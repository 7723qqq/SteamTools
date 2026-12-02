// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 注入脚本通过 <c>xxx-steamtool</c> 请求头传递的 Cookie / Referer 处理
/// </summary>
static class ScriptRequestHeaderHelper
{
    /// <summary>
    /// 将请求 Cookie 头写入 <see cref="CookieContainer"/>
    /// </summary>
    /// <param name="cookieContainer">Cookie 容器</param>
    /// <param name="requestUri">请求地址</param>
    /// <param name="cookieHeader">请求 Cookie 头值，形如 <c>name=value; name2=value2</c></param>
    /// <returns>是否写入了至少一个 Cookie</returns>
    /// <remarks>
    /// 必须逐个按名字写入：<see cref="CookieContainer.Add(Cookie)"/> 要求 Cookie 带名字，
    /// 传入无名 Cookie 会抛 <see cref="CookieException"/>，导致整个请求以 500 结束。
    /// <see cref="CookieContainer.SetCookies(Uri, string)"/> 也不能用于请求 Cookie 头，
    /// 它按响应 Set-Cookie 解析，分号后的内容会被当成第一个 Cookie 的属性丢弃。
    /// </remarks>
    public static bool TrySetCookies(CookieContainer cookieContainer, Uri requestUri, string? cookieHeader)
    {
        if (string.IsNullOrEmpty(cookieHeader))
            return false;

        var added = false;
        foreach (var pair in cookieHeader.Split(';'))
        {
            var index = pair.IndexOf('=');
            if (index <= 0)
                continue; // 无名 Cookie 无法写入容器，跳过

            var name = pair[..index].Trim();
            if (name.Length == 0)
                continue;

            try
            {
                cookieContainer.Add(requestUri, new Cookie(name, pair[(index + 1)..].Trim()));
                added = true;
            }
            catch (CookieException)
            {
                // Cookie 头已直接转发到请求上，容器写入失败不影响本次请求
            }
        }
        return added;
    }

    /// <summary>
    /// 设置请求的 Referer，地址非法时忽略
    /// </summary>
    /// <param name="request">请求</param>
    /// <param name="referer">Referer 头值</param>
    /// <returns>是否设置成功</returns>
    public static bool TrySetReferer(HttpRequestMessage request, string? referer)
    {
        if (!Uri.TryCreate(referer, UriKind.Absolute, out var refererUri))
            return false;

        request.Headers.Referrer = refererUri;
        return true;
    }
}
