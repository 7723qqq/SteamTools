using System.Net;
using MediaTypeHeaderValue = System.Net.Http.Headers.MediaTypeHeaderValue;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// Http 代理策略中间件
/// </summary>
sealed class HttpLocalRequestMiddleware
{
    readonly IReverseProxyConfig reverseProxyConfig;
    readonly CookieHttpClient cookieHttpClient;

    HttpClient HttpClient => cookieHttpClient.HttpClient;

    public HttpLocalRequestMiddleware(
        IReverseProxyConfig reverseProxyConfig,
        CookieHttpClient cookieHttpClient)
    {
        this.reverseProxyConfig = reverseProxyConfig;
        this.cookieHttpClient = cookieHttpClient;
    }

    /// <summary>
    /// 处理请求
    /// </summary>
    /// <param name="context"></param>
    /// <param name="next"></param>
    /// <returns></returns>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (TryGetInjectScriptLocalId(context.Request.Path, out var injectScriptLid))
        {
            await HandleScriptRequestAsync(context, injectScriptLid);
            return;
        }

        if (HttpMethods.IsOptions(context.Request.Method) && context.Request.Headers.ContainsKey("Access-Control-Request-Private-Network"))
        {
            // https://wicg.github.io/private-network-access/
            context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
        }

        if (context.Request.Host.Host.Equals(IReverseProxyService.Constants.LocalDomain, StringComparison.OrdinalIgnoreCase))
        {
            if (HttpMethods.IsOptions(context.Request.Method))
            {
                context.Response.Headers.AccessControlAllowOrigin = context.Request.Headers.Origin.Count == 0 ? "*" : context.Request.Headers.Origin;
                context.Response.Headers.AccessControlAllowHeaders = "*";
                context.Response.Headers.AccessControlAllowMethods = "*";
                context.Response.Headers.AccessControlAllowCredentials = "true";

                await context.Response.WriteAsync(string.Empty);
                return;
            }

            var type = context.Request.Headers["requestType"];
            switch (type)
            {
                case "status":
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    await context.Response.WriteAsync("OK");
                    return;
                case "xhr":
                    await HandleHttpRequestAsync(context);
                    return;
                default: //默认处理脚本匹配
                    if (!int.TryParse(context.Request.Path.Value?.Trim('/'), out var lid) || lid <= 0)
                    {
                        await Handle404NotFoundAsync(context);
                        return;
                    }
                    await HandleScriptRequestAsync(context, lid);
                    return;
            }
        }

        await next(context);
    }

    static bool TryGetInjectScriptLocalId(PathString path, out int localId)
    {
        localId = default;
        var pathValue = path.Value;
        if (string.IsNullOrEmpty(pathValue))
            return false;

        var prefix = IReverseProxyService.Constants.InjectScriptPathPrefix;
        var span = pathValue.AsSpan();
        if (!span.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var idPart = span[prefix.Length..];
        if (!idPart.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            return false;

        idPart = idPart[..^3];
        return int.TryParse(idPart, NumberStyles.None, CultureInfo.InvariantCulture, out localId) && localId > 0;
    }

    async Task HandleScriptRequestAsync(HttpContext context, int lid)
    {
        if (reverseProxyConfig.TryGetScriptContent(lid, out var content) && !string.IsNullOrEmpty(content))
        {
            context.Response.Headers.ContentType = "application/javascript;charset=UTF-8";
            await context.Response.WriteAsync(content);
            return;
        }

        await Handle404NotFoundAsync(context);
    }

    /// <summary>
    /// 处理脚本所需要的 HTTP 请求
    /// </summary>
    /// <param name="context"></param>
    /// <returns></returns>
    async Task HandleHttpRequestAsync(HttpContext context)
    {
        try
        {
            var url = context.Request.QueryString.Value;
            if (string.IsNullOrEmpty(url))
                return;
            url = HttpUtility.UrlDecode(url.Replace("?request=", ""));
            Uri requestUri;
            try
            {
                requestUri = new Uri(url);
            }
            catch
            {
                return;
            }

            var method = context.Request.Method;
            var methodObj = method switch
            {
                "GET" => HttpMethod.Get,
                "PUT" => HttpMethod.Put,
                "POST" => HttpMethod.Post,
                "DELETE" => HttpMethod.Delete,
                "HEAD" => HttpMethod.Head,
                "OPTIONS" => HttpMethod.Options,
                "TRACE" => HttpMethod.Trace,
                "PATCH" => HttpMethod.Patch,
                "CONNECT" => HttpMethod.Connect,
                _ => TryParse(method),
            };
            if (methodObj == null)
                return;

            static HttpMethod? TryParse(string method)
            {
                try
                {
                    return new HttpMethod(method.ToUpperInvariant());
                }
                catch
                {

                }
                return null;
            }

            context.Response.Headers.AccessControlAllowOrigin = context.Request.Headers.Origin.Count == 0 ? "*" : context.Request.Headers.Origin;
            context.Response.Headers.AccessControlAllowHeaders = "*";
            context.Response.Headers.AccessControlAllowMethods = "*";
            context.Response.Headers.AccessControlAllowCredentials = "true";

            //if (cookie != null)
            //    context.Response.Cookies.Append(cookie);

            if (context.Request.ContentType != null)
                context.Response.Headers.ContentType = context.Request.ContentType;

            async Task SendAsync()
            {
                var method = context.Request.Method;
                var hasReqContent = !HttpMethods.IsGet(method) && context.Request.ContentLength > 0;
                using var req = new HttpRequestMessage
                {
                    RequestUri = requestUri,
                    Method = methodObj,
                    Content = hasReqContent ? new StreamContent(context.Request.Body) : null,
                };
                const string suffix = "-steamtool";
                foreach (var item in context.Request.Headers)
                {
                    if (item.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        var headerName = item.Key[..^suffix.Length];
                        if (headerName.Equals("cookie", StringComparison.OrdinalIgnoreCase))
                        {
                            // CookieContainer 只接受带名字的 Cookie，直接 Add 无名 Cookie 会抛 CookieException，
                            // 导致整个请求以 500 结束，此处按 Cookie 头格式写入
                            var cookieHeader = item.Value.ToString();
                            if (!string.IsNullOrEmpty(cookieHeader))
                            {
                                try
                                {
                                    CookieHttpClient.CookieContainer.SetCookies(requestUri, cookieHeader);
                                }
                                catch (CookieException)
                                {
                                    // Cookie 头已直接转发到请求上，容器写入失败不影响本次请求
                                }
                            }
                        }
                        if (headerName.Equals("referer", StringComparison.OrdinalIgnoreCase))
                        {
                            // Referer 由客户端提供，格式非法时忽略而不是中断整个请求
                            if (Uri.TryCreate(item.Value.ToString(), UriKind.Absolute, out var refererUri))
                            {
                                req.Headers.Referrer = refererUri;
                            }
                        }
                        req.Headers.TryAddWithoutValidation(headerName, (IEnumerable<string?>)item.Value);
                    }
                }
                req.Headers.UserAgent.ParseAdd(context.Request.Headers.UserAgent);
                if (hasReqContent)
                {
                    req.Content!.Headers.ContentType = MediaTypeHeaderValue.Parse(context.Request.ContentType.ThrowIsNull());
                    req.Content.Headers.ContentLength = context.Request.ContentLength;
                }
                using var rsp = await HttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted).ConfigureAwait(false);
                if (rsp.IsSuccessStatusCode && rsp.Content != null)
                {
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    using var body = await rsp.Content.ReadAsStreamAsync(context.RequestAborted);
                    await body.CopyToAsync(context.Response.BodyWriter.AsStream(), context.RequestAborted);
                }
                else
                {
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    return;
                }
            }

            if (HttpMethods.IsGet(context.Request.Method))
            {
                await SendAsync();
                return;
            }
            else if (HttpMethods.IsPost(context.Request.Method))
            {
                if (context.Request.ContentLength > 0)
                {
                    await SendAsync();
                    return;
                }
            }

            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        }
        catch (Exception error)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsync(error.Message, context.RequestAborted);
        }
    }

    static async Task HandleStatusCodeAsync(HttpContext context, int statusCode)
    {
        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsync(string.Empty, context.RequestAborted);
    }

    /// <summary>
    /// 返回未匹配信息
    /// </summary>
    /// <param name="context"></param>
    /// <returns></returns>
    static Task Handle404NotFoundAsync(HttpContext context)
        => HandleStatusCodeAsync(context, StatusCodes.Status404NotFound);
}