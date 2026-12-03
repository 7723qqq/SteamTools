#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
#if !WTTS_NATIVE_AOT
using System.Runtime.Loader;
#endif
using static BD.WTTS.AssemblyInfo;

namespace BD.WTTS.Plugins;

public static partial class PluginsCore
{
    const string TAG = nameof(PluginsCore);

    /// <summary>
    /// 插件排序序号，JIT 与 Native AOT 两条加载路径共用同一份，避免两条路径的页签顺序漂移
    /// </summary>
    internal static int OrderPlugin(IPlugin plugin) => plugin.UniqueEnglishName switch
    {
        Accelerator => 25,
        GameAccount => 35,
        GameList => 45,
        Authenticator => 55,
        ArchiSteamFarmPlus => 65,
        SteamIdleCard => 75,
        GameTools => 85,
        _ => ushort.MaxValue,
    };

    /// <summary>
    /// 插件排序比较器：禁用的在前 → 官方的在前 → <see cref="OrderPlugin(IPlugin)"/> → 唯一英文名。
    /// 用委托实现而不是 <c>Nito.Comparers</c>，两条加载路径（含 Native AOT）共用同一份实例。
    /// </summary>
    internal static readonly IComparer<PluginResult<IPlugin>> pluginComparer =
        Comparer<PluginResult<IPlugin>>.Create(static (left, right) =>
        {
            if (ReferenceEquals(left, right)) return 0;
            if (left is null) return -1;
            if (right is null) return 1;
            var result = left.IsDisable.CompareTo(right.IsDisable);
            if (result != 0) return result;
            result = right.Data.IsOfficial.CompareTo(left.Data.IsOfficial);
            if (result != 0) return result;
            result = OrderPlugin(left.Data).CompareTo(OrderPlugin(right.Data));
            return result != 0 ? result : Comparer<string>.Default.Compare(left.Data.UniqueEnglishName, right.Data.UniqueEnglishName);
        });

#if !WTTS_NATIVE_AOT
    /// <summary>
    /// 禁用的插件使用单独的 <see cref="AssemblyLoadContext"/> 加载与卸载
    /// </summary>
    sealed class DisablePluginsAssemblyLoadContext : AssemblyLoadContext
    {
        public DisablePluginsAssemblyLoadContext() : base($"{Constants.HARDCODED_APP_NAME_NEW}.DisablePlugins", true)
        {

        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var assemblyLoadContext = DefaultAssemblyLoadContext;
            if (assemblyLoadContext != this)
            {
                try
                {
                    var assembly = assemblyLoadContext.LoadFromAssemblyName(assemblyName);
                    if (assembly != null)
                    {
                        return assembly;
                    }
                }
                catch
                {

                }
            }
            return base.Load(assemblyName);
        }
    }

    static AssemblyLoadContext DefaultAssemblyLoadContext
    {
        get
        {
            // 在 Windows 上通过自定义 AppHost 程序集加载上下文为 IsolatedComponentLoadContext 而不是 Default
            var assemblyLoadContext = AssemblyLoadContext.GetLoadContext(typeof(PluginsCore).Assembly);
            assemblyLoadContext ??= AssemblyLoadContext.Default;
            return assemblyLoadContext;
        }
    }

    static DisablePluginsAssemblyLoadContext disablePluginsAssemblyLoadContext = new();
#endif

    [DebuggerDisplay("{DebuggerDisplay,nq}")]
    sealed record class DisablePlugin : IPlugin
    {
        bool hasValue;
        string? hasNotValueError;
        readonly string name;
        readonly string? description;

        public DisablePlugin(IPlugin plugin
#if WTTS_NATIVE_AOT
            , bool hasValue, string? hasNotValueError
#endif
            )
        {
#if !WTTS_NATIVE_AOT
            StackTrace stackTrace = new();
            var isInternalCall = ReflectionHelper.IsInternalCall<DisablePlugin>(stackTrace);
            if (!isInternalCall)
                throw new ApplicationException("Disable reflection calls to this constructor.");
#endif

            Id = plugin.Id;
            name = plugin.Name;
            NameResourceKey = plugin.NameResourceKey;
            UniqueEnglishName = plugin.UniqueEnglishName;
            Version = plugin.Version;
            description = plugin.Description;
            DescriptionResourceKey = plugin.DescriptionResourceKey;
            StoreUrl = plugin.StoreUrl;
            HelpUrl = plugin.HelpUrl;
            Author = plugin.Author;
            AuthorStoreUrl = plugin.AuthorStoreUrl;
            AssemblyLocation = plugin.AssemblyLocation;
            AppDataDirectory = plugin.AppDataDirectory;
            CacheDirectory = plugin.CacheDirectory;
            IsOfficial = plugin.IsOfficial;
            Icon = plugin.Icon;
            InstallTime = plugin.InstallTime;
            ReleaseTime = plugin.ReleaseTime;

#if WTTS_NATIVE_AOT
            this.hasValue = hasValue;
            this.hasNotValueError = hasNotValueError;
#else
            try
            {
                hasValue = plugin.HasValue(out hasNotValueError);
            }
            catch (Exception ex)
            {
                hasValue = false;
                hasNotValueError = ex.ToString();
            }
#endif
        }

        string DebuggerDisplay => $"{UniqueEnglishName} v{Version}";

        public override string ToString() => DebuggerDisplay;

        public Guid Id { get; init; }

        public string Name => NameResourceKey is { } key ? Strings.ResourceManager.GetString(key, Strings.Culture) ?? name : name;

        public string? NameResourceKey { get; }

        public string UniqueEnglishName { get; init; }

        public string Version { get; init; }

        public string? Description => DescriptionResourceKey is { } key ? Strings.ResourceManager.GetString(key, Strings.Culture) ?? description : description;

        public string? DescriptionResourceKey { get; }

        public string StoreUrl { get; init; }

        public string HelpUrl { get; init; }

        public Type? SettingsPageViewType => null;

        public string? Author { get; init; }

        public string AuthorStoreUrl { get; init; }

        public string AssemblyLocation { get; init; }

        public string AppDataDirectory { get; init; }

        public string CacheDirectory { get; init; }

        public bool IsOfficial { get; init; }

        public object? Icon { get; init; }

        public DateTimeOffset InstallTime { get; init; }

        public DateTimeOffset ReleaseTime { get; init; }

        string? IPlugin.LoadError
        {
            get => hasNotValueError;
            set
            {
                hasNotValueError = value;
                hasValue = string.IsNullOrWhiteSpace(value);
            }
        }

        public bool HasValue([NotNullWhen(false)] out string? error)
        {
            error = hasNotValueError!;
            return hasValue;
        }

        public void ConfigureDemandServices(IServiceCollection services, Startup startup)
        {
        }

        public void ConfigureRequiredServices(IServiceCollection services, Startup startup)
        {
        }

        public IEnumerable<(Action<IServiceCollection>? @delegate, bool isInvalid, string name)>? GetConfiguration(bool directoryExists)
        {
            return default;
        }

        public IEnumerable<MenuTabItemViewModel>? GetMenuTabItems()
        {
            return default;
        }

        public void OnAddAutoMapper(IMapperConfigurationExpression cfg)
        {
        }

        public ValueTask OnExit()
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask OnInitializeAsync()
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask OnPeerConnected(bool isReconnected)
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask OnCommandRun(params string[] commandParams)
        {
            return ValueTask.CompletedTask;
        }

        public void OnUnhandledException(Exception ex, string name, bool? isTerminating = null)
        {
        }

        public Task<int> RunSubProcessMainAsync(string moduleName, string pipeName, string processId, string? encodedArgs)
        {
            return Task.FromResult(0);
        }
    }

#if !WTTS_NATIVE_AOT
    static bool IsModuleSupported(string name) =>
        OperatingSystem.IsWindows() ||
        (!string.Equals(name, GameTools, StringComparison.OrdinalIgnoreCase) &&
         !string.Equals(name, ArchiSteamFarmPlus, StringComparison.OrdinalIgnoreCase));

    //static readonly HashSet<string> ignoreDirNames = new(StringComparer.OrdinalIgnoreCase)
    //{
    //    Update,
    //};

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Assembly LoadFrom(bool disable, string assemblyPath)
    {
        AssemblyLoadContext? assemblyLoadContext;
        if (disable && disablePluginsAssemblyLoadContext != null)
        {
            assemblyLoadContext = disablePluginsAssemblyLoadContext;
        }
        else
        {
            assemblyLoadContext = DefaultAssemblyLoadContext;
        }
        var assembly = assemblyLoadContext.LoadFromAssemblyPath(assemblyPath);
        return assembly;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Assembly? TryLoadFrom(bool disable, string assemblyPath)
    {
        try
        {
            return LoadFrom(disable, assemblyPath);
        }
        catch (Exception e)
        {
            Log.Error(TAG, e, $"AssemblyLoadFrom fail, assemblyPath: {assemblyPath}");
            return null;
        }
    }

    /// <summary>
    /// 目标加载上下文是否已经能按名称解析该程序集（已加载或应用自身携带）
    /// </summary>
    internal static bool IsResolvedInLoadContext(bool disable, AssemblyName assemblyName)
    {
        var assemblyLoadContext = disable && disablePluginsAssemblyLoadContext != null
            ? disablePluginsAssemblyLoadContext
            : DefaultAssemblyLoadContext;
        try
        {
            assemblyLoadContext.LoadFromAssemblyName(assemblyName);
            return true;
        }
        catch
        {
            // 目标上下文解析不到（未加载、应用目录里也没有），才考虑插件目录里的那份
            return false;
        }
    }

    /// <summary>
    /// 插件目录里的程序集文件，按简单名索引，同名时取目录层级最浅的（顶层优先）
    /// </summary>
    internal static Dictionary<string, string> GetPluginDirectoryAssemblyFiles(string directory)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly))
        {
            var simpleName = Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrEmpty(simpleName))
                result[simpleName] = path;
        }
        foreach (var path in Directory.EnumerateFiles(directory, "*.dll", SearchOption.AllDirectories))
        {
            var simpleName = Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrEmpty(simpleName))
                result.TryAdd(simpleName, path);
        }
        return result;
    }

    /// <summary>
    /// 加载插件引用、且只存在于插件目录里的依赖程序集
    /// </summary>
    /// <remarks>
    /// 插件目录不再无差别加载全部 DLL：只加载插件程序集本身，以及它（直接或间接）引用、
    /// 目标 <see cref="AssemblyLoadContext"/> 解析不到、并且文件就在插件目录里的程序集。
    /// 目录里其余的 DLL 不再加载，也不再交给 MEF 反射，例如加速插件目录里随子进程发布的
    /// 整套产物与原生库（主进程只启动子进程并通过 IPC 通信）。
    /// </remarks>
    static void LoadPluginDependencies(
        string directory,
        Assembly pluginAssembly,
        bool disable,
        HashSet<PluginResult<Assembly>> assemblies)
    {
        LoadPluginDependencies(
            GetPluginDirectoryAssemblyFiles(directory),
            pluginAssembly.GetName().Name ?? string.Empty,
            pluginAssembly.GetReferencedAssemblies(),
            dependencyPath => TryLoadFrom(disable, dependencyPath),
            dependency => dependency.GetReferencedAssemblies(),
            reference => IsResolvedInLoadContext(disable, reference),
            dependency => assemblies.Add(new(disable, dependency)));
    }

    /// <summary>
    /// 按引用闭包挑选插件目录里需要额外加载的依赖程序集，加载与解析都通过参数注入以便回归测试
    /// </summary>
    /// <param name="assemblyFiles">插件目录里的程序集文件（简单名 → 文件路径）</param>
    /// <param name="pluginSimpleName">插件程序集自身的简单名，不会被重复加载</param>
    /// <param name="pluginReferences">插件程序集引用的程序集</param>
    /// <param name="load">按路径加载程序集，失败返回 <see langword="null"/></param>
    /// <param name="getReferences">读取已加载程序集引用的程序集</param>
    /// <param name="isResolved">目标加载上下文是否已能解析该引用</param>
    /// <param name="onLoaded">记录一份已加载的依赖</param>
    internal static void LoadPluginDependencies(
        IReadOnlyDictionary<string, string> assemblyFiles,
        string pluginSimpleName,
        IEnumerable<AssemblyName> pluginReferences,
        Func<string, Assembly?> load,
        Func<Assembly, IEnumerable<AssemblyName>> getReferences,
        Func<AssemblyName, bool> isResolved,
        Action<Assembly> onLoaded)
    {
        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            pluginSimpleName,
        };
        var pending = new Queue<AssemblyName>(pluginReferences);
        while (pending.Count > 0)
        {
            var reference = pending.Dequeue();
            var simpleName = reference.Name;
            if (string.IsNullOrEmpty(simpleName) || !handled.Add(simpleName))
                continue;
            if (!assemblyFiles.TryGetValue(simpleName, out var dependencyPath))
                continue; // 插件目录里没有这份依赖，交回默认解析
            if (isResolved(reference))
                continue; // 目标上下文已能解析，不从插件目录再加载一份副本
            var dependency = load(dependencyPath);
            if (dependency == null)
                continue; // 加载失败已记录日志，继续处理其余依赖
            onLoaded(dependency);
            foreach (var next in getReferences(dependency))
                pending.Enqueue(next);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static HashSet<PluginResult<Assembly>>? LoadAssemblies(
        HashSet<string>? disablePluginNames = null,
        params string[] loadModules)
    {
        HashSet<PluginResult<Assembly>>? assemblies = null;
#if DEBUG // DEBUG 模式遍历项目查找模块
        var projPath = ProjectUtils.ProjPath;
        if (!string.IsNullOrWhiteSpace(projPath))
        {
            var modules = loadModules.Any_Nullable() ? loadModules : new[] {
                Accelerator,
                GameAccount,
                GameList,
                ArchiSteamFarmPlus,
                Authenticator,
                GameTools,
                SteamIdleCard,
            };
            foreach (var item in modules)
            {
                if (!IsModuleSupported(item))
                    continue;

                var disable = disablePluginNames != null && disablePluginNames.Contains(item);

                //HashSet<string?>? entryAssemblyNames_ = null;
                //HashSet<string?> GetEntryAssemblyNames()
                //{
                //    entryAssemblyNames_ ??= new HashSet<string?>(DependencyContext.Load(Assembly.GetEntryAssembly()!)?.GetDefaultAssemblyNames().Select(x => x.Name) ?? Array.Empty<string?>());
                //    return entryAssemblyNames_;
                //}

                var assemblyPath = Path.Combine(projPath, "src", $"BD.WTTS.Client.Plugins.{item}", "bin", "Debug", ProjectUtils.tfm, $"BD.WTTS.Client.Plugins.{item}.dll");
#if WINDOWS
                // MSBuild also accepts the Windows platform version with a trailing zero component.
                if (!File.Exists(assemblyPath))
                    assemblyPath = Path.Combine(projPath, "src", $"BD.WTTS.Client.Plugins.{item}", "bin", "Debug", ProjectUtils.tfm + ".0", $"BD.WTTS.Client.Plugins.{item}.dll");
#endif
                if (File.Exists(assemblyPath))
                {
                    Assembly assembly;
                    try
                    {
                        assembly = LoadFrom(disable, assemblyPath);
                        //var assemblyNames = DependencyContext.Load(assembly)?.GetDefaultAssemblyNames()?.ToArray();
                        //if (assemblyNames.Any_Nullable())
                        //{
                        //    var entryAssemblyNames = GetEntryAssemblyNames();
                        //    assemblyNames = assemblyNames.Where(x => !entryAssemblyNames!.Contains(x.Name)).ToArray();
                        //    foreach (var assemblyName in assemblyNames)
                        //    {
                        //        try
                        //        {
                        //            Assembly.Load(assemblyName);
                        //        }
                        //        catch (Exception e)
                        //        {
                        //            Log.Error(TAG, e, $"AssemblyLoad fail, assemblyName: {assemblyName}");
                        //        }
                        //    }
                        //}
                    }
                    catch (Exception e)
                    {
                        Log.Error(TAG, e, $"AssemblyLoadFrom fail, assemblyPath: {assemblyPath}");
                        continue;
                    }

                    assemblies ??= new();
                    assemblies.Add(new(disable, assembly));
                }
            }
        }
#endif
        var pluginsPath = Path.Combine(AppContext.BaseDirectory, "modules");
        if (Directory.Exists(pluginsPath))
        {
            bool EachDirectories(string directory, string? dirName = null)
            {
                if (string.IsNullOrEmpty(dirName))
                {
                    dirName = new DirectoryInfo(directory).Name;
                }
                if (string.IsNullOrEmpty(dirName) || !IsModuleSupported(dirName))
                {
                    return true;
                }
                var disable = disablePluginNames != null && disablePluginNames.Contains(dirName);
                var dllPath = Path.Combine(directory,
                    $"BD.WTTS.Client.Plugins.{dirName}.dll");
                if (!File.Exists(dllPath))
                {
                    return false;
                }

                var pluginAssembly = TryLoadFrom(disable, dllPath);
                if (pluginAssembly == null)
                {
                    // 插件程序集本身加载失败，目录里没有可发现的插件
                    return true;
                }

                assemblies ??= new();
                assemblies.Add(new(disable, pluginAssembly));
                LoadPluginDependencies(directory, pluginAssembly, disable, assemblies);
                return false;
            }

            if (loadModules.Any_Nullable())
            {
                foreach (var loadModule in loadModules)
                {
                    var directory = Path.Combine(pluginsPath, loadModule);
                    if (!Directory.Exists(directory))
                        continue;
                    if (EachDirectories(directory, loadModule))
                        continue;
                }
            }
            else
            {
                var directories = Directory.EnumerateDirectories(pluginsPath);
                foreach (var directory in directories)
                {
                    if (EachDirectories(directory))
                        continue;
                }
            }
        }
        return assemblies;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static IEnumerable<(bool IsDisable, Type[] Types)> VerifyAssemblies(IEnumerable<PluginResult<Assembly>> assemblies)
    {
        foreach (var assembly in assemblies)
        {
            Type[]? types = null;
            try
            {
                // Validate every type once, then reuse the result for MEF discovery.
                types = assembly.Data.GetTypes();
            }
            catch (Exception e)
            {
                Log.Error(TAG, e, $"assembly.GetTypes fail, assembly: {assembly}");
            }
            if (types != null) yield return (assembly.IsDisable, types);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static HashSet<IPlugin>? GetExports(
        HashSet<IPlugin> plugins,
        HashSet<IPlugin> disablePlugins,
        IEnumerable<Type> types)
    {
        ConventionBuilder conventions = new();
        conventions.ForTypesDerivedFrom<IPlugin>().Export<IPlugin>();

        var configuration = new ContainerConfiguration().WithParts(types, conventions);

        try
        {
            using CompositionHost container = configuration.CreateContainer();
            var exports = container.GetExports<IPlugin>().ToArray();
            foreach (var plugin in exports)
            {
                if (string.IsNullOrWhiteSpace(plugin.UniqueEnglishName) ||
                    string.Equals(plugin.UniqueEnglishName,
                    IPlatformService.IPCRoot.moduleName,
                    StringComparison.OrdinalIgnoreCase))
                {
                    continue; // 屏蔽此名词
                }

                var isPluginBase = false;
                if (plugin.HasValue(out var error))
                {
                    if (plugin is PluginBase pluginBase)
                    {
                        isPluginBase = true;
#if DEBUG
                        var isOfficial = pluginBase.IsOfficial;
#endif
                        plugins.Add(pluginBase);
                        continue;
                    }
                }
                Log.Error(TAG,
                        "CompositionHost.GetExports plugin validation failed, name: {name}, isPluginBase: {isPluginBase}, error: {error}.",
                        plugin.UniqueEnglishName,
                        isPluginBase,
                        error);
                disablePlugins.Add(plugin);
            }
        }
        catch (Exception e)
        {
            Log.Error(TAG, e, "CompositionHost.GetExports fail.");
            return null;
        }
        return plugins;
    }

    //[MethodImpl(MethodImplOptions.AggressiveInlining)]
    //static HashSet<IPlugin>? GetExports(IEnumerable<Assembly> assemblies)
    //{
    //    var plugins = assemblies.Select(x =>
    //    {
    //        try
    //        {
    //            var pluginObj = x.CreateInstance("BD.WTTS.Plugins.Plugin", false);
    //            //Dictionary<string, object?> dict = new()
    //            //{
    //            //    { "pluginObj",
    //            //        pluginObj?.ToString()
    //            //    },
    //            //    { "pluginObjType",
    //            //        pluginObj?.GetType()?.ToString()
    //            //    },
    //            //    { "pluginObjTypeFullName",
    //            //        pluginObj?.GetType()?.FullName
    //            //    },
    //            //    { "pluginObjTypeBaseType",
    //            //        pluginObj?.GetType()?.BaseType?.ToString()
    //            //    },
    //            //    { "pluginObjTypeBaseTypeBaseType == PluginBase",
    //            //        typeof(PluginBase) == pluginObj?.GetType()?.BaseType?.BaseType
    //            //    },
    //            //    { "PluginBase(AssemblyLoadContext)",
    //            //        AssemblyLoadContext.GetLoadContext(typeof(PluginBase).Assembly)?.Name
    //            //    },
    //            //    { "pluginObj(AssemblyLoadContext)",
    //            //        AssemblyLoadContext.GetLoadContext(pluginObj?.GetType()?.BaseType?.BaseType.Assembly!)?.Name
    //            //    },
    //            //    { "pluginObjTypeBaseTypeBaseType",
    //            //        pluginObj?.GetType()?.BaseType?.BaseType?.ToString()
    //            //    },
    //            //    { "pluginObjTypeBaseTypeBaseTypeBaseType",
    //            //        pluginObj?.GetType()?.BaseType?.BaseType?.BaseType?.ToString()
    //            //    },
    //            //};
    //            //Log.Error("Plugin", string.Join(Environment.NewLine, dict.Select(x => $"{x.Key}={x.Value}")));
    //            if (pluginObj is PluginBase plugin)
    //            {
    //                IPlugin plugin1 = plugin;
    //                return plugin1;
    //            }
    //        }
    //        catch (Exception e)
    //        {
    //            Log.Error(TAG, e, "CompositionHost.GetExports fail.");
    //        }
    //        return null;
    //    }).ToHashSet();
    //    plugins.Remove(null);
    //    return plugins!;
    //}

    internal static SortedSet<PluginResult<IPlugin>>? InitPlugins(
        HashSet<string>? disablePluginNames = null,
        params string[] loadModules)
    {
        var assemblies = LoadAssemblies(disablePluginNames, loadModules);
        if (!assemblies.Any_Nullable()) return null;

        // Keep reflection results local so disabled plugin contexts remain collectible.
        var assemblyTypes = VerifyAssemblies(assemblies).ToArray();
        if (assemblyTypes.Length == 0) return null;

        SortedSet<PluginResult<IPlugin>> pluginResults = new(pluginComparer);
        HashSet<IPlugin> disablePlugins = new();
        HashSet<IPlugin> activePlugins = new();
        GetExports(activePlugins, disablePlugins, assemblyTypes.Where(x => !x.IsDisable).SelectMany(x => x.Types));
        foreach (var plugin in activePlugins)
        {
            pluginResults.Add(new(false, plugin));
        }
        GetExports(disablePlugins, disablePlugins, assemblyTypes.Where(x => x.IsDisable).SelectMany(x => x.Types));
        foreach (var plugin in disablePlugins)
        {
            try
            {
                var plugin_ = new DisablePlugin(plugin);
                pluginResults.Add(new(true, plugin_));
            }
            catch (Exception e)
            {
                Log.Error(TAG, e, "Failed to initialize disabled plugin.");
            }
        }
        disablePluginsAssemblyLoadContext.Unload();
        disablePluginsAssemblyLoadContext = null!;
        return pluginResults;
    }
#endif
}
#endif
