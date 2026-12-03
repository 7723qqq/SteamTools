using System.Text.RegularExpressions;

namespace BD.WTTS.UnitTest;

/// <summary>
/// FIX41 回归守卫：<c>System.Management.Automation</c> 7.2.4 的传递依赖
/// <c>System.Security.Cryptography.Pkcs</c> 6.0.1 受 CVE-2023-29331（GHSA-555c-2p6r-68mm）影响，
/// 必须在 <c>src/Directory.Packages.props</c> 里显式固定到已修复版本，并且
/// <c>BD.WTTS.Client.Tools.Publish</c> 要有一条同名直接引用——中央包管理下
/// <c>PackageVersion</c> 只作用于直接引用，没有这条直接引用固定就是空转、NU1903 会立刻回来。
/// <para>
/// 签名校验行为（<c>IsDigitalSigned</c> / <c>GetSignature</c>）走 Windows 的 wintrust / 目录签名原生 API，
/// 不经过 Pkcs；单元测试里构造不出签名样本，改动前后对同一批 10 个样本的逐字段实测对比见任务报告。
/// 这里锁定的是「漏洞版本不许回来」「固定不许被改成靠降级 SMA」「不许用会影响全仓包图的做法」。
/// </para>
/// </summary>
public sealed class FIX41VulnerableTransitiveDependencyTest
{
    /// <summary>
    /// NuGet 官方漏洞库（<c>https://api.nuget.org/v3/vulnerabilities/</c>）里
    /// <c>system.security.cryptography.pkcs</c> 的两条受影响区间，闭区间
    /// </summary>
    static readonly (Version From, Version To)[] VulnerableRanges =
    [
        (new Version(6, 0, 0), new Version(6, 0, 2)),
        (new Version(7, 0, 0), new Version(7, 0, 1)),
    ];

    /// <summary>
    /// 首个已修复版本
    /// </summary>
    static readonly Version FirstFixedVersion = new(6, 0, 3);

    static readonly string[] PackagesProps =
    [
        "src", "Directory.Packages.props",
    ];

    static readonly string[] UpstreamPackagesProps =
    [
        "ref", "DirectoryPackages", "Directory.Packages.props",
    ];

    static readonly string[] PublishCsproj =
    [
        "src", "BD.WTTS.Client.Tools.Publish", "BD.WTTS.Client.Tools.Publish.csproj",
    ];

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

    static bool IsBuildOutput(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/bin/") || normalized.Contains("/obj/");
    }

    /// <summary>
    /// 只比较 主.次.修订，避免 <c>6.0.2</c> 与 <c>6.0.2.0</c> 被当成不同版本
    /// </summary>
    static Version Normalize(Version version) =>
        new(version.Major, version.Minor, version.Build < 0 ? 0 : version.Build);

    static bool IsVulnerable(Version version)
    {
        var normalized = Normalize(version);
        return VulnerableRanges.Any(x => normalized >= x.From && normalized <= x.To);
    }

    static Version ReadPinnedPkcsVersion()
    {
        var props = ReadSource(PackagesProps);
        var matches = Regex.Matches(
            props,
            @"<PackageVersion\s+Include=""System\.Security\.Cryptography\.Pkcs""\s+Version=""([^""]+)""\s*/>");
        Assert.That(matches.Count, Is.EqualTo(1),
            "src/Directory.Packages.props 里必须恰好有一条 System.Security.Cryptography.Pkcs 的 PackageVersion");
        return Normalize(Version.Parse(matches[0].Groups[1].Value));
    }

    /// <summary>
    /// 中央包管理必须把 Pkcs 固定在已修复版本上，且仍然导入上游的版本清单
    /// </summary>
    [Test]
    public void PkcsIsPinnedCentrallyToAFixedVersion()
    {
        var pinned = ReadPinnedPkcsVersion();
        var props = ReadSource(PackagesProps);

        Assert.Multiple(() =>
        {
            Assert.That(IsVulnerable(pinned), Is.False,
                $"固定的 {pinned} 仍在 CVE-2023-29331 的受影响区间内");
            Assert.That(pinned, Is.GreaterThanOrEqualTo(FirstFixedVersion),
                $"固定版本 {pinned} 低于首个已修复版本 {FirstFixedVersion}");
            Assert.That(props, Does.Contain(@"<Import Project=""..\ref\DirectoryPackages\Directory.Packages.props"" />"),
                "src/Directory.Packages.props 不再导入上游的中央版本清单");
        });
    }

    /// <summary>
    /// 中央包管理下 <c>PackageVersion</c> 只作用于直接引用：没有这条直接引用，固定就是空转
    /// </summary>
    [Test]
    public void PublishToolHasADirectReferenceSoTheCentralPinApplies()
    {
        var csproj = ReadSource(PublishCsproj);
        var props = ReadSource(PackagesProps);

        Assert.Multiple(() =>
        {
            Assert.That(csproj, Does.Contain(@"<PackageReference Include=""System.Security.Cryptography.Pkcs"" />"),
                "发布工具工程没有直接引用 System.Security.Cryptography.Pkcs，中央固定不会生效");
            Assert.That(csproj, Does.Not.Contain(@"Include=""System.Security.Cryptography.Pkcs"" Version="),
                "直接引用必须走中央包管理，不能在 csproj 里写死版本");
            Assert.That(csproj, Does.Contain(@"<PackageReference Include=""System.Management.Automation"" />"),
                "发布工具工程不再引用官方 System.Management.Automation");
            Assert.That(props, Does.Contain(@"<PackageVersion Include=""System.Management.Automation"" Version=""7.2.4"" />"),
                "不能靠降级 System.Management.Automation 来消掉 NU1903");
        });
    }

    /// <summary>
    /// 上游 <c>ref/DirectoryPackages</c> 里不能再出现同名 <c>PackageVersion</c>：
    /// 两处同时声明会触发 NU1506（重复的 PackageVersion 项）
    /// </summary>
    [Test]
    public void UpstreamCentralPropsDoesNotAlsoPinPkcs()
    {
        var upstream = ReadSource(UpstreamPackagesProps);

        Assert.That(upstream, Does.Not.Contain(@"Include=""System.Security.Cryptography.Pkcs"""),
            "上游中央版本清单也声明了 System.Security.Cryptography.Pkcs，会与 src 侧重复（NU1506）");
    }

    /// <summary>
    /// 匹配「打开全仓传递固定」的两种写法（配合 <see cref="RegexOptions.IgnoreCase"/>，MSBuild 属性名与取值都不区分大小写）：
    /// <list type="bullet">
    /// <item>属性写法 <c>CentralPackageTransitivePinningEnabled = "true"</c>（等号两侧允许空白）</item>
    /// <item>元素写法 <c>&lt;CentralPackageTransitivePinningEnabled Condition="…"&gt;true&lt;/…&gt;</c>（属性名后允许跟 Condition 等属性）</item>
    /// </list>
    /// 元素写法的属性区用 <c>[^&lt;]*?</c>：不能跨过 <c>&lt;</c>，所以匹配被限制在同一个开始标签加其后到下一个
    /// <c>&lt;</c> 之间的文本里，不会跨元素误报；同时又允许条件里出现裸 <c>&gt;</c>（如
    /// <c>Condition="'$(X)' &gt; '1'"</c>）。<c>(?&lt;!/)</c> 排除结束标签 <c>&lt;/CentralPackageTransitivePinningEnabled&gt;</c>。
    /// </summary>
    const string TransitivePinningEnabledPattern =
        @"(?<!/)CentralPackageTransitivePinningEnabled(?:\s*=\s*[""']|\s[^<]*?>|\s*>)\s*true";

    /// <summary>
    /// 扫描前先剥掉 XML 注释：MSBuild 文件里注释很常见，注释里写出「打开传递固定」的样子并不等于真的打开
    /// </summary>
    static string StripXmlComments(string text) =>
        Regex.Replace(text, @"<!--.*?-->", string.Empty, RegexOptions.Singleline);

    static bool EnablesTransitivePinning(string text) =>
        Regex.IsMatch(StripXmlComments(text), TransitivePinningEnabledPattern, RegexOptions.IgnoreCase);

    /// <summary>
    /// 正则必须命中的写法（第 1 轮审查实测的 9 个变体，含当时漏掉的 3 个：等号两侧带空格、等号后带空格、带 Condition 的元素写法）
    /// </summary>
    static readonly string[] TransitivePinningMustMatch =
    [
        @"CentralPackageTransitivePinningEnabled=""true""",
        @"CentralPackageTransitivePinningEnabled='true'",
        @"<CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>",
        @"<CentralPackageTransitivePinningEnabled>True</CentralPackageTransitivePinningEnabled>",
        @"CentralPackageTransitivePinningEnabled = ""true""",
        @"CentralPackageTransitivePinningEnabled= ""true""",
        @"CentralPackageTransitivePinningEnabled = 'true'",
        @"<CentralPackageTransitivePinningEnabled Condition=""'$(X)'=='true'"">true</CentralPackageTransitivePinningEnabled>",
        @"<CentralPackageTransitivePinningEnabled Condition=""'$(X)'=='true'"">True</CentralPackageTransitivePinningEnabled>",
        "<CentralPackageTransitivePinningEnabled>\n  true\n</CentralPackageTransitivePinningEnabled>",
        @"<CentralPackageTransitivePinningEnabled Condition=""'$(X)' > '1'"">true</CentralPackageTransitivePinningEnabled>",
    ];

    /// <summary>
    /// 正则不得误报的写法：关闭、变量取值、只在注释里提到（含把打开的写法写在注释里）、结束标签
    /// </summary>
    static readonly string[] TransitivePinningMustNotMatch =
    [
        @"<CentralPackageTransitivePinningEnabled>false</CentralPackageTransitivePinningEnabled>",
        @"<CentralPackageTransitivePinningEnabled>$(SomeVar)</CentralPackageTransitivePinningEnabled>",
        @"<CentralPackageTransitivePinningEnabled Condition=""'$(X)'=='true'"">false</CentralPackageTransitivePinningEnabled>",
        @"<CentralPackageTransitivePinningEnabled Condition=""'$(X)' > '1'"">false</CentralPackageTransitivePinningEnabled>",
        @"<!-- 不开 CentralPackageTransitivePinningEnabled -->",
        @"<!-- 不要写 CentralPackageTransitivePinningEnabled = ""true"" -->",
        @"<!-- <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled> -->",
        "（不开 CentralPackageTransitivePinningEnabled）。",
        @"</CentralPackageTransitivePinningEnabled>true",
    ];

    /// <summary>
    /// 修复不能靠打开全仓传递固定来实现：那会把每个工程里带中央版本的传递依赖全部钉住，
    /// 改动整个解决方案的包图。
    /// <para>
    /// 扫描范围是 <c>src</c> 下全部 props / targets / csproj（跳过 bin / obj），外加仓库根的
    /// <c>Directory.Build.props</c> / <c>Directory.Build.targets</c> 与 <c>src/Directory.Packages.props</c>
    /// 直接 Import 的上游 <c>ref/DirectoryPackages/Directory.Packages.props</c>——后者正是打开全仓传递固定
    /// 最自然的位置（src 侧直接 Import 它）。<c>ref/</c> 只读，这里只扫描、不修改。
    /// </para>
    /// </summary>
    [Test]
    public void TheFixDoesNotEnableRepositoryWideTransitivePinning()
    {
        var root = RepoRoot();
        var extraScope = new[]
        {
            Path.Combine(root, "Directory.Build.props"),
            Path.Combine(root, "Directory.Build.targets"),
            Path.Combine(root, Path.Combine(UpstreamPackagesProps)),
        };

        var candidates = Directory
            .EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
            .Where(x => !IsBuildOutput(x))
            .Where(x => x.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
                || x.EndsWith(".targets", StringComparison.OrdinalIgnoreCase)
                || x.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Concat(extraScope)
            .Where(File.Exists)
            .ToArray();

        var offenders = candidates
            .Where(x => EnablesTransitivePinning(File.ReadAllText(x)))
            .Select(x => Path.GetRelativePath(root, x))
            .ToArray();

        Assert.That(offenders, Is.Empty,
            "src 下打开了 CentralPackageTransitivePinningEnabled，会改动所有工程的包图");

        Assert.Multiple(() =>
        {
            // 扫描范围本身要有牙齿：仓库根与上游清单必须在候选集合里。
            // 仓库根 Directory.Build.props 今天不存在，会被 File.Exists 过滤掉，所以这里断言的是候选列表而不是扫描结果
            Assert.That(extraScope, Does.Contain(Path.Combine(root, "Directory.Build.props")),
                "仓库根 Directory.Build.props 不在扫描范围内");
            Assert.That(candidates, Does.Contain(Path.Combine(root, "Directory.Build.targets")),
                "仓库根 Directory.Build.targets 不在扫描范围内");
            Assert.That(candidates, Does.Contain(Path.Combine(root, Path.Combine(UpstreamPackagesProps))),
                "上游 ref/DirectoryPackages/Directory.Packages.props 不在扫描范围内");

            // 正则自检：审查实测的写法（含第 1 轮漏掉的 3 个）必须命中，正常文件里的写法不得误报
            foreach (var text in TransitivePinningMustMatch)
            {
                Assert.That(EnablesTransitivePinning(text), Is.True,
                    $"没有命中：{text}");
            }
            foreach (var text in TransitivePinningMustNotMatch)
            {
                Assert.That(EnablesTransitivePinning(text), Is.False,
                    $"误报：{text}");
            }
        });
    }

    /// <summary>
    /// 受影响区间判定本身必须有牙齿：漏洞版本必须被判为受影响，已修复版本必须不被误判
    /// </summary>
    [Test]
    public void TheVulnerableRangeCheckIsNotVacuous()
    {
        Assert.Multiple(() =>
        {
            Assert.That(IsVulnerable(new Version(6, 0, 0)), Is.True, "6.0.0 应判为受影响");
            Assert.That(IsVulnerable(new Version(6, 0, 1)), Is.True, "6.0.1 应判为受影响");
            Assert.That(IsVulnerable(new Version(6, 0, 2)), Is.True, "6.0.2 应判为受影响");
            Assert.That(IsVulnerable(new Version(6, 0, 2, 0)), Is.True, "6.0.2.0 应判为受影响");
            Assert.That(IsVulnerable(new Version(7, 0, 0)), Is.True, "7.0.0 应判为受影响");
            Assert.That(IsVulnerable(new Version(7, 0, 1)), Is.True, "7.0.1 应判为受影响");
            Assert.That(IsVulnerable(new Version(6, 0, 3)), Is.False, "6.0.3 是首个已修复版本");
            Assert.That(IsVulnerable(new Version(6, 0, 5)), Is.False, "6.0.5 已修复");
            Assert.That(IsVulnerable(new Version(8, 0, 0)), Is.False, "8.0.0 不在受影响区间");
        });
    }
}
