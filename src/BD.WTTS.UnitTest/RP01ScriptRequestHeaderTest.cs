using System.Net;
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 注入脚本 <c>xxx-steamtool</c> 请求头处理回归测试
/// </summary>
/// <remarks>
/// 旧实现把 <c>cookie-steamtool</c> 用无名 <see cref="Cookie"/> 写入进程级
/// <see cref="CookieHttpClient.CookieContainer"/>，<see cref="CookieContainer.Add(Cookie)"/> 抛
/// <see cref="CookieException"/>，整个 xhr 请求以 500 结束。
/// 现在 Cookie 头只原样转发，容器不再被写入（原因见 <see cref="ScriptRequestHeaderHelper"/> 的类型备注）。
/// </remarks>
public sealed class RP01ScriptRequestHeaderTest
{
    static readonly Uri requestUri = new("https://store.steampowered.com/");

    [Test]
    public void CookieScriptHeaderIsForwardedAndTheCookieContainerIsNotWritten()
    {
        var container = CookieHttpClient.CookieContainer;
        var countBefore = container.Count;
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

        // 旧实现在这一步抛 CookieException，导致整个请求 500
        Assert.DoesNotThrow(() => ScriptRequestHeaderHelper.ApplyScriptHeader(
            request, "cookie", new StringValues("sessionid=abc; steamCountry=CN")));

        Assert.Multiple(() =>
        {
            Assert.That(request.Headers.GetValues("cookie"),
                Is.EqualTo(new[] { "sessionid=abc; steamCountry=CN" }));
            Assert.That(container.Count, Is.EqualTo(countBefore), "进程级 Cookie 容器不能被写入");
            Assert.That(container.GetCookies(requestUri).Count, Is.Zero);
        });
    }

    [Test]
    public void MalformedCookieScriptHeaderIsForwardedWithoutThrowing()
    {
        var container = CookieHttpClient.CookieContainer;
        var countBefore = container.Count;
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

        Assert.DoesNotThrow(() => ScriptRequestHeaderHelper.ApplyScriptHeader(
            request, "cookie", new StringValues("=invalid")));

        Assert.Multiple(() =>
        {
            Assert.That(request.Headers.GetValues("cookie"), Is.EqualTo(new[] { "=invalid" }));
            Assert.That(container.Count, Is.EqualTo(countBefore));
        });
    }

    [Test]
    public void MultipleScriptHeaderValuesAreAllForwarded()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

        ScriptRequestHeaderHelper.ApplyScriptHeader(
            request, "cookie", new StringValues(new[] { "a=1", "b=2" }));

        Assert.That(request.Headers.GetValues("cookie"), Is.EqualTo(new[] { "a=1", "b=2" }));
    }

    [Test]
    public void RefererIsSetWhenTheValueIsAnAbsoluteUri()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

        ScriptRequestHeaderHelper.ApplyScriptHeader(
            request, "referer", new StringValues("https://steamcommunity.com/"));

        Assert.Multiple(() =>
        {
            Assert.That(request.Headers.Referrer, Is.EqualTo(new Uri("https://steamcommunity.com/")));
            // 设置 Referrer 成功后不能再原样转发同名头，否则出站请求会发出两个 Referer 值
            Assert.That(request.Headers.GetValues("Referer").Count(), Is.EqualTo(1));
        });
    }

    [Test]
    public void InvalidRefererIsForwardedVerbatimExactlyOnceWithoutThrowing()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

        Assert.DoesNotThrow(() => ScriptRequestHeaderHelper.ApplyScriptHeader(
            request, "referer", new StringValues("not a uri")));

        Assert.Multiple(() =>
        {
            // 解析失败时保持原有容错行为：原样转发(用 NonValidated 读未经解析的原始值)，且只出现一次
            Assert.That(request.Headers.NonValidated["Referer"].ToString(), Is.EqualTo("not a uri"));
            Assert.That(request.Headers.GetValues("Referer").Count(), Is.EqualTo(1));
        });
    }

    [Test]
    public void NamelessCookieCannotBeAddedToTheContainer()
    {
        // 锁定旧实现 500 的根因：CookieContainer 只接受带名字的 Cookie
        var container = new CookieContainer();

        Assert.Throws<CookieException>(() => container.Add(new Cookie
        {
            CommentUri = requestUri,
            Domain = requestUri.Host,
            Value = "sessionid=abc",
        }));
    }

    [Test]
    public void SetCookiesDropsTheSecondRequestCookie()
    {
        // 锁定 CookieContainer.SetCookies 同样不能用于请求 Cookie 头：
        // 它按响应 Set-Cookie 解析，分号后的内容会被当成第一个 Cookie 的属性
        var container = new CookieContainer();

        container.SetCookies(requestUri, "sessionid=abc; steamCountry=CN");

        Assert.That(container.GetCookies(requestUri).Count, Is.EqualTo(1));
    }
}
