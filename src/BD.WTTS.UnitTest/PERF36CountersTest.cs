using BD.WTTS;

namespace BD.WTTS.UnitTest;

/// <summary>
/// PERF36 埋点计数器的运行时单测
/// </summary>
/// <remarks>
/// <para>
/// 计数器本体通过 <c>CompileLinks.PERF36.props</c> 链接进测试程序集（<c>Steam++.Accelerator</c> 是独立 Exe，
/// 测试工程既没有它的 ProjectReference 也没有 InternalsVisibleTo）。
/// </para>
/// <para>
/// 计数器是进程级静态状态，且生产代码（<c>ReverseProxyConfig</c> / <c>HttpReverseProxyMiddleware</c> /
/// <c>TunnelRelayHelper</c>）都没有链接进测试程序集，所以本程序集里只有这里的用例会写这些计数器；
/// 每个用例前后都 <see cref="Perf36Counters.Reset"/>，并标记 <see cref="NonParallelizableAttribute"/>。
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class PERF36CountersTest
{
    [SetUp]
    public void SetUp() => Perf36Counters.Reset();

    [TearDown]
    public void TearDown() => Perf36Counters.Reset();

    static void RecordEverything()
    {
        Perf36Counters.RecordDomainLookup(urlKey: true);
        Perf36Counters.RecordDomainLookup(urlKey: false);
        Perf36Counters.RecordDomainHit();
        Perf36Counters.RecordDomainInsert();
        Perf36Counters.RecordDomainTrim(0);
        Perf36Counters.RecordDomainTrim(3);

        Perf36Counters.RecordScriptLookup(urlKey: true);
        Perf36Counters.RecordScriptLookup(urlKey: false);
        Perf36Counters.RecordScriptHit();
        Perf36Counters.RecordScriptInsert();
        Perf36Counters.RecordScriptTrim(0);
        Perf36Counters.RecordScriptTrim(5);

        Perf36Counters.RecordScriptHostLookup();
        Perf36Counters.RecordScriptHostHit();
        Perf36Counters.RecordScriptHostInsert();
        Perf36Counters.RecordScriptHostTrim(0);
        Perf36Counters.RecordScriptHostTrim(7);

        Perf36Counters.RecordDestinationPrefixLookup();
        Perf36Counters.RecordDestinationPrefixHit();
        Perf36Counters.RecordDestinationPrefixCountCall();
        Perf36Counters.RecordDestinationPrefixClear();

        Perf36Counters.RecordScriptBuffered();
        Perf36Counters.RecordScriptOversizePassthrough();
        Perf36Counters.RecordScriptHandleCall();
        Perf36Counters.RecordScriptSkippedNotInjectable();
        Perf36Counters.RecordScriptSkippedBrowser();
        Perf36Counters.RecordScriptDecompressCall(1024);
        Perf36Counters.RecordScriptDecompressed(4096);
        Perf36Counters.RecordScriptInjected();
        Perf36Counters.RecordScriptPositionNotFound();
        Perf36Counters.RecordScriptInjectException();

        Perf36Counters.RecordRelaySession();
        Perf36Counters.RecordUpstreamRound(bytesRead: 4096, memoryLength: 4096);
        Perf36Counters.RecordDownstreamRound(bytes: 2048, segments: 2);
    }

    /// <summary>
    /// 埋点路径不得分配：预热（首次调用会 JIT）后测当前线程分配量，必须为 0
    /// </summary>
    [Test]
    public void RecordingDoesNotAllocate()
    {
        for (var i = 0; i < 2000; i++)
            RecordEverything();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 2000; i++)
            RecordEverything();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(allocated, Is.Zero, "埋点路径在 Release 下不得引入分配");
    }

    /// <summary>
    /// <see cref="Perf36Counters.Reset"/> 必须把每一个计数与分桶都清零
    /// </summary>
    [Test]
    public void ResetClearsEveryCounterAndBucket()
    {
        RecordEverything();
        var dirty = Perf36Counters.Snapshot();
        Assert.That(dirty.DomainLookups, Is.EqualTo(2), "前提：Reset 之前确实有计数");

        Perf36Counters.Reset();

        var snapshot = Perf36Counters.Snapshot();
        var properties = typeof(Perf36Snapshot).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Assert.That(properties, Is.Not.Empty);

        Assert.Multiple(() =>
        {
            foreach (var property in properties)
            {
                var value = property.GetValue(snapshot);
                switch (value)
                {
                    case long number:
                        Assert.That(number, Is.Zero, $"{property.Name} 未清零");
                        break;
                    case double ratio:
                        Assert.That(ratio, Is.Zero, $"{property.Name} 未清零");
                        break;
                    case long[] buckets:
                        Assert.That(buckets, Is.All.Zero, $"{property.Name} 未清零");
                        break;
                    default:
                        Assert.Fail($"{property.Name} 的类型 {value?.GetType()} 未被覆盖");
                        break;
                }
            }
        });
    }

    /// <summary>
    /// P5：域名配置缓存的键形态必须分开统计（host 键 vs 完整 URL 键）
    /// </summary>
    [Test]
    public void DomainLookupsSeparateHostKeysFromUrlKeys()
    {
        Perf36Counters.RecordDomainLookup(urlKey: true);
        Perf36Counters.RecordDomainLookup(urlKey: true);
        Perf36Counters.RecordDomainLookup(urlKey: true);
        Perf36Counters.RecordDomainLookup(urlKey: false);
        Perf36Counters.RecordDomainLookup(urlKey: false);

        var snapshot = Perf36Counters.Snapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.DomainLookups, Is.EqualTo(5));
            Assert.That(snapshot.DomainUrlKeyLookups, Is.EqualTo(3));
            Assert.That(snapshot.DomainHostKeyLookups, Is.EqualTo(2));
            Assert.That(snapshot.DomainHostKeyLookups + snapshot.DomainUrlKeyLookups, Is.EqualTo(snapshot.DomainLookups));
        });
    }

    /// <summary>
    /// P5：命中 / 插入 / 淘汰互不串扰，淘汰为 0 时只记一次上限检查
    /// </summary>
    [Test]
    public void HitsInsertsAndEvictionsAreCountedPerCache()
    {
        Perf36Counters.RecordDomainLookup(urlKey: false);
        Perf36Counters.RecordDomainHit();
        Perf36Counters.RecordDomainHit();
        Perf36Counters.RecordDomainInsert();
        Perf36Counters.RecordDomainTrim(0);
        Perf36Counters.RecordDomainTrim(256);

        Perf36Counters.RecordScriptLookup(urlKey: true);
        Perf36Counters.RecordScriptHit();
        Perf36Counters.RecordScriptInsert();
        Perf36Counters.RecordScriptInsert();
        Perf36Counters.RecordScriptTrim(0);
        Perf36Counters.RecordScriptTrim(0);
        Perf36Counters.RecordScriptTrim(128);

        Perf36Counters.RecordScriptHostLookup();
        Perf36Counters.RecordScriptHostHit();
        Perf36Counters.RecordScriptHostInsert();
        Perf36Counters.RecordScriptHostTrim(64);

        Perf36Counters.RecordDestinationPrefixLookup();
        Perf36Counters.RecordDestinationPrefixLookup();
        Perf36Counters.RecordDestinationPrefixHit();
        Perf36Counters.RecordDestinationPrefixCountCall();
        Perf36Counters.RecordDestinationPrefixClear();

        var snapshot = Perf36Counters.Snapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.DomainHits, Is.EqualTo(2));
            Assert.That(snapshot.DomainInserts, Is.EqualTo(1));
            Assert.That(snapshot.DomainTrimChecks, Is.EqualTo(2), "每次插入前都会做一次上限检查");
            Assert.That(snapshot.DomainEvictedEntries, Is.EqualTo(256), "未淘汰的检查不能计入淘汰数");

            Assert.That(snapshot.ScriptLookups, Is.EqualTo(1));
            Assert.That(snapshot.ScriptHits, Is.EqualTo(1));
            Assert.That(snapshot.ScriptInserts, Is.EqualTo(2));
            Assert.That(snapshot.ScriptTrimChecks, Is.EqualTo(3));
            Assert.That(snapshot.ScriptEvictedEntries, Is.EqualTo(128));
            Assert.That(snapshot.ScriptUrlKeyLookups, Is.EqualTo(1));
            Assert.That(snapshot.ScriptHostKeyLookups, Is.Zero);

            Assert.That(snapshot.ScriptHostLookups, Is.EqualTo(1));
            Assert.That(snapshot.ScriptHostHits, Is.EqualTo(1));
            Assert.That(snapshot.ScriptHostInserts, Is.EqualTo(1));
            Assert.That(snapshot.ScriptHostTrimChecks, Is.EqualTo(1));
            Assert.That(snapshot.ScriptHostEvictedEntries, Is.EqualTo(64));

            Assert.That(snapshot.DestinationPrefixLookups, Is.EqualTo(2));
            Assert.That(snapshot.DestinationPrefixHits, Is.EqualTo(1));
            Assert.That(snapshot.DestinationPrefixCountCalls, Is.EqualTo(1));
            Assert.That(snapshot.DestinationPrefixClears, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// P7：响应体大小分桶边界
    /// </summary>
    [TestCase(0L, 0)]
    [TestCase(1L, 0)]
    [TestCase(4095L, 0)]
    [TestCase(4096L, 1)]
    [TestCase(16383L, 1)]
    [TestCase(16384L, 2)]
    [TestCase(65535L, 2)]
    [TestCase(65536L, 3)]
    [TestCase(262143L, 3)]
    [TestCase(262144L, 4)]
    [TestCase(1048575L, 4)]
    [TestCase(1048576L, 5)]
    [TestCase(4194303L, 5)]
    [TestCase(4194304L, 6)]
    [TestCase(long.MaxValue, 6)]
    public void SizeBucketBoundariesAreExact(long length, int expected)
    {
        Assert.That(Perf36Counters.GetSizeBucketIndex(length), Is.EqualTo(expected));
    }

    /// <summary>
    /// P7：每个分桶下标都必须有标签，且与分桶数组长度一致
    /// </summary>
    [Test]
    public void SizeBucketLabelsCoverEveryBucket()
    {
        // 每个分桶的代表性长度（分桶边界值）
        long[] representatives = [0, 4096, 16384, 65536, 262144, 1048576, 4194304];

        var labels = Perf36Counters.SizeBucketLabels;
        var snapshot = Perf36Counters.Snapshot();

        Assert.Multiple(() =>
        {
            Assert.That(labels, Has.Length.EqualTo(representatives.Length));
            Assert.That(snapshot.ScriptBodySizeBuckets, Has.Length.EqualTo(labels.Length));
            Assert.That(snapshot.ScriptDecompressedSizeBuckets, Has.Length.EqualTo(labels.Length));

            for (var i = 0; i < labels.Length; i++)
            {
                Assert.That(labels[i], Is.Not.Null.And.Not.Empty, $"第 {i} 个分桶缺少标签");
                Assert.That(Perf36Counters.GetSizeBucketIndex(representatives[i]), Is.EqualTo(i),
                    $"标签 {labels[i]} 与分桶下标 {i} 不对应");
            }
        });
    }

    /// <summary>
    /// P7：进入解压的响应记录缓冲长度与分桶；解压后记录解压长度与分桶
    /// </summary>
    [Test]
    public void ScriptDecompressionRecordsBytesAndBuckets()
    {
        Perf36Counters.RecordScriptDecompressCall(5000);      // 4-16KB
        Perf36Counters.RecordScriptDecompressCall(300_000);   // 256KB-1MB
        Perf36Counters.RecordScriptDecompressed(70_000);      // 64-256KB

        var snapshot = Perf36Counters.Snapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.ScriptDecompressCalls, Is.EqualTo(2));
            Assert.That(snapshot.ScriptBodyBytes, Is.EqualTo(305_000));
            Assert.That(snapshot.ScriptBodySizeBuckets[1], Is.EqualTo(1));
            Assert.That(snapshot.ScriptBodySizeBuckets[4], Is.EqualTo(1));
            Assert.That(snapshot.ScriptBodySizeBuckets.Sum(), Is.EqualTo(2), "分桶总数必须等于进入解压的响应数");

            Assert.That(snapshot.ScriptDecompressedResponses, Is.EqualTo(1));
            Assert.That(snapshot.ScriptDecompressedBytes, Is.EqualTo(70_000));
            Assert.That(snapshot.ScriptDecompressedSizeBuckets[3], Is.EqualTo(1));
            Assert.That(snapshot.ScriptDecompressedSizeBuckets.Sum(), Is.EqualTo(1));
        });
    }

    /// <summary>
    /// P7：注入命中率 / 未找到比率 / 进入解压比率都由计数推导，且与手算一致
    /// </summary>
    [Test]
    public void ScriptInjectRatesAreDerivedFromTheCounters()
    {
        Perf36Counters.RecordScriptBuffered();
        Perf36Counters.RecordScriptBuffered();
        Perf36Counters.RecordScriptBuffered();
        Perf36Counters.RecordScriptBuffered();

        Perf36Counters.RecordScriptDecompressCall(1000);
        Perf36Counters.RecordScriptDecompressCall(1000);
        Perf36Counters.RecordScriptInjected();
        Perf36Counters.RecordScriptPositionNotFound();

        var snapshot = Perf36Counters.Snapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.ScriptInjectHitRate, Is.EqualTo(0.5d).Within(1e-9));
            Assert.That(snapshot.ScriptPositionNotFoundRate, Is.EqualTo(0.5d).Within(1e-9));
            Assert.That(snapshot.ScriptDecompressRate, Is.EqualTo(0.5d).Within(1e-9));
            Assert.That(snapshot.ScriptInjectHitRate + snapshot.ScriptPositionNotFoundRate, Is.EqualTo(1d).Within(1e-9));
        });
    }

    /// <summary>
    /// P9：隧道中继的会话数、往返次数、字节数与 GetMemory 缓冲长度
    /// </summary>
    [Test]
    public void RelayCountersTrackRoundsBytesAndBufferLength()
    {
        Perf36Counters.RecordRelaySession();
        Perf36Counters.RecordRelaySession();

        Perf36Counters.RecordUpstreamRound(bytesRead: 4096, memoryLength: 4096);
        Perf36Counters.RecordUpstreamRound(bytesRead: 1024, memoryLength: 4096);

        Perf36Counters.RecordDownstreamRound(bytes: 2048, segments: 1);
        Perf36Counters.RecordDownstreamRound(bytes: 512, segments: 3);

        var snapshot = Perf36Counters.Snapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.RelaySessions, Is.EqualTo(2));
            Assert.That(snapshot.UpstreamRounds, Is.EqualTo(2));
            Assert.That(snapshot.UpstreamBytes, Is.EqualTo(5120));
            Assert.That(snapshot.UpstreamGetMemoryBytes, Is.EqualTo(8192));
            Assert.That(snapshot.UpstreamBytesPerRound, Is.EqualTo(2560d).Within(1e-9));
            Assert.That(snapshot.UpstreamGetMemoryBytesPerRound, Is.EqualTo(4096d).Within(1e-9));

            Assert.That(snapshot.DownstreamRounds, Is.EqualTo(2));
            Assert.That(snapshot.DownstreamBytes, Is.EqualTo(2560));
            Assert.That(snapshot.DownstreamSegments, Is.EqualTo(4));
        });
    }

    /// <summary>
    /// 没有任何计数时比率必须是 0，而不是 NaN / Infinity
    /// </summary>
    [Test]
    public void RatiosAreZeroWhenNothingWasRecorded()
    {
        var snapshot = Perf36Counters.Snapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.DomainHitRate, Is.Zero);
            Assert.That(snapshot.ScriptHitRate, Is.Zero);
            Assert.That(snapshot.ScriptHostHitRate, Is.Zero);
            Assert.That(snapshot.ScriptInjectHitRate, Is.Zero);
            Assert.That(snapshot.ScriptPositionNotFoundRate, Is.Zero);
            Assert.That(snapshot.ScriptDecompressRate, Is.Zero);
            Assert.That(snapshot.UpstreamBytesPerRound, Is.Zero);
            Assert.That(snapshot.UpstreamGetMemoryBytesPerRound, Is.Zero);
        });
    }

    /// <summary>
    /// <see cref="Perf36Counters.Format"/> 必须覆盖三组埋点与全部分桶标签
    /// </summary>
    [Test]
    public void FormatCoversEverySectionAndBucketLabel()
    {
        RecordEverything();
        var text = Perf36Counters.Format();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("P5 domainConfigCache"));
            Assert.That(text, Does.Contain("P5 scriptConfigCache"));
            Assert.That(text, Does.Contain("P5 scriptHostMatchCache"));
            Assert.That(text, Does.Contain("P5 destinationPrefixCache"));
            Assert.That(text, Does.Contain("P7 scriptInject"));
            Assert.That(text, Does.Contain("P7 body size"));
            Assert.That(text, Does.Contain("P7 decompressed size"));
            Assert.That(text, Does.Contain("P9 relay"));
            foreach (var label in Perf36Counters.SizeBucketLabels)
                Assert.That(text, Does.Contain(label));
            Assert.That(text, Does.Contain("lookups=2"), "domainConfigCache 的查找数应出现在文本里");
        });
    }

    /// <summary>
    /// 默认不输出：日志级别被过滤时 <see cref="Perf36Counters.LogSnapshot"/> 不写任何条目
    /// </summary>
    [Test]
    public void LogSnapshotWritesNothingWhenInformationIsDisabled()
    {
        var logger = new CapturingLogger { InformationEnabled = false };
        RecordEverything();

        Perf36Counters.LogSnapshot(logger);

        Assert.That(logger.Entries, Is.Empty);
    }

    /// <summary>
    /// 按需输出：显式调用且级别开启时只写一条 Information
    /// </summary>
    [Test]
    public void LogSnapshotWritesExactlyOneInformationEntryWhenEnabled()
    {
        var logger = new CapturingLogger { InformationEnabled = true };
        RecordEverything();

        Perf36Counters.LogSnapshot(logger);

        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries, Has.Count.EqualTo(1));
            Assert.That(logger.Entries[0].Level, Is.EqualTo(LogLevel.Information));
            Assert.That(logger.Entries[0].Message, Does.Contain("P9 relay"));
        });
    }

    /// <summary>
    /// 默认不启动定时输出：只有设置了 <c>WTTS_PERF36_DUMP_SECONDS</c> 才会建定时器
    /// </summary>
    [Test]
    public void AttachLoggerOnlyStartsTheTimerWhenTheEnvironmentVariableIsSet()
    {
        var interval = (int)typeof(Perf36Counters)
            .GetField("dumpIntervalSeconds", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;
        var expected = int.TryParse(
            Environment.GetEnvironmentVariable(Perf36Counters.DumpIntervalSecondsEnvironmentVariable),
            out var seconds) && seconds > 0 ? seconds : 0;

        Assert.That(interval, Is.EqualTo(expected), "间隔必须只在启动时从环境变量读一次");

        Perf36Counters.AttachLogger(new CapturingLogger());

        var timer = typeof(Perf36Counters)
            .GetField("dumpTimer", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null);

        if (interval <= 0)
            Assert.That(timer, Is.Null, "未设置环境变量时不得启动定时输出（默认必须完全静默）");
        else
            Assert.That(timer, Is.Not.Null, "设置了环境变量时应启动定时输出");
    }

    sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public bool InformationEnabled { get; set; } = true;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.Information || InformationEnabled;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }
}
