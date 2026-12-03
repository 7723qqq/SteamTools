namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL34 源码回归守卫：<c>BD.WTTS.Client.Tools.Publish</c> 里内嵌的
/// <c>System.Management.Automation</c> 上游源码（16 个 .cs + 3 个 .resx，10,673 行）已换成官方包引用。
/// <para>
/// 签名校验本身（<c>IsDigitalSigned</c> / <c>GetSignature</c> 的返回值）依赖官方程序集与 Windows 的
/// wintrust / 目录签名 API，单元测试里构造不出签名样本；改动前后对同一批样本的实测对比见任务报告。
/// 这里锁定的是「不许把上游源码内嵌回来」以及换包后必须保留的两处行为补偿。
/// </para>
/// </summary>
public sealed class QUAL34EmbeddedPowerShellSourceTest
{
    static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "WattToolkit.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("从测试输出目录向上找不到 WattToolkit.slnx。");
    }

    static string ReadSource(params string[] relativePath)
    {
        var path = Path.Combine(RepoRoot(), Path.Combine(relativePath));
        if (!File.Exists(path))
            throw new FileNotFoundException($"找不到 {string.Join('/', relativePath)}。", path);
        return File.ReadAllText(path);
    }

    static readonly string[] PublishProjectDir =
    [
        "src", "BD.WTTS.Client.Tools.Publish",
    ];

    static readonly string[] PublishCsproj =
    [
        "src", "BD.WTTS.Client.Tools.Publish", "BD.WTTS.Client.Tools.Publish.csproj",
    ];

    static readonly string[] PackagesProps =
    [
        "src", "Directory.Packages.props",
    ];

    static readonly string[] MsixHelper =
    [
        "src", "BD.WTTS.Client.Tools.Publish", "Helpers", "MSIXHelper.cs",
    ];

    static bool IsBuildOutput(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/bin/") || normalized.Contains("/obj/");
    }

    /// <summary>
    /// 内嵌的上游源码与对应 .resx / Designer 必须保持删除状态
    /// </summary>
    [Test]
    public void EmbeddedUpstreamPowerShellSourcesAreRemoved()
    {
        var root = RepoRoot();
        var publishDir = Path.Combine(root, Path.Combine(PublishProjectDir));

        Assert.That(Directory.Exists(Path.Combine(publishDir, "PowerShell")), Is.False,
            "内嵌的 System.Management.Automation 上游源码又回来了");

        var embeddedDirs = Directory
            .EnumerateDirectories(Path.Combine(root, "src"), "System.Management.Automation", SearchOption.AllDirectories)
            .Where(x => !IsBuildOutput(x))
            .Select(x => Path.GetRelativePath(root, x))
            .ToArray();
        Assert.That(embeddedDirs, Is.Empty, "src 下又出现了内嵌上游源码的目录");

        var offenders = Directory
            .EnumerateFiles(publishDir, "*.cs", SearchOption.AllDirectories)
            .Where(x => !IsBuildOutput(x))
            .Where(x => File.ReadAllText(x).Contains("namespace System.Management.Automation"))
            .Select(x => Path.GetRelativePath(root, x))
            .ToArray();
        Assert.That(offenders, Is.Empty, "发布工具工程里仍有文件声明 System.Management.Automation 命名空间");
    }

    /// <summary>
    /// 版本必须对齐被删掉的内嵌源码文件头标注的上游 v7.2.4
    /// </summary>
    [Test]
    public void PublishToolReferencesTheOfficialPackageAtTheHeaderVersion()
    {
        var csproj = ReadSource(PublishCsproj);
        var packages = ReadSource(PackagesProps);

        Assert.Multiple(() =>
        {
            Assert.That(csproj, Does.Contain(@"<PackageReference Include=""System.Management.Automation"" />"),
                "发布工具工程没有引用官方 System.Management.Automation 包");
            Assert.That(csproj, Does.Not.Contain(@"PowerShell\System.Management.Automation"),
                "csproj 里还留着内嵌源码的 Compile / EmbeddedResource 配置");
            Assert.That(packages, Does.Contain(@"<PackageVersion Include=""System.Management.Automation"" Version=""7.2.4"" />"),
                "包版本没有对齐内嵌源码文件头标注的上游 v7.2.4");
        });
    }

    /// <summary>
    /// 上游 <c>SignatureHelper</c> 在官方程序集里是 internal，只能反射调用；
    /// 直接写 <c>SignatureHelper.GetSignature(...)</c> 对着官方包编译不过
    /// </summary>
    [Test]
    public void SignatureVerificationCallsTheOfficialInternalHelperByReflection()
    {
        var source = ReadSource(MsixHelper);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain(@"GetType(""System.Management.Automation.SignatureHelper"""),
                "没有按类型名解析官方程序集里的 internal SignatureHelper");
            Assert.That(source, Does.Not.Contain("SignatureHelper.GetSignature("),
                "仍在直接调用 internal 的 SignatureHelper.GetSignature");
            Assert.That(source, Does.Contain("var signature = GetSignature(filePath);"),
                "IsDigitalSigned 没有走反射桥接");
            Assert.That(source, Does.Contain("signature.SignerCertificate != null"),
                "IsDigitalSigned 的判定条件被改动");
            Assert.That(source, Does.Contain("signature.Status != SignatureStatus.NotSigned"),
                "IsDigitalSigned 的判定条件被改动");
        });
    }

    /// <summary>
    /// 换包前内嵌副本把上游的"产品文件"探测目标从 <c>&lt;SMA.dll 目录&gt;</c> 改成了
    /// <c>%SystemDirectory%\WindowsPowerShell\v1.0</c>；官方程序集探测的是前者，
    /// 未签名文件会因此抛 <c>FileNotFoundException</c> 而不是返回 <c>NotSigned</c>。
    /// 桥接必须按换包前的目标重做同一次探测，再重试。
    /// </summary>
    [Test]
    public void CatalogApiProbeTargetMatchesThePrePackageSwitchBehaviour()
    {
        var source = ReadSource(MsixHelper);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain(@"Modules\\PSDiagnostics\\PSDiagnostics.psm1"),
                "产品文件相对路径与上游不一致");
            Assert.That(source, Does.Contain("WindowsPowerShell"),
                "没有按换包前的目标（Windows PowerShell 目录）探测");
            Assert.That(source, Does.Contain(@"""v1.0"""),
                "没有按换包前的目标（WindowsPowerShell\\v1.0）探测");
            Assert.That(source, Does.Contain("SysWOW64"),
                "32 位进程在 64 位系统上的 SysWOW64 分支丢了");
            Assert.That(source, Does.Contain("CatalogApiAvailable"),
                "没有读写上游的 Signature.CatalogApiAvailable");
            Assert.That(source, Does.Contain("IsOfficialProductFileProbe"),
                "没有区分「上游产品文件探测失败」与「目标文件不存在」");
        });

        var probeIndex = source.IndexOf("EnsureCatalogApiAvailable();", source.IndexOf("catch (FileNotFoundException ex)", StringComparison.Ordinal), StringComparison.Ordinal);
        var retryIndex = probeIndex < 0
            ? -1
            : source.IndexOf("return InvokeGetSignature(filePath);", probeIndex, StringComparison.Ordinal);
        Assert.That(probeIndex, Is.GreaterThanOrEqualTo(0), "没有在 catch 里重做探测");
        Assert.That(retryIndex, Is.GreaterThan(probeIndex), "探测之后没有重试 GetSignature");
    }

    /// <summary>
    /// M27 把证书指纹校验与 X509Store 查找抽到了 <c>SignTool.WithSigningCertificate</c>，不得回退
    /// </summary>
    [Test]
    public void M27SigningCertificateConvergenceIsNotReverted()
    {
        var source = ReadSource(MsixHelper);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("internal static void WithSigningCertificate("),
                "M27 的 WithSigningCertificate 被回退");
            Assert.That(source, Does.Contain("ValidateSigningCertificate"),
                "M27 的 ValidateSigningCertificate 被回退");
            Assert.That(source, Does.Contain("new X509Store(StoreName.My, StoreLocation.CurrentUser)"),
                "M27 的 CurrentUser\\My 查找被回退");
            Assert.That(source, Does.Contain("X509FindType.FindByThumbprint"),
                "M27 的指纹查找被回退");
        });
    }

    /// <summary>
    /// 第 2 轮 P2-1：<c>Assembly.Location</c> 为 ""（single-file / NativeAOT 宿主）时
    /// <c>Path.GetDirectoryName("")</c> 返回 null，<c>Path.Combine(null, …)</c> 抛 <c>ArgumentNullException</c>。
    /// 这个表达式在 <c>catch … when</c> 的过滤器里求值，抛出的异常会被丢弃、过滤器按 false 处理，
    /// 补偿会被静默关闭——未签名文件会抛 <c>FileNotFoundException</c> 而不是返回 <c>NotSigned</c>。
    /// </summary>
    [Test]
    public void EmptyAssemblyLocationWouldThrowInsideTheCatchFilter()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Path.GetDirectoryName(string.Empty), Is.Null,
                "Path.GetDirectoryName(\"\") 应返回 null");
            Assert.Throws<ArgumentNullException>(
                () => Path.Combine(null!, @"Modules\\PSDiagnostics\\PSDiagnostics.psm1"),
                "Path.Combine(null, …) 应抛 ArgumentNullException");
        });

        var handlerRan = false;
        var fellThrough = false;
        try
        {
            throw new InvalidOperationException("上游产品文件探测失败");
        }
        catch (InvalidOperationException) when (ThrowInsideFilter())
        {
            handlerRan = true;
        }
        catch (InvalidOperationException)
        {
            fellThrough = true;
        }

        Assert.Multiple(() =>
        {
            Assert.That(handlerRan, Is.False, "过滤器抛异常时补偿处理块不应执行（补偿被静默关闭）");
            Assert.That(fellThrough, Is.True, "过滤器抛异常时原异常应继续向上传播");
        });
    }

    static bool ThrowInsideFilter() => throw new ArgumentNullException("模拟 Path.Combine(null, …)");

    /// <summary>
    /// 第 3 轮 P2-1：谓词必须先判空、绝不在过滤器里调用 <c>Path.Combine(null, …)</c>；
    /// 目录不可得（single-file / NativeAOT，今天不可达）时不能靠后缀匹配兜底——那个宿主下上游
    /// <c>Utils.DefaultPowerShellAppBase</c> 同样为 null，会在探测行先抛 <c>ArgumentNullException</c>，
    /// 过滤器根本不会被求值。必须由 <c>GetSignature</c> 在调用上游之前预置 <c>Signature.CatalogApiAvailable</c>。
    /// 目录可用时仍是完整路径相等（今天可达的行为一字不变）。
    /// </summary>
    [Test]
    public void ProductFileProbeFilterNeverThrowsAndCatalogApiIsPreSeededWhenTheDirectoryIsUnavailable()
    {
        var source = ReadSource(MsixHelper);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("static bool IsOfficialProductFileProbe(FileNotFoundException ex, string? assemblyDirectory)"),
                "谓词没有把程序集目录作为参数");
            Assert.That(source, Does.Contain("catch (FileNotFoundException ex) when (IsOfficialProductFileProbe(ex, assemblyDirectory))"),
                "过滤器没有传程序集目录");
            Assert.That(source, Does.Contain("string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location)"),
                "取目录时没有先判空 Location");
            Assert.That(source, Does.Not.Contain("EndsWith(ProductFileRelativePath"),
                "后缀匹配在真实 single-file / NativeAOT 宿主下不可达，不得作为兜底");
            Assert.That(source, Does.Not.Contain("OfficialProductFilePath"),
                "仍在过滤器里求值会在空目录时抛异常的 Path.Combine 表达式");
            Assert.That(source, Does.Contain("var assemblyDirectory = SmaAssemblyDirectory;"),
                "GetSignature 没有取一次程序集目录");
            Assert.That(source, Does.Contain("if (assemblyDirectory is null)"),
                "目录不可得时没有走预置分支");
            Assert.That(source, Does.Contain("if (s_catalogApiAvailable.GetValue(null) is not null)"),
                "预置没有「已算过则不重复探测」的守卫");
            Assert.That(source, Does.Contain("single-file"),
                "注释里没有写明 single-file / NativeAOT 宿主");
            Assert.That(source, Does.Contain("NativeAOT"),
                "注释里没有写明 single-file / NativeAOT 宿主");
        });

        var predicateIndex = source.IndexOf("static bool IsOfficialProductFileProbe(", StringComparison.Ordinal);
        var emptyGuardIndex = predicateIndex < 0
            ? -1
            : source.IndexOf("string.IsNullOrEmpty(assemblyDirectory)", predicateIndex, StringComparison.Ordinal);
        var combineIndex = emptyGuardIndex < 0
            ? -1
            : source.IndexOf("Path.Combine(assemblyDirectory, ProductFileRelativePath)", emptyGuardIndex, StringComparison.Ordinal);
        Assert.That(emptyGuardIndex, Is.GreaterThan(predicateIndex), "谓词没有先判空目录");
        Assert.That(combineIndex, Is.GreaterThan(emptyGuardIndex), "Path.Combine 没有放在判空之后");

        var getSignatureIndex = source.IndexOf("internal static Signature? GetSignature(string filePath)", StringComparison.Ordinal);
        var preSeedIndex = getSignatureIndex < 0
            ? -1
            : source.IndexOf("EnsureCatalogApiAvailable();", getSignatureIndex, StringComparison.Ordinal);
        var firstInvokeIndex = getSignatureIndex < 0
            ? -1
            : source.IndexOf("return InvokeGetSignature(filePath);", getSignatureIndex, StringComparison.Ordinal);
        Assert.That(preSeedIndex, Is.GreaterThan(getSignatureIndex), "目录不可得时没有预置 CatalogApiAvailable");
        Assert.That(firstInvokeIndex, Is.GreaterThan(preSeedIndex), "预置必须发生在调用上游之前");
    }
}
