using DnsClient;
using DnsClient.Protocol;
using System.Runtime.ExceptionServices;
using static BD.WTTS.Services.IDnsAnalysisService;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

sealed class DnsAnalysisServiceImpl
{
    const int MaxDnsCacheEntries = 4096;
    const int SystemDnsCacheSeconds = 30;
    const int MinUdpDnsCacheSeconds = 5;
    const int MaxUdpDnsCacheSeconds = 300;
    static readonly TimeSpan DnsLookupTimeout = TimeSpan.FromSeconds(2);

    readonly LookupClient lookupClient = new(new LookupClientOptions
    {
        Retries = 0,
        Timeout = DnsLookupTimeout,
        UseCache = false,
    });

    // DnsClient caches by question, so sharing a client would let a fallback answer mask the preferred server.
    readonly ConcurrentDictionary<IPAddress, LookupClient> serverClients = new();
    readonly ConcurrentDictionary<IPAddress[], DnsQueryAndServerOptions> multiServerOptions = new(ReferenceEqualityComparer.Instance);
    readonly ConcurrentDictionary<DnsCacheKey, DnsCacheEntry> dnsCache = new(DnsCacheKeyComparer.Instance);

    // dnsCache 的条目计数。
    // 不能用 ConcurrentDictionary.Count：它要锁住全部桶再逐个统计（实测 64 / 512 / 4096 条时
    // 为 2.0 / 8.2 / 16.0 µs），而每次写入缓存前都要做上限判断。
    // dnsCache 的每一次写入（新增 / 覆盖 / 淘汰 / 清空）都在 dnsCacheLock 内进行，
    // 计数在同一个临界区里更新，所以计数与条目数严格一致：不会为负，
    // 也不会因为偏小而要累积到超过上限才触发淘汰。
    // 读取（AnalysisDomainIpAsync 的 TryGetValue）不需要锁：读不改变条目数。
    // 锁的开销可以忽略：写入是「每次解析」级别（相对一次 DNS 往返的毫秒级），
    // 而 InvalidateDns 只在连接建立失败时调用（ReverseProxyHttpClientHandler 的三处都是失败分支）。
    readonly object dnsCacheLock = new();
    int dnsCacheCount;

    readonly record struct DnsCacheKey(string Host, string ServerKey, bool IsIPv6);
    readonly record struct DnsCacheEntry(IPAddress[] Addresses, long ExpiresAtTicks);

    sealed class DnsCacheKeyComparer : IEqualityComparer<DnsCacheKey>
    {
        public static readonly DnsCacheKeyComparer Instance = new();

        public bool Equals(DnsCacheKey x, DnsCacheKey y)
            => x.IsIPv6 == y.IsIPv6 &&
               string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(x.ServerKey, y.ServerKey, StringComparison.Ordinal);

        public int GetHashCode(DnsCacheKey obj)
            => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Host), obj.ServerKey, obj.IsIPv6);
    }

    LookupClient GetClient(IPAddress[]? servers)
        => servers is { Length: 1 }
            ? serverClients.GetOrAdd(servers[0], static server => new LookupClient(new LookupClientOptions(server)
            {
                Retries = 0,
                Timeout = DnsLookupTimeout,
                UseCache = false,
            }))
            : lookupClient;

    public void InvalidateDns(string host)
    {
        if (string.IsNullOrEmpty(host))
            return;
        lock (dnsCacheLock)
        {
            foreach (var pair in dnsCache)
            {
                if (string.Equals(pair.Key.Host, host, StringComparison.OrdinalIgnoreCase) &&
                    dnsCache.TryRemove(pair))
                {
                    dnsCacheCount--;
                }
            }
        }
    }

    public void ClearDnsCache()
    {
        serverClients.Clear();
        multiServerOptions.Clear();
        // 清空与计数归零必须在同一个临界区：分开做的话，并发的 InvalidateDns 可能移除一条
        // 已被归零的旧条目并递减，让计数变负（偏小 → 要累积到超过上限才触发淘汰）。
        lock (dnsCacheLock)
        {
            dnsCache.Clear();
            dnsCacheCount = 0;
        }
    }

    public async Task<int> AnalysisHostnameTimeAsync(string url, IPAddress[]? dnsServers = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(url))
            return 0;
        var question = new DnsQuestion(url, QueryType.A);
        var client = GetClient(dnsServers);
        var result = dnsServers is { Length: > 1 }
            ? await client.QueryAsync(question, CreateMultiServerOptions(dnsServers), cancellationToken)
            : await client.QueryAsync(question, cancellationToken);
        return result.HasError ? 0 : result.Answers.ARecords().FirstOrDefault()?.InitialTimeToLive ?? 0;
    }

    public IEnumerable<ARecord>? GetPingHostNameData(string url)
    {
        if (!string.IsNullOrEmpty(url))
        {
            var client = lookupClient;
            var result = client.Query(url, QueryType.A);
            if (result.Answers.Count > 0)
            {
                return result.Answers.ARecords();
            }
        }
        return null;
    }

    static string GetServerKey(IPAddress[]? dnsServers)
    {
        if (dnsServers == null || dnsServers.Length == 0)
            return string.Empty;
        if (dnsServers.Length == 1)
            return dnsServers[0].ToString();
        return string.Join(',', Array.ConvertAll(dnsServers, static x => x.ToString()));
    }

    /// <summary>
    /// 多 DNS 服务器查询参数
    /// </summary>
    /// <remarks>
    /// <see cref="DnsQueryAndServerOptions"/> 自带 <c>Timeout=5s</c>、<c>Retries=2</c>，
    /// 会覆盖 <see cref="LookupClientOptions"/> 上配置的 <see cref="DnsLookupTimeout"/> 与 0 重试；
    /// 而 Retries 是「单个服务器的重试次数」，两个服务器都无响应时最长会阻塞 2×(2+1)×5s。
    /// 这里与单服务器路径保持一致：每个服务器只试一次、单次超时 2s，仍然会依次尝试下一个服务器。
    /// </remarks>
    static DnsQueryAndServerOptions CreateMultiServerOptions(IPAddress[] servers)
        => new(servers)
        {
            UseCache = false,
            Retries = 0,
            Timeout = DnsLookupTimeout,
        };

    void CacheDnsResult(DnsCacheKey key, IPAddress[] addresses, int ttlSeconds)
    {
        if (addresses.Length == 0 || ttlSeconds <= 0)
            return;
        lock (dnsCacheLock)
        {
            if (dnsCacheCount >= MaxDnsCacheEntries)
            {
                var removed = 0;
                foreach (var pair in dnsCache)
                {
                    if (dnsCache.TryRemove(pair))
                    {
                        dnsCacheCount--;
                        if (++removed >= 256)
                            break;
                    }
                }
            }
            var expiresAt = Stopwatch.GetTimestamp() + ttlSeconds * Stopwatch.Frequency;
            var entry = new DnsCacheEntry(addresses, expiresAt);
            if (dnsCache.TryAdd(key, entry))
            {
                dnsCacheCount++;
            }
            else
            {
                // 键已存在（条目过期后重新解析）：覆盖旧值，条目数不变，不能计数。
                // 覆盖与上面的 TryAdd 在同一个临界区里，不会被并发的 InvalidateDns 插队
                // （否则索引器会重新插入一条而不计数，计数比实际少 1）。
                dnsCache[key] = entry;
            }
        }
    }

    public async IAsyncEnumerable<IPAddress> AnalysisDomainIpAsync(string hostNameOrAddress, IPAddress[]? dnsServers, bool isIPv6, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(hostNameOrAddress))
            yield break;

        var cacheKey = new DnsCacheKey(hostNameOrAddress, GetServerKey(dnsServers), isIPv6);
        var now = Stopwatch.GetTimestamp();
        if (dnsCache.TryGetValue(cacheKey, out var cached) && now < cached.ExpiresAtTicks)
        {
            foreach (var item in cached.Addresses)
                yield return item;
            yield break;
        }

        if (dnsServers == null)
        {
#if NET6_0_OR_GREATER
            var resolveTask = Dns.GetHostAddressesAsync(hostNameOrAddress, cancellationToken);
            var items = resolveTask.IsCompletedSuccessfully
                ? resolveTask.Result
                : await resolveTask.WaitAsync(DnsLookupTimeout, cancellationToken);
#else
            var items = await Dns.GetHostAddressesAsync(hostNameOrAddress);
#endif
            if (items.Length > 0)
                CacheDnsResult(cacheKey, items, SystemDnsCacheSeconds);
            foreach (var item in items)
                yield return item;
            yield break;
        }

        var options = dnsServers.Length > 1
            ? multiServerOptions.GetOrAdd(dnsServers, static s => CreateMultiServerOptions(s))
            : null;
        var client = GetClient(dnsServers);

        // AAAA 与 A 并行查询，避免两次往返串行累加；输出顺序仍保持 AAAA 优先
        var ipv6Query = isIPv6 ? QuerySafeAsync(client, options, hostNameOrAddress, QueryType.AAAA, cancellationToken) : null;
        var ipv4Query = QuerySafeAsync(client, options, hostNameOrAddress, QueryType.A, cancellationToken);

        var collected = new List<IPAddress>(4);
        var minTtl = MaxUdpDnsCacheSeconds;
        var hasIpv6 = false;
        if (ipv6Query != null)
        {
            var (ipv6, ipv6Error) = await ipv6Query;
            ThrowIfCanceled(ipv6Error, cancellationToken);
            if (ipv6 != null && !ipv6.HasError)
                foreach (var item in ipv6.Answers.AaaaRecords())
                {
                    hasIpv6 = true;
                    minTtl = Math.Min(minTtl, item.TimeToLive);
                    collected.Add(item.Address);
                    yield return item.Address;
                }
        }

        var (ipv4, ipv4Error) = await ipv4Query;
        ThrowIfCanceled(ipv4Error, cancellationToken);
        if (ipv4 != null && !ipv4.HasError)
            foreach (var item in ipv4.Answers.ARecords())
            {
                minTtl = Math.Min(minTtl, item.TimeToLive);
                collected.Add(item.Address);
                yield return item.Address;
            }
        else if (ipv4Error != null && !hasIpv6)
            ExceptionDispatchInfo.Throw(ipv4Error);

        if (collected.Count > 0)
            CacheDnsResult(cacheKey, collected.ToArray(), Math.Clamp(minTtl, MinUdpDnsCacheSeconds, MaxUdpDnsCacheSeconds));
    }

    /// <summary>
    /// 查询失败时把异常作为结果返回，避免并发任务未被观察
    /// </summary>
    static async Task<(IDnsQueryResponse? Response, Exception? Error)> QuerySafeAsync(
        LookupClient client,
        DnsQueryAndServerOptions? options,
        string hostNameOrAddress,
        QueryType queryType,
        CancellationToken cancellationToken)
    {
        try
        {
            var question = new DnsQuestion(hostNameOrAddress, queryType);
            var response = options == null
                ? await client.QueryAsync(question, cancellationToken).ConfigureAwait(false)
                : await client.QueryAsync(question, options, cancellationToken).ConfigureAwait(false);
            return (response, null);
        }
        catch (Exception ex)
        {
            return (null, ex);
        }
    }

    static void ThrowIfCanceled(Exception? error, CancellationToken cancellationToken)
    {
        if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)
            ExceptionDispatchInfo.Throw(error);
    }

    public async Task<string?> GetHostByIPAddressAsync(IPAddress ip)
    {
        //var hostName = Dns.GetHostEntry(IPAddress2.Parse(ip)).HostName;
        var client = lookupClient;
        var result = await client.QueryReverseAsync(ip);
        var hostName = result.Answers.PtrRecords().FirstOrDefault()?.PtrDomainName.Value;
        return hostName;
    }

    public async Task<bool> GetIsIpv6SupportAsync()
    {
        try
        {
            var options = new LookupClientOptions
            {
                Retries = 1,
                Timeout = TimeSpan.FromSeconds(1),
                UseCache = false,
            };
            var client = new LookupClient(options);
            var response = await client.QueryServerAsync(
                new[] {
                    IPAddress.Parse(PrimaryDNS_IPV6_Ali),
                },
                IPV6_TESTDOMAIN,
                QueryType.AAAA,
                QueryClass.IN);
            if (response.Answers.AaaaRecords().Any(s =>
                s.Address.Equals(IPAddress.Parse(IPV6_TESTDOMAIN_SUCCESS))))
            {
                return true;
            }
        }
        catch
        {
        }
        return false;
    }
}