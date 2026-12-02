// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.Configuration/FastGithubConfig.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Models;

sealed class ReverseProxyConfig : IReverseProxyConfig
{
    const int MaxDomainCacheEntries = 4096;
    const int MaxScriptHostCacheEntries = 4096;
    const int MaxScriptConfigCacheEntries = 4096;

    readonly SortedDictionary<DomainPattern, IDomainConfig> domainConfigs;
    readonly bool hasPathPattern;
    readonly ScriptConfigEntry[] scriptConfigs;
    readonly ScriptHostMatcher[]? scriptHostMatchers;
    readonly ConcurrentDictionary<string, IDomainConfig?> domainConfigCache;
    readonly ConcurrentDictionary<string, bool> scriptHostMatchCache;
    readonly ConcurrentDictionary<string, IScriptConfig[]?> scriptConfigCache;
    readonly YarpReverseProxyServiceImpl reverseProxyService;
    // Populated before the host starts; requests only read this snapshot.
    readonly Dictionary<int, string> scriptsContent;

    readonly record struct ScriptHostMatcher(bool AlwaysMatch, Regex? HostRegex);
    readonly record struct ScriptConfigEntry(DomainPattern MatchPattern, DomainPattern? ExcludePattern, IScriptConfig Config);

    internal bool HasPathPattern => hasPathPattern;
    internal bool HasScripts => reverseProxyService.IsEnableScript && scriptConfigs.Length > 0;

    public ReverseProxyConfig(YarpReverseProxyServiceImpl reverseProxyService)
    {
        this.reverseProxyService = reverseProxyService;
        domainConfigs = new();
        scriptsContent = new();
        AddDomainConfigs(domainConfigs, reverseProxyService.ProxyDomains);
        hasPathPattern = domainConfigs.Keys.Any(static k => ContainsPathItem(k.ToString()));
        scriptConfigs = BuildScriptConfigs(reverseProxyService.IsEnableScript, reverseProxyService.Scripts);
        scriptHostMatchers = BuildScriptHostMatchers(reverseProxyService.IsEnableScript, reverseProxyService.Scripts);
        LoadScriptContent(scriptsContent, reverseProxyService.IsEnableScript, reverseProxyService.Scripts);
        domainConfigCache = new(StringComparer.OrdinalIgnoreCase);
        scriptHostMatchCache = new(StringComparer.OrdinalIgnoreCase);
        scriptConfigCache = new(StringComparer.OrdinalIgnoreCase);
    }

    YarpReverseProxyServiceImpl IReverseProxyConfig.Service => reverseProxyService;

    public ushort HttpProxyPort
    {
        get => reverseProxyService.ProxyPort;
        set => reverseProxyService.ProxyPort = value;
    }

    public IReadOnlyCollection<AccelerateProjectDTO>? ProxyDomains
    {
        get => reverseProxyService.ProxyDomains;
        set => reverseProxyService.ProxyDomains = value;
    }

    public IReadOnlyCollection<ScriptIPCDTO>? ProxyScripts
    {
        get => reverseProxyService.Scripts;
        set => reverseProxyService.Scripts = value;
    }

    /// <summary>
    /// 表达式中是否存在必须用完整 URL 才能匹配的项目
    /// </summary>
    /// <remarks>
    /// <see cref="DomainPattern"/> 逐项(分号分隔)解析：以 '/' 开头的是正则项，其余项按前缀匹配。
    /// 只要某一项含 '/'（正则项，或带路径的域名），只按 host 匹配就永远匹配不到，
    /// 必须用完整 URL 匹配；仅当所有项都是纯域名时才能走 host 快速路径。
    /// </remarks>
    static bool ContainsPathItem(string domainPattern)
    {
        foreach (var item in domainPattern.Split(DomainPattern.GeneralSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (item.Contains('/'))
                return true;
        }
        return false;
    }

    static void AddDomainConfigs(IDictionary<DomainPattern, IDomainConfig> dict,
        IEnumerable<AccelerateProjectDTO>? accelerates)
    {
        if (accelerates != null)
        {
            foreach (var item in accelerates)
            {
                var matchDomainNames = item.MatchDomainNames;
                if (string.IsNullOrWhiteSpace(matchDomainNames))
                    throw new ArgumentNullException(nameof(matchDomainNames));
                dict.Add(new DomainPattern(matchDomainNames) { Order = item.Order }, item);
            }
        }
    }

    static void LoadScriptContent(Dictionary<int, string> dict, bool isEnableScript, IEnumerable<ScriptIPCDTO>? scripts)
    {
        if (isEnableScript && scripts != null)
        {
            foreach (var item in scripts)
            {
                if (!dict.ContainsKey(item.LocalId))
                {
                    if (LoadScriptFille(item.CachePath, out string? content))
                    {
                        if (!string.IsNullOrEmpty(content))
                            dict.Add(item.LocalId, content);
                    }
                }
            }
        }
    }

    static bool LoadScriptFille(string cachePath, out string? content)
    {
        if (string.IsNullOrEmpty(cachePath))
        {
            content = null;
            return false;
        }
        var cacheFilePath = Path.Combine(IOPath.CacheDirectory, cachePath);
        if (File.Exists(cacheFilePath))
        {
            content = File.ReadAllText(cacheFilePath);
            return true;
        }
        content = null;
        return false;
    }

    static ScriptConfigEntry[] BuildScriptConfigs(bool isEnableScript, IEnumerable<ScriptIPCDTO>? scripts)
    {
        if (!isEnableScript || scripts == null)
            return Array.Empty<ScriptConfigEntry>();

        var list = new List<ScriptConfigEntry>();
        foreach (var item in scripts)
        {
            var domainNames = string.Join(DomainPattern.GeneralSeparator, item.MatchDomainNamesArray.Select(GetDomainPatternString));
            var matchPattern = new DomainPattern(domainNames) { Order = item.Order };
            var excludePattern = ((IScriptConfig)item).ExcludeDomainPattern;
            list.Add(new ScriptConfigEntry(matchPattern, excludePattern, item));
        }
        return list.ToArray();

        static string GetDomainPatternString(string s)
        {
            if (s.IndexOf("/") != 0)
            {
                return "/^" + Regex.Escape(s).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            }
            return s;
        }
    }

    //static void AddDomainConfigs(IDictionary<DomainPattern, IDomainConfig> dict, IReadOnlyDictionary<string, DomainConfig>? domainConfigs)
    //{
    //    if (domainConfigs != null)
    //    {
    //        foreach (var kv in domainConfigs)
    //        {
    //            dict.Add(new DomainPattern(kv.Key), kv.Value);
    //        }
    //    }
    //}

    ///// <summary>
    ///// 配置转换
    ///// </summary>
    ///// <param name="domainConfigs"></param>
    ///// <returns></returns>
    //[Obsolete("use AddDomainConfigs")]
    //static SortedDictionary<DomainPattern, IDomainConfig> ConvertDomainConfigs(IEnumerable<AccelerateProjectDTO>? domainConfigs)
    //{
    //    var result = new SortedDictionary<DomainPattern, IDomainConfig>();
    //    if (domainConfigs != null)
    //    {
    //        foreach (var item in domainConfigs)
    //        {
    //            foreach (var domainName in item.DomainNamesArray)
    //            {
    //                result.Add(new DomainPattern(domainName), item);
    //            }
    //        }
    //    }
    //    return result;
    //}

    static ScriptHostMatcher[]? BuildScriptHostMatchers(bool isEnableScript, IEnumerable<ScriptIPCDTO>? scripts)
    {
        if (!isEnableScript || scripts == null)
            return null;

        var list = new List<ScriptHostMatcher>();
        foreach (var script in scripts)
        {
            foreach (var pattern in script.MatchDomainNamesArray)
            {
                var schemeEnd = pattern.IndexOf("://", StringComparison.Ordinal);
                if (pattern.StartsWith('/') || schemeEnd < 0)
                {
                    list.Add(new ScriptHostMatcher(true, null));
                    return list.ToArray();
                }

                var afterScheme = pattern.AsSpan(schemeEnd + 3);
                var slashIndex = afterScheme.IndexOf('/');
                var authority = slashIndex >= 0 ? afterScheme[..slashIndex] : afterScheme;
                if (authority.Contains(':') || authority.Contains('?') || authority.Contains('#'))
                {
                    list.Add(new ScriptHostMatcher(true, null));
                    return list.ToArray();
                }

                var hostPattern = "^" + Regex.Escape(authority.ToString()).Replace("\\*", ".*") + "$";
                list.Add(new ScriptHostMatcher(false, new Regex(hostPattern, RegexOptions.IgnoreCase | RegexOptions.Compiled)));
            }
        }
        return list.Count > 0 ? list.ToArray() : null;
    }

    internal bool IsScriptHostMatch(string host)
    {
        if (!reverseProxyService.IsEnableScript || scriptHostMatchers == null)
            return false;

        if (scriptHostMatchCache.TryGetValue(host, out var cached))
            return cached;

        var matched = false;
        foreach (var matcher in scriptHostMatchers)
        {
            if (matcher.AlwaysMatch || matcher.HostRegex!.IsMatch(host))
            {
                matched = true;
                break;
            }
        }

        if (scriptHostMatchCache.Count >= MaxScriptHostCacheEntries)
        {
            var removed = 0;
            foreach (var pair in scriptHostMatchCache)
            {
                if (scriptHostMatchCache.TryRemove(pair) && ++removed >= 256)
                    break;
            }
        }
        scriptHostMatchCache.TryAdd(host, matched);
        return matched;
    }

    static string ExtractHostFast(string url)
    {
        var span = url.AsSpan();
        var schemeIndex = span.IndexOf("://", StringComparison.Ordinal);
        if (schemeIndex >= 0)
            span = span[(schemeIndex + 3)..];

        var pathEnd = span.IndexOfAny('/', '?', '#');
        if (pathEnd >= 0)
            span = span[..pathEnd];

        if (span.Length > 0 && span[0] == '[')
        {
            var closeBracket = span.IndexOf(']');
            if (closeBracket > 0)
                return span.Length == url.Length ? url : span[..(closeBracket + 1)].ToString();
        }
        else
        {
            var colonIndex = span.IndexOf(':');
            if (colonIndex >= 0)
                span = span[..colonIndex];
        }

        return span.Length == url.Length ? url : span.ToString();
    }

    internal bool TryGetDomainConfigByHost(string host, [MaybeNullWhen(false)] out IDomainConfig value)
    {
        if (domainConfigCache.TryGetValue(host, out value))
            return value != null;

        value = LookupDomainConfig(host);
        CacheDomainConfig(host, value);
        return value != null;
    }

    public bool TryGetDomainConfig(string url, [MaybeNullWhen(false)] out IDomainConfig value)
    {
        var cacheKey = hasPathPattern ? url : ExtractHostFast(url);

        if (domainConfigCache.TryGetValue(cacheKey, out value))
            return value != null;

        value = LookupDomainConfig(url);
        CacheDomainConfig(cacheKey, value);
        return value != null;
    }

    IDomainConfig? LookupDomainConfig(string target)
    {
        foreach (var item in domainConfigs)
            if (item.Key.IsMatch(target))
                return item.Value;
        return null;
    }

    void CacheDomainConfig(string cacheKey, IDomainConfig? value)
    {
        if (domainConfigCache.Count >= MaxDomainCacheEntries)
        {
            var removed = 0;
            foreach (var pair in domainConfigCache)
            {
                if (domainConfigCache.TryRemove(pair) && ++removed >= 256)
                    break;
            }
        }
        domainConfigCache.TryAdd(cacheKey, value);
    }

    public bool TryGetScriptConfig(string domain, [MaybeNullWhen(false)] out IEnumerable<IScriptConfig> value)
    {
        if (!reverseProxyService.IsEnableScript || scriptConfigs.Length == 0)
        {
            value = null;
            return false;
        }

        if (scriptConfigCache.TryGetValue(domain, out var cached))
        {
            value = cached;
            return cached != null;
        }

        var host = ExtractHostFast(domain);
        return TryGetScriptConfigCore(host, domain, out value);
    }

    internal bool TryGetScriptConfig(string host, string url, [MaybeNullWhen(false)] out IEnumerable<IScriptConfig> value)
    {
        if (!reverseProxyService.IsEnableScript || scriptConfigs.Length == 0)
        {
            value = null;
            return false;
        }

        if (scriptConfigCache.TryGetValue(url, out var cached))
        {
            value = cached;
            return cached != null;
        }

        return TryGetScriptConfigCore(host, url, out value);
    }

    bool TryGetScriptConfigCore(string host, string url, [MaybeNullWhen(false)] out IEnumerable<IScriptConfig> value)
    {
        if (!IsScriptHostMatch(host))
        {
            CacheScriptConfig(url, null);
            value = null;
            return false;
        }

        List<IScriptConfig>? matched = null;
        foreach (var item in scriptConfigs)
        {
            if (item.MatchPattern.IsMatch(url) && item.ExcludePattern?.IsMatch(url) != true)
            {
                matched ??= new List<IScriptConfig>(4);
                matched.Add(item.Config);
            }
        }

        var array = matched?.ToArray();
        CacheScriptConfig(url, array);
        value = array;
        return array != null;
    }

    void CacheScriptConfig(string url, IScriptConfig[]? value)
    {
        if (scriptConfigCache.Count >= MaxScriptConfigCacheEntries)
        {
            var removed = 0;
            foreach (var pair in scriptConfigCache)
            {
                if (scriptConfigCache.TryRemove(pair) && ++removed >= 256)
                    break;
            }
        }
        scriptConfigCache.TryAdd(url, value);
    }

    public bool TryGetScriptContent(int lid, out string? content)
    {
        if (!reverseProxyService.IsEnableScript)
        {
            content = null;
            return false;
        }
        if (scriptsContent.TryGetValue(lid, out string? content_))
        {
            if (string.IsNullOrEmpty(content_))
            {
                content = null;
                return false;
            }
            content = content_;
            return true;
        }
        content = null;
        return false;
    }

    public DomainPattern[] GetDomainPatterns() => domainConfigs.Keys.ToArray();
}