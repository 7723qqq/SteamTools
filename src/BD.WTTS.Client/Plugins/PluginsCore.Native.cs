#if WTTS_NATIVE_AOT && (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
namespace BD.WTTS.Plugins;

partial class PluginsCore
{
    static (string UniqueEnglishName, Func<PluginBase> Create)[]? builtInPlugins;

    /// <summary>
    /// Registers the statically linked official plugins before startup loads any modules.
    /// Factories defer construction until after module selection, including in subprocesses.
    /// </summary>
    public static void RegisterBuiltInPlugins(params (string UniqueEnglishName, Func<PluginBase> Create)[] plugins)
    {
        builtInPlugins = plugins;
    }

    internal static SortedSet<PluginResult<IPlugin>>? InitPlugins(
        HashSet<string>? disablePluginNames = null,
        params string[] loadModules)
    {
        var registrations = builtInPlugins ?? throw new InvalidOperationException("Built-in plugins must be registered before startup.");
        SortedSet<PluginResult<IPlugin>>? results = null;
        foreach (var registration in registrations)
        {
            if (loadModules is { Length: > 0 } &&
                !loadModules.Contains(registration.UniqueEnglishName, StringComparer.OrdinalIgnoreCase))
                continue;

            try
            {
                IPlugin plugin = registration.Create();
                if (string.IsNullOrWhiteSpace(plugin.UniqueEnglishName) ||
                    string.Equals(plugin.UniqueEnglishName, IPlatformService.IPCRoot.moduleName, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool hasValue;
                string? error;
                try
                {
                    hasValue = plugin.HasValue(out error);
                }
                catch (Exception ex)
                {
                    hasValue = false;
                    error = ex.ToString();
                }

                if (!hasValue)
                    Log.Error(TAG, "Built-in plugin validation failed, name: {name}, error: {error}.", plugin.UniqueEnglishName, error);

                var disabled = !hasValue || disablePluginNames?.Contains(registration.UniqueEnglishName) == true;
                if (disabled)
                    plugin = new DisablePlugin(plugin, hasValue, error);

                // 与 JIT 路径共用同一份排序比较器，两条路径的插件顺序不会漂移
                results ??= new(pluginComparer);
                results.Add(new(disabled, plugin));
            }
            catch (Exception ex)
            {
                Log.Error(TAG, ex, "Failed to initialize built-in plugin {name}.", registration.UniqueEnglishName);
            }
        }
        return results;
    }
}
#endif
