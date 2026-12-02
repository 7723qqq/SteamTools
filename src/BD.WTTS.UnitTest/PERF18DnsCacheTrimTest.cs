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
/// 淘汰阈值（4096）与批量（256）都不变，下面用真实的 <c>CacheDnsResult</c> /
/// <c>InvalidateDns</c> / <c>ClearDnsCache</c> 路径断言计数与字典条目数始终一致。
/// <c>ReverseProxyConfig</c> 的三个缓存是同一套写法，但它依赖 <c>YarpReverseProxyServiceImpl</c>，
/// 链接不进测试程序集，这里覆盖的是同形状的 <c>DnsAnalysisServiceImpl</c>。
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
}
