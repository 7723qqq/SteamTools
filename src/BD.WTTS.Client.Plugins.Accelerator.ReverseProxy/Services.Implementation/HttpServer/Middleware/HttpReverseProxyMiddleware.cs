// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.HttpServer/HttpReverseProxyMiddleware.cs

using Microsoft.AspNetCore.Http;
using Yarp.ReverseProxy.Forwarder;
using HttpVersion = System.Net.HttpVersion;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 反向代理中间件
/// </summary>
sealed partial class HttpReverseProxyMiddleware
{
    static readonly IDomainConfig defaultDomainConfig = new DomainConfig() { TlsSni = true, };
    static readonly ReadOnlyMemory<byte> scriptXmlStart = Encoding.ASCII.GetBytes($"<script type=\"text/javascript\" src=\"{IReverseProxyService.Constants.InjectScriptPathPrefix}");
    static readonly ReadOnlyMemory<byte> scriptXmlEnd = ".js\"></script>"u8.ToArray();
    static readonly ForwarderRequestConfig http10ForwardConfig = new() { Version = HttpVersion.Version10 };
    static readonly ForwarderRequestConfig http11ForwardConfig = new() { Version = HttpVersion.Version11 };
    static readonly ForwarderRequestConfig http20ForwardConfig = new() { Version = HttpVersion.Version20 };
    static readonly ForwarderRequestConfig http30ForwardConfig = new() { Version = HttpVersion.Version30 };
    static readonly ForwarderRequestConfig serverSideProxyForwardConfig = new()
    {
        Version = HttpVersion.Version30,
        VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
    };

    readonly IHttpForwarder httpForwarder;
    readonly IReverseProxyHttpClientFactory httpClientFactory;
    readonly IReverseProxyConfig reverseProxyConfig;
    readonly ReverseProxyConfig? concreteConfig;
    readonly IPCToastService toast;
    readonly ILogger<HttpReverseProxyMiddleware> logger;
    string? cachedDnsWarningTemplate;

    public HttpReverseProxyMiddleware(
        IHttpForwarder httpForwarder,
        IReverseProxyHttpClientFactory httpClientFactory,
        IReverseProxyConfig reverseProxyConfig,
        IPCToastService toast,
        ILogger<HttpReverseProxyMiddleware> logger)
    {
        this.httpForwarder = httpForwarder;
        this.httpClientFactory = httpClientFactory;
        this.toast = toast;
        this.reverseProxyConfig = reverseProxyConfig;
        concreteConfig = reverseProxyConfig as ReverseProxyConfig;
        this.logger = logger;
        // PERF36：仅当设置了 WTTS_PERF36_DUMP_SECONDS 时才会启动按需快照输出，默认什么都不做
        Perf36Counters.AttachLogger(logger);
    }

    static ArgumentOutOfRangeException GetUnknownHttpVersionException(string? actualValue, [CallerArgumentExpression(nameof(actualValue))] string? paramName = null) => new(
$"""
Version doesn't map to a known HTTP protocol. (Parameter '{paramName}')
Actual value was {actualValue}.
""");

    static ForwarderRequestConfig GetForwarderRequestConfig(string requestProtocol) =>
    (requestProtocol != null && requestProtocol.Length >= 6) ? requestProtocol[5] switch
    {
        // 参考 Microsoft.AspNetCore.Http.HttpProtocol.GetHttpProtocol
        '1' => requestProtocol.Length >= 8 ? requestProtocol[7] switch
        {
            '0' => http10ForwardConfig,
            '1' => http11ForwardConfig,
            _ => throw GetUnknownHttpVersionException(requestProtocol),
        } : throw GetUnknownHttpVersionException(requestProtocol),
        '2' => http20ForwardConfig,
        '3' => http30ForwardConfig,
        _ => throw GetUnknownHttpVersionException(requestProtocol),
    } : throw GetUnknownHttpVersionException(requestProtocol);

    /// <summary>
    /// 处理请求
    /// </summary>
    /// <param name="context"></param>
    /// <param name="next"></param>
    /// <returns></returns>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var host = context.Request.Host.Host;
        string? url = null;

        var isScriptInject = false;
        IEnumerable<IScriptConfig>? scriptConfigs = null;
        if (HttpMethods.IsGet(context.Request.Method))
        {
            if (concreteConfig == null)
            {
                url = context.Request.GetDisplayUrl();
                isScriptInject = reverseProxyConfig.TryGetScriptConfig(url, out scriptConfigs);
            }
            else if (concreteConfig.HasScripts && concreteConfig.IsScriptHostMatch(host))
            {
                url = context.Request.GetDisplayUrl();
                isScriptInject = concreteConfig.TryGetScriptConfig(host, url, out scriptConfigs);
            }
        }

        var originalBody = context.Response.Body;
        ScriptResponseBufferStream? responseBuffer = null;

        if (!TryGetDomainConfig(context, host, ref url, out var domainConfig, out var unknownHost))
        {
            if (reverseProxyConfig.Service.TwoLevelAgentEnable)
            {
                var httpClient = httpClientFactory.CreateHttpClient("GlobalProxy", defaultDomainConfig);
                var destinationPrefix = GetDestinationPrefix(context.Request.Scheme, context.Request.Host, null);
                var forwarderRequestConfig = GetForwarderRequestConfig(context.Request.Protocol);
                var error = await httpForwarder.SendAsync(context, destinationPrefix, httpClient, forwarderRequestConfig, HttpTransformer.Empty);
                if (error != ForwarderError.None)
                {
                    await HandleErrorAsync(context, error);
                }
            }
            else
            {
                await next(context);
            }
            return;
        }

        string? dnsWarning = null;
        if (unknownHost != null)
        {
            dnsWarning = cachedDnsWarningTemplate;
            if (dnsWarning == null)
            {
                dnsWarning = await toast.GetTextAsync(IPCToastService.ToastText.CommunityFix_DnsPollutionResponse)
                    ?? BD.WTTS.Client.Resources.ProxyStrings.DnsPollution(null);
                Volatile.Write(ref cachedDnsWarningTemplate, dnsWarning);
            }
            logger.LogWarning("{DnsWarning}", string.Format(dnsWarning, unknownHost));
        }

        if (domainConfig == defaultDomainConfig &&
            !reverseProxyConfig.Service.OnlyEnableProxyScript)
        {
            // 部分运营商将奇怪的域名解析到 127.0.0.1 再此排除这些不支持的代理域名
            var ip = await reverseProxyConfig.DnsAnalysis.AnalysisDomainIpAsync(host, IDnsAnalysisService.DNS_Dnspods, context.RequestAborted).FirstOrDefaultAsync(context.RequestAborted);
            if (ip == null || IPAddress.IsLoopback(ip))
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsync(string.Format(dnsWarning!, host), Encoding.UTF8);
                return;
            }
        }

        if (domainConfig.Items.Any_Nullable())
        {
            url ??= context.Request.GetDisplayUrl();
            domainConfig = RecursionMatchDomainConfig(url, domainConfig);
        }

        if (domainConfig.Response == null)
        {
            if (reverseProxyConfig.Service.EnableHttpProxyToHttps && context.Request.Scheme == Uri.UriSchemeHttp)
            {
                context.Response.Redirect(Uri.UriSchemeHttps + "://" + host + context.Request.RawUrl());
                return;
            }

            var destination = domainConfig.Destination;
            if (destination?.AbsoluteUri.Contains('@') == true)
            {
                var newUrl = destination.AbsoluteUri.Replace("@domain", host);
                newUrl = newUrl.Replace("@uri", context.Request.RawUrl());
                destination = new Uri(newUrl);
            }

            var destinationPrefix = GetDestinationPrefix(context.Request.Scheme, context.Request.Host, destination);
            var httpClient = httpClientFactory.CreateHttpClient(host, domainConfig);
            if (!string.IsNullOrEmpty(domainConfig.UserAgent))
            {
                var uaTemplate = domainConfig.UserAgent;
                context.Request.Headers.UserAgent = uaTemplate.Contains("${origin}", StringComparison.OrdinalIgnoreCase)
                    ? uaTemplate.Replace("${origin}", context.Request.Headers.UserAgent, StringComparison.OrdinalIgnoreCase)
                    : uaTemplate;
            }

            var forwarderRequestConfig = domainConfig.IsServerSideProxy
                ? serverSideProxyForwardConfig
                : GetForwarderRequestConfig(context.Request.Protocol);

            if (domainConfig.IsServerSideProxy)
            {
                SetWattHeaders(context, reverseProxyConfig.Service.ServerSideProxyToken);
            }

            if (isScriptInject)
            {
                responseBuffer = new ScriptResponseBufferStream(originalBody, MaxScriptBufferSize);
                context.Response.Body = responseBuffer;
                Perf36Counters.RecordScriptBuffered();
            }

            var error = await httpForwarder.SendAsync(context, destinationPrefix, httpClient, forwarderRequestConfig, HttpTransformer.Empty);

            if (error != ForwarderError.None)
            {
                await HandleErrorAsync(context, error);
                await RestoreResponseBufferAsync(responseBuffer, originalBody, context);
            }
            else if (responseBuffer != null)
            {
                try
                {
                    if (!responseBuffer.Passthrough)
                        await HandleScriptInject(context, scriptConfigs, responseBuffer.Buffer, originalBody);
                    else
                        Perf36Counters.RecordScriptOversizePassthrough();
                }
                finally
                {
                    if (context.Response.Body == responseBuffer)
                        context.Response.Body = originalBody;
                    responseBuffer.Dispose();
                    responseBuffer = null;
                }
            }
        }
        else
        {
            context.Response.StatusCode = (int)domainConfig.Response.StatusCode;
            context.Response.ContentType = domainConfig.Response.ContentType;
            if (domainConfig.Response.ContentValue != null)
            {
                await context.Response.WriteAsync(domainConfig.Response.ContentValue);
            }
        }
    }

    /// <summary>
    /// 递归匹配子域名配置
    /// </summary>
    /// <param name="url"></param>
    /// <param name="domainConfig"></param>
    /// <returns></returns>
    static IDomainConfig RecursionMatchDomainConfig(string url, IDomainConfig domainConfig)
    {
        if (domainConfig.Items.Any_Nullable())
        {
            var item = domainConfig.Items.FirstOrDefault(s => s.Key.IsMatch(url)).Value;
            if (item != null)
                return RecursionMatchDomainConfig(url, item);
        }
        return domainConfig;
    }

    bool TryGetDomainConfig(HttpContext context, string host, ref string? url, [MaybeNullWhen(false)] out IDomainConfig domainConfig, out string? unknownHost)
    {
        domainConfig = null;
        unknownHost = null;

        if (!reverseProxyConfig.Service.OnlyEnableProxyScript)
        {
            if (concreteConfig != null && !concreteConfig.HasPathPattern)
            {
                if (concreteConfig.TryGetDomainConfigByHost(host, out domainConfig))
                    return true;
            }
            else
            {
                url ??= context.Request.GetDisplayUrl();
                var uriWithoutScheme = url.AsSpan(context.Request.Scheme.Length + 3).ToString();
                if (reverseProxyConfig.TryGetDomainConfig(uriWithoutScheme, out domainConfig))
                    return true;
            }
        }

        // 未配置的域名，但仍然被解析到本机 IP 的域名
        if (IsDomain(host))
        {
            unknownHost = host;
            domainConfig = defaultDomainConfig;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 是否为域名
    /// </summary>
    /// <param name="host"></param>
    /// <returns></returns>
    static bool IsDomain(string host) => !string.IsNullOrEmpty(host) && !IPAddress.TryParse(host, out _) && host.Contains('.');

    readonly ConcurrentDictionary<(string Scheme, string Host), string> destinationPrefixCache = new(DestinationPrefixKeyComparer.Instance);
    const int MaxDestinationPrefixCacheEntries = 1024;

    // 缓存条目计数，随每次成功的增删维护。
    // 不能用 ConcurrentDictionary.Count：它要锁住全部桶再逐个统计（M18 实测 64 / 512 / 4096 条时
    // 为 2.0 / 8.2 / 16.0 µs），而每次未命中都要做一次上限判断；
    // 改读这个计数后是纳秒级。
    int destinationPrefixCacheCount;

    sealed class DestinationPrefixKeyComparer : IEqualityComparer<(string Scheme, string Host)>
    {
        public static readonly DestinationPrefixKeyComparer Instance = new();

        public bool Equals((string Scheme, string Host) x, (string Scheme, string Host) y)
            => string.Equals(x.Scheme, y.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Scheme, string Host) obj)
            => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Scheme), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Host));
    }

    /// <summary>
    /// 获取目标前缀
    /// </summary>
    /// <param name="scheme"></param>
    /// <param name="host"></param>
    /// <param name="destination"></param>
    /// <returns></returns>
    string GetDestinationPrefix(string scheme, HostString host, Uri? destination)
    {
        if (destination == null)
        {
            var hostValue = host.Value ?? string.Empty;
            var key = (scheme, hostValue);
            Perf36Counters.RecordDestinationPrefixLookup();
            if (destinationPrefixCache.TryGetValue(key, out var cached))
            {
                Perf36Counters.RecordDestinationPrefixHit();
                return cached;
            }

            var prefix = string.Concat(scheme, "://", hostValue, "/");
            // 埋点名字里的 Count 指的是「做上限判断」这一步；判断本身已不再读 ConcurrentDictionary.Count
            Perf36Counters.RecordDestinationPrefixCountCall();
            if (Volatile.Read(ref destinationPrefixCacheCount) >= MaxDestinationPrefixCacheEntries)
            {
                Perf36Counters.RecordDestinationPrefixClear();
                ClearDestinationPrefixCache();
            }
            if (destinationPrefixCache.TryAdd(key, prefix))
                Interlocked.Increment(ref destinationPrefixCacheCount);
            return prefix;
        }

        string result;
        if (destination.IsAbsoluteUri)
        {
            result = destination.AbsoluteUri;
        }
        else
        {
            var defaultValue = $"{scheme}://{host}/";
            var baseUri = new Uri(defaultValue);
            result = new Uri(baseUri, destination).ToString();
        }
        if (logger.IsEnabled(LogLevel.Debug))
            logger.LogDebug("{Scheme}://{Host}/ => {Result}", scheme, host, result);
        return result;
    }

    /// <summary>
    /// 缓存达到上限时一次清空全部条目
    /// </summary>
    /// <remarks>
    /// 与原先的 <c>destinationPrefixCache.Count &gt;= MaxDestinationPrefixCacheEntries</c> + <c>Clear()</c> 等价：
    /// 淘汰阈值与「一次清空整批」的语义都不变，只是上限判断改读随增删维护的计数。
    /// 逐条 <c>TryRemove</c> 并同步递减计数（与 M18 的 <c>TrimCache</c> 同一写法），
    /// 计数不会因为并发插入而与实际条目数漂移。
    /// </remarks>
    void ClearDestinationPrefixCache()
    {
        foreach (var pair in destinationPrefixCache)
        {
            if (destinationPrefixCache.TryRemove(pair))
                Interlocked.Decrement(ref destinationPrefixCacheCount);
        }
    }

    const int MaxScriptBufferSize = 4 * 1024 * 1024;

    async Task RestoreResponseBufferAsync(
        ScriptResponseBufferStream? responseBuffer,
        Stream originalBody,
        HttpContext context)
    {
        if (responseBuffer == null) return;
        if (!responseBuffer.Passthrough)
            await responseBuffer.CopyToOriginalAsync();
        responseBuffer.Dispose();
        context.Response.Body = originalBody;
    }

    /// <summary>
    /// 处理错误信息
    /// </summary>
    /// <param name="context"></param>
    /// <param name="error"></param>
    /// <returns></returns>
    static async Task HandleErrorAsync(HttpContext context, ForwarderError error)
    {
        await context.Response.WriteAsync($"{error}:{context.GetForwarderErrorFeature()?.Exception?.Message}");
    }

    /// <summary>
    /// 处理脚本注入内容
    /// </summary>
    /// <param name="context"></param>
    /// <param name="scripts"></param>
    /// <param name="body"></param>
    /// <param name="originalBody"></param>
    /// <returns></returns>
    async Task HandleScriptInject(HttpContext context, IEnumerable<IScriptConfig>? scripts, MemoryStream body, Stream originalBody)
    {
        await using var _ = body;

        Perf36Counters.RecordScriptHandleCall();

        async Task SetBodyAsync(Stream stream)
        {
            context.Response.ContentLength = stream.Length;
            stream.Seek(0, SeekOrigin.Begin);
            await stream.CopyToAsync(originalBody);
            context.Response.Body = originalBody;
        }

        var scriptList = scripts as IReadOnlyCollection<IScriptConfig> ?? scripts?.ToArray();
        if (scriptList == null || scriptList.Count == 0 ||
            context.Request.Method != HttpMethods.Get ||
            context.Response.StatusCode != StatusCodes.Status200OK ||
            context.Response.ContentType == null ||
            !context.Response.ContentType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            Perf36Counters.RecordScriptSkippedNotInjectable();
            await SetBodyAsync(body);
            return;
        }

        if (IReverseProxyService.Constants.Instance.IsOnlyWorkSteamBrowser && context.Request.UserAgent()?.Contains("Valve Steam") == false)
        {
            Perf36Counters.RecordScriptSkippedBrowser();
            await SetBodyAsync(body);
            return;
        }

        if (!string.IsNullOrEmpty(context.Response.Headers.ContentSecurityPolicy))
        {
            context.Response.Headers.Remove("Content-Security-Policy");
        }

        var isSetBody = false;

        if (body.Length < int.MaxValue)
        {
            try
            {
                body.Seek(0, SeekOrigin.Begin);
                // https://developer.mozilla.org/en-US/docs/Web/HTTP/Headers/Content-Encoding
                var contentCompression = context.Response.Headers.ContentEncoding.ToString().ToLowerInvariant();
                using Stream? bodyDecompress = GetStreamByContentCompression(body, contentCompression, CompressionMode.Decompress, true);

                Perf36Counters.RecordScriptDecompressCall(body.Length);

                using MemoryStream? decompressedStream = bodyDecompress == null ? null : new MemoryStream();
                ReadOnlyMemory<byte> buffer_;
                if (bodyDecompress == null)
                {
                    buffer_ = body.GetBuffer().AsMemory(0, checked((int)body.Length));
                }
                else
                {
                    await bodyDecompress.CopyToAsync(decompressedStream!);
                    buffer_ = decompressedStream!.GetBuffer().AsMemory(0, checked((int)decompressedStream.Length));
                    Perf36Counters.RecordScriptDecompressed(decompressedStream.Length);
                }

                // https://github.com/dotnet/runtime/blob/v6.0.6/src/libraries/System.Net.Http/src/System/Net/Http/HttpContent.cs#L175
                Encoding? encoding = context.Response.ContentTextEncoding();
                if (encoding == null)
                {
                    if (!TryDetectEncoding(buffer_.Span, out encoding))
                    {
                        encoding = Encoding.UTF8;
                    }
                }

                var isGithubHost = IsGithubHost(context.Request.Host.Host);
                var isFindPosition = isGithubHost
                    ? FindScriptInjectInsertPositionForGithub(buffer_, encoding, out var buffer, out var position)
                    : FindScriptInjectInsertPosition(buffer_, encoding, out buffer, out position);

                if (isFindPosition)
                {
                    using var bodyWriter = new MemoryStream();
                    using Stream? bodyCompress = GetStreamByContentCompression(bodyWriter, contentCompression, CompressionMode.Compress, true);

                    if (bodyCompress != null)
                    {
                        await WriteAsync(bodyCompress);
                        await bodyCompress.DisposeAsync(); // 不主动释放压缩流会有残余数据未写入
                    }
                    else
                    {
                        await WriteAsync(bodyWriter);
                        context.Response.Headers.Remove("Content-Encoding");
                    }

                    async Task WriteAsync(Stream bodyCoreWriter)
                    {
                        var html_start = buffer[..position];
                        await bodyCoreWriter.WriteAsync(html_start);
                        foreach (var script in scriptList)
                        {
                            await bodyCoreWriter.WriteAsync(scriptXmlStart);
                            await WriteLocalIdAsync(bodyCoreWriter, script.LocalId, encoding);
                            await bodyCoreWriter.WriteAsync(scriptXmlEnd);
                        }
                        var html_end = buffer[position..];
                        await bodyCoreWriter.WriteAsync(html_end);
                    }

                    isSetBody = true;
                    await SetBodyAsync(bodyWriter);
                    Perf36Counters.RecordScriptInjected();
                }
                else
                {
                    Perf36Counters.RecordScriptPositionNotFound();
                }
            }
#if !DEBUG
            catch
#else
            catch (Exception e)
#endif
            {
                Perf36Counters.RecordScriptInjectException();
#if DEBUG
                var rawUrl = context.Request.RawUrl();
                logger.LogError(e, "HandleScriptInject fail, rawUrl: {rawUrl}", rawUrl);
#endif
            }
            finally
            {
                if (!isSetBody)
                {
                    await SetBodyAsync(body);
                }
            }
        }
        else
        {
            await SetBodyAsync(body);
        }

        static async ValueTask WriteLocalIdAsync(Stream writer, int localId, Encoding encoding)
        {
            if (encoding.CodePage == Encoding.UTF8.CodePage)
            {
                byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(16);
                try
                {
                    if (System.Buffers.Text.Utf8Formatter.TryFormat(localId, rented, out var bytesWritten))
                    {
                        await writer.WriteAsync(rented.AsMemory(0, bytesWritten));
                        return;
                    }
                }
                finally
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(rented);
                }
            }
            await writer.WriteAsync(encoding.GetBytes(localId.ToString()));
        }

        static bool IsGithubHost(string? host)
        {
            if (string.IsNullOrWhiteSpace(host))
                return false;

            return host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase);
        }
    }

    static Stream? GetStreamByContentCompression(Stream stream, string contentCompression, CompressionMode mode, bool leaveOpen) => contentCompression switch
    {
        "gzip" => new GZipStream(stream, mode, leaveOpen),
        "deflate" => new DeflateStream(stream, mode, leaveOpen),
        "br" => new BrotliStream(stream, mode, leaveOpen),
        _ => null,
    };

    static bool TryDetectEncoding(ReadOnlySpan<byte> data, [NotNullWhen(true)] out Encoding? encoding/*, out int preambleLength*/)
    {
        // https://github.com/dotnet/runtime/blob/v6.0.6/src/libraries/System.Net.Http/src/System/Net/Http/HttpContent.cs#L773

        const int offset = 0;
        var dataLength = data.Length;

        if (dataLength >= 2)
        {
            int first2Bytes = data[offset + 0] << 8 | data[offset + 1];

            switch (first2Bytes)
            {
                case UTF8PreambleFirst2Bytes:
                    if (dataLength >= UTF8PreambleLength && data[offset + 2] == UTF8PreambleByte2)
                    {
                        encoding = Encoding.UTF8;
                        //preambleLength = UTF8PreambleLength;
                        return true;
                    }
                    break;

                case UTF32OrUnicodePreambleFirst2Bytes:
                    // UTF32 not supported on Phone
                    if (dataLength >= UTF32PreambleLength && data[offset + 2] == UTF32PreambleByte2 && data[offset + 3] == UTF32PreambleByte3)
                    {
                        encoding = Encoding.UTF32;
                        //preambleLength = UTF32PreambleLength;
                    }
                    else
                    {
                        encoding = Encoding.Unicode;
                        //preambleLength = UnicodePreambleLength;
                    }
                    return true;

                case BigEndianUnicodePreambleFirst2Bytes:
                    encoding = Encoding.BigEndianUnicode;
                    //preambleLength = BigEndianUnicodePreambleLength;
                    return true;
            }
        }

        encoding = null;
        //preambleLength = 0;
        return false;
    }

    static void SetWattHeaders(HttpContext context, string? token)
    {
        // 必须覆盖客户端传入的同名头，TryAdd 在头已存在时会保留客户端的值，
        // 客户端可借此伪造原始目标地址与二级代理令牌
        context.Request.Headers["X-Watt-Origin-Dest-Scheme"] = context.Request.Scheme;
        context.Request.Headers["X-Watt-Origin-Dest-Host"] = context.Request.Host.ToString();
        context.Request.Headers["X-Watt-Origin-Dest-PathAndQuery"] = context.Request.GetEncodedPathAndQuery();

        context.Request.Headers["X-Watt-Token"] = token ?? string.Empty;
    }

    const int UTF8PreambleLength = 3;
    const byte UTF8PreambleByte2 = 0xBF;
    const int UTF8PreambleFirst2Bytes = 0xEFBB;

    const int UTF32PreambleLength = 4;
    const byte UTF32PreambleByte2 = 0x00;
    const byte UTF32PreambleByte3 = 0x00;
    const int UTF32OrUnicodePreambleFirst2Bytes = 0xFFFE;

    //const int UnicodePreambleLength = 2;

    //const int BigEndianUnicodePreambleLength = 2;
    const int BigEndianUnicodePreambleFirst2Bytes = 0xFEFF;
}