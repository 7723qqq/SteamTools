using System.Reflection;
using System.Text.RegularExpressions;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL26 回归测试：已确认零引用并删除的死代码、孤立工程与从未引用的成员不得被重新引入。
/// <para>
/// 删除前每一项都复核过 <c>.cs</c> / <c>.axaml</c> / <c>.json</c> / <c>.resx</c> /
/// <c>.csproj</c> / <c>.props</c> / <c>.targets</c> / <c>.slnx</c>，并排除了反射、
/// 字符串拼接与 DI 扫描式注册的可能。本测试把这些结论固定下来，同时守住"没有误删"的一侧：
/// 仍在使用的类型与成员必须仍然存在。
/// </para>
/// <para>
/// 测试工程只引用 <c>BD.WTTS.Client</c>、<c>BD.WTTS.Client.Plugins.Accelerator</c>、
/// <c>BD.WTTS.Client.Plugins.Authenticator</c> 与 <c>BD.WTTS.Client.Plugins.GameAccount</c>，
/// 其余程序集（<c>BD.WTTS.Client.Avalonia</c>、反向代理工程）里的删除项用源码文本断言。
/// </para>
/// </summary>
public sealed class QUAL26DeadCodeTest
{
    const string ClientAssemblyName = "BD.WTTS.Client";
    const string AcceleratorAssemblyName = "BD.WTTS.Client.Plugins.Accelerator";
    const string GameAccountAssemblyName = "BD.WTTS.Client.Plugins.GameAccount";

    /// <summary>
    /// 已删除的类型（含 <c>#if DEBUG</c> 下的空枚举 / 空接口）。
    /// </summary>
    static readonly (string Assembly, string Type)[] DeletedTypes =
    [
        (ClientAssemblyName, "BD.WTTS.UrlConstants"),
        (ClientAssemblyName, "BD.WTTS.Columns.IReadOnlyStaticDisplayName"),
        (ClientAssemblyName, "BD.WTTS.Enums.SystemEndMode"),
        (ClientAssemblyName, "BD.WTTS.Enums.AppFolder"),
        (ClientAssemblyName, "BD.WTTS.Enums.AppFolderEnumExtensions"),
        (ClientAssemblyName, "BD.WTTS.Enums.AppThemeEnumExtensions"),
        (ClientAssemblyName, "BD.WTTS.Enums.ResIconEnumExtensions"),
        (ClientAssemblyName, "BD.WTTS.Services.Implementation.EmptyLocalDataProtectionProvider"),
        (ClientAssemblyName, "BD.WTTS.Services.INativeWindowApiService"),
        (ClientAssemblyName, "BD.WTTS.UI.ViewModels.MenuItemCustomName"),
        (ClientAssemblyName, "BD.WTTS.UI.ViewModels.MenuItemRadio"),
        (ClientAssemblyName, "BD.WTTS.UI.ViewModels.MenuItemSeparator"),
        (ClientAssemblyName, "BD.WTTS.UI.ViewModels.MenuItemSubItem"),
        (ClientAssemblyName, "BD.WTTS.UI.ViewModels.MenuItemToggle"),
        (AcceleratorAssemblyName, "BD.WTTS.Services.Implementation.NetworkEnvCheckService"),
        (AcceleratorAssemblyName, "BD.WTTS.Enums.NetworkEnvCheckStep"),
        (GameAccountAssemblyName, "BD.WTTS.Enums.ClosingMethod"),
        (GameAccountAssemblyName, "BD.WTTS.Enums.StartingMethod"),
    ];

    /// <summary>
    /// 名字看起来像死代码、实际仍在使用的类型，必须保留。
    /// </summary>
    static readonly (string Assembly, string Type)[] KeptTypes =
    [
        // TabItemViewModel.MenuItems 的元素类型
        (ClientAssemblyName, "BD.WTTS.UI.ViewModels.MenuItemViewModel"),
        // SteamSettings.DownloadCompleteSystemEndMode 的值类型，build/settings_v4_app.json 也在用
        (ClientAssemblyName, "BD.WTTS.Enums.OSExitMode"),
        // IUISettings.Theme 的值类型
        (ClientAssemblyName, "BD.WTTS.Enums.AppTheme"),
        // ExternalLoginChannelViewModel 的图标类型
        (ClientAssemblyName, "BD.WTTS.Enums.ResIcon"),
        (ClientAssemblyName, "BD.WTTS.ApiRspImplHandleUIExtensions"),
        // Platforms.json 用数值反序列化 UniqueIdType，成员一个都不能动
        (GameAccountAssemblyName, "BD.WTTS.Enums.UniqueIdType"),
    ];

    static readonly string[] DeletedPaths =
    [
        "src/AboutAppInfoPopup.cs",
        "src/BD.WTTS.Client.Plugins.Update/BD.WTTS.Client.Plugins.Update.csproj",
        "src/BD.WTTS.Client.Plugins.Update/Program.cs",
        "src/BD.WTTS.Client.Plugins.Update/Properties/app.manifest",
        "src/BD.WTTS.Client.Plugins.Update/WebEncoders.cs",
        "src/BD.WTTS.Generators/BD.WTTS.Generators.csproj",
        "src/BD.WTTS.Generators/AttributeGenerator.cs",
        "src/BD.WTTS.Generators/IsExternalInit.cs",
        "src/BD.WTTS.Generators/SettingsGenerator.cs",
        "src/ImplicitUsings.Common.Mvvm.cs",
        "src/ImplicitUsings.Controllers.cs",
        "src/ImplicitUsings.Data.cs",
        "src/ImplicitUsings.EntityFrameworkCore.cs",
        "src/ImplicitUsings.Identity.cs",
        "src/ImplicitUsings.JWT.cs",
        "src/ImplicitUsings.Jobs.cs",
        "src/ImplicitUsings.Quartz.cs",
        "src/BD.WTTS.Client.Plugins.Accelerator/Services.Implementation/NetworkEnvCheckService.cs",
        "src/BD.WTTS.Client.Plugins.Accelerator/Enums/NetworkEnvCheckStep.cs",
        "src/BD.WTTS.Client/Constants/UrlConstants.cs",
        "src/BD.WTTS.Client/Columns/IReadOnlyStaticDisplayName.cs",
        "src/BD.WTTS.Client/Enums/AppFolder.cs",
        "src/BD.WTTS.Client/Services.Implementation/Security/EmptyLocalDataProtectionProvider.cs",
        "src/BD.WTTS.Client/UI/ViewModels/Items/Menus/MenuItemCustomName.cs",
        "src/BD.WTTS.Client/UI/ViewModels/Items/Menus/MenuItemRadio.cs",
        "src/BD.WTTS.Client/UI/ViewModels/Items/Menus/MenuItemSeparator.cs",
        "src/BD.WTTS.Client/UI/ViewModels/Items/Menus/MenuItemSubItem.cs",
        "src/BD.WTTS.Client/UI/ViewModels/Items/Menus/MenuItemToggle.cs",
        "src/BD.WTTS.Client.Plugins.GameAccount/Enums/ClosingMethod.cs",
        "src/BD.WTTS.Client.Plugins.GameAccount/Enums/StartingMethod.cs",
    ];

    static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "WattToolkit.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new FileNotFoundException("从测试输出目录向上找不到 WattToolkit.slnx。");
    }

    static string FindRepoFile(params string[] relativeParts)
    {
        var candidate = Path.Combine(FindRepoRoot(), Path.Combine(relativeParts));
        if (!File.Exists(candidate))
            throw new FileNotFoundException($"找不到 {candidate}。");
        return candidate;
    }

    static Type? GetType(string assemblyName, string typeName)
        => Assembly.Load(new AssemblyName(assemblyName)).GetType(typeName, throwOnError: false);

    [Test]
    public void DeletedFilesAndOrphanProjectsAreGone()
    {
        var root = FindRepoRoot();

        Assert.Multiple(() =>
        {
            foreach (var relative in DeletedPaths)
            {
                var full = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                Assert.That(File.Exists(full), Is.False, $"{relative} 已确认零引用并删除，不应被重新加回");
            }

            // 孤立工程目录整体消失
            Assert.That(Directory.Exists(Path.Combine(root, "src", "BD.WTTS.Client.Plugins.Update")), Is.False,
                "BD.WTTS.Client.Plugins.Update 是未进解决方案的孤立工程，不应被重新加回");
            Assert.That(Directory.Exists(Path.Combine(root, "src", "BD.WTTS.Generators")), Is.False,
                "BD.WTTS.Generators 是没有任何工程当 Analyzer 引用的孤立工程，不应被重新加回");
        });
    }

    [Test]
    public void EveryImplicitUsingsFileIsCompiledBySomeProject()
    {
        var root = FindRepoRoot();
        var srcDirectory = Path.Combine(root, "src");

        var onDisk = Directory.GetFiles(srcDirectory, "ImplicitUsings.*.cs", SearchOption.TopDirectoryOnly)
            .Select(x => Path.GetFileName(x)!)
            .ToArray();

        var buildFiles = Directory.GetFiles(srcDirectory, "*.csproj", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(srcDirectory, "*.props", SearchOption.AllDirectories))
            .Concat(Directory.GetFiles(srcDirectory, "*.targets", SearchOption.AllDirectories))
            .Concat(new[]
            {
                Path.Combine(root, "Directory.Build.props"),
                Path.Combine(root, "Directory.Build.targets"),
            })
            .Where(File.Exists)
            .ToArray();

        var compiled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var buildFile in buildFiles)
        {
            var text = File.ReadAllText(buildFile);
            // 只认 Include，不认 Remove：只被 Remove 的文件并没有真的参与编译
            foreach (Match match in Regex.Matches(text, "<Compile\\s+Include=\"([^\"]*ImplicitUsings[^\"]*)\""))
            {
                var fileName = Path.GetFileName(match.Groups[1].Value.Replace('\\', '/'));
                compiled.Add(fileName);
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(onDisk, Is.Not.Empty, "src 下应仍然有被编译的 ImplicitUsings 文件");
            foreach (var fileName in onDisk)
            {
                Assert.That(compiled, Does.Contain(fileName),
                    $"{fileName} 没有任何工程编译它；未编译的全局 using 文件属于死代码，应删除而不是留着");
            }
        });
    }

    [Test]
    public void DeletedTypesAreNotPresentInTheCompiledAssemblies()
    {
        Assert.Multiple(() =>
        {
            foreach (var (assemblyName, typeName) in DeletedTypes)
            {
                Assert.That(GetType(assemblyName, typeName), Is.Null,
                    $"{assemblyName} 中的 {typeName} 已确认零引用并删除，不应被重新加回");
            }
        });
    }

    [Test]
    public void TypesThatLookDeadButAreStillUsedAreKept()
    {
        Assert.Multiple(() =>
        {
            foreach (var (assemblyName, typeName) in KeptTypes)
            {
                Assert.That(GetType(assemblyName, typeName), Is.Not.Null,
                    $"{assemblyName} 中的 {typeName} 仍在使用，不能删除");
            }
        });
    }

    [Test]
    public void ResIconOnlyKeepsTheMembersThatAreStillProduced()
    {
        var type = GetType(ClientAssemblyName, "BD.WTTS.Enums.ResIcon");
        Assert.That(type, Is.Not.Null);

        var names = Enum.GetNames(type!);

        Assert.That(names, Is.EquivalentTo(new[] { "None", "Steam", "Xbox", "Apple", "QQ", "Phone" }),
            "ResIcon 只保留 ExternalLoginChannelViewModel.GetIconById 真正会产生的成员；" +
            "其余成员没有任何引用点，XAML 与设置里也都没有出现");
    }

    [Test]
    public void UniqueIdTypeKeepsEveryMemberBecausePlatformsJsonUsesNumericValues()
    {
        var type = GetType(GameAccountAssemblyName, "BD.WTTS.Enums.UniqueIdType");
        Assert.That(type, Is.Not.Null);

        var names = Enum.GetNames(type!);

        Assert.That(names, Is.EquivalentTo(new[]
        {
            "CREATE_ID_FILE", "REGKEY", "REGEX", "JSON_SELECT",
            "JSON_SELECT_FIRST", "JSON_SELECT_LAST", "FILE_MD5",
        }), "Platforms.json 用数值反序列化 UniqueIdType，删掉任何成员都会让后面的成员整体错位");
    }

    [Test]
    public void ApiRspHandleUiExtensionsHasNoUnusedOverload()
    {
        var type = GetType(ClientAssemblyName, "BD.WTTS.ApiRspImplHandleUIExtensions");
        Assert.That(type, Is.Not.Null);

        var methods = type!.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(x => x.Name)
            .Distinct()
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(methods, Does.Contain("HandleUI"), "HandleUI 的两个重载都在使用");
            Assert.That(methods, Does.Not.Contain("HandleUIAllowNull"),
                "HandleUIAllowNull 没有任何调用点，已删除");
        });
    }

    [Test]
    public void DebugOnlyDeadDeclarationsAreGoneFromSource()
    {
        var sources = new (string File, string[] MustNotContain, string[] MustContain)[]
        {
            (
                Path.Combine("src", "BD.WTTS.Client", "Enums", "OSExitMode.cs"),
                ["SystemEndMode"],
                ["enum OSExitMode"]
            ),
            (
                Path.Combine("src", "BD.WTTS.Client", "Services", "Platform", "IPlatformService.NativeWindow.cs"),
                ["INativeWindowApiService"],
                ["interface IPlatformService"]
            ),
            (
                Path.Combine("src", "BD.WTTS.Client", "Settings", "Infrastructure", "SettingsProperty.cs"),
                ["WindowSizePositions", "#if DEBUG"],
                ["class SettingsProperty"]
            ),
            (
                Path.Combine("src", "BD.WTTS.Client", "Enums", "AppTheme.cs"),
                ["ToString2", "ToString3", "ToEnglishString", "ToDisplayString", "AppThemeEnumExtensions"],
                ["enum AppTheme"]
            ),
            (
                Path.Combine("src", "BD.WTTS.Client.Avalonia", "Extensions", "WindowExtensions.cs"),
                ["IsActiveWindow", "ShowActivate"],
                ["SetResizeMode", "ActivateWorkaround"]
            ),
            (
                Path.Combine("src", "BD.WTTS.Client.Plugins.Accelerator.ReverseProxy", "Extensions", "SystemWebExtensions.cs"),
                ["UserHostAddress", "IUrlHelper"],
                // UserAgent 在 HttpReverseProxyMiddleware 里仍在使用，初查时曾被漏掉
                ["UserAgent", "ContentTextEncoding", "RawUrl"]
            ),
            (
                Path.Combine("src", "BD.WTTS.Client.Plugins.Accelerator", "Services.Implementation", "NetworkTestService.cs"),
                ["DnsRecordClass", "DEFAULT_TLSPORT"],
                ["DnsRecordType", "DEFAULT_TESTSTUN3489_PORT", "DEFAULT_TESTSTUN5389_PORT"]
            ),
        };

        Assert.Multiple(() =>
        {
            foreach (var (file, mustNotContain, mustContain) in sources)
            {
                var text = File.ReadAllText(FindRepoFile(file));

                foreach (var symbol in mustNotContain)
                {
                    Assert.That(text, Does.Not.Contain(symbol),
                        $"{file} 里的 {symbol} 已确认零引用并删除，不应被重新加回");
                }

                foreach (var symbol in mustContain)
                {
                    Assert.That(text, Does.Contain(symbol),
                        $"{file} 里的 {symbol} 仍在使用，不能删除");
                }
            }
        });
    }
}
