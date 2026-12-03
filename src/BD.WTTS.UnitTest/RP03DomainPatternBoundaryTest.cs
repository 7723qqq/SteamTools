using BD.WTTS.Models;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 域名表达式边界匹配回归测试
/// </summary>
/// <remarks>
/// <see cref="DomainPattern"/> 对非正则项只编译 <c>^{转义后的前缀}</c>，于是表达式
/// <c>store.steampowered.com</c> 会命中 <c>store.steampowered.com.evil.com</c>。
/// 这些表达式决定哪些域名被 DNS 拦截并由本应用根证书解密，命中范围过宽就是安全问题，
/// 所以 <see cref="DomainPatternHelper"/> 要求非正则项匹配到域名/路径边界。
/// </remarks>
public sealed class RP03DomainPatternBoundaryTest
{
    [TestCase("store.steampowered.com", "store.steampowered.com.evil.com", false)] // 后缀域名不命中
    [TestCase("store.steampowered.com", "store.steampowered.com", true)] // 精确域名命中
    [TestCase("store.steampowered.com", "store.steampowered.com/market", true)] // 带路径命中
    [TestCase("store.steampowered.com", "store.steampowered.com:443/app", true)] // 带端口命中
    [TestCase("store.steampowered.com", "store.steampowered.com?x=1", true)]
    [TestCase("store.steampowered.com", "store.steampowered.com#a", true)]
    [TestCase("store.steampowered.com", "evil.com/store.steampowered.com", false)] // 只锚定开头
    [TestCase("store.steampowered.com", "mystore.steampowered.com", false)]
    [TestCase("steamcommunity.com/market", "steamcommunity.com/market", true)]
    [TestCase("steamcommunity.com/market", "steamcommunity.com/market/listings", true)]
    [TestCase("steamcommunity.com/market", "steamcommunity.com/marketfoo", false)] // 路径也要落在边界上
    [TestCase("steamcommunity.com/market", "steamcommunity.com", false)]
    [TestCase("store.steampowered.com;steamcommunity.com", "store.steampowered.com.evil.com", false)]
    [TestCase("store.steampowered.com;steamcommunity.com", "steamcommunity.com/app", true)]
    public void NonRegexItemMustMatchDomainBoundary(string pattern, string target, bool expected)
        => Assert.That(DomainPatternHelper.IsMatch(pattern, target), Is.EqualTo(expected));

    /// <summary>
    /// 表达式本身以边界字符结尾时保持前缀语义，否则会漏掉更深的路径
    /// </summary>
    [TestCase("steamcommunity.com/market/", "steamcommunity.com/market/listings", true)]
    [TestCase("steamcommunity.com/market/", "steamcommunity.com/market", false)]
    [TestCase("steamcommunity.com/market/", "steamcommunity.com/marketfoo", false)]
    public void ItemsEndingWithBoundaryCharKeepPrefixSemantics(string pattern, string target, bool expected)
        => Assert.That(DomainPatternHelper.IsMatch(pattern, target), Is.EqualTo(expected));

    /// <summary>
    /// 通配符行为不变：表达式能匹配到的目标与 <see cref="DomainPattern"/> 一致
    /// </summary>
    [TestCase("*.steampowered.com", "store.steampowered.com")]
    [TestCase("*.steampowered.com", "steampowered.com")]
    [TestCase("*.steampowered.com", "a.b.steampowered.com")]
    [TestCase("*.steampowered.com", "store.steampowered.com/market")]
    [TestCase("steam*.steampowered.com", "steampowered.steampowered.com")]
    [TestCase("store.steampowered.*", "store.steampowered.com")]
    [TestCase("store.steampowered.*", "store.steampowered.com.evil.com")] // 以 * 结尾：开放式匹配，保持原行为
    [TestCase("steamcommunity.com/*", "steamcommunity.com/market/listings")]
    [TestCase("*", "localhost")]
    [TestCase("*", "localhost:8080")]
    public void WildcardItemsKeepDomainPatternBehaviour(string pattern, string target)
        => Assert.That(DomainPatternHelper.IsMatch(pattern, target), Is.EqualTo(new DomainPattern(pattern).IsMatch(target)));

    /// <summary>
    /// 正则项保持原语义
    /// </summary>
    [TestCase("/^api\\.example\\.com$", "api.example.com", true)]
    [TestCase("/^api\\.example\\.com$", "api.example.com/market", false)]
    [TestCase("/^api\\.example\\.com/", "api.example.com", false)]
    [TestCase("/^api\\.example\\.com/", "api.example.com/market", true)]
    [TestCase("/^steamcommunity\\.com\\/market/", "steamcommunity.com/market/listings", true)]
    [TestCase("store.steampowered.com;/^api\\.example\\.com$", "api.example.com", true)]
    [TestCase("store.steampowered.com;/^api\\.example\\.com$", "api.example.com.evil.com", false)]
    public void RegexItemsKeepOriginalSemantics(string pattern, string target, bool expected)
    {
        Assert.Multiple(() =>
        {
            Assert.That(DomainPatternHelper.IsMatch(pattern, target), Is.EqualTo(expected));
            Assert.That(new DomainPattern(pattern).IsMatch(target), Is.EqualTo(expected), "正则项不能改变语义");
        });
    }

    /// <summary>
    /// 拦截判定入口：后缀域名拿不到配置，精确域名与带路径仍然命中
    /// </summary>
    /// <remarks>
    /// <see cref="DomainPatternHelper.TryGetMatch{T}(KeyValuePair{DomainPattern, T}[], string, out T)"/>
    /// 只接受按排序顺序物化好的数组（生产用的就是它，经由 <see cref="IEnumerable{T}"/> 取枚举器会装箱），
    /// 这里与生产保持同一条路径。
    /// </remarks>
    [Test]
    public void LookupDoesNotInterceptSuffixDomain()
    {
        var configs = new SortedDictionary<DomainPattern, string>
        {
            [new DomainPattern("store.steampowered.com")] = "store",
            [new DomainPattern("*.steamcommunity.com")] = "community",
        }.ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(DomainPatternHelper.TryGetMatch(configs, "store.steampowered.com", out var exact), Is.True);
            Assert.That(exact, Is.EqualTo("store"));

            Assert.That(DomainPatternHelper.TryGetMatch(configs, "store.steampowered.com/market", out var path), Is.True);
            Assert.That(path, Is.EqualTo("store"));

            Assert.That(DomainPatternHelper.TryGetMatch(configs, "store.steampowered.com.evil.com", out var suffix), Is.False);
            Assert.That(suffix, Is.Null);

            Assert.That(DomainPatternHelper.TryGetMatch(configs, "bbs.steamcommunity.com", out var wildcard), Is.True);
            Assert.That(wildcard, Is.EqualTo("community"));
        });
    }

    /// <summary>
    /// <see cref="DomainPattern"/> 重载与字符串重载结果一致
    /// </summary>
    [Test]
    public void PatternOverloadUsesSameBoundaryCheck()
    {
        var pattern = new DomainPattern("store.steampowered.com");

        Assert.Multiple(() =>
        {
            Assert.That(DomainPatternHelper.IsMatch(pattern, "store.steampowered.com"), Is.True);
            Assert.That(DomainPatternHelper.IsMatch(pattern, "store.steampowered.com/app/123"), Is.True);
            Assert.That(DomainPatternHelper.IsMatch(pattern, "store.steampowered.com.evil.com"), Is.False);
        });
    }
}
