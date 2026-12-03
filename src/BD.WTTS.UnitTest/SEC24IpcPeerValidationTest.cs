using BD.WTTS.Services.Implementation;
using dotnetCampus.Ipc.Utils.Logging;

namespace BD.WTTS.UnitTest;

/// <summary>
/// SEC24：IPC 对端路径校验、拒绝路径与去重
/// <para>被测成员是 BD.WTTS.Client.IPC 程序集里的 internal 成员，测试程序集不可直接访问，统一走反射。</para>
/// </summary>
public sealed class SEC24IpcPeerValidationTest
{
    const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    static MethodInfo GetStaticMethod(Type type, string name)
        => type.GetMethod(name, StaticMembers)
        ?? throw new AssertionException($"{type.FullName}.{name} 不存在，测试与生产实现已不同步。");

    static bool InvokeIsAllowedPeerDirectory(string localPath, string peerPath)
        => (bool)GetStaticMethod(typeof(IPCSubProcessServiceImpl), "IsAllowedPeerDirectory")
            .Invoke(null, new object?[] { localPath, peerPath })!;

    static string[] InvokeGetExpectedPeerDirectories(string localPath)
        => ((IEnumerable<string>)GetStaticMethod(typeof(IPCSubProcessServiceImpl), "GetExpectedPeerDirectories")
            .Invoke(null, new object?[] { localPath })!).ToArray();

    static (bool allowed, string? reason) InvokeCheckBePidCore(string localPath, string? peerPath, int peerPid)
    {
        var args = new object?[] { localPath, peerPath, peerPid, null };
        var allowed = (bool)GetStaticMethod(typeof(IPCSubProcessServiceImpl), "CheckBePidCore").Invoke(null, args)!;
        return (allowed, (string?)args[3]);
    }

    static (string result, string? reason) InvokeValidatePipeClient(int? clientProcessId, bool peerProcessIdSupported)
    {
        var args = new object?[] { clientProcessId, peerProcessIdSupported, null };
        var result = GetStaticMethod(typeof(IPCSubProcessServiceImpl), "ValidatePipeClient").Invoke(null, args)!;
        return (result.ToString()!, (string?)args[2]);
    }

    static bool InvokeShouldLogSkippedPeerValidation(long tickCount64)
        => (bool)GetStaticMethod(typeof(IPCSubProcessServiceImpl), "ShouldLogSkippedPeerValidation")
            .Invoke(null, new object?[] { tickCount64 })!;

    #region 对端目录约束（取代可伪造的 AssemblyInfo.ValidateAssembly 兜底）

    [Test]
    public void PeerInsideTheApplicationTreeIsAllowed()
    {
        var root = Path.GetFullPath(Path.Combine("test-app"));
        var main = Path.Combine(root, "Steam++.exe");
        var accelerator = Path.Combine(root, "modules", "Accelerator", "Steam++.Accelerator.exe");

        Assert.Multiple(() =>
        {
            Assert.That(InvokeIsAllowedPeerDirectory(main, accelerator), Is.True);
            Assert.That(InvokeIsAllowedPeerDirectory(accelerator, main), Is.True);
        });
    }

    [Test]
    public void BundledRuntimeHostInsideTheApplicationTreeIsAllowed()
    {
        var root = Path.GetFullPath(Path.Combine("test-app"));
        var host = Path.Combine(root, "dotnet", "dotnet");
        var accelerator = Path.Combine(root, "modules", "Accelerator", "Steam++.Accelerator");

        Assert.Multiple(() =>
        {
            Assert.That(InvokeIsAllowedPeerDirectory(host, accelerator), Is.True);
            Assert.That(InvokeIsAllowedPeerDirectory(accelerator, host), Is.True);
        });
    }

    [Test]
    public void MacOsBundleContentsIsAnExpectedRoot()
    {
        var contents = Path.GetFullPath(Path.Combine("WattToolkit.app", "Contents"));
        var main = Path.Combine(contents, "MacOS", "Steam++");
        var accelerator = Path.Combine(contents, "MonoBundle", "modules", "Accelerator", "Steam++.Accelerator");

        Assert.Multiple(() =>
        {
            Assert.That(InvokeIsAllowedPeerDirectory(main, accelerator), Is.True);
            Assert.That(InvokeIsAllowedPeerDirectory(accelerator, main), Is.True);
        });
    }

    [Test]
    public void PeerOutsideTheApplicationTreeIsRejected()
    {
        var local = Path.GetFullPath(Path.Combine("test-app", "Steam++.exe"));
        var peer = Path.GetFullPath(Path.Combine("elsewhere", "Steam++.Accelerator.exe"));

        Assert.That(InvokeIsAllowedPeerDirectory(local, peer), Is.False,
            "安装目录之外的可执行文件不得通过目录约束。");
    }

    [Test]
    public void SiblingDirectoryWithSharedPrefixIsRejected()
    {
        var local = Path.GetFullPath(Path.Combine("test-app", "Steam++.exe"));
        var peer = Path.GetFullPath(Path.Combine("test-app-evil", "Steam++.Accelerator.exe"));

        Assert.That(InvokeIsAllowedPeerDirectory(local, peer), Is.False,
            "目录前缀相同但不是子目录时必须拒绝。");
    }

    [Test]
    public void UnknownLayoutDirectoriesDoNotWalkUp()
    {
        var local = Path.GetFullPath(Path.Combine("test-project", "bin", "Debug", "net11.0", "Steam++.exe"));
        var directories = InvokeGetExpectedPeerDirectories(local);

        Assert.Multiple(() =>
        {
            Assert.That(directories, Has.Length.EqualTo(1));
            Assert.That(directories[0], Is.EqualTo(Path.GetDirectoryName(local)));
        });
    }

    [Test]
    public void FilesystemRootIsNeverAnExpectedRoot()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var local = Path.Combine(root, "modules", "Steam++.exe");
        var directories = InvokeGetExpectedPeerDirectories(local);

        Assert.Multiple(() =>
        {
            Assert.That(directories, Has.Length.EqualTo(1));
            Assert.That(directories[0], Is.EqualTo(Path.Combine(root, "modules")));
            Assert.That(InvokeIsAllowedPeerDirectory(local, Path.Combine(root, "elsewhere", "evil.exe")), Is.False,
                "文件系统根目录不得成为允许目录。");
        });
    }

    #endregion

    #region CheckBePid 拒绝路径

    [Test]
    public void PackagedAcceleratorPairIsStillAllowed()
    {
        var root = Path.GetFullPath(Path.Combine("test-app"));
        var main = Path.Combine(root, "Steam++.exe");
        var accelerator = Path.Combine(root, "modules", "Accelerator", "Steam++.Accelerator.exe");

        Assert.Multiple(() =>
        {
            Assert.That(InvokeCheckBePidCore(main, accelerator, 4321).allowed, Is.True);
            Assert.That(InvokeCheckBePidCore(accelerator, main, 4321).allowed, Is.True);
        });
    }

    [Test]
    public void ForeignPeerIsRejectedWithAnActionableReason()
    {
        var local = Path.GetFullPath(Path.Combine("test-app", "Steam++.exe"));
        var peer = Path.GetFullPath(Path.Combine("elsewhere", "Steam++.Accelerator.exe"));

        var (allowed, reason) = InvokeCheckBePidCore(local, peer, 4321);

        Assert.Multiple(() =>
        {
            Assert.That(allowed, Is.False);
            Assert.That(reason, Is.Not.Null.And.Contains(peer), "拒绝原因必须包含对端路径，便于定位。");
        });
    }

    [Test]
    public void MissingPeerPathIsRejectedWithAReason()
    {
        var local = Path.GetFullPath(Path.Combine("test-app", "Steam++.exe"));

        var (allowed, reason) = InvokeCheckBePidCore(local, null, 4321);

        Assert.Multiple(() =>
        {
            Assert.That(allowed, Is.False);
            Assert.That(reason, Is.Not.Null.And.Contains("4321"));
        });
    }

    [Test]
    public void PeerWithForgeableVersionInfoOutsideTheInstallTreeIsRejected()
    {
        // 旧实现用 AssemblyInfo.ValidateAssembly 兜底，它只比对 PE 版本资源字符串，任何可执行文件都能伪造。
        // 这里把一个能通过该校验的程序集复制到安装目录之外，断言新的目录约束会拒绝它。
        var source = typeof(IPCSubProcessServiceImpl).Assembly.Location;
        var tempDirectory = Path.Combine(Path.GetTempPath(), $"sec24-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var peer = Path.Combine(tempDirectory, Path.GetFileName(source));
            File.Copy(source, peer, overwrite: true);

            Assert.That(AssemblyInfo.ValidateAssembly(peer), Is.True,
                "前提不成立：复制的文件应当能通过旧的版本信息校验，否则本用例无法证明兜底已被移除。");

            var local = Path.Combine(AppContext.BaseDirectory, "Steam++.exe");
            var (allowed, reason) = InvokeCheckBePidCore(local, peer, 4321);

            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.False, "安装目录之外的可执行文件不得凭版本信息通过校验。");
                Assert.That(reason, Is.Not.Null.And.Contains(peer));
            });
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    #endregion

    #region 命名管道连接校验

    [Test]
    public void PlatformWithoutPeerProcessIdKeepsAllowingAndSaysSo()
    {
        var (result, reason) = InvokeValidatePipeClient(clientProcessId: null, peerProcessIdSupported: false);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo("AllowWithoutPeerVerification"));
            Assert.That(reason, Is.Not.Null.And.Contains("未做对端校验"));
        });
    }

    [Test]
    public void MissingClientProcessIdIsRejected()
    {
        var (result, reason) = InvokeValidatePipeClient(clientProcessId: null, peerProcessIdSupported: true);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo("Reject"));
            Assert.That(reason, Is.Not.Null.And.Not.Empty);
        });
    }

    [Test]
    public void UnknownClientProcessIdIsRejected()
    {
        var (result, reason) = InvokeValidatePipeClient(clientProcessId: int.MaxValue, peerProcessIdSupported: true);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo("Reject"));
            Assert.That(reason, Is.Not.Null.And.Not.Empty);
        });
    }

    [Test]
    public void CurrentProcessIsAllowed()
    {
        var (result, reason) = InvokeValidatePipeClient(Environment.ProcessId, peerProcessIdSupported: true);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo("Allow"));
            Assert.That(reason, Is.Null);
        });
    }

    static long tickBase = Environment.TickCount64;

    [Test]
    public void SkippedPeerValidationWarningIsThrottled()
    {
        const long interval = 5 * 60 * 1000;
        // 每次调用都把基准往前推，保证与上一次记录（若有）相隔超过节流间隔
        var tickCount64 = Interlocked.Add(ref tickBase, 1000L * interval);

        Assert.Multiple(() =>
        {
            Assert.That(InvokeShouldLogSkippedPeerValidation(tickCount64), Is.True);
            Assert.That(InvokeShouldLogSkippedPeerValidation(tickCount64 + 1), Is.False);
            Assert.That(InvokeShouldLogSkippedPeerValidation(tickCount64 + interval - 1), Is.False);
            Assert.That(InvokeShouldLogSkippedPeerValidation(tickCount64 + interval), Is.True);
        });
    }

    #endregion

    #region Q8 去重

    [Test]
    public void TryGetProcessByIdIsDeclaredOnlyOnce()
    {
        Assert.Multiple(() =>
        {
            Assert.That(typeof(IPCSubProcessService).GetMethod("TryGetProcessById", StaticMembers), Is.Null,
                "接口里不应再保留自己的一份 TryGetProcessById。");
            Assert.That(typeof(IPCSubProcessServiceImpl).GetMethod("TryGetProcessById", StaticMembers), Is.Not.Null);
        });
    }

    [Test]
    public void IpcLoggerIsDeclaredOnceAndSharedByBothSides()
    {
        var assembly = typeof(IPCMainProcessServiceImpl).Assembly;

        Assert.Multiple(() =>
        {
            Assert.That(typeof(IPCSubProcessServiceImpl).Assembly, Is.SameAs(assembly));
            Assert.That(typeof(IPCMainProcessServiceImpl).GetNestedType("IpcLogger_", BindingFlags.Public | BindingFlags.NonPublic), Is.Null,
                "主进程实现里不应再保留嵌套的 IpcLogger_。");
            Assert.That(typeof(IPCSubProcessServiceImpl).GetNestedType("IpcLogger_", BindingFlags.Public | BindingFlags.NonPublic), Is.Null,
                "子进程实现里不应再保留嵌套的 IpcLogger_。");

            var types = assembly.GetTypes().Where(static x => x.Name == "IpcLogger_").ToArray();
            Assert.That(types, Has.Length.EqualTo(1), "IpcLogger_ 应当只保留一份。");
            Assert.That(typeof(IpcLogger).IsAssignableFrom(types[0]), Is.True);
        });
    }

    #endregion
}
