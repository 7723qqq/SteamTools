using BD.WTTS.Models;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 域名表达式是否需要完整 URL 匹配的判定回归测试
/// </summary>
/// <remarks>
/// <see cref="DomainPattern"/> 逐项(分号分隔)解析：以 '/' 开头的是正则项，其余项按前缀匹配。
/// <c>ReverseProxyConfig.hasPathPattern</c> 决定请求走 host 快速路径还是完整 URL 匹配，
/// 原实现只检查「整个字符串以 '/' 开头且还含第二个 '/'」，漏掉了下面几类表达式，
/// 导致它们在 host 快速路径下永远匹配不到。
/// </remarks>
public sealed class RP02DomainPatternHelperTest
{
    [TestCase("store.steampowered.com", false)]
    [TestCase("*.steampowered.com;steamcommunity.com", false)]
    [TestCase("/^steamcommunity\\.com\\/market/", true)]
    [TestCase("/^steamcommunity\\.com$", true)] // 没有结尾 '/' 的正则项
    [TestCase("store.steampowered.com;/^api\\.example\\.com/", true)] // 正则项不在第一项
    [TestCase("steamcommunity.com/market", true)] // 带路径的普通项
    public void ContainsPathItemDetectsEveryItemThatNeedsUrlMatch(string domainPattern, bool expected)
        => Assert.That(DomainPatternHelper.ContainsPathItem(domainPattern), Is.EqualTo(expected));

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
