using dotnetCampus.Ipc.CompilerServices.GeneratedProxies;
using dotnetCampus.Ipc.Context;
using dotnetCampus.Ipc.Pipes;
using dotnetCampus.Ipc.Utils.Logging;
using IPCLogLevel = dotnetCampus.Ipc.Utils.Logging.LogLevel;
using MSEXLogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 把 dotnetCampus.Ipc 的日志转发到 <see cref="ILoggerFactory"/>
/// <para>主进程与子进程共用这一份实现，避免两个程序集各写一份</para>
/// </summary>
public sealed class IpcLogger_ : IpcLogger
{
    readonly ILogger logger;

    public IpcLogger_(ILoggerFactory loggerFactory, string name) : base(name)
    {
        logger = loggerFactory.CreateLogger(name);
    }

    static MSEXLogLevel Convert(IPCLogLevel logLevel)
    {
        if (logLevel <= IPCLogLevel.Debug)
            return MSEXLogLevel.Debug;
        return (MSEXLogLevel)logLevel;
    }

    protected override void Log<TState>(
        IPCLogLevel logLevel,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        logger.Log(Convert(logLevel), default, state, exception, formatter);
    }
}

/// <summary>
/// 命名管道客户端连接的校验结果
/// </summary>
internal enum PipeClientValidationResult
{
    /// <summary>
    /// 对端校验通过，允许连接
    /// </summary>
    Allow,

    /// <summary>
    /// 无法取得对端进程 PID，未做对端校验，按现状放行
    /// </summary>
    AllowWithoutPeerVerification,

    /// <summary>
    /// 对端不是自身程序，拒绝连接
    /// </summary>
    Reject,
}

public sealed class IPCSubProcessServiceImpl : IPCSubProcessService
{
    bool disposedValue;
    IpcProvider? ipcProvider;
    PeerProxy? peer;
    TaskCompletionSource? tcs;
    readonly ILoggerFactory loggerFactory;

    public IPCSubProcessServiceImpl(ILoggerFactory loggerFactory)
    {
        this.loggerFactory = loggerFactory;
    }

    /// <summary>
    /// 按 PID 获取进程，接口与实现共用这一份
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryGetProcessById(int pid, [NotNullWhen(true)] out Process? process)
    {
        try
        {
            process = Process.GetProcessById(pid);
            return true;
        }
        catch
        {
            // 异常不记录日志
            process = null;
            return false;
        }
    }

    static bool IsAllowedLinuxBundledHost(string localPath, string peerPath, int peerPid)
    {
        if (!OperatingSystem.IsLinux())
            return false;

        var hostIsLocal = string.Equals(Path.GetFileName(localPath), "dotnet", StringComparison.Ordinal);
        var hostPath = hostIsLocal ? localPath : peerPath;
        var acceleratorPath = hostIsLocal ? peerPath : localPath;
        if (!string.Equals(Path.GetFileName(hostPath), "dotnet", StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(acceleratorPath), "Steam++.Accelerator", StringComparison.Ordinal))
            return false;

        var hostPid = hostIsLocal ? Environment.ProcessId : peerPid;
        try
        {
            var args = File.ReadAllText($"/proc/{hostPid}/cmdline").Split('\0');
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
                return false;
            var workingDirectory = Directory.ResolveLinkTarget($"/proc/{hostPid}/cwd", true)?.FullName;
            if (workingDirectory == null)
                return false;
            return IsAllowedLinuxBundledHostPath(hostPath, acceleratorPath, args[1], workingDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[IPC startup] Could not inspect bundled host PID {hostPid}: {ex.Message}");
            return false;
        }
    }

    static bool IsAllowedLinuxBundledHostPath(string hostPath, string acceleratorPath, string assemblyPath, string workingDirectory)
    {
        hostPath = Path.GetFullPath(hostPath);
        acceleratorPath = Path.GetFullPath(acceleratorPath);
        var runtimeDirectory = Path.GetDirectoryName(hostPath);
        if (runtimeDirectory == null || !string.Equals(Path.GetFileName(runtimeDirectory), "dotnet", StringComparison.Ordinal))
            return false;
        var appDirectory = Path.GetDirectoryName(runtimeDirectory);
        if (appDirectory == null)
            return false;

        return string.Equals(hostPath, Path.Combine(appDirectory, "dotnet", "dotnet"), StringComparison.Ordinal) &&
            string.Equals(acceleratorPath, Path.Combine(appDirectory, "modules", "Accelerator", "Steam++.Accelerator"), StringComparison.Ordinal) &&
            string.Equals(Path.GetFullPath(assemblyPath, workingDirectory), Path.Combine(appDirectory, "assemblies", "Steam++.dll"), StringComparison.Ordinal);
    }

    internal static bool CheckBePid(Process proc) => CheckBePid(proc, out _);

    internal static bool CheckBePid(Process proc, [NotNullWhen(false)] out string? rejectReason)
    {
        if (proc.Id == Environment.ProcessId)
        {
            rejectReason = null;
            return true;
        }

        var procPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(procPath))
        {
            rejectReason = "无法读取自身可执行文件路径，无法校验对端进程。";
            return false;
        }

        var fn = proc.TryGetMainModule()?.FileName;
        return CheckBePidCore(procPath, fn, proc.Id, out rejectReason);
    }

    /// <summary>
    /// 校验对端进程的可执行文件是否为自身程序
    /// </summary>
    /// <param name="localPath">自身可执行文件路径</param>
    /// <param name="peerPath">对端可执行文件路径，为 null 表示读取失败</param>
    /// <param name="peerPid">对端进程 PID</param>
    /// <param name="rejectReason">拒绝原因，仅在返回 false 时有值</param>
    internal static bool CheckBePidCore(string localPath, string? peerPath, int peerPid, [NotNullWhen(false)] out string? rejectReason)
    {
        if (string.IsNullOrWhiteSpace(peerPath))
        {
            rejectReason = $"无法读取对端进程 {peerPid} 的主模块路径（进程可能已退出，或当前进程权限不足），无法确认对端是否为自身程序。";
            return false;
        }

        string? debugAcceleratorPath = null;
#if DEBUG
        // Debug builds load the accelerator from the project output rather than modules/.
        var mainName = OperatingSystem.IsWindows() ? "Steam++.exe" : "Steam++";
        var mainPath = string.Equals(Path.GetFileName(localPath), mainName, StringComparison.OrdinalIgnoreCase) ? localPath : peerPath;
        var directory = Directory.GetParent(Path.GetFullPath(mainPath));
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "WattToolkit.slnx")))
            directory = directory.Parent;
        if (directory != null)
            debugAcceleratorPath = Path.Combine(directory.FullName, "src", "BD.WTTS.Client.Plugins.Accelerator.ReverseProxy", "bin", "Debug", $"net{Environment.Version.Major}.{Environment.Version.Minor}", OperatingSystem.IsWindows() ? "Steam++.Accelerator.exe" : "Steam++.Accelerator");
#endif
        // 不再使用 AssemblyInfo.ValidateAssembly 兜底：它只比对 PE 版本资源字符串，
        // 任何可执行文件都能伪造，路径限制因此形同虚设。改为要求对端位于自身安装目录树内。
        if (IsAllowedPeerPath(localPath, peerPath, debugAcceleratorPath) ||
            IsAllowedLinuxBundledHost(localPath, peerPath, peerPid) ||
            IsAllowedPeerDirectory(localPath, peerPath))
        {
            rejectReason = null;
            return true;
        }

        rejectReason = $"对端进程 {peerPid} 的可执行文件 {peerPath} 不在允许的路径内（自身可执行文件：{localPath}）。";
        return false;
    }

    static bool IsAllowedPeerPath(string localPath, string peerPath, string? debugAcceleratorPath)
    {
        localPath = Path.GetFullPath(localPath);
        peerPath = Path.GetFullPath(peerPath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(localPath, peerPath, comparison))
            return true;

        var mainName = OperatingSystem.IsWindows() ? "Steam++.exe" : "Steam++";
        var acceleratorName = OperatingSystem.IsWindows() ? "Steam++.Accelerator.exe" : "Steam++.Accelerator";
        var mainPath = string.Equals(Path.GetFileName(localPath), mainName, comparison) ? localPath : peerPath;
        var acceleratorPath = mainPath == localPath ? peerPath : localPath;
        if (!string.Equals(Path.GetFileName(mainPath), mainName, comparison) ||
            !string.Equals(Path.GetFileName(acceleratorPath), acceleratorName, comparison))
            return false;

        var mainDirectory = Path.GetDirectoryName(mainPath)!;
        var contentsDirectory = Directory.GetParent(mainDirectory);
        var modulesDirectory = Path.Combine(mainDirectory, "modules");
        if (OperatingSystem.IsMacOS() &&
            string.Equals(Path.GetFileName(mainDirectory), "MacOS", comparison) &&
            contentsDirectory != null &&
            string.Equals(contentsDirectory.Name, "Contents", comparison))
        {
            modulesDirectory = Path.Combine(contentsDirectory.FullName, "MonoBundle", "modules");
        }
        var packagedPath = Path.GetFullPath(Path.Combine(modulesDirectory, "Accelerator", acceleratorName));
        return string.Equals(acceleratorPath, packagedPath, comparison) ||
            (debugAcceleratorPath != null && string.Equals(acceleratorPath, Path.GetFullPath(debugAcceleratorPath), comparison));
    }

    /// <summary>
    /// 应用安装目录树中已知的布局层级名称，用于向上定位应用安装根目录
    /// </summary>
    static readonly string[] KnownLayoutDirectoryNames =
    [
        "Accelerator",
        "assemblies",
        "Contents",
        "dotnet",
        "MacOS",
        "modules",
        "MonoBundle",
    ];

    /// <summary>
    /// 对端可执行文件必须位于自身安装目录树内
    /// <para>取代原先只比对 PE 版本资源字符串的 <c>AssemblyInfo.ValidateAssembly</c> 兜底：
    /// 任何可执行文件都能伪造版本信息，路径限制因此形同虚设。</para>
    /// </summary>
    internal static bool IsAllowedPeerDirectory(string localPath, string peerPath)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullPeerPath = Path.GetFullPath(peerPath);
        foreach (var directory in GetExpectedPeerDirectories(localPath))
        {
            var prefix = Path.GetFullPath(directory);
            if (!prefix.EndsWith(Path.DirectorySeparatorChar))
                prefix += Path.DirectorySeparatorChar;
            if (fullPeerPath.StartsWith(prefix, comparison))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 允许对端可执行文件所在的目录：自身可执行文件所在目录，以及沿已知安装布局层级向上定位到的应用安装根目录
    /// </summary>
    internal static IEnumerable<string> GetExpectedPeerDirectories(string localPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(localPath));
        // 自身位于文件系统根目录时不作为允许目录，避免退化为允许整个磁盘
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(Path.GetFileName(directory)))
            yield break;

        // 自身可执行文件所在目录始终允许
        yield return directory;

        // 只沿已知的安装布局层级向上，最多 4 层；遇到未知目录名即停止，
        // 因此不会退化为允许上级共享目录或整个磁盘根目录
        for (var depth = 0; depth < 4; depth++)
        {
            var name = Path.GetFileName(directory);
            var isKnownLayout = OperatingSystem.IsWindows()
                ? KnownLayoutDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase)
                : KnownLayoutDirectoryNames.Contains(name, StringComparer.Ordinal);
            if (!isKnownLayout)
                yield break;

            var parent = Directory.GetParent(directory);
            // 文件系统根目录不作为允许目录
            if (parent == null || string.IsNullOrEmpty(Path.GetFileName(parent.FullName)))
                yield break;

            directory = parent.FullName;
            yield return directory;
        }
    }

    internal static bool CheckBePid(int pid) => CheckBePid(pid, out _);

    internal static bool CheckBePid(int pid, [NotNullWhen(false)] out string? rejectReason)
    {
        if (pid == Environment.ProcessId)
        {
            rejectReason = null;
            return true;
        }
        if (!TryGetProcessById(pid, out var proc))
        {
            rejectReason = $"无法找到对端进程 {pid}（进程可能已退出），无法确认对端是否为自身程序。";
            return false;
        }
        using (proc)
        {
            return CheckBePid(proc, out rejectReason);
        }
    }

    /// <summary>
    /// 未做对端校验的告警最小间隔，避免每条连接都写一条日志
    /// </summary>
    const long SkippedPeerValidationLogIntervalMilliseconds = 5 * 60 * 1000;

    static long lastSkippedPeerValidationLogTickCount64 = -SkippedPeerValidationLogIntervalMilliseconds;

    /// <summary>
    /// 是否需要记录「未做对端校验」的告警，按时间节流
    /// </summary>
    internal static bool ShouldLogSkippedPeerValidation(long tickCount64)
    {
        var last = Interlocked.Read(ref lastSkippedPeerValidationLogTickCount64);
        if (tickCount64 - last < SkippedPeerValidationLogIntervalMilliseconds)
            return false;
        Interlocked.Exchange(ref lastSkippedPeerValidationLogTickCount64, tickCount64);
        return true;
    }

    /// <summary>
    /// 校验命名管道客户端连接
    /// </summary>
    /// <param name="clientProcessId">对端进程 PID，由 IPC 库提供</param>
    /// <param name="peerProcessIdSupported">当前平台是否能取得对端进程 PID</param>
    /// <param name="reason">放行但未校验、或拒绝时的原因</param>
    internal static PipeClientValidationResult ValidatePipeClient(int? clientProcessId, bool peerProcessIdSupported, out string? reason)
    {
        if (!peerProcessIdSupported)
        {
            // 已知限制：非 Windows 上 ref/dotnetCampus.Ipc 只在 Windows 调用 GetNamedPipeClientProcessId，
            // 事件参数里既没有对端 PID 也没有管道流，因此这里无法做任何对端校验，只能放行。
            reason = "当前平台无法取得命名管道对端进程 PID（IPC 库仅在 Windows 上提供对端 PID），未做对端校验。";
            return PipeClientValidationResult.AllowWithoutPeerVerification;
        }

        if (!clientProcessId.HasValue)
        {
            reason = "无法取得命名管道对端进程 PID，无法确认对端是否为自身程序。";
            return PipeClientValidationResult.Reject;
        }

        if (!CheckBePid(clientProcessId.Value, out reason))
            return PipeClientValidationResult.Reject;

        reason = null;
        return PipeClientValidationResult.Allow;
    }

    internal static void ValidateNamedPipeClientConnection(object? s, NamedPipeClientConnectingEventArgs e)
    {
#if DEBUG
        Log.Info(nameof(IPCSubProcessServiceImpl), "服务端正在校验命名管道客户端进程，{ClientProcessId}", e.ClientProcessId);
#endif
        try
        {
            // The shared IPC library targets plain net11.0 and does not define WINDOWS.
            var result = ValidatePipeClient(e.ClientProcessId, peerProcessIdSupported: OperatingSystem.IsWindows(), out var reason);
            switch (result)
            {
                case PipeClientValidationResult.Allow:
                    break;
                case PipeClientValidationResult.AllowWithoutPeerVerification:
                    // 未校验就放行属于已知限制，必须留痕；按时间节流，避免每次连接刷屏
                    if (ShouldLogSkippedPeerValidation(Environment.TickCount64))
                        Log.Warn(nameof(IPCSubProcessServiceImpl), "命名管道客户端连接未做对端校验：{reason}", reason);
                    break;
                default:
                    Log.Error(nameof(IPCSubProcessServiceImpl), "命名管道客户端连接被拒绝：{reason}", reason);
                    e.AllowConnection = false;
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error(nameof(IPCSubProcessServiceImpl), ex, "IpcConfiguration.NamedPipeClientConnecting fail");
            e.AllowConnection = false;
        }
    }

    public async Task RunAsync(string moduleName, TaskCompletionSource tcs, string pipeName,
        Action<IpcProvider>? configureIpcProvider = null)
    {
        this.tcs = tcs;
        var ipcCfg = new IpcConfiguration
        {
            IpcLoggerProvider = _ => new IpcLogger_(loggerFactory, nameof(IPCSubProcessServiceImpl)),
        };
#if WTTS_NATIVE_AOT
        ipcCfg.IpcObjectSerializer = dotnetCampus.Ipc.Serialization.GeneratedIpcJsonSerializer.Instance;
#endif
        ipcCfg.NamedPipeClientConnecting += ValidateNamedPipeClientConnection;
        ipcProvider = new IpcProvider(IPCSubProcessModuleService.Constants.GetClientPipeName(moduleName, pipeName), ipcCfg);
        ipcProvider.CreateIpcJoint<IPCSubProcessModuleService>(new IPCSubProcessModuleServiceImpl(this));
        configureIpcProvider?.Invoke(ipcProvider);
        ipcProvider.StartServer();

        peer = await ipcProvider.GetAndConnectToPeerAsync(pipeName);
    }

    sealed class IPCSubProcessModuleServiceImpl : IPCSubProcessModuleService
    {
        readonly IPCSubProcessServiceImpl impl;

        public IPCSubProcessModuleServiceImpl(IPCSubProcessServiceImpl impl)
        {
            this.impl = impl;
        }

        public void Dispose() => impl.Dispose();
    }

    public T? GetService<T>() where T : class
    {
        if (ipcProvider != null && peer != null)
        {
            return ipcProvider.CreateIpcProxy<T>(peer);
        }
        return default;
    }

    void Dispose(bool disposing)
    {
        if (!disposedValue)
        {
            if (disposing)
            {
                // 释放托管状态(托管对象)
                try
                {
                    ipcProvider?.Dispose();
                }
                catch (InvalidOperationException)
                {
                    // Unhandled exception. System.InvalidOperationException: 未启动之前，不能获取 IpcServerService 属性的值
                    // at dotnetCampus.Ipc.Pipes.IpcProvider.get_IpcServerService()
                    // at dotnetCampus.Ipc.Pipes.IpcProvider.Dispose()
                    // at BD.WTTS.Services.Implementation.IPCServiceImpl.Dispose(Boolean disposing)
                }
                tcs?.TrySetResult();
            }

            // 释放未托管的资源(未托管的对象)并重写终结器
            // 将大型字段设置为 null
            peer = null;
            ipcProvider = null;
            disposedValue = true;
        }
    }

    public void Dispose()
    {
        // 不要更改此代码。请将清理代码放入“Dispose(bool disposing)”方法中
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}
