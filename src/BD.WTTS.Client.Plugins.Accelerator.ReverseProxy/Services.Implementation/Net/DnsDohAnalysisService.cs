using Ae.Dns.Protocol;
using Ae.Dns.Protocol.Records;
using static BD.WTTS.Services.IDnsAnalysisService;
using DnsQueryType = Ae.Dns.Protocol.Enums.DnsQueryType;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

sealed class DnsDohAnalysisService : GeneralHttpClientFactory, IDisposable
{
    const string TAG = "DnsDohAnalysisS";
    const string DnsMessageMediaType = "application/dns-message";

    protected override string? DefaultClientName => TAG;

    readonly ConcurrentDictionary<(Uri Server, string Host, DnsQueryType Type), IPAddressResult> Cache = new(CacheKeyComparer.Instance);
    readonly ConcurrentDictionary<Uri, Lazy<HttpClient>> dnsClients = new();

    sealed class CacheKeyComparer : IEqualityComparer<(Uri Server, string Host, DnsQueryType Type)>
    {
        public static readonly CacheKeyComparer Instance = new();

        public bool Equals((Uri Server, string Host, DnsQueryType Type) x, (Uri Server, string Host, DnsQueryType Type) y)
            => x.Type == y.Type &&
               Equals(x.Server, y.Server) &&
               string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((Uri Server, string Host, DnsQueryType Type) obj)
            => HashCode.Combine(obj.Server, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Host), obj.Type);
    }

    public DnsDohAnalysisService(
            ILoggerFactory loggerFactory,
            IHttpPlatformHelperService http_helper,
            IHttpClientFactory clientFactory)
            : base(loggerFactory.CreateLogger(TAG), http_helper, clientFactory)
    {
    }

    public void Dispose()
    {
        foreach (var client in dnsClients.Values)
            if (client.IsValueCreated)
                client.Value.Dispose();
        dnsClients.Clear();
        Cache.Clear();
    }

    public void InvalidateDns(string host)
    {
        foreach (var pair in Cache)
        {
            if (string.Equals(pair.Key.Host, host, StringComparison.OrdinalIgnoreCase))
                Cache.TryRemove(pair);
        }
    }

    public void ClearDnsCache() => Cache.Clear();

    public const string DefaultDohAddres = "https://doh.pub/dns-query";

    static Uri GetDohAddres(string? dohAddres)
    {
        var uri = new Uri(string.IsNullOrWhiteSpace(dohAddres) ? DefaultDohAddres : dohAddres);
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("DoH endpoint must use HTTPS.", nameof(dohAddres));
        return uri;
    }

    HttpClient GetDnsHttpClient(Uri server) => dnsClients.GetOrAdd(server, static _ =>
        new Lazy<HttpClient>(static () =>
        {
            var handler = new SocketsHttpHandler
            {
                UseCookies = false,
                UseProxy = false,
                Proxy = HttpNoProxy.Instance,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        })).Value;

    async Task<DnsMessage> QueryServerAsync(Uri server, string host, DnsQueryType queryType, CancellationToken cancellationToken)
    {
        var query = DnsQueryFactory.CreateQuery(host, queryType);
        // A DNS header and a single question fit within 512 bytes even with the longest valid name.
        var payload = System.Buffers.ArrayPool<byte>.Shared.Rent(512);
        try
        {
            var length = 0;
            query.WriteBytes(payload, ref length);

            using var request = new HttpRequestMessage(HttpMethod.Post, server)
            {
                Content = new ReadOnlyMemoryContent(payload.AsMemory(0, length)),
            };
            request.Content.Headers.ContentType = new(DnsMessageMediaType);
            request.Headers.Accept.Add(new(DnsMessageMediaType));

            using var response = await GetDnsHttpClient(server).SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var answer = new DnsMessage();
            var offset = 0;
            answer.ReadBytes(bytes, ref offset);
            if (offset != bytes.Length)
                throw new InvalidDataException("The DoH response contains trailing data.");

            return answer;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(payload);
        }
    }

    public async Task<int> DohAnalysisHostnameTimeAsync(string? dohAddres, string url, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(url))
        {
            var answer = await QueryServerAsync(GetDohAddres(dohAddres), url, DnsQueryType.A, cancellationToken);
            var value = answer.Answers.FirstOrDefault(x => x.Resource is DnsIpAddressResource)?.TimeToLive;
            return (int)(value ?? 0);
        }
        return 0;
    }

    // Cache successful answers only; empty answers and failures must be retried.

    static readonly TimeSpan TTL = TimeSpan.FromMinutes(9.9D);

    /// <summary>
    /// DNS 解析查询
    /// </summary>
    /// <param name="dohAddresUri">DoH 地址</param>
    /// <param name="hostNameOrAddress">解析的地址</param>
    /// <param name="queryType">查询类型</param>
    /// <param name="cancellationToken">取消标记</param>
    /// <returns></returns>
    async Task<IPAddress[]> Query(Uri server, string host, DnsQueryType queryType, bool useCache, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = (server, host, queryType);
        if (useCache && Cache.TryGetValue(key, out var cached) && Stopwatch.GetTimestamp() < cached.ExpiresAtTicks)
            return cached.IPAddresses;

        var answer = await QueryServerAsync(server, host, queryType, cancellationToken);
        var addresses = answer.Answers.Select(x => x.Resource).OfType<DnsIpAddressResource>().Select(x => x.IPAddress).ToArray();
        if (useCache && addresses.Length > 0)
        {
            var seconds = Math.Min((double)answer.Answers.Min(static record => record.TimeToLive), TTL.TotalSeconds);
            if (seconds > 0)
            {
                if (Cache.Count >= 4096)
                {
                    var removed = 0;
                    foreach (var pair in Cache)
                    {
                        if (Cache.TryRemove(pair) && ++removed >= 256)
                            break;
                    }
                }
                Cache[key] = new()
                {
                    IPAddresses = addresses,
                    ExpiresAtTicks = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency),
                };
            }
        }
        return addresses;
    }

    readonly record struct IPAddressResult
    {
        public IPAddress[] IPAddresses { get; init; }

        public long ExpiresAtTicks { get; init; }
    }

    /// <summary>
    /// DOH 解析域名 IP 地址
    /// </summary>
    /// <param name="hostNameOrAddress">要解析的主机名或 IP 地址</param>
    /// <param name="isIPv6"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async IAsyncEnumerable<IPAddress> DohAnalysisDomainIpAsync(string? dohAddres, string hostNameOrAddress, bool isIPv6, bool useCache = true, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var server = GetDohAddres(dohAddres);
        // AAAA 与 A 并行查询，避免 IPv6 可解析但不可达时缺少 IPv4 候选回退
        var ipv6Task = isIPv6 ? QuerySafeAsync(server, hostNameOrAddress, DnsQueryType.AAAA, useCache, cancellationToken) : null;
        var ipv4Task = QuerySafeAsync(server, hostNameOrAddress, DnsQueryType.A, useCache, cancellationToken);

        var hasAny = false;
        if (ipv6Task != null)
        {
            var (ipv6, ipv6Error) = await ipv6Task;
            if (ipv6Error is OperationCanceledException && cancellationToken.IsCancellationRequested)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ipv6Error);
            if (ipv6 != null)
            {
                foreach (var item in ipv6)
                {
                    hasAny = true;
                    yield return item;
                }
            }
        }

        var (ipv4, ipv4Error) = await ipv4Task;
        if (ipv4Error is OperationCanceledException && cancellationToken.IsCancellationRequested)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ipv4Error);
        if (ipv4 != null)
        {
            foreach (var item in ipv4)
                yield return item;
        }
        else if (ipv4Error != null && !hasAny)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ipv4Error);
        }
    }

    async Task<(IPAddress[]? Addresses, Exception? Error)> QuerySafeAsync(Uri server, string host, DnsQueryType queryType, bool useCache, CancellationToken cancellationToken)
    {
        try
        {
            return (await Query(server, host, queryType, useCache, cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception ex)
        {
            return (null, ex);
        }
    }
}
