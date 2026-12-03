using System.Collections;
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.UnitTest;

/// <summary>
/// PERF18 P2：DNS 缓存上限判断不再调用 <c>ConcurrentDictionary.Count</c>
/// </summary>
/// <remarks>
/// <para>
/// <c>ConcurrentDictionary.Count</c> 要锁住全部桶再逐个统计（实测 64 / 512 / 4096 条时为
/// 2.0 / 8.2 / 16.0 µs），而 <c>CacheDnsResult</c> 每次写入前都要用它做上限判断；
/// 一次 <c>TryGetValue</c> 只要 12.6–25 ns。改为随增删维护的 Interlocked 计数。
/// </para>
/// <para>
/// 淘汰阈值（4096）与批量（256）都不变。计数与条目数的一致性由 <c>dnsCacheLock</c> 保证：
/// <c>dnsCache</c> 的每一次写入（新增 / 覆盖 / 淘汰 / 清空）都在同一个临界区里更新计数。
/// 下面除了单线程的精确断言，还并发交错 <c>ClearDnsCache</c> / <c>InvalidateDns</c> /
/// <c>CacheDnsResult</c>，断言计数不为负、不偏小、不突破上限。
/// </para>
/// <para>
/// <c>ReverseProxyConfig</c> 的三个缓存是无锁计数（每个缓存只有 <c>TryAdd</c> 一个写入点、
/// 没有 <c>Clear</c>、递减只在 <c>TryRemove</c> 成功分支），写法不同；它依赖
/// <c>YarpReverseProxyServiceImpl</c>，链接不进测试程序集。
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class PERF18DnsCacheTrimTest
{
    const int MaxDnsCacheEntries = 4096;
    const int EvictBatchSize = 256;

    static readonly FieldInfo dnsCacheField = typeof(DnsAnalysisServiceImpl)
        .GetField("dnsCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
    static readonly FieldInfo countField = typeof(DnsAnalysisServiceImpl)
        .GetField("dnsCacheCount", BindingFlags.Instance | BindingFlags.NonPublic)!;
    static readonly MethodInfo cacheDnsResultMethod = typeof(DnsAnalysisServiceImpl)
        .GetMethod("CacheDnsResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
    static readonly ConstructorInfo keyCtor = typeof(DnsAnalysisServiceImpl)
        .GetNestedType("DnsCacheKey", BindingFlags.NonPublic)!
        .GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(string), typeof(string), typeof(bool) }, null)!;

    static IDictionary GetCache(DnsAnalysisServiceImpl service) => (IDictionary)dnsCacheField.GetValue(service)!;

    static int GetCount(DnsAnalysisServiceImpl service) => (int)countField.GetValue(service)!;

    static void Cache(DnsAnalysisServiceImpl service, string host, string serverKey = "")
        => cacheDnsResultMethod.Invoke(service, new object?[]
        {
            keyCtor.Invoke(new object?[] { host, serverKey, false }),
            new[] { IPAddress.Loopback },
            300,
        });

    /// <summary>
    /// 上限内不淘汰；达到上限后每次插入先淘汰 256 条，计数与条目数始终一致
    /// </summary>
    [Test]
    public void CounterMatchesEntryCountAndThresholdStillTrims()
    {
        var service = new DnsAnalysisServiceImpl();
        var cache = GetCache(service);

        for (var i = 0; i < MaxDnsCacheEntries; i++)
            Cache(service, $"host{i}.example.com");

        Assert.Multiple(() =>
        {
            Assert.That(cache.Count, Is.EqualTo(MaxDnsCacheEntries), "达到上限前不应淘汰");
            Assert.That(GetCount(service), Is.EqualTo(MaxDnsCacheEntries), "计数必须与条目数一致");
        });

        const int Total = 5000;
        for (var i = MaxDnsCacheEntries; i < Total; i++)
            Cache(service, $"extra{i}.example.com");

        // 第 4097 次插入触发第一次淘汰：4096 - 256 + 1 = 3841；
        // 之后每 256 次插入再淘汰一次，所以 5000 次后是 3841 + ((5000 - 4097) % 256) = 3976
        var expected = MaxDnsCacheEntries - EvictBatchSize + 1 + (Total - MaxDnsCacheEntries - 1) % EvictBatchSize;
        Assert.Multiple(() =>
        {
            Assert.That(cache.Count, Is.EqualTo(expected), "淘汰阈值与批量不变");
            Assert.That(GetCount(service), Is.EqualTo(expected), "计数必须与条目数一致");
            Assert.That(cache.Count, Is.LessThanOrEqualTo(MaxDnsCacheEntries), "不得超过上限");
        });
    }

    /// <summary>
    /// 键已存在时是覆盖（条目过期后重新解析），条目数不变，不能多计
    /// </summary>
    [Test]
    public void OverwritingAnExistingKeyDoesNotChangeTheCount()
    {
        var service = new DnsAnalysisServiceImpl();
        var cache = GetCache(service);

        Cache(service, "same.example.com");
        Cache(service, "same.example.com");
        Cache(service, "same.example.com");

        Assert.Multiple(() =>
        {
            Assert.That(cache.Count, Is.EqualTo(1));
            Assert.That(GetCount(service), Is.EqualTo(1), "覆盖不能多计");
        });
    }

    /// <summary>
    /// <c>InvalidateDns</c> 与 <c>ClearDnsCache</c> 都要维护计数
    /// </summary>
    [Test]
    public void InvalidateAndClearKeepTheCounterInSync()
    {
        var service = new DnsAnalysisServiceImpl();
        var cache = GetCache(service);

        for (var i = 0; i < 10; i++)
            Cache(service, $"host{i}.example.com");
        Assert.That(GetCount(service), Is.EqualTo(10));

        service.InvalidateDns("host3.example.com");
        Assert.Multiple(() =>
        {
            Assert.That(cache.Count, Is.EqualTo(9));
            Assert.That(GetCount(service), Is.EqualTo(9));
        });

        // 同一主机在多个 DNS 服务器 / IPv6 下各有条目，InvalidateDns 要全部移除
        Cache(service, "multi.example.com", serverKey: "1.1.1.1");
        Cache(service, "multi.example.com", serverKey: "8.8.8.8");
        Assert.That(GetCount(service), Is.EqualTo(11));

        service.InvalidateDns("multi.example.com");
        Assert.Multiple(() =>
        {
            Assert.That(cache.Count, Is.EqualTo(9));
            Assert.That(GetCount(service), Is.EqualTo(9));
        });

        // 主机名不存在时不应改变计数
        service.InvalidateDns("never-cached.example.com");
        Assert.Multiple(() =>
        {
            Assert.That(cache.Count, Is.EqualTo(9));
            Assert.That(GetCount(service), Is.EqualTo(9));
        });

        service.ClearDnsCache();
        Assert.Multiple(() =>
        {
            Assert.That(cache.Count, Is.Zero);
            Assert.That(GetCount(service), Is.Zero, "清空后计数必须归零");
        });

        // 清空后重新写入仍然从 0 开始计
        Cache(service, "after-clear.example.com");
        Assert.Multiple(() =>
        {
            Assert.That(cache.Count, Is.EqualTo(1));
            Assert.That(GetCount(service), Is.EqualTo(1));
        });
    }

    /// <summary>
    /// 清空与并发移除 / 写入交错：计数不能为负，也不能比条目数少
    /// </summary>
    /// <remarks>
    /// 曾经的缺陷：<c>ClearDnsCache</c> 先把计数归零再 <c>Clear()</c>，并发的 <c>InvalidateDns</c>
    /// 只要在两步之间成功移除一条旧条目就会递减，让计数变负（偏小 → 要累积到超过上限才触发淘汰）；
    /// 同理 <c>CacheDnsResult</c> 在 <c>TryAdd</c> 失败后走索引器覆盖时，若该键被并发移除，
    /// 索引器会重新插入一条而不计数。现在这些写入都在 <c>dnsCacheLock</c> 内，计数与条目数严格一致。
    /// </remarks>
    [Test]
    public void ConcurrentClearInvalidateAndWriteKeepTheCounterExact()
    {
        for (var round = 0; round < 32; round++)
        {
            var service = new DnsAnalysisServiceImpl();
            var cache = GetCache(service);

            // 同一主机的大量条目：一次 InvalidateDns 会连续递减很多次，
            // 最容易撞上 ClearDnsCache 归零计数的窗口
            for (var i = 0; i < 256; i++)
                Cache(service, "hot.example.com", serverKey: $"10.0.0.{i}");

            using var start = new ManualResetEventSlim(false);
            var tasks = new[]
            {
                Task.Run(() => { start.Wait(); service.InvalidateDns("hot.example.com"); }),
                Task.Run(() => { start.Wait(); service.InvalidateDns("hot.example.com"); }),
                Task.Run(() => { start.Wait(); service.ClearDnsCache(); }),
                // 覆盖已存在的键：TryAdd 失败后走索引器
                Task.Run(() =>
                {
                    start.Wait();
                    for (var i = 0; i < 32; i++)
                        Cache(service, "hot.example.com", serverKey: "10.0.0.0");
                }),
                Task.Run(() =>
                {
                    start.Wait();
                    for (var i = 0; i < 32; i++)
                        Cache(service, $"w{i}.example.com");
                }),
            };
            start.Set();
            Task.WaitAll(tasks);

            Assert.Multiple(() =>
            {
                Assert.That(GetCount(service), Is.EqualTo(cache.Count), $"第 {round} 轮：计数必须与条目数一致");
                Assert.That(GetCount(service), Is.GreaterThanOrEqualTo(0), $"第 {round} 轮：计数不能为负");
                Assert.That(cache.Count, Is.LessThanOrEqualTo(MaxDnsCacheEntries), $"第 {round} 轮：不得超过上限");
            });
        }
    }

    /// <summary>
    /// 并发插入不能突破上限：上限判断、淘汰与写入在同一个临界区里
    /// </summary>
    [Test]
    public void ConcurrentWritersNeverExceedTheCap()
    {
        var service = new DnsAnalysisServiceImpl();
        var cache = GetCache(service);

        for (var i = 0; i < MaxDnsCacheEntries; i++)
            Cache(service, $"seed{i}.example.com");

        var tasks = new Task[8];
        for (var t = 0; t < tasks.Length; t++)
        {
            var offset = t * 1000;
            tasks[t] = Task.Run(() =>
            {
                for (var i = 0; i < 500; i++)
                    Cache(service, $"w{offset + i}.example.com");
            });
        }
        Task.WaitAll(tasks);

        Assert.Multiple(() =>
        {
            Assert.That(cache.Count, Is.LessThanOrEqualTo(MaxDnsCacheEntries), "并发插入不得超过上限");
            Assert.That(GetCount(service), Is.EqualTo(cache.Count), "计数必须与条目数一致");
        });
    }
}
