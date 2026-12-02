// ReSharper disable once CheckNamespace
namespace BD.WTTS.Models;

/// <summary>
/// <see cref="DomainPattern"/> 表达式辅助
/// </summary>
static class DomainPatternHelper
{
    /// <summary>
    /// 域名/路径边界字符，匹配必须结束在这些字符之前（或字符串结尾）
    /// </summary>
    const string BoundaryChars = "/:?#";

    /// <summary>
    /// 编译后的匹配器缓存，键为表达式原文
    /// </summary>
    static readonly ConcurrentDictionary<string, Regex[]> matchers = new(StringComparer.Ordinal);

    /// <summary>
    /// 表达式中是否存在必须用完整 URL 才能匹配的项目
    /// </summary>
    /// <remarks>
    /// <see cref="DomainPattern"/> 逐项(分号分隔)解析：以 '/' 开头的项是正则项，编译体是 <c>s[1..]</c>
    /// （只有开头的 '/' 是分隔符，结尾的 '/' 属于正则正文，会参与匹配）；
    /// 其余项按 <c>^{转义后的前缀}</c> 匹配。
    /// 因此判定依据是「编译体里是否含 '/'」：含 '/' 的项可能要求路径，只按 host 匹配会漏掉；
    /// 不含 '/' 的项（例如 <c>/^api\.example\.com$</c>）锚定主机，走完整 URL 反而匹配不到。
    /// </remarks>
    public static bool ContainsPathItem(string domainPattern)
    {
        foreach (var item in domainPattern.Split(DomainPattern.GeneralSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            // 正则项的编译体是 s[1..]，开头的 '/' 只是分隔符，不能算进正文
            var body = item.StartsWith('/') ? item[1..] : item;
            if (body.Contains('/'))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 在域名配置中查找第一个与 <paramref name="target"/> 匹配的项
    /// </summary>
    /// <remarks>
    /// 拦截判定（<c>ReverseProxyConfig.TryGetDomainConfig</c> / <c>IsMatch</c>）与 DNS 拦截都走这里，
    /// 命中即会被本应用根证书解密，所以匹配必须落在域名边界上。
    /// <para>
    /// 参数是调用方按排序顺序物化好的数组：这里每个新主机 / 新 URL 都要走一遍，
    /// 而 <see cref="SortedDictionary{TKey, TValue}"/> 经由 <see cref="IEnumerable{T}"/> 取枚举器会装箱
    /// （实测 184 B），即使直接遍历具体类型，它的枚举器每次也会分配内部 <c>Stack</c>（实测 88 B）；
    /// 按下标遍历数组才是 0 分配。
    /// </para>
    /// </remarks>
    public static bool TryGetMatch<T>(KeyValuePair<DomainPattern, T>[] configs, string target, [MaybeNullWhen(false)] out T value)
    {
        for (var i = 0; i < configs.Length; i++)
        {
            if (IsMatch(configs[i].Key, target))
            {
                value = configs[i].Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>
    /// 与 <see cref="DomainPattern.IsMatch(string)"/> 同样逐项匹配，但非正则项必须匹配到域名/路径边界
    /// </summary>
    /// <remarks>
    /// <see cref="DomainPattern"/> 对非正则项只编译 <c>^{转义后的前缀}</c>，
    /// 于是表达式 <c>store.steampowered.com</c> 会命中 <c>store.steampowered.com.evil.com</c>，
    /// 拦截范围过宽；这里补上边界校验，正则项保持原语义。
    /// </remarks>
    public static bool IsMatch(DomainPattern pattern, string target) => IsMatch(pattern.ToString(), target);

    /// <inheritdoc cref="IsMatch(DomainPattern, string)"/>
    public static bool IsMatch(string domainPattern, string target)
    {
        var regexs = matchers.GetOrAdd(domainPattern, static s => BuildRegexs(s));
        for (var i = 0; i < regexs.Length; i++)
        {
            if (regexs[i].IsMatch(target))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 编译表达式
    /// </summary>
    /// <remarks>
    /// 只加 <see cref="RegexOptions.Compiled"/>（<c>ReverseProxyConfig</c> 的脚本主机匹配器本来就是这样），
    /// 实测单模式命中 122–124 ns → 约 39 ns、41 模式全扫描未命中 6.8–9.6 µs → 3.3–3.8 µs。
    /// <para>
    /// 不要加 <see cref="RegexOptions.CultureInvariant"/>：实测没有额外收益（39.0 vs 38.9 ns），
    /// 而它会改变非 ASCII 大小写折叠语义，属于行为变更。
    /// </para>
    /// </remarks>
    static Regex[] BuildRegexs(string domainPattern)
    {
        var items = domainPattern.Split(DomainPattern.GeneralSeparator, StringSplitOptions.RemoveEmptyEntries);
        var regexs = new Regex[items.Length];
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (item.IndexOf('/') == 0)
            {
                // 正则项与 DomainPattern 一致：编译体是 s[1..]，只有开头的 '/' 是分隔符
                regexs[i] = new Regex(item[1..], RegexOptions.IgnoreCase | RegexOptions.Compiled);
                continue;
            }

            var body = Regex.Escape(item).Replace(@"\*", @"[^\.]*");
            // 以边界字符或通配符结尾的表达式保持原来的前缀语义：
            // 以 / : ? # 结尾时已经落在边界上，再要求一个边界字符会漏掉更深的路径；
            // 以 * 结尾时通配符本身就是开放式匹配。
            var lastChar = item[^1];
            var needBoundary = lastChar != '*' && BoundaryChars.IndexOf(lastChar) < 0;
            regexs[i] = new Regex(needBoundary ? $"^{body}($|[{BoundaryChars}])" : $"^{body}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        }
        return regexs;
    }
}
