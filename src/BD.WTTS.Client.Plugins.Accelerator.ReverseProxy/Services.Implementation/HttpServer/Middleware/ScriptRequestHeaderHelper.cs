// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 注入脚本通过 <c>xxx-steamtool</c> 请求头传递的 Cookie / Referer 处理
/// </summary>
/// <remarks>
/// <para>
/// <c>cookie-steamtool</c> 只原样转发到出站请求，<b>刻意不写入</b>进程级静态
/// <see cref="CookieHttpClient.CookieContainer"/>，理由：
/// </para>
/// <list type="number">
/// <item>
/// 修复前写入容器的代码恒抛 <see cref="CookieException"/>（<see cref="CookieContainer.Add(Cookie)"/> 要求 Cookie 带名字），
/// 这条路径从未真正生效；不写容器不改变修复前的实际行为，只消除 500。
/// </item>
/// <item>
/// 该容器是 <c>static readonly</c>，且被 <c>CookieHttpClient</c> 的 handler 以 <c>UseCookies = true</c> 使用。
/// 写入后 Cookie 会保留整个进程生命周期，而出站请求同时还会带上原样转发的 Cookie 头，
/// 同名 Cookie（如 sessionid）可能重复或取到旧值。
/// </item>
/// <item>
/// 容器并不接受所有合法的请求 Cookie 值（例如含逗号的值），写入与否会导致行为不一致。
/// </item>
/// </list>
/// <para>
/// 若日后确实需要 Cookie 持久化，必须先解决上面第 2、3 点，不能直接恢复写入容器的代码。
/// </para>
/// </remarks>
static class ScriptRequestHeaderHelper
{
    /// <summary>
    /// 把注入脚本的 <c>xxx-steamtool</c> 请求头应用到出站请求
    /// </summary>
    /// <param name="request">出站请求</param>
    /// <param name="headerName">去掉 <c>-steamtool</c> 后缀后的头名</param>
    /// <param name="headerValue">头值</param>
    /// <remarks>
    /// <c>referer</c> 额外设置 <see cref="System.Net.Http.Headers.HttpRequestHeaders.Referrer"/>，
    /// 地址非法时忽略而不是中断整个请求；其余头（含 <c>cookie</c>）原样转发。
    /// 任何情况下都不会写入 <see cref="CookieHttpClient.CookieContainer"/>，见类型备注。
    /// </remarks>
    public static void ApplyScriptHeader(HttpRequestMessage request, string headerName, StringValues headerValue)
    {
        if (headerName.Equals("referer", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(headerValue.ToString(), UriKind.Absolute, out var refererUri))
        {
            // Referer 由客户端提供，格式非法时落到下面原样转发，不中断整个请求
            request.Headers.Referrer = refererUri;
            return; // 避免同一个 Referer 头发两次
        }

        request.Headers.TryAddWithoutValidation(headerName, (IEnumerable<string?>)headerValue);
    }
}
