#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
using System.CommandLine;
#endif
#if WINDOWS
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
#endif

// ReSharper disable once CheckNamespace
namespace BD.WTTS;

/// <summary>
/// 应用程序启动
/// </summary>
public abstract partial class Startup
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetConsoleTitle(string title)
    {
        try
        {
            Console.Title = title;
        }
        catch
        {
            // 无控制台的宿主（GUI 子系统、控制台已分离或已关闭）设置标题必然失败，
            // 标题只是提示信息，失败不影响启动，忽略即可
        }
    }

#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
    string[]? args;

    public Startup(string[]? args = null)
    {
        // 从 Main 函数中启动传递 string[] args，从其他地方启动传递 null
        this.args = args;
        instance = this;
    }

#if WINDOWS
    /// <summary>
    /// 处理协议激活参数
    /// </summary>
    /// <param name="args"></param>
    /// <returns></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static string[]? HandleProtocolActivation(ProtocolActivatedEventArgs args)
    {
        var uri = args.Uri;
        if (uri != null)
        {
            var urlString = uri.ToString();
            var argsByCustomUrlScheme = GetArgsByCustomUrlScheme(urlString);
            if (argsByCustomUrlScheme != null)
            {
                return argsByCustomUrlScheme;
            }

        }
        return null;
    }
#endif

    /// <summary>
    /// 获取命令行参数，返回 <see langword="null"/> 时执行退出
    /// </summary>
    /// <returns></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    string[]? GetCommandLineArgs()
    {
        if (IsDesignMode)
            return Array.Empty<string>();

#if WINDOWS
        if (DesktopBridge.IsRunningAsUwp)
        {
            var activatedArgs = AppInstance.GetActivatedEventArgs();
            if (activatedArgs != null)
            {
                switch (activatedArgs.Kind)
                {
                    case ActivationKind.Protocol:
                        if (activatedArgs is ProtocolActivatedEventArgs protocolActivatedEventArgs)
                        {
                            var handledArgs = HandleProtocolActivation(protocolActivatedEventArgs);
                            if (handledArgs != null)
                                this.args = handledArgs;
                        }
                        break;
                    case ActivationKind.StartupTask:
                        this.args = IPlatformService.SystemBootRunArguments.Split(' ');
                        break;
                }
            }
        }
#endif

        Span<string> args;
        if (this.args != null)
        {
            args = this.args.AsSpan();
        }
        else
        {
            // Environment.GetCommandLineArgs()[0] 为程序启动进程文件路径
            args = Environment.GetCommandLineArgs().AsSpan();
            args = args[1..];
        }

        if (args.Length >= 1)
        {
            #region CUSTOM_URL_SCHEME

            bool analysisCustomUrlSchemeArgs = true;

#if WINDOWS
            if (DesktopBridge.IsRunningAsUwp)
            {
                // 已由 HandleProtocolActivation 处理
                analysisCustomUrlSchemeArgs = false;
            }
#endif

            if (analysisCustomUrlSchemeArgs)
            {
                var argsByCustomUrlScheme = GetArgsByCustomUrlScheme(args[0]);
                if (argsByCustomUrlScheme != null)
                {
                    args = argsByCustomUrlScheme;
                }
            }

            #endregion
        }

        IsMainProcess = args.IsEmpty;
        IsConsoleLineToolProcess = !IsMainProcess &&
            string.Equals(args[0], clt_, StringComparison.OrdinalIgnoreCase);

        if (IsConsoleLineToolProcess) // 命令行模式
        {
            if (args.Length == 2 &&
                string.Equals(args[1], command_main,
                StringComparison.OrdinalIgnoreCase))
            {
                // -clt main 禁止使用此参数
                return null;
            }
            else
            {
                args = args[1..];
                if (args.IsEmpty)
                {
                    // 无参数且不为主进程的清空使用 help 参数
                    return new[] { help_ };
                }
                return args.ToArray();
            }
        }
        else
        {
            // 返回启动主进程的参数
            return new[] { command_main };
        }
    }

    #region 自定义协议

    const string customUrlSchemeArgs = $"{Constants.CUSTOM_URL_SCHEME}args";
    const string customUrlSchemeArgs2 = $"{Constants.CUSTOM_URL_SCHEME}args/";

    static string[]? GetArgsByCustomUrlScheme(string urlString)
    {
        if (urlString.StartsWith(customUrlSchemeArgs2, StringComparison.OrdinalIgnoreCase))
        {
            return GetArgsByCustomUrlSchemeCore(urlString[customUrlSchemeArgs2.Length..]);
        }
        else if (urlString.StartsWith(customUrlSchemeArgs, StringComparison.OrdinalIgnoreCase))
        {
            return GetArgsByCustomUrlSchemeCore(urlString[customUrlSchemeArgs.Length..]);
        }
        return null;
    }

    static string[] GetArgsByCustomUrlSchemeCore(string value)
    {
        var args = HttpUtility.UrlDecode(value).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return args;
    }

    #endregion

    /// <summary>
    /// 启动应用程序
    /// </summary>
    /// <returns></returns>
    public virtual async Task<int> StartAsync()
    {
#if DEBUG
        Console.WriteLine("BaseDirectory: " + AppContext.BaseDirectory);
#endif
        if (!IsDesignMode)
            ThreadPoolHelper.ConfigureMinThreads();
#if DEBUG && WINDOWS
        if (!IsDesignMode)
        {
            var apartmentState = Thread.CurrentThread.GetApartmentState();
            if (apartmentState != ApartmentState.STA)
            {
                throw new ArgumentOutOfRangeException("CurrentThread != ApartmentState.STA");
            }
        }

#endif

#if WINDOWS
        var isRunningAsUwp = DesktopBridgeHelper.Init();
#else
        // 非 Windows 平台没有 UWP 概念，固定为 false，仅用于让 InitFileSystem 的参数在所有平台上一致
        const bool isRunningAsUwp = false;
#endif

        try
        {
#if STARTUP_WATCH_TRACE || DEBUG
            WatchTrace.Start();
#endif

            var args = GetCommandLineArgs();
            if (args == null)
                return 0;

            if (args.FirstOrDefault() == IPlatformService.IPCRoot.CommandName)
            {
                ModuleName = IPlatformService.IPCRoot.moduleName;
            }

            if (!RunPlatformPrerequisite(args))
                return 0;

            ConfigureCustomAppDomain();

            ConfigureRuntime();

            if (!InitFileSystem(isRunningAsUwp))
                return 401;

            InitLog();

            GlobalExceptionHandler.Init();

            #region InitSettings 初始化设置项

            if (!IsDesignMode)
            {
#if DBREEZE
                throw new NotImplementedException("TODO");
                SettingsProviderV3.Migrate();
                if (isTrace) StartWatchTrace.Record("SettingsHost.Migrate");
                PreferencesPlatformServiceImplV2.Migrate();
                if (isTrace) StartWatchTrace.Record("Preferences.Migrate");
#endif
            }

            #endregion

#if STARTUP_WATCH_TRACE || DEBUG
            WatchTrace.StopWriteTotal();
#endif
            if (IsDesignMode)
                return 0;

            return await RunCommandsAsync(args);
        }
        catch (Exception ex)
        {
            GlobalExceptionHandler.Handler(ex, nameof(StartAsync));
            throw;
        }
        finally
        {
            await DisposeApplicationAsync();
        }
    }

    /// <summary>
    /// 平台先决条件，返回 <see langword="false"/> 时执行退出
    /// </summary>
    /// <param name="args">命令行参数</param>
    bool RunPlatformPrerequisite(string[] args)
    {
        if (!IsDesignMode) // 仅在非设计器中执行
        {
#if WINDOWS // Windows 需要检查兼容性
            if (args.Length == 0 && !IsCustomEntryPoint && !CompatibilityCheck(AppContext.BaseDirectory))
                return false;
#elif MACOS // macOS 需要初始化 NSApplication
            NSApplication.Init();
#endif
#if STARTUP_WATCH_TRACE || DEBUG
            WatchTrace.Record("PlatformPrerequisite");
#endif
        }
        return true;
    }

    /// <summary>
    /// 自定义应用程序域：程序集加载监听、本机库导入解析与程序集解析
    /// </summary>
    void ConfigureCustomAppDomain()
    {
#if WINDOWS || LINUX
#if WINDOWS && !WTTS_NATIVE_AOT
        GlobalDllImportResolver.RegisterJitResolver();
#else
        // 监听当前应用程序域的程序集加载
        AppDomain.CurrentDomain.AssemblyLoad += (_, args)
            => CurrentDomain_AssemblyLoad(args.LoadedAssembly);
        static void CurrentDomain_AssemblyLoad(Assembly loadedAssembly)
        {
#if DEBUG
            if (DebugConsole.WriteAssemblyLoad)
            {
                DebugConsole.WriteLine($"loadasm: {loadedAssembly}, location: {loadedAssembly.Location}");
            }
#endif
            // 使用 native 文件夹导入解析本机库
            try
            {
                NativeLibrary.SetDllImportResolver(loadedAssembly, GlobalDllImportResolver.Delegate);
            }
            catch
            {
                // ArgumentNullException assembly 或 resolver 为 null。
                // ArgumentException 已为此程序集设置解析程序。
                // 此每程序集解析程序是第一次尝试解析此程序集启动的本机库加载。
                // 此方法的调用方应仅为自己的程序集注册解析程序。
                // 每个程序集只能注册一个解析程序。 尝试注册第二个解析程序失败并出现 InvalidOperationException。
                // https://learn.microsoft.com/zh-cn/dotnet/api/system.runtime.interopservices.nativelibrary.setdllimportresolver
            }
        }
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        foreach (var assembly in assemblies)
            CurrentDomain_AssemblyLoad(assembly);
#endif
#if STARTUP_WATCH_TRACE || DEBUG
        WatchTrace.Record("CustomAppDomain.AssemblyLoad");
#endif

#if !WTTS_NATIVE_AOT
        // 自定义当前应用程序域程序集解析
        static string GetAssemblyLocation()
        {
            try
            {
                var value = typeof(Startup).Assembly.Location;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    value = Path.GetDirectoryName(value);
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        return value;
                    }
                }
            }
            catch
            {
                // 单文件/裁剪等场景下取程序集位置可能失败或为空，退回 AppContext.BaseDirectory 即可
            }
            return AppContext.BaseDirectory;
        }
        var assemblyLocation = GetAssemblyLocation();
        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
        {
            try
            {
                var nameSpan = args.Name.AsSpan().TrimStart();
                var commaIndex = nameSpan.IndexOf(',');
                var simpleName = commaIndex >= 0 ? nameSpan[..commaIndex].TrimEnd() : nameSpan;
                if (!simpleName.IsEmpty)
                {
                    if (simpleName.EndsWith(".resources", StringComparison.Ordinal))
                    {
                        // System.Composition.Convention.resources
                        goto RENULL;
                    }
                    // 当前根目录下搜索程序集
                    var fileName = string.Concat(simpleName, ".dll");
                    var filePath = Path.Combine(assemblyLocation, fileName);
                    if (File.Exists(filePath))
                        return Assembly.LoadFrom(filePath);
                }
            }
            catch
            {
                // 候选文件损坏或加载失败时返回 null，交回 CLR 默认解析，DEBUG 下另有调试输出
            }
#if DEBUG
            if (DebugConsole.WriteAssemblyResolve)
            {
                DebugConsole.WriteLine($"asm-resolve fail, name: {args.Name}");
            }
#endif
        RENULL: return null;
        };
#if STARTUP_WATCH_TRACE || DEBUG
        WatchTrace.Record("CustomAppDomain.AssemblyResolve");
#endif
#endif
#endif
    }

    /// <summary>
    /// 运行时配置：序列化格式化器注册与编码提供程序
    /// </summary>
    void ConfigureRuntime()
    {
        // 注册 MemoryPack 某些自定义类型的格式化，如 Cookie, IPAddress, RSAParameters
        HashSet<Type> types = new();
        MemoryPackFormatters.OnRegister = type => types.Add(type);
        MemoryPackFormatterProvider.Register<MemoryPackFormatters>();
        MemoryPackFormatters.OnRegister = null;
        InitNJsonSerializer(types);

        // 添加 .NET Framework 中可用的代码页提供对编码提供程序
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

#if !NET6_0_OR_GREATER
        // fix The request was aborted: Could not create SSL/TLS secure channel
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13;
#endif

#if STARTUP_WATCH_TRACE || DEBUG
        WatchTrace.Record("RuntimeConfiguration");
#endif
    }

    /// <summary>
    /// 初始化文件系统，返回 <see langword="false"/> 时执行退出
    /// </summary>
    /// <param name="isRunningAsUwp">当前是否以 UWP 方式运行，仅 Windows 使用</param>
    bool InitFileSystem(bool isRunningAsUwp)
    {
        // 设置 IOPath.AppDataDirectory 与 IOPath.CacheDirectory 的路径
        try
        {
#if MACOS || MACCATALYST || IOS
            MacCatalystFileSystem.InitFileSystem();
#elif LINUX
            LinuxFileSystem.InitFileSystem();
#elif WINDOWS
            if (isRunningAsUwp)
            {
                WindowsRuntimeFileSystem.InitFileSystem();
            }
            else
            {
                WindowsFileSystem.InitFileSystem();
            }
#elif ANDROID
            FileSystemEssentials.InitFileSystem();
#else
            FileSystem2.InitFileSystem();
#endif
        }
        catch (UnauthorizedAccessException ex)
        {
#if WINDOWS
            var mbText =
$"""
Failed to initialize FileSystem, access denied.
{ex}
""";
            GlobalExceptionHandler.ShowApplicationCrash(mbText);
#endif
            return false;
        }

        // 设置仓储层数据库文件存放路径
        Repository.DataBaseDirectory = IOPath.AppDataDirectory;
#if STARTUP_WATCH_TRACE || DEBUG
        WatchTrace.Record("InitFileSystem");
#endif
        return true;
    }

    /// <summary>
    /// 初始化日志
    /// </summary>
    void InitLog()
    {
        string? logDirPath = null, mainProcessModuleName = null;
        switch (ModuleName)
        {
            case IPlatformService.IPCRoot.moduleName:
                mainProcessModuleName = IPlatformService.IPCRoot.moduleName;
                break;
        }
        IPCSubProcessFileSystem.InitLog(
            ref logDirPath,
            mainProcessModuleName
#if STARTUP_WATCH_TRACE || DEBUG
#pragma warning disable IDE0079 // 请删除不必要的忽略
#pragma warning disable SA1001 // Commas should be spaced correctly
#pragma warning disable SA1115 // Parameter should follow comma
#pragma warning disable SA1113 // Comma should be on the same line as previous parameter
                , watchTrace: true
#pragma warning restore SA1113 // Comma should be on the same line as previous parameter
#pragma warning restore SA1115 // Parameter should follow comma
#pragma warning restore SA1001 // Commas should be spaced correctly
#pragma warning restore IDE0079 // 请删除不必要的忽略
#endif
            );
        IApplication.LogDirPath = logDirPath!;
    }

    /// <summary>
    /// 注册命令行并执行，执行结束后调用插件的退出回调
    /// </summary>
    /// <param name="args">命令行参数</param>
    async Task<int> RunCommandsAsync(string[] args)
    {
        // https://docs.microsoft.com/zh-cn/archive/msdn-magazine/2019/march/net-parse-the-command-line-with-system-commandline
        var rootCommand = new RootCommand(Strings.L10nCore_CommandLineTools);
        ConfigureCommands(rootCommand);

        var exitCode = await rootCommand.Parse(args).InvokeAsync();

        if (TryGetPlugins(out var plugins))
        {
            foreach (var plugin in plugins)
            {
                try
                {
                    await plugin.OnExit();
                }
                catch (Exception ex)
                {
                    GlobalExceptionHandler.Handler(ex,
                        $"{plugin.UniqueEnglishName}{nameof(IPlugin.OnExit)}");
                }
            }
        }

        return exitCode;
    }

    /// <summary>
    /// 退出流程：释放应用、依赖注入容器与日志系统
    /// </summary>
    async Task DisposeApplicationAsync()
    {
        if (!IsDesignMode)
        {
            try
            {
                await DisposeAppAsync();
            }
            catch (Exception ex)
            {
                GlobalExceptionHandler.Handler(ex, nameof(DisposeAppAsync));
            }

            try
            {
#if MACOS
                Ioc.Dispose();
#else
                await Ioc.DisposeAsync();
#endif
            }
            catch (Exception ex)
            {
                const string _name = $"{nameof(Ioc)}.{nameof(Ioc.DisposeAsync)}";
                GlobalExceptionHandler.Handler(ex, _name);
            }

            try
            {
                NLogManager.Shutdown();
            }
            catch
            {
                // 退出流程中日志系统可能尚未初始化或已关闭，失败不影响退出，忽略即可
            }

#if WINDOWS || LINUX || APP_REVERSE_PROXY
            try
            {
                VisualStudioAppCenterSDK.UtilsImpl.Instance.OnExit(null, EventArgs.Empty);
            }
            catch
            {
                // 退出时的遥测上报失败（网络不可用、SDK 未初始化等）不影响退出，忽略即可
            }
#endif

            switch (ModuleName)
            {
                case IPlatformService.IPCRoot.moduleName:
#if WINDOWS
                    try
                    {
                        // 退出时执行覆盖更新
                        IAppUpdateService.OverwriteUpgrade();
                    }
                    catch
                    {
                        // 此处写不了日志
                    }
#endif
                    break;
            }
        }
    }
#endif
}
