using System.Net;
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 注入脚本 <c>xxx-steamtool</c> 请求头处理回归测试
/// </summary>
/// <remarks>
/// 注入脚本的 xhr 请求会带上 <c>cookie-steamtool</c> / <c>referer-steamtool</c> 请求头。
/// 旧实现用无名 <see cref="Cookie"/> 写入 <see cref="CookieContainer"/>，
/// <see cref="CookieContainer.Add(Cookie)"/> 会抛 <see cref="CookieException"/>，
/// 导致整个请求以 500 结束。
/// </remarks>
public sealed class RP01ScriptRequestHeaderTest
{
    static readonly Uri requestUri = new("https://store.steampowered.com/");

    [Test]
    public void CookieHeaderIsWrittenToTheContainer()
    {
        var container = new CookieContainer();

        var result = ScriptRequestHeaderHelper.TrySetCookies(container, requestUri, "sessionid=abc; steamCountry=CN");

        var cookies = container.GetCookies(requestUri);
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.True);
            Assert.That(cookies["sessionid"]?.Value, Is.EqualTo("abc"));
            Assert.That(cookies["steamCountry"]?.Value, Is.EqualTo("CN"));
        });
    }

    [Test]
    public void CookieRejectedByTheContainerIsSkippedWithoutThrowing()
    {
        var container = new CookieContainer();

        // 容器不接受的值(例如含逗号)跳过即可，不能中断整个请求
        Assert.DoesNotThrow(() => ScriptRequestHeaderHelper.TrySetCookies(container, requestUri, "a=1,2; b=3"));

        Assert.That(container.GetCookies(requestUri)["b"]?.Value, Is.EqualTo("3"));
    }

    [Test]
    public void SetCookiesDropsTheSecondRequestCookie()
    {
        // 锁定不使用 CookieContainer.SetCookies 的原因：分号后的内容会被当成第一个 Cookie 的属性
        var container = new CookieContainer();

        container.SetCookies(requestUri, "sessionid=abc; steamCountry=CN");

        Assert.That(container.GetCookies(requestUri).Count, Is.EqualTo(1));
    }

    [Test]
    public void NamelessCookieCannotBeAddedToTheContainer()
    {
        // 锁定旧实现失败的原因：CookieContainer 只接受带名字的 Cookie
        var container = new CookieContainer();

        Assert.Throws<CookieException>(() => container.Add(new Cookie
        {
            CommentUri = requestUri,
            Domain = requestUri.Host,
            Value = "sessionid=abc",
        }));
    }

    [Test]
    public void MalformedCookieHeaderDoesNotThrow()
    {
        var container = new CookieContainer();

        // 容器写入失败不能中断请求，Cookie 头已直接转发
        Assert.DoesNotThrow(() => ScriptRequestHeaderHelper.TrySetCookies(container, requestUri, "=invalid"));
    }

    [Test]
    public void EmptyCookieHeaderIsIgnored()
    {
        var container = new CookieContainer();

        Assert.Multiple(() =>
        {
            Assert.That(ScriptRequestHeaderHelper.TrySetCookies(container, requestUri, null), Is.False);
            Assert.That(ScriptRequestHeaderHelper.TrySetCookies(container, requestUri, string.Empty), Is.False);
            Assert.That(container.GetCookies(requestUri).Count, Is.Zero);
        });
    }

    [Test]
    public void RefererIsSetOnlyWhenTheValueIsAnAbsoluteUri()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

        Assert.Multiple(() =>
        {
            Assert.That(ScriptRequestHeaderHelper.TrySetReferer(request, "https://steamcommunity.com/"), Is.True);
            Assert.That(request.Headers.Referrer, Is.EqualTo(new Uri("https://steamcommunity.com/")));
            // 非法值不得抛出，也不得覆盖已设置的 Referer
            Assert.That(ScriptRequestHeaderHelper.TrySetReferer(request, "not a uri"), Is.False);
            Assert.That(ScriptRequestHeaderHelper.TrySetReferer(request, null), Is.False);
            Assert.That(request.Headers.Referrer, Is.EqualTo(new Uri("https://steamcommunity.com/")));
        });
    }
}
