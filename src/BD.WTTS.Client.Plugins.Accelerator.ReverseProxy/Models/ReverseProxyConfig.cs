// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.Configuration/FastGithubConfig.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Models;

sealed class ReverseProxyConfig : IReverseProxyConfig
{
    const int MaxDomainCacheEntries = 4096;
    const int MaxScriptHostCacheEntries = 4096;
    const int MaxScriptConfigCacheEntries = 4096;

    readonly KeyValuePair<DomainPattern, IDomainConfig>[] domainConfigEntries;
    readonly bool hasPathPattern;
    readonly ScriptConfigEntry[] scriptConfigs;
    readonly ScriptHostMatcher[]? scriptHostMatchers;
    readonly ConcurrentDictionary<string, IDomainConfig?> domainConfigCache;
    readonly ConcurrentDictionary<string, bool> scriptHostMatchCache;
    readonly ConcurrentDictionary<string, IScriptConfig[]?> scriptConfigCache;
    readonly YarpReverseProxyServiceImpl reverseProxyService;
    // Populated before the host starts; requests only read this snapshot.
    readonly Dictionary<int, string> scriptsContent;

    // 三个缓存的条目计数，随每次成功的增删维护。
    // 不能用 ConcurrentDictionary.Count：它要锁住全部桶再逐个统计（实测 64 / 512 / 4096 条时
    // 为 2.0 / 8.2 / 16.0 µs），而这三个缓存每次插入前都要做上限判断；
    // 一次 TryGetValue 只要 12.6–25 ns，差三个数量级。
    int domainConfigCacheCount;
    int scriptHostMatchCacheCount;
    int scriptConfigCacheCount;

    readonly record struct ScriptHostMatcher(bool AlwaysMatch, Regex? HostRegex);
    readonly record struct ScriptConfigEntry(DomainPattern MatchPattern, DomainPattern? ExcludePattern, IScriptConfig Config);

    internal bool HasPathPattern => hasPathPattern;
    internal bool HasScripts => reverseProxyService.IsEnableScript && scriptConfigs.Length > 0;

    public ReverseProxyConfig(YarpReverseProxyServiceImpl reverseProxyService)
    {
        this.reverseProxyService = reverseProxyService;
        scriptsContent = new();
        var domainConfigs = new SortedDictionary<DomainPattern, IDomainConfig>();
        AddDomainConfigs(domainConfigs, reverseProxyService.ProxyDomains);
        // 按排序顺序物化成数组，查找时按下标遍历（0 分配）。
        // SortedDictionary 经由接口取枚举器会装箱（实测 184 B），直接遍历具体类型时
        // 它的枚举器每次也会分配内部 Stack（实测 88 B）；而查找是每个新主机 / 新 URL 都要走的热路径。
        // 顺序与原先的 foreach 完全一致（同一个比较器 Comparer<DomainPattern>.Default）；
        // 配置只在构造时写入：唯一写入点是下面的 AddDomainConfigs，ProxyDomains 的 setter 只写
        // reverseProxyService（改动前也一样不会重建 domainConfigs），所以快照不会与原字典不一致。
        domainConfigEntries = domainConfigs.ToArray();
        hasPathPattern = domainConfigs.Keys.Any(static k => DomainPatternHelper.ContainsPathItem(k.ToString()));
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

    /// <summary>
    /// 缓存达到上限时淘汰一批
    /// </summary>
    /// <remarks>
    /// 与原先的 <c>cache.Count &gt;= max</c> 等价：<paramref name="count"/> 随每次成功的增删维护，
    /// 淘汰时机与批量（256 条）都不变。返回本次实际淘汰的条目数，仅供 PERF36 埋点统计，
    /// 调用方不据此改变任何行为。
    /// </remarks>
    static int TrimCache<TKey, TValue>(ConcurrentDictionary<TKey, TValue> cache, ref int count, int max)
    {
        if (Volatile.Read(ref count) < max)
            return 0;

        var removed = 0;
        foreach (var pair in cache)
        {
            if (cache.TryRemove(pair))
            {
                Interlocked.Decrement(ref count);
                if (++removed >= 256)
                    break;
            }
        }
        return removed;
    }

    internal bool IsScriptHostMatch(string host)
    {
        if (!reverseProxyService.IsEnableScript || scriptHostMatchers == null)
            return false;

        Perf36Counters.RecordScriptHostLookup();
        if (scriptHostMatchCache.TryGetValue(host, out var cached))
        {
            Perf36Counters.RecordScriptHostHit();
            return cached;
        }

        var matched = false;
        foreach (var matcher in scriptHostMatchers)
        {
            if (matcher.AlwaysMatch || matcher.HostRegex!.IsMatch(host))
            {
                matched = true;
                break;
            }
        }

        Perf36Counters.RecordScriptHostTrim(TrimCache(scriptHostMatchCache, ref scriptHostMatchCacheCount, MaxScriptHostCacheEntries));
        if (scriptHostMatchCache.TryAdd(host, matched))
        {
            Interlocked.Increment(ref scriptHostMatchCacheCount);
            Perf36Counters.RecordScriptHostInsert();
        }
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

    /// <summary>
    /// 缓存键是否为完整 URL 形态（含路径 / 查询 / 片段），否则是纯主机形态
    /// </summary>
    /// <remarks>
    /// 仅用于 PERF36 埋点区分键形态，不参与任何匹配或缓存判定。
    /// </remarks>
    static bool IsUrlShapedKey(string key) => key.AsSpan().IndexOfAny('/', '?', '#') >= 0;

    internal bool TryGetDomainConfigByHost(string host, [MaybeNullWhen(false)] out IDomainConfig value)
    {
        Perf36Counters.RecordDomainLookup(urlKey: false);
        if (domainConfigCache.TryGetValue(host, out value))
        {
            Perf36Counters.RecordDomainHit();
            return value != null;
        }

        value = LookupDomainConfig(host);
        CacheDomainConfig(host, value);
        return value != null;
    }

    public bool TryGetDomainConfig(string url, [MaybeNullWhen(false)] out IDomainConfig value)
    {
        var cacheKey = hasPathPattern ? url : ExtractHostFast(url);

        Perf36Counters.RecordDomainLookup(urlKey: hasPathPattern);
        if (domainConfigCache.TryGetValue(cacheKey, out value))
        {
            Perf36Counters.RecordDomainHit();
            return value != null;
        }

        value = LookupDomainConfig(url);
        CacheDomainConfig(cacheKey, value);
        return value != null;
    }

    IDomainConfig? LookupDomainConfig(string target)
    {
        // 命中即会被本应用根证书解密，匹配必须落在域名边界上（见 DomainPatternHelper）
        return DomainPatternHelper.TryGetMatch(domainConfigEntries, target, out var value) ? value : null;
    }

    void CacheDomainConfig(string cacheKey, IDomainConfig? value)
    {
        Perf36Counters.RecordDomainTrim(TrimCache(domainConfigCache, ref domainConfigCacheCount, MaxDomainCacheEntries));
        if (domainConfigCache.TryAdd(cacheKey, value))
        {
            Interlocked.Increment(ref domainConfigCacheCount);
            Perf36Counters.RecordDomainInsert();
        }
    }

    public bool TryGetScriptConfig(string domain, [MaybeNullWhen(false)] out IEnumerable<IScriptConfig> value)
    {
        if (!reverseProxyService.IsEnableScript || scriptConfigs.Length == 0)
        {
            value = null;
            return false;
        }

        Perf36Counters.RecordScriptLookup(IsUrlShapedKey(domain));
        if (scriptConfigCache.TryGetValue(domain, out var cached))
        {
            Perf36Counters.RecordScriptHit();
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

        Perf36Counters.RecordScriptLookup(IsUrlShapedKey(url));
        if (scriptConfigCache.TryGetValue(url, out var cached))
        {
            Perf36Counters.RecordScriptHit();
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
        Perf36Counters.RecordScriptTrim(TrimCache(scriptConfigCache, ref scriptConfigCacheCount, MaxScriptConfigCacheEntries));
        if (scriptConfigCache.TryAdd(url, value))
        {
            Interlocked.Increment(ref scriptConfigCacheCount);
            Perf36Counters.RecordScriptInsert();
        }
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

    public DomainPattern[] GetDomainPatterns() => Array.ConvertAll(domainConfigEntries, static x => x.Key);
}