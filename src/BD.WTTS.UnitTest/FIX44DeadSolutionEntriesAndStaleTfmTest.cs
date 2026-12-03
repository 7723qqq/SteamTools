using System.Text.RegularExpressions;

namespace BD.WTTS.UnitTest;

/// <summary>
/// FIX44 回归守卫：解决方案里的死条目与过期的 TFM 引用不得回归。
/// <para>
/// 本任务改的四处都是「文件里写着某个路径 / 某个 TFM，但磁盘上的事实已经不是那样」：
/// </para>
/// <list type="bullet">
/// <item><c>WattToolkit.slnx</c> 里 7 条指向 QUAL26 已删除 <c>src/ImplicitUsings.*.cs</c> 的死条目；</item>
/// <item><c>WattToolkit.slnx</c> 的 <c>nuget.config</c> 大小写与磁盘上的 <c>NuGet.Config</c> 不一致
/// （Windows 大小写不敏感可解析，Linux / macOS 上该解决方案项指向不存在的路径）；</item>
/// <item><c>linux-x64.pubxml</c> 与 <c>build/publish_apphost_linux_x64.sh</c> 一起钉在 <c>net7.0</c>，
/// 而 AppHost 的 TFM 是 <c>net$(DotNet_Version)</c>；</item>
/// <item><c>build/macos/build.sh</c> 里的个人机器绝对路径与 <c>net8.0*</c>。</item>
/// </list>
/// <para>
/// 另外 <c>NativeAotPublisher</c> 引用了上游已删除的 <c>packaging/watt-toolkit-aot.nsi</c>。
/// 测试工程没有引用 <c>BD.WTTS.Client.Tools.Publish</c>，且 <c>BD.WTTS.UnitTest.csproj</c> 的
/// <c>CompileLinks.*.props</c> 导入清单是固定的（不在本任务 scope 内），所以这一项用源码文本守卫
/// （复用 <see cref="QUAL31Source"/>），其余几项直接读磁盘上的真实文件做行为断言。
/// </para>
/// </summary>
public sealed class FIX44DeadSolutionEntriesAndStaleTfmTest
{
    static readonly string[] NativeAotPublisherPath =
    [
        "src", "BD.WTTS.Client.Tools.Publish", "Helpers", "NativeAotPublisher.cs",
    ];

    /// <summary>
    /// QUAL26 删除、且本任务从解决方案里删掉条目的 7 个文件。
    /// </summary>
    static readonly string[] DeletedImplicitUsings =
    [
        "src/ImplicitUsings.Controllers.cs",
        "src/ImplicitUsings.Data.cs",
        "src/ImplicitUsings.EntityFrameworkCore.cs",
        "src/ImplicitUsings.Identity.cs",
        "src/ImplicitUsings.Jobs.cs",
        "src/ImplicitUsings.JWT.cs",
        "src/ImplicitUsings.Quartz.cs",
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

    static string ReadRepoFile(params string[] relativePath)
    {
        var path = Path.Combine(RepoRoot(), Path.Combine(relativePath));
        if (!File.Exists(path))
            throw new FileNotFoundException($"找不到 {path}。", path);
        return File.ReadAllText(path);
    }

    /// <summary>
    /// 逐段按 <see cref="StringComparison.Ordinal"/> 核对路径在磁盘上真实存在。
    /// </summary>
    /// <remarks>
    /// Windows 文件系统大小写不敏感，<see cref="File.Exists"/> 发现不了 <c>nuget.config</c> /
    /// <c>NuGet.Config</c> 这类差异，而 Linux / macOS 上它们就是两个不同的路径。
    /// 因此这里枚举父目录的真实条目名做大小写敏感比较。
    /// </remarks>
    static bool ExistsWithExactCase(string root, string relativePath)
    {
        var current = root;
        foreach (var segment in relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = new DirectoryInfo(current);
            if (!directory.Exists)
                return false;

            var match = directory.EnumerateFileSystemInfos()
                .FirstOrDefault(entry => string.Equals(entry.Name, segment, StringComparison.Ordinal));
            if (match == null)
                return false;

            current = match.FullName;
        }

        return true;
    }

    static string DotNetVersion()
    {
        var props = ReadRepoFile("src", "Directory.Build.props");
        var match = Regex.Match(props, @"<DotNet_Version>(?<version>[^<]+)</DotNet_Version>");
        Assert.That(match.Success, $"src/Directory.Build.props 里找不到 DotNet_Version。");
        return match.Groups["version"].Value.Trim();
    }

    static string CurrentTfm() => $"net{DotNetVersion()}";

    [Test]
    public void EverySolutionEntryExistsOnDiskWithTheExactCase()
    {
        var root = RepoRoot();
        var slnx = ReadRepoFile("WattToolkit.slnx");

        var entries = Regex.Matches(slnx, @"<(?:File|Project)\s+Path=""(?<path>[^""]+)""")
            .Select(match => match.Groups["path"].Value)
            .ToArray();
        Assert.That(entries, Is.Not.Empty, "解析不出任何解决方案条目，守卫会静默失效。");

        var broken = entries.Where(entry => !ExistsWithExactCase(root, entry)).ToArray();
        Assert.That(broken, Is.Empty,
            "解决方案条目指向磁盘上不存在（或大小写不一致）的路径；Linux / macOS 上大小写不一致的条目" +
            $"会让该解决方案项指向不存在的文件：{string.Join(", ", broken)}");
    }

    [Test]
    public void ImplicitUsingsFilesDeletedByQual26AreNotReferencedByTheSolution()
    {
        var root = RepoRoot();
        var slnx = ReadRepoFile("WattToolkit.slnx");

        // 先确认这些文件确实已不存在，否则下面的断言是空的
        var restored = DeletedImplicitUsings.Where(path => ExistsWithExactCase(root, path)).ToArray();
        Assert.That(restored, Is.Empty,
            "这些文件已由 QUAL26 删除；若被重新加回，请同时恢复解决方案条目并更新本用例：" +
            string.Join(", ", restored));

        foreach (var path in DeletedImplicitUsings)
        {
            Assert.That(slnx, Does.Not.Contain($"Path=\"{path}\""),
                $"解决方案仍引用已删除的 {path}。");
        }
    }

    [Test]
    public void SolutionNuGetConfigEntryMatchesTheFileNameOnDisk()
    {
        var root = RepoRoot();
        var slnx = ReadRepoFile("WattToolkit.slnx");

        var candidates = new DirectoryInfo(root).EnumerateFiles()
            .Select(file => file.Name)
            .Where(name => string.Equals(name, "NuGet.Config", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.That(candidates, Has.Length.EqualTo(1),
            $"仓库根目录必须恰好有一个 NuGet 配置文件，实际：{string.Join(", ", candidates)}");

        var onDisk = candidates[0];
        Assert.That(slnx, Does.Contain($"<File Path=\"{onDisk}\" />"),
            $"解决方案必须按磁盘真实大小写引用 {onDisk}，否则 Linux / macOS 上该解决方案项指向不存在的路径。");
        Assert.That(slnx, Does.Not.Contain("Path=\"nuget.config\""), "大小写错误的条目不得回归。");
    }

    [Test]
    public void LinuxPublishProfileAndScriptTargetTheCurrentTfmTogether()
    {
        var expected = CurrentTfm();
        var profile = ReadRepoFile("src", "BD.WTTS.Client.AppHost", "Properties", "PublishProfiles", "linux-x64.pubxml");
        var script = ReadRepoFile("build", "publish_apphost_linux_x64.sh");

        var profileMatch = Regex.Match(profile, @"<TargetFramework>(?<tfm>[^<]+)</TargetFramework>");
        Assert.That(profileMatch.Success, "linux-x64.pubxml 里找不到 TargetFramework。");
        var profileTfm = profileMatch.Groups["tfm"].Value.Trim();

        // 允许写成字面量或 net$(DotNet_Version)；后者与 AppHost 工程自己的写法一致，不会再次腐化
        Assert.That(new[] { expected, "net$(DotNet_Version)" }, Does.Contain(profileTfm),
            $"linux-x64.pubxml 的 TargetFramework 必须指向当前 TFM（{expected}）或 net$(DotNet_Version)，实际：{profileTfm}");

        var scriptMatch = Regex.Match(script, @"-f\s+(?<tfm>\S+)");
        Assert.That(scriptMatch.Success, "build/publish_apphost_linux_x64.sh 里找不到 -f。");
        var scriptTfm = scriptMatch.Groups["tfm"].Value;
        Assert.That(scriptTfm, Is.EqualTo(expected),
            $"build/publish_apphost_linux_x64.sh 的 -f 必须指向当前 TFM（{expected}），实际：{scriptTfm}");

        // 两者必须指向同一个 TFM：只改一半是半修
        var resolvedProfileTfm = profileTfm == "net$(DotNet_Version)" ? expected : profileTfm;
        Assert.That(resolvedProfileTfm, Is.EqualTo(scriptTfm),
            "linux-x64.pubxml 与 build/publish_apphost_linux_x64.sh 必须指向同一个 TFM。");

        var appHost = ReadRepoFile("src", "BD.WTTS.Client.AppHost", "BD.WTTS.Client.AppHost.csproj");
        Assert.That(appHost, Does.Contain("<TargetFrameworks>net$(DotNet_Version)</TargetFrameworks>"),
            "AppHost 的 TFM 声明变了，pubxml 的 net$(DotNet_Version) 需要重新核对。");
    }

    [Test]
    public void NoStaleTfmLiteralRemainsInTheTouchedBuildFiles()
    {
        var expected = CurrentTfm();
        string[][] files =
        [
            ["src", "BD.WTTS.Client.AppHost", "Properties", "PublishProfiles", "linux-x64.pubxml"],
            ["build", "publish_apphost_linux_x64.sh"],
            ["build", "macos", "build.sh"],
        ];

        foreach (var relativePath in files)
        {
            var text = ReadRepoFile(relativePath);
            var stale = Regex.Matches(text, @"net\d+\.\d+")
                .Select(match => match.Value)
                .Distinct(StringComparer.Ordinal)
                .Where(value => !string.Equals(value, expected, StringComparison.Ordinal))
                .ToArray();

            Assert.That(stale, Is.Empty,
                $"{string.Join('/', relativePath)} 里仍有不是当前 TFM（{expected}）的版本字面量：{string.Join(", ", stale)}");
        }
    }

    [Test]
    public void MacosBuildScriptDerivesTheRepositoryRootFromItsOwnLocation()
    {
        var root = RepoRoot();
        var scriptPath = Path.Combine(root, "build", "macos", "build.sh");
        var script = File.ReadAllText(scriptPath);

        Assert.That(script, Does.Not.Contain("/Users/"),
            "build/macos/build.sh 不得再包含个人机器上的绝对路径。");

        var basePathLines = Regex.Matches(script, @"^Base_Path=.*$", RegexOptions.Multiline)
            .Select(match => match.Value)
            .ToArray();
        Assert.That(basePathLines, Has.Length.EqualTo(1), "Base_Path 必须恰好赋值一次。");
        Assert.That(basePathLines[0], Does.Not.Contain("\"/"),
            $"Base_Path 不得再写成绝对路径字面量：{basePathLines[0]}");
        Assert.That(script, Does.Match(@"\$\{BASH_SOURCE\[0\]:-\$0\}|\$0"),
            "Base_Path 必须由脚本自身位置推导。");

        // 脚本位于 build/macos/，../.. 才是仓库根；脚本用 Base_Path 拼出的每个工程目录都必须真实存在
        var derived = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(scriptPath)!, "..", ".."));
        Assert.That(Path.TrimEndingDirectorySeparator(derived),
            Is.EqualTo(Path.TrimEndingDirectorySeparator(root)),
            "由脚本位置推导出的仓库根与实际仓库根不一致。");

        var referenced = Regex.Matches(script, @"\$Base_Path/(?<dir>src/[\w.]+)")
            .Select(match => match.Groups["dir"].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.That(referenced, Is.Not.Empty, "解析不出任何 $Base_Path/src/... 引用，守卫会静默失效。");

        foreach (var directory in referenced)
        {
            Assert.That(Directory.Exists(Path.Combine(derived, directory)), Is.True,
                $"脚本引用的 {directory} 在仓库根下不存在。");
        }
    }

    [Test]
    public void MacosBuildScriptPublishFrameworksAreDeclaredByTheirProjects()
    {
        var root = RepoRoot();
        var script = ReadRepoFile("build", "macos", "build.sh");
        var version = DotNetVersion();

        var currentProject = default(string);
        var checkedPublishCommands = 0;

        foreach (var line in script.Split('\n'))
        {
            var projectMatch = Regex.Match(line, @"^\w+_Path=""\$Base_Path/(?<dir>src/[\w.]+)""");
            if (projectMatch.Success)
            {
                currentProject = projectMatch.Groups["dir"].Value;
                continue;
            }

            if (!line.Contains("dotnet publish", StringComparison.Ordinal))
                continue;

            var tfmMatch = Regex.Match(line, @"-f\s+(?<tfm>net[\w.\-]+)");
            Assert.That(tfmMatch.Success, $"dotnet publish 行缺少 -f：{line.Trim()}");
            var tfm = tfmMatch.Groups["tfm"].Value;
            checkedPublishCommands++;

            Assert.That(currentProject, Is.Not.Null, $"dotnet publish 之前没有对应的工程目录：{line.Trim()}");

            // 这是 macOS 构建脚本：只允许 netX.Y 或 netX.Y-macos
            Assert.That(new[] { $"net{version}", $"net{version}-macos" }, Does.Contain(tfm),
                $"{currentProject} 的 -f 只能是 net{version} 或 net{version}-macos，实际：{tfm}");

            var declared = DeclaredTargetFrameworks(root, currentProject!, version);
            Assert.That(declared, Does.Contain(tfm),
                $"{currentProject} 没有声明 {tfm}（它声明的是：{string.Join(", ", declared)}）。" +
                "把 -f 指向工程没声明的 TFM 会把死引用换成必然失败的发布。");
        }

        Assert.That(checkedPublishCommands, Is.GreaterThan(0),
            "没有解析到任何 dotnet publish 行，守卫会静默失效。");
    }

    /// <summary>
    /// 收集工程在 macOS 上可能声明的 TFM：读它实际导入的 <c>TFM_*.props</c>（注释掉的 <c>Import</c> 不算），
    /// 再把 <c>$(DotNet_Version)</c> 换成当前版本。
    /// </summary>
    static string[] DeclaredTargetFrameworks(string root, string projectDirectory, string version)
    {
        var directory = Path.Combine(root, projectDirectory);
        var projects = Directory.EnumerateFiles(directory, "*.csproj").ToArray();
        Assert.That(projects, Has.Length.EqualTo(1), $"{projectDirectory} 下必须恰好有一个 csproj。");

        var project = StripXmlComments(File.ReadAllText(projects[0]));
        var frameworks = new List<string>();

        foreach (Match import in Regex.Matches(project, @"<Import\s+Project=""(?<path>[^""]*TFM_[^""]*\.props)"""))
        {
            var propsPath = Path.GetFullPath(Path.Combine(directory, import.Groups["path"].Value.Replace('\\', '/')));
            Assert.That(File.Exists(propsPath), Is.True, $"{projectDirectory} 导入的 {propsPath} 不存在。");

            var props = StripXmlComments(File.ReadAllText(propsPath));
            foreach (Match tfm in Regex.Matches(props, @"net\$\(DotNet_Version\)(?<platform>-[A-Za-z0-9.]+)?"))
                frameworks.Add($"net{version}{tfm.Groups["platform"].Value}");
        }

        foreach (Match declared in Regex.Matches(project, @"<TargetFrameworks?>(?<value>[^<]+)</TargetFrameworks?>"))
        {
            foreach (var part in declared.Groups["value"].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                frameworks.Add(part.Replace("$(DotNet_Version)", version, StringComparison.Ordinal));
        }

        return frameworks.Distinct(StringComparer.Ordinal).ToArray();
    }

    static string StripXmlComments(string xml) => Regex.Replace(xml, @"<!--.*?-->", string.Empty, RegexOptions.Singleline);

    [Test]
    public void NativeAotPublisherValidatesTheInstallerScriptBeforeInvokingMakensis()
    {
        var code = QUAL31Source.Code(NativeAotPublisherPath);

        var buildInstaller = QUAL31Source.GetBody(code, "static void BuildInstaller(");
        QUAL31Source.AssertInOrder(buildInstaller,
            "BuildInstaller 必须在调用 makensis 之前校验安装包脚本存在，绝不能把不存在的路径交给 makensis",
            ["ResolveAotInstallerScript(root)"],
            ["Run(makensis"]);

        var resolver = QUAL31Source.GetBody(code, "static string ResolveAotInstallerScript(");
        QUAL31Source.AssertInOrder(resolver,
            "ResolveAotInstallerScript 必须先判存在、再抛可操作的异常",
            ["File.Exists(script)"],
            ["throw new FileNotFoundException("]);
    }

    [Test]
    public void NativeAotPublisherKeepsTheOriginalInstallerScriptTargetAndDoesNotRepointIt()
    {
        // Statements 只去掉注释、保留字符串字面量，用于断言字面量内容
        var statements = QUAL31Source.Statements(NativeAotPublisherPath);

        Assert.That(statements, Does.Contain("const string AotInstallerScript = \"packaging/watt-toolkit-aot.nsi\";"),
            "安装包脚本目标必须保持原样（packaging/watt-toolkit-aot.nsi）。");

        Assert.That(statements, Does.Not.Contain("Path.Combine(root, \"packaging/watt-toolkit-aot.nsi\")"),
            "makensis 的参数里不得再出现裸的 Path.Combine(root, \"packaging/watt-toolkit-aot.nsi\")。");

        // 仓库里现存的 packaging/nsis/SteamPP_setup.nsi 与 BuildInstaller 生成的 payload.nsh / /DOUTPUT 契约不兼容，
        // 改指向它只会把死引用换成必然失败的调用
        Assert.That(statements, Does.Not.Contain("SteamPP_setup"),
            "不得把 AOT 安装包脚本改指向 packaging/nsis/SteamPP_setup.nsi（契约不兼容）。");

        // 异常消息必须可操作：缺哪个脚本、为什么没有、现在走哪条路、怎么恢复
        Assert.That(statements, Does.Contain("786442b"), "异常消息必须写明该脚本是在哪个提交里被删除的。");
        Assert.That(statements, Does.Contain("Helpers/NsisInstaller.cs"), "异常消息必须写明现行安装包路径。");
        Assert.That(statements, Does.Contain("Commands/INativeAotPublishCommand.cs"), "异常消息必须写明唯一调用方也已删除。");
        Assert.That(statements, Does.Contain("NativeAotPublisher.Publish 目前没有调用方"), "异常消息必须写明 Publish 无调用方。");
    }

    [Test]
    public void NativeAotPublisherPublishAndItsInstallerBranchAreNotDeleted()
    {
        var code = QUAL31Source.Code(NativeAotPublisherPath);
        var statements = QUAL31Source.Statements(NativeAotPublisherPath);

        Assert.That(code, Does.Contain("internal static void Publish("),
            "Publish 不得被删除（是否移除属于发布流程负责人的决定）。");
        Assert.That(statements, Does.Contain("formats.Contains(\"exe\")"),
            "exe 安装包格式分支不得被删除。");
        Assert.That(code, Does.Contain("BuildInstaller(nsis!"),
            "Publish 里的 BuildInstaller 调用不得被删除。");
        Assert.That(code, Does.Contain("static string ResolveMakeNsis("),
            "ResolveMakeNsis 不得被删除。");
        Assert.That(code, Does.Contain("static string GetSigningPublisher("),
            "GetSigningPublisher 不得被删除。");
    }
}
