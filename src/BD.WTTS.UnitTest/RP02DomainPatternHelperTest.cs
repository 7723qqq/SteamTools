using BD.WTTS.Models;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 域名表达式是否需要完整 URL 匹配的判定回归测试
/// </summary>
/// <remarks>
/// <see cref="DomainPattern"/> 逐项(分号分隔)解析：以 '/' 开头的项是正则项，编译体是 <c>s[1..]</c>
/// —— 只有开头的 '/' 是分隔符，结尾的 '/' 属于正则正文；其余项按 <c>^{转义前缀}</c> 匹配。
/// <c>ReverseProxyConfig.hasPathPattern</c> 决定请求走 host 快速路径还是完整 URL 匹配，
/// 判定依据必须是「编译体里是否含 '/'」，下面每个用例都用 <see cref="DomainPattern.IsMatch"/>
/// 的真实匹配结果作为依据。
/// </remarks>
public sealed class RP02DomainPatternHelperTest
{
    [TestCase("store.steampowered.com", false)]
    [TestCase("*.steampowered.com;steamcommunity.com", false)]
    [TestCase("/^api\\.example\\.com$", false)] // 正则项，编译体不含 '/'，锚定主机
    [TestCase("store.steampowered.com;/^api\\.example\\.com$", false)] // 正则项不在第一项
    [TestCase("/^api\\.example\\.com/", true)] // 编译体以 '/' 结尾，要求路径
    [TestCase("store.steampowered.com;/^api\\.example\\.com/", true)] // 正则项不在第一项
    [TestCase("/^steamcommunity\\.com\\/market/", true)]
    [TestCase("steamcommunity.com/market", true)] // 带路径的普通项
    public void ContainsPathItemDetectsEveryItemThatNeedsUrlMatch(string domainPattern, bool expected)
        => Assert.That(DomainPatternHelper.ContainsPathItem(domainPattern), Is.EqualTo(expected));

    /// <summary>
    /// 编译体以 '/' 结尾的正则项：只按 host 匹配不到，必须走完整 URL
    /// </summary>
    [Test]
    public void RegexItemRequiringPathMustUseFullUrl()
    {
        var pattern = new DomainPattern("/^api\\.example\\.com/");

        Assert.Multiple(() =>
        {
            Assert.That(pattern.IsMatch("api.example.com"), Is.False, "host 快速路径匹配不到");
            Assert.That(pattern.IsMatch("api.example.com/market"), Is.True, "完整 URL 才能匹配");
            Assert.That(DomainPatternHelper.ContainsPathItem("/^api\\.example\\.com/"), Is.True);
        });
    }

    /// <summary>
    /// 编译体不含 '/' 的正则项：锚定主机，走完整 URL 反而匹配不到，必须留在 host 快速路径
    /// </summary>
    [Test]
    public void RegexItemAnchoredToHostMustKeepHostFastPath()
    {
        var pattern = new DomainPattern("/^api\\.example\\.com$");

        Assert.Multiple(() =>
        {
            Assert.That(pattern.IsMatch("api.example.com"), Is.True);
            Assert.That(pattern.IsMatch("api.example.com/market"), Is.False, "完整 URL 会把它弄丢");
            Assert.That(DomainPatternHelper.ContainsPathItem("/^api\\.example\\.com$"), Is.False);
        });
    }

    [Test]
    public void PathItemsCannotBeMatchedByHostOnly()
    {
        var regexItem = new DomainPattern("/^steamcommunity\\.com\\/market/");
        var pathItem = new DomainPattern("steamcommunity.com/market");

        Assert.Multiple(() =>
        {
            // 只按 host 匹配时这两类表达式都匹配不到，必须改用完整 URL
            Assert.That(regexItem.IsMatch("steamcommunity.com"), Is.False);
            Assert.That(pathItem.IsMatch("steamcommunity.com"), Is.False);
            Assert.That(regexItem.IsMatch("steamcommunity.com/market/listings"), Is.True);
            Assert.That(pathItem.IsMatch("steamcommunity.com/market/listings"), Is.True);
        });
    }

    [Test]
    public void HostOnlyItemsKeepMatchingHostAndUrl()
    {
        var hostItem = new DomainPattern("store.steampowered.com");

        Assert.Multiple(() =>
        {
            Assert.That(DomainPatternHelper.ContainsPathItem(hostItem.ToString()), Is.False);
            Assert.That(hostItem.IsMatch("store.steampowered.com"), Is.True);
            Assert.That(hostItem.IsMatch("store.steampowered.com/app/123"), Is.True);
        });
    }
}
