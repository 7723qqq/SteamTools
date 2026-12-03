// ReSharper disable once CheckNamespace
namespace BD.WTTS;

/// <summary>
/// PERF36 性能埋点计数器（P5 缓存键形态 / P7 脚本注入 / P9 隧道中继）
/// </summary>
/// <remarks>
/// <para>
/// <b>只统计，不改变任何行为。</b>所有写入都是 <see cref="Interlocked"/> 增减或定长数组分桶，
/// 计数方法只接收值类型参数，Release 下零分配；埋点只在原有语句之间插入，不改变任何分支与返回值。
/// </para>
/// <para>
/// <b>默认不输出任何日志。</b>读取方式：
/// <list type="bullet">
/// <item><see cref="Snapshot"/> / <see cref="Format"/>：调试器、即时窗口或单元测试里直接读；</item>
/// <item><see cref="LogSnapshot"/>：把快照写成一条 Information 日志（会出现在主进程的「代理日志」里）；</item>
/// <item>设置环境变量 <c>WTTS_PERF36_DUMP_SECONDS=N</c> 后，<see cref="AttachLogger"/> 会每 N 秒自动写一条快照日志；
/// 未设置该变量时 <see cref="AttachLogger"/> 什么都不做（不建定时器、不起线程）。</item>
/// </list>
/// </para>
/// <para>
/// 计数是进程级累加值，不随代理重启清零以外的任何事件清零；需要只观察某一段时间时先调用 <see cref="Reset"/>。
/// 读取路径（<see cref="Snapshot"/> / <see cref="Format"/> / <see cref="LogSnapshot"/>）会分配，埋点路径不会。
/// </para>
/// </remarks>
static class Perf36Counters
{
    /// <summary>
    /// 按需输出的环境变量：值为正整数时，每隔该秒数写一条快照日志
    /// </summary>
    public const string DumpIntervalSecondsEnvironmentVariable = "WTTS_PERF36_DUMP_SECONDS";

    #region P5 域名配置缓存 domainConfigCache

    static long domainLookups;
    static long domainHits;
    static long domainInserts;
    static long domainTrimChecks;
    static long domainEvictedEntries;
    static long domainHostKeyLookups;
    static long domainUrlKeyLookups;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordDomainLookup(bool urlKey)
    {
        Interlocked.Increment(ref domainLookups);
        if (urlKey)
            Interlocked.Increment(ref domainUrlKeyLookups);
        else
            Interlocked.Increment(ref domainHostKeyLookups);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordDomainHit() => Interlocked.Increment(ref domainHits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordDomainInsert() => Interlocked.Increment(ref domainInserts);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordDomainTrim(int evictedEntries)
    {
        Interlocked.Increment(ref domainTrimChecks);
        if (evictedEntries != 0)
            Interlocked.Add(ref domainEvictedEntries, evictedEntries);
    }

    #endregion

    #region P5 脚本配置缓存 scriptConfigCache

    static long scriptLookups;
    static long scriptHits;
    static long scriptInserts;
    static long scriptTrimChecks;
    static long scriptEvictedEntries;
    static long scriptHostKeyLookups;
    static long scriptUrlKeyLookups;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptLookup(bool urlKey)
    {
        Interlocked.Increment(ref scriptLookups);
        if (urlKey)
            Interlocked.Increment(ref scriptUrlKeyLookups);
        else
            Interlocked.Increment(ref scriptHostKeyLookups);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptHit() => Interlocked.Increment(ref scriptHits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptInsert() => Interlocked.Increment(ref scriptInserts);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptTrim(int evictedEntries)
    {
        Interlocked.Increment(ref scriptTrimChecks);
        if (evictedEntries != 0)
            Interlocked.Add(ref scriptEvictedEntries, evictedEntries);
    }

    #endregion

    #region P5 脚本主机匹配缓存 scriptHostMatchCache

    static long scriptHostLookups;
    static long scriptHostHits;
    static long scriptHostInserts;
    static long scriptHostTrimChecks;
    static long scriptHostEvictedEntries;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptHostLookup() => Interlocked.Increment(ref scriptHostLookups);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptHostHit() => Interlocked.Increment(ref scriptHostHits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptHostInsert() => Interlocked.Increment(ref scriptHostInserts);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptHostTrim(int evictedEntries)
    {
        Interlocked.Increment(ref scriptHostTrimChecks);
        if (evictedEntries != 0)
            Interlocked.Add(ref scriptHostEvictedEntries, evictedEntries);
    }

    #endregion

    #region P5 目标前缀缓存 destinationPrefixCache（仍然调用 ConcurrentDictionary.Count）

    static long destinationPrefixLookups;
    static long destinationPrefixHits;
    static long destinationPrefixCountCalls;
    static long destinationPrefixClears;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordDestinationPrefixLookup() => Interlocked.Increment(ref destinationPrefixLookups);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordDestinationPrefixHit() => Interlocked.Increment(ref destinationPrefixHits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordDestinationPrefixCountCall() => Interlocked.Increment(ref destinationPrefixCountCalls);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordDestinationPrefixClear() => Interlocked.Increment(ref destinationPrefixClears);

    #endregion

    #region P7 脚本注入

    /// <summary>
    /// 响应体大小分桶边界（字节）：&lt;4KB / 4–16KB / 16–64KB / 64–256KB / 256KB–1MB / 1–4MB / ≥4MB
    /// </summary>
    public static readonly string[] SizeBucketLabels = new[]
    {
        "<4KB", "4-16KB", "16-64KB", "64-256KB", "256KB-1MB", "1-4MB", ">=4MB",
    };

    static readonly long[] scriptBodySizeBuckets = new long[SizeBucketLabels.Length];
    static readonly long[] scriptDecompressedSizeBuckets = new long[SizeBucketLabels.Length];

    static long scriptBufferedResponses;
    static long scriptOversizePassthrough;
    static long scriptHandleCalls;
    static long scriptSkippedNotInjectable;
    static long scriptSkippedBrowser;
    static long scriptDecompressCalls;
    static long scriptDecompressedResponses;
    static long scriptInjected;
    static long scriptPositionNotFound;
    static long scriptInjectExceptions;
    static long scriptBodyBytes;
    static long scriptDecompressedBytes;

    /// <summary>
    /// 响应体长度 → 分桶下标（纯比较，无分配）
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetSizeBucketIndex(long length) => length switch
    {
        < 4L * 1024 => 0,
        < 16L * 1024 => 1,
        < 64L * 1024 => 2,
        < 256L * 1024 => 3,
        < 1024L * 1024 => 4,
        < 4L * 1024 * 1024 => 5,
        _ => 6,
    };

    /// <summary>
    /// 响应被整包缓冲（脚本注入候选）
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptBuffered() => Interlocked.Increment(ref scriptBufferedResponses);

    /// <summary>
    /// 响应超过 4 MB 上限，改走直通（不再注入）
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptOversizePassthrough() => Interlocked.Increment(ref scriptOversizePassthrough);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptHandleCall() => Interlocked.Increment(ref scriptHandleCalls);

    /// <summary>
    /// 缓冲后因非 GET / 非 200 / 非 text/html / 无脚本而直接回写（不进入解压）
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptSkippedNotInjectable() => Interlocked.Increment(ref scriptSkippedNotInjectable);

    /// <summary>
    /// 因「仅 Steam 内置浏览器」而直接回写
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptSkippedBrowser() => Interlocked.Increment(ref scriptSkippedBrowser);

    /// <summary>
    /// 进入整包解压 / 查找注入位置 / 重压缩这一段（峰值内存 ≈ 3× 正文）
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptDecompressCall(long bodyLength)
    {
        Interlocked.Increment(ref scriptDecompressCalls);
        Interlocked.Add(ref scriptBodyBytes, bodyLength);
        Interlocked.Increment(ref scriptBodySizeBuckets[GetSizeBucketIndex(bodyLength)]);
    }

    /// <summary>
    /// 响应带 Content-Encoding，确实做了解压
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptDecompressed(long decompressedLength)
    {
        Interlocked.Increment(ref scriptDecompressedResponses);
        Interlocked.Add(ref scriptDecompressedBytes, decompressedLength);
        Interlocked.Increment(ref scriptDecompressedSizeBuckets[GetSizeBucketIndex(decompressedLength)]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptInjected() => Interlocked.Increment(ref scriptInjected);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptPositionNotFound() => Interlocked.Increment(ref scriptPositionNotFound);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordScriptInjectException() => Interlocked.Increment(ref scriptInjectExceptions);

    #endregion

    #region P9 隧道中继

    static long relaySessions;
    static long upstreamRounds;
    static long upstreamBytes;
    static long upstreamGetMemoryBytes;
    static long downstreamRounds;
    static long downstreamBytes;
    static long downstreamSegments;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordRelaySession() => Interlocked.Increment(ref relaySessions);

    /// <summary>
    /// 上游 → 客户端方向的一次 <c>GetMemory()</c> + 读 + <c>FlushAsync()</c> 往返
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordUpstreamRound(int bytesRead, int memoryLength)
    {
        Interlocked.Increment(ref upstreamRounds);
        Interlocked.Add(ref upstreamBytes, bytesRead);
        Interlocked.Add(ref upstreamGetMemoryBytes, memoryLength);
    }

    /// <summary>
    /// 客户端 → 上游方向的一次 <c>ReadAsync()</c> 往返；<paramref name="segments"/> 是本次写出的分段数
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordDownstreamRound(long bytes, int segments)
    {
        Interlocked.Increment(ref downstreamRounds);
        Interlocked.Add(ref downstreamBytes, bytes);
        Interlocked.Add(ref downstreamSegments, segments);
    }

    #endregion

    #region 读取

    /// <summary>
    /// 读取当前全部计数（会分配，仅用于调试 / 测试 / 按需日志）
    /// </summary>
    public static Perf36Snapshot Snapshot() => new()
    {
        DomainLookups = Interlocked.Read(ref domainLookups),
        DomainHits = Interlocked.Read(ref domainHits),
        DomainInserts = Interlocked.Read(ref domainInserts),
        DomainTrimChecks = Interlocked.Read(ref domainTrimChecks),
        DomainEvictedEntries = Interlocked.Read(ref domainEvictedEntries),
        DomainHostKeyLookups = Interlocked.Read(ref domainHostKeyLookups),
        DomainUrlKeyLookups = Interlocked.Read(ref domainUrlKeyLookups),
        ScriptLookups = Interlocked.Read(ref scriptLookups),
        ScriptHits = Interlocked.Read(ref scriptHits),
        ScriptInserts = Interlocked.Read(ref scriptInserts),
        ScriptTrimChecks = Interlocked.Read(ref scriptTrimChecks),
        ScriptEvictedEntries = Interlocked.Read(ref scriptEvictedEntries),
        ScriptHostKeyLookups = Interlocked.Read(ref scriptHostKeyLookups),
        ScriptUrlKeyLookups = Interlocked.Read(ref scriptUrlKeyLookups),
        ScriptHostLookups = Interlocked.Read(ref scriptHostLookups),
        ScriptHostHits = Interlocked.Read(ref scriptHostHits),
        ScriptHostInserts = Interlocked.Read(ref scriptHostInserts),
        ScriptHostTrimChecks = Interlocked.Read(ref scriptHostTrimChecks),
        ScriptHostEvictedEntries = Interlocked.Read(ref scriptHostEvictedEntries),
        DestinationPrefixLookups = Interlocked.Read(ref destinationPrefixLookups),
        DestinationPrefixHits = Interlocked.Read(ref destinationPrefixHits),
        DestinationPrefixCountCalls = Interlocked.Read(ref destinationPrefixCountCalls),
        DestinationPrefixClears = Interlocked.Read(ref destinationPrefixClears),
        ScriptBufferedResponses = Interlocked.Read(ref scriptBufferedResponses),
        ScriptOversizePassthrough = Interlocked.Read(ref scriptOversizePassthrough),
        ScriptHandleCalls = Interlocked.Read(ref scriptHandleCalls),
        ScriptSkippedNotInjectable = Interlocked.Read(ref scriptSkippedNotInjectable),
        ScriptSkippedBrowser = Interlocked.Read(ref scriptSkippedBrowser),
        ScriptDecompressCalls = Interlocked.Read(ref scriptDecompressCalls),
        ScriptDecompressedResponses = Interlocked.Read(ref scriptDecompressedResponses),
        ScriptInjected = Interlocked.Read(ref scriptInjected),
        ScriptPositionNotFound = Interlocked.Read(ref scriptPositionNotFound),
        ScriptInjectExceptions = Interlocked.Read(ref scriptInjectExceptions),
        ScriptBodyBytes = Interlocked.Read(ref scriptBodyBytes),
        ScriptDecompressedBytes = Interlocked.Read(ref scriptDecompressedBytes),
        ScriptBodySizeBuckets = ReadBuckets(scriptBodySizeBuckets),
        ScriptDecompressedSizeBuckets = ReadBuckets(scriptDecompressedSizeBuckets),
        RelaySessions = Interlocked.Read(ref relaySessions),
        UpstreamRounds = Interlocked.Read(ref upstreamRounds),
        UpstreamBytes = Interlocked.Read(ref upstreamBytes),
        UpstreamGetMemoryBytes = Interlocked.Read(ref upstreamGetMemoryBytes),
        DownstreamRounds = Interlocked.Read(ref downstreamRounds),
        DownstreamBytes = Interlocked.Read(ref downstreamBytes),
        DownstreamSegments = Interlocked.Read(ref downstreamSegments),
    };

    static long[] ReadBuckets(long[] buckets)
    {
        var copy = new long[buckets.Length];
        for (var i = 0; i < buckets.Length; i++)
            copy[i] = Interlocked.Read(ref buckets[i]);
        return copy;
    }

    /// <summary>
    /// 当前计数的可读文本（会分配，仅用于调试 / 按需日志）
    /// </summary>
    public static string Format() => Snapshot().ToString();

    /// <summary>
    /// 把当前计数写成一条 Information 日志；默认没有任何调用方，只有显式调用才输出
    /// </summary>
    public static void LogSnapshot(ILogger logger)
    {
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("{Perf36}", Format());
    }

    /// <summary>
    /// 全部计数归零（用于只观察某一段时间；不改变任何代理行为）
    /// </summary>
    public static void Reset()
    {
        Interlocked.Exchange(ref domainLookups, 0);
        Interlocked.Exchange(ref domainHits, 0);
        Interlocked.Exchange(ref domainInserts, 0);
        Interlocked.Exchange(ref domainTrimChecks, 0);
        Interlocked.Exchange(ref domainEvictedEntries, 0);
        Interlocked.Exchange(ref domainHostKeyLookups, 0);
        Interlocked.Exchange(ref domainUrlKeyLookups, 0);
        Interlocked.Exchange(ref scriptLookups, 0);
        Interlocked.Exchange(ref scriptHits, 0);
        Interlocked.Exchange(ref scriptInserts, 0);
        Interlocked.Exchange(ref scriptTrimChecks, 0);
        Interlocked.Exchange(ref scriptEvictedEntries, 0);
        Interlocked.Exchange(ref scriptHostKeyLookups, 0);
        Interlocked.Exchange(ref scriptUrlKeyLookups, 0);
        Interlocked.Exchange(ref scriptHostLookups, 0);
        Interlocked.Exchange(ref scriptHostHits, 0);
        Interlocked.Exchange(ref scriptHostInserts, 0);
        Interlocked.Exchange(ref scriptHostTrimChecks, 0);
        Interlocked.Exchange(ref scriptHostEvictedEntries, 0);
        Interlocked.Exchange(ref destinationPrefixLookups, 0);
        Interlocked.Exchange(ref destinationPrefixHits, 0);
        Interlocked.Exchange(ref destinationPrefixCountCalls, 0);
        Interlocked.Exchange(ref destinationPrefixClears, 0);
        Interlocked.Exchange(ref scriptBufferedResponses, 0);
        Interlocked.Exchange(ref scriptOversizePassthrough, 0);
        Interlocked.Exchange(ref scriptHandleCalls, 0);
        Interlocked.Exchange(ref scriptSkippedNotInjectable, 0);
        Interlocked.Exchange(ref scriptSkippedBrowser, 0);
        Interlocked.Exchange(ref scriptDecompressCalls, 0);
        Interlocked.Exchange(ref scriptDecompressedResponses, 0);
        Interlocked.Exchange(ref scriptInjected, 0);
        Interlocked.Exchange(ref scriptPositionNotFound, 0);
        Interlocked.Exchange(ref scriptInjectExceptions, 0);
        Interlocked.Exchange(ref scriptBodyBytes, 0);
        Interlocked.Exchange(ref scriptDecompressedBytes, 0);
        for (var i = 0; i < scriptBodySizeBuckets.Length; i++)
        {
            Interlocked.Exchange(ref scriptBodySizeBuckets[i], 0);
            Interlocked.Exchange(ref scriptDecompressedSizeBuckets[i], 0);
        }
        Interlocked.Exchange(ref relaySessions, 0);
        Interlocked.Exchange(ref upstreamRounds, 0);
        Interlocked.Exchange(ref upstreamBytes, 0);
        Interlocked.Exchange(ref upstreamGetMemoryBytes, 0);
        Interlocked.Exchange(ref downstreamRounds, 0);
        Interlocked.Exchange(ref downstreamBytes, 0);
        Interlocked.Exchange(ref downstreamSegments, 0);
    }

    #endregion

    #region 按需输出（默认关闭）

    static ILogger? dumpLogger;
    static Timer? dumpTimer;
    static readonly int dumpIntervalSeconds = ReadDumpIntervalSeconds();

    static int ReadDumpIntervalSeconds()
    {
        try
        {
            var value = Environment.GetEnvironmentVariable(DumpIntervalSecondsEnvironmentVariable);
            return int.TryParse(value, out var seconds) && seconds > 0 ? seconds : 0;
        }
        catch
        {
            // 读环境变量失败不应影响代理启动，按关闭处理
            return 0;
        }
    }

    /// <summary>
    /// 绑定日志器；仅当设置了 <see cref="DumpIntervalSecondsEnvironmentVariable"/> 时才启动定时输出。
    /// 未设置时本方法只记录日志器引用，不创建定时器、不启动线程、不输出任何内容。
    /// </summary>
    public static void AttachLogger(ILogger logger)
    {
        if (Interlocked.CompareExchange(ref dumpLogger, logger, null) != null)
            return;

        if (dumpIntervalSeconds <= 0)
            return;

        dumpTimer = new Timer(static _ =>
        {
            try
            {
                var logger = dumpLogger;
                if (logger != null)
                    LogSnapshot(logger);
            }
            catch
            {
                // 定时回调里的异常会终止进程，输出失败必须吞掉
            }
        }, null, TimeSpan.FromSeconds(dumpIntervalSeconds), TimeSpan.FromSeconds(dumpIntervalSeconds));
    }

    #endregion
}

/// <summary>
/// <see cref="Perf36Counters"/> 某一时刻的计数快照（读取时分配）
/// </summary>
sealed class Perf36Snapshot
{
    #region P5

    public long DomainLookups { get; init; }
    public long DomainHits { get; init; }
    public long DomainInserts { get; init; }
    public long DomainTrimChecks { get; init; }
    public long DomainEvictedEntries { get; init; }
    public long DomainHostKeyLookups { get; init; }
    public long DomainUrlKeyLookups { get; init; }

    public long ScriptLookups { get; init; }
    public long ScriptHits { get; init; }
    public long ScriptInserts { get; init; }
    public long ScriptTrimChecks { get; init; }
    public long ScriptEvictedEntries { get; init; }
    public long ScriptHostKeyLookups { get; init; }
    public long ScriptUrlKeyLookups { get; init; }

    public long ScriptHostLookups { get; init; }
    public long ScriptHostHits { get; init; }
    public long ScriptHostInserts { get; init; }
    public long ScriptHostTrimChecks { get; init; }
    public long ScriptHostEvictedEntries { get; init; }

    public long DestinationPrefixLookups { get; init; }
    public long DestinationPrefixHits { get; init; }
    public long DestinationPrefixCountCalls { get; init; }
    public long DestinationPrefixClears { get; init; }

    #endregion

    #region P7

    public long ScriptBufferedResponses { get; init; }
    public long ScriptOversizePassthrough { get; init; }
    public long ScriptHandleCalls { get; init; }
    public long ScriptSkippedNotInjectable { get; init; }
    public long ScriptSkippedBrowser { get; init; }
    public long ScriptDecompressCalls { get; init; }
    public long ScriptDecompressedResponses { get; init; }
    public long ScriptInjected { get; init; }
    public long ScriptPositionNotFound { get; init; }
    public long ScriptInjectExceptions { get; init; }
    public long ScriptBodyBytes { get; init; }
    public long ScriptDecompressedBytes { get; init; }
    public long[] ScriptBodySizeBuckets { get; init; } = Array.Empty<long>();
    public long[] ScriptDecompressedSizeBuckets { get; init; } = Array.Empty<long>();

    #endregion

    #region P9

    public long RelaySessions { get; init; }
    public long UpstreamRounds { get; init; }
    public long UpstreamBytes { get; init; }
    public long UpstreamGetMemoryBytes { get; init; }
    public long DownstreamRounds { get; init; }
    public long DownstreamBytes { get; init; }
    public long DownstreamSegments { get; init; }

    #endregion

    public double DomainHitRate => Ratio(DomainHits, DomainLookups);

    public double ScriptHitRate => Ratio(ScriptHits, ScriptLookups);

    public double ScriptHostHitRate => Ratio(ScriptHostHits, ScriptHostLookups);

    /// <summary>
    /// 注入命中率：找到注入位置并写出的响应 / 进入解压的响应
    /// </summary>
    public double ScriptInjectHitRate => Ratio(ScriptInjected, ScriptDecompressCalls);

    /// <summary>
    /// 未找到注入位置的比率：/ 进入解压的响应
    /// </summary>
    public double ScriptPositionNotFoundRate => Ratio(ScriptPositionNotFound, ScriptDecompressCalls);

    /// <summary>
    /// 整包缓冲的响应里真正进入解压（3× 内存）的比例
    /// </summary>
    public double ScriptDecompressRate => Ratio(ScriptDecompressCalls, ScriptBufferedResponses);

    /// <summary>
    /// 上游 → 客户端方向每次 <c>GetMemory()</c> 往返实际读到的平均字节数
    /// </summary>
    public double UpstreamBytesPerRound => Ratio(UpstreamBytes, UpstreamRounds);

    /// <summary>
    /// 上游 → 客户端方向 <c>GetMemory()</c> 返回的平均缓冲长度
    /// </summary>
    public double UpstreamGetMemoryBytesPerRound => Ratio(UpstreamGetMemoryBytes, UpstreamRounds);

    static double Ratio(long part, long total) => total <= 0 ? 0d : (double)part / total;

    public override string ToString()
    {
        var sb = new StringBuilder(1024);
        AppendLine(sb, "P5 domainConfigCache", $"lookups={DomainLookups} hits={DomainHits} ({Percent(DomainHitRate)}) inserts={DomainInserts} trimChecks={DomainTrimChecks} evicted={DomainEvictedEntries} hostKey={DomainHostKeyLookups} urlKey={DomainUrlKeyLookups}");
        AppendLine(sb, "P5 scriptConfigCache", $"lookups={ScriptLookups} hits={ScriptHits} ({Percent(ScriptHitRate)}) inserts={ScriptInserts} trimChecks={ScriptTrimChecks} evicted={ScriptEvictedEntries} hostKey={ScriptHostKeyLookups} urlKey={ScriptUrlKeyLookups}");
        AppendLine(sb, "P5 scriptHostMatchCache", $"lookups={ScriptHostLookups} hits={ScriptHostHits} ({Percent(ScriptHostHitRate)}) inserts={ScriptHostInserts} trimChecks={ScriptHostTrimChecks} evicted={ScriptHostEvictedEntries}");
        AppendLine(sb, "P5 destinationPrefixCache", $"lookups={DestinationPrefixLookups} hits={DestinationPrefixHits} countCalls={DestinationPrefixCountCalls} clears={DestinationPrefixClears}");
        AppendLine(sb, "P7 scriptInject", $"buffered={ScriptBufferedResponses} oversize={ScriptOversizePassthrough} handleCalls={ScriptHandleCalls} skippedNotInjectable={ScriptSkippedNotInjectable} skippedBrowser={ScriptSkippedBrowser} decompressCalls={ScriptDecompressCalls} ({Percent(ScriptDecompressRate)}) decompressed={ScriptDecompressedResponses} injected={ScriptInjected} ({Percent(ScriptInjectHitRate)}) positionNotFound={ScriptPositionNotFound} ({Percent(ScriptPositionNotFoundRate)}) exceptions={ScriptInjectExceptions} bodyBytes={ScriptBodyBytes} decompressedBytes={ScriptDecompressedBytes}");
        AppendLine(sb, "P7 body size", FormatBuckets(ScriptBodySizeBuckets));
        AppendLine(sb, "P7 decompressed size", FormatBuckets(ScriptDecompressedSizeBuckets));
        AppendLine(sb, "P9 relay", $"sessions={RelaySessions} upstreamRounds={UpstreamRounds} upstreamBytes={UpstreamBytes} bytesPerRound={UpstreamBytesPerRound:F1} getMemoryPerRound={UpstreamGetMemoryBytesPerRound:F1} downstreamRounds={DownstreamRounds} downstreamBytes={DownstreamBytes} downstreamSegments={DownstreamSegments}");
        return sb.ToString();

        static void AppendLine(StringBuilder sb, string name, string value)
        {
            sb.Append("[PERF36] ").Append(name).Append(": ").Append(value).AppendLine();
        }

        static string Percent(double ratio) => (ratio * 100d).ToString("F1", CultureInfo.InvariantCulture) + "%";

        static string FormatBuckets(long[] buckets)
        {
            if (buckets.Length == 0)
                return "(none)";
            var labels = Perf36Counters.SizeBucketLabels;
            var sb = new StringBuilder();
            for (var i = 0; i < buckets.Length; i++)
            {
                if (i != 0)
                    sb.Append(' ');
                sb.Append(labels[i]).Append('=').Append(buckets[i].ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
