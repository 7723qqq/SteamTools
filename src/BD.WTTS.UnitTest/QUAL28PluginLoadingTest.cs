using System.Reflection;
using BD.WTTS.Plugins;
using BD.WTTS.Plugins.Abstractions;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL28 插件加载顺序与插件目录程序集扫描的回归测试。
/// </summary>
/// <remarks>
/// Q7：排序表与比较器在 JIT / Native AOT 两条加载路径收敛为一份，排序数值保持不变。
/// P11：插件目录不再无差别加载全部 DLL，只加载插件程序集本身，以及它引用、目标加载上下文解析不到、
/// 并且文件就在插件目录里的依赖；目录里其余的 DLL（例如加速子进程自带的整套发布产物）不再加载。
/// </remarks>
public sealed class QUAL28PluginLoadingTest
{
    static readonly (string Name, int Order)[] KnownPluginOrders =
    [
        ("Accelerator", 25),
        ("GameAccount", 35),
        ("GameList", 45),
        ("Authenticator", 55),
        ("ArchiSteamFarmPlus", 65),
        ("SteamIdleCard", 75),
        ("GameTools", 85),
    ];

    #region Q7 排序表与比较器

    [Test]
    public void OrderPluginKeepsTheOriginalNumbers()
    {
        Assert.Multiple(() =>
        {
            foreach (var (name, order) in KnownPluginOrders)
            {
                Assert.That(PluginsCore.OrderPlugin(new FixturePlugin(name, isOfficial: true)), Is.EqualTo(order),
                    $"{name} 的排序序号不能变，否则页签顺序会变。");
            }
            Assert.That(PluginsCore.OrderPlugin(new FixturePlugin("NotAPlugin", isOfficial: true)), Is.EqualTo(ushort.MaxValue),
                "未登记的插件排在最后。");
        });
    }

    [Test]
    public void TheSharedComparerOrdersEnabledThenOfficialThenPluginOrderThenName()
    {
        SortedSet<PluginResult<IPlugin>> results = new(PluginsCore.pluginComparer);
        foreach (var (isDisable, isOfficial, name) in new[]
        {
            (false, true, "GameTools"),
            (true, true, "Authenticator"),
            (false, true, "Unknown"),
            (false, false, "Accelerator"),
            (false, true, "GameList"),
            (false, true, "Zeta"),
            (false, true, "Accelerator"),
            (false, true, "Alpha"),
        })
        {
            results.Add(new PluginResult<IPlugin>(isDisable, new FixturePlugin(name, isOfficial)));
        }

        Assert.That(results.Select(Describe).ToArray(), Is.EqualTo(new[]
        {
            "Accelerator/official/enabled",
            "GameList/official/enabled",
            "GameTools/official/enabled",
            "Alpha/official/enabled",
            "Unknown/official/enabled",
            "Zeta/official/enabled",
            "Accelerator/unofficial/enabled",
            "Authenticator/official/disabled",
        }), "启用项在前 → 官方插件在前 → 插件序号 → 唯一英文名。");
    }

    [Test]
    public void BothLoadingPathsShareOneOrderTableAndOneComparer()
    {
        var jit = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client", "Plugins", "PluginsCore.cs"));
        var native = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client", "Plugins", "PluginsCore.Native.cs"));

        Assert.Multiple(() =>
        {
            foreach (var (name, order) in KnownPluginOrders)
            {
                var entry = $"{name} => {order},";
                Assert.That(CountOccurrences(jit, entry), Is.EqualTo(1),
                    $"排序表只保留一份（JIT 路径）：{entry}");
                Assert.That(CountOccurrences(native, entry), Is.Zero,
                    $"Native AOT 路径不能再自带排序表：{entry}");
            }

            Assert.That(native, Does.Not.Contain("OrderPlugin"),
                "Native AOT 路径不能再声明自己的 OrderPlugin。");
            Assert.That(native, Does.Not.Contain("builtInPluginComparer"),
                "Native AOT 路径不能再声明自己的比较器。");
            Assert.That(jit, Does.Not.Contain("ComparerBuilder.For<PluginResult<IPlugin>>"),
                "JIT 路径改用共享比较器，不再另建一条比较器链。");
            Assert.That(CountOccurrences(jit, "internal static readonly IComparer<PluginResult<IPlugin>> pluginComparer"), Is.EqualTo(1),
                "共享比较器只声明一份。");
            Assert.That(CountOccurrences(jit, "new(pluginComparer)"), Is.EqualTo(1),
                "JIT 路径用共享比较器排序。");
            Assert.That(CountOccurrences(native, "new(pluginComparer)"), Is.EqualTo(1),
                "Native AOT 路径用同一份共享比较器排序，两条路径的顺序不会漂移。");
        });
    }

    #endregion

    #region P11 插件目录加载范围

    [Test]
    public void PluginDirectoryFilesPreferTheTopLevelCopyAndIgnoreOtherExtensions()
    {
        var directory = CreateTempDirectory();
        try
        {
            var nested = Path.Combine(directory, "runtimes", "win-x64");
            Directory.CreateDirectory(nested);
            File.WriteAllText(Path.Combine(directory, "Top.dll"), string.Empty);
            File.WriteAllText(Path.Combine(directory, "Native.txt"), string.Empty);
            File.WriteAllText(Path.Combine(nested, "Top.dll"), string.Empty);
            File.WriteAllText(Path.Combine(nested, "Nested.dll"), string.Empty);

            var files = PluginsCore.GetPluginDirectoryAssemblyFiles(directory);

            Assert.Multiple(() =>
            {
                Assert.That(files["Top"], Is.EqualTo(Path.Combine(directory, "Top.dll")),
                    "同名程序集取目录层级最浅的（顶层优先）。");
                Assert.That(files["Nested"], Is.EqualTo(Path.Combine(nested, "Nested.dll")),
                    "子目录里的依赖仍然能找到。");
                Assert.That(files["top"], Is.EqualTo(Path.Combine(directory, "Top.dll")),
                    "程序集简单名不区分大小写。");
                Assert.That(files.ContainsKey("Native"), Is.False,
                    "只索引 DLL。");
            });
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public void OnlyReferencedDependenciesTheContextCannotResolveAreLoaded()
    {
        var assemblyFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Plugin"] = "plugin.dll",
            ["PrivateDep"] = "private.dll",
            ["AppDep"] = "app.dll",
            ["Unrelated"] = "unrelated.dll",
        };
        var loaded = new List<string>();
        var probed = new List<string>();

        PluginsCore.LoadPluginDependencies(
            assemblyFiles,
            "Plugin",
            [new AssemblyName("PrivateDep"), new AssemblyName("AppDep"), new AssemblyName("Missing")],
            path =>
            {
                loaded.Add(path);
                return typeof(object).Assembly;
            },
            _ => [],
            reference =>
            {
                probed.Add(reference.Name!);
                return reference.Name == "AppDep";
            },
            _ => { });

        Assert.Multiple(() =>
        {
            Assert.That(loaded, Is.EqualTo(new[] { "private.dll" }),
                "只加载插件引用、且目标上下文解析不到的依赖；目录里没人引用的文件不加载。");
            Assert.That(probed, Is.EqualTo(new[] { "PrivateDep", "AppDep" }),
                "插件目录里没有的引用不需要探测上下文，也不会去加载。");
        });
    }

    [Test]
    public void TransitiveDependenciesInThePluginDirectoryAreLoadedExactlyOnce()
    {
        var assemblyFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Plugin"] = "plugin.dll",
            ["First"] = "first.dll",
            ["Second"] = "second.dll",
        };
        var first = typeof(object).Assembly;
        var second = typeof(PluginsCore).Assembly;
        var references = new Dictionary<Assembly, AssemblyName[]>
        {
            [first] = [new AssemblyName("Second"), new AssemblyName("Plugin")],
            [second] = [new AssemblyName("First"), new AssemblyName("Second")],
        };
        var loaded = new List<string>();

        PluginsCore.LoadPluginDependencies(
            assemblyFiles,
            "Plugin",
            [new AssemblyName("First"), new AssemblyName("First")],
            path =>
            {
                loaded.Add(path);
                return path == "first.dll" ? first : second;
            },
            assembly => references[assembly],
            _ => false,
            _ => { });

        Assert.That(loaded, Is.EqualTo(new[] { "first.dll", "second.dll" }),
            "依赖闭包逐层加载；重复引用、循环引用与插件自身都只算一次。");
    }

    [Test]
    public void AssembliesTheLoadContextCanAlreadyResolveAreNotLoadedAgain()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PluginsCore.IsResolvedInLoadContext(false, typeof(PluginsCore).Assembly.GetName()), Is.True,
                "上下文已能解析的程序集不应再从插件目录加载一份副本。");
            Assert.That(PluginsCore.IsResolvedInLoadContext(false, new AssemblyName("BD.WTTS.Client.Plugins.NoSuchAssembly")), Is.False,
                "上下文解析不到的程序集才考虑插件目录里的那份。");
        });
    }

    [Test]
    public void ThePluginDirectoryIsNoLongerLoadedWholesale()
    {
        var jit = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client", "Plugins", "PluginsCore.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(jit, Does.Not.Contain("foreach (string assemblyPath in Directory.EnumerateFiles"),
                "不能再无差别加载插件目录里的全部 DLL。");
            Assert.That(jit, Does.Contain("LoadPluginDependencies(directory, pluginAssembly, disable, assemblies)"),
                "插件目录只加载插件程序集与它的依赖。");
        });
    }

    #endregion

    static string Describe(PluginResult<IPlugin> result) =>
        $"{result.Data.UniqueEnglishName}/{(result.Data.IsOfficial ? "official" : "unofficial")}/{(result.IsDisable ? "disabled" : "enabled")}";

    static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = text.IndexOf(value, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal);
        }
        return count;
    }

    static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "QUAL28-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    static string FindRepoFile(params string[] relativeParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "WattToolkit.slnx")))
            directory = directory.Parent;
        Assert.That(directory, Is.Not.Null, "从测试输出目录向上找不到 WattToolkit.slnx。");
        var candidate = Path.Combine(directory!.FullName, Path.Combine(relativeParts));
        Assert.That(File.Exists(candidate), Is.True, $"找不到 {candidate}。");
        return candidate;
    }

    sealed class FixturePlugin(string uniqueEnglishName, bool isOfficial) : PluginBase, IPlugin
    {
        public override string Name => uniqueEnglishName;

        public override string UniqueEnglishName => uniqueEnglishName;

        public override string Version => "1.0.0";

        public override string AssemblyLocation => typeof(FixturePlugin).Assembly.Location;

        // PluginBase.IsOfficial 按程序集名与类型名实时判定，测试里直接指定；重新实现 IPlugin 让接口调用走这里
        public new bool IsOfficial => isOfficial;
    }
}
