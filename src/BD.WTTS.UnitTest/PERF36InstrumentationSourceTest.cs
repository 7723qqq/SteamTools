namespace BD.WTTS.UnitTest;

/// <summary>
/// PERF36 埋点调用点的源码守卫
/// </summary>
/// <remarks>
/// <para>
/// 计数器本体由 <see cref="PERF36CountersTest"/> 做运行时断言，但三处生产调用点
/// （<c>ReverseProxyConfig</c> / <c>HttpReverseProxyMiddleware</c> / <c>TunnelRelayHelper</c>）
/// 依赖 <c>YarpReverseProxyServiceImpl</c>、Kestrel 连接与 HTTP 转发器，链接不进测试程序集，
/// 也没有可在单测里驱动的入口。因此这里锁定源码里必须存在的埋点调用，防止埋点被后续改动悄悄删掉，
/// 同时守住「本轮只加埋点、不做 P5/P7/P9 重构」与「不回退 M18 已合并优化」这两条边界。
/// </para>
/// </remarks>
public sealed class PERF36InstrumentationSourceTest
{
    static string ReadSource(params string[] relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(relativePath));
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {string.Join('/', relativePath)}。");
    }

    static readonly string[] ReverseProxyConfigSource =
    [
        "src", "BD.WTTS.Client.Plugins.Accelerator.ReverseProxy", "Models", "ReverseProxyConfig.cs",
    ];

    static readonly string[] MiddlewareSource =
    [
        "src", "BD.WTTS.Client.Plugins.Accelerator.ReverseProxy", "Services.Implementation", "HttpServer", "Middleware", "HttpReverseProxyMiddleware.cs",
    ];

    static readonly string[] TunnelRelaySource =
    [
        "src", "BD.WTTS.Client.Plugins.Accelerator.ReverseProxy", "Services.Implementation", "HttpServer", "Middleware", "TunnelRelayHelper.cs",
    ];

    /// <summary>
    /// P5：三个缓存的查找 / 命中 / 插入 / 淘汰与键形态都必须有埋点
    /// </summary>
    [Test]
    public void ReverseProxyConfigKeepsEveryCacheInstrumented()
    {
        var source = ReadSource(ReverseProxyConfigSource);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("Perf36Counters.RecordDomainLookup(urlKey: false)"), "按主机查找的键形态未统计");
            Assert.That(source, Does.Contain("Perf36Counters.RecordDomainLookup(urlKey: hasPathPattern)"), "按 URL 查找的键形态未统计");
            Assert.That(source, Does.Contain("Perf36Counters.RecordDomainHit()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordDomainInsert()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordDomainTrim("));

            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptLookup(IsUrlShapedKey(domain))"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptLookup(IsUrlShapedKey(url))"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptHit()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptInsert()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptTrim("));

            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptHostLookup()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptHostHit()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptHostInsert()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptHostTrim("));

            Assert.That(source, Does.Contain("static bool IsUrlShapedKey(string key)"));
        });
    }

    /// <summary>
    /// M18 已把三个缓存的上限判断从 <c>ConcurrentDictionary.Count</c> 换成随增删维护的计数，不得回退
    /// </summary>
    [Test]
    public void CacheTrimmingStillAvoidsConcurrentDictionaryCount()
    {
        var source = ReadSource(ReverseProxyConfigSource);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("domainConfigCache.Count"), "域名配置缓存又回到 Count 上限判断");
            Assert.That(source, Does.Not.Contain("scriptConfigCache.Count"), "脚本配置缓存又回到 Count 上限判断");
            Assert.That(source, Does.Not.Contain("scriptHostMatchCache.Count"), "脚本主机缓存又回到 Count 上限判断");
            Assert.That(source, Does.Contain("Volatile.Read(ref count) < max"), "淘汰阈值判断被改动");
            Assert.That(source, Does.Contain("Interlocked.Decrement(ref count)"));
        });
    }

    /// <summary>
    /// P7：缓冲 / 跳过 / 解压 / 注入 / 未找到 / 异常 / 超限直通都必须有埋点
    /// </summary>
    [Test]
    public void MiddlewareKeepsEveryScriptInjectionInstrumented()
    {
        var source = ReadSource(MiddlewareSource);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptBuffered()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptOversizePassthrough()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptHandleCall()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptSkippedNotInjectable()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptSkippedBrowser()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptDecompressCall(body.Length)"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptDecompressed(decompressedStream.Length)"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptInjected()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptPositionNotFound()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordScriptInjectException()"));

            Assert.That(source, Does.Contain("Perf36Counters.RecordDestinationPrefixLookup()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordDestinationPrefixHit()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordDestinationPrefixCountCall()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordDestinationPrefixClear()"));

            Assert.That(source, Does.Contain("Perf36Counters.AttachLogger(logger)"));
        });
    }

    /// <summary>
    /// 本轮只加埋点：注入流程的控制流不得被改动
    /// </summary>
    [Test]
    public void ScriptInjectionControlFlowIsUnchanged()
    {
        var source = ReadSource(MiddlewareSource);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("if (!responseBuffer.Passthrough)"), "直通判定被改动");
            Assert.That(source, Does.Contain("await HandleScriptInject(context, scriptConfigs, responseBuffer.Buffer, originalBody);"));
            Assert.That(source, Does.Contain("const int MaxScriptBufferSize = 4 * 1024 * 1024;"), "4 MB 缓冲上限被改动");
            Assert.That(source, Does.Contain("await bodyDecompress.CopyToAsync(decompressedStream!);"), "整包解压被改动");
            Assert.That(source, Does.Contain("using Stream? bodyCompress = GetStreamByContentCompression(bodyWriter, contentCompression, CompressionMode.Compress, true);"), "整包重压缩被改动");
        });
    }

    /// <summary>
    /// P9：中继会话 / 上游往返 / 下游往返都要有埋点；<c>GetMemory()</c> 本轮不得加 sizeHint
    /// </summary>
    [Test]
    public void TunnelRelayIsInstrumentedWithoutChangingTheBufferStrategy()
    {
        var source = ReadSource(TunnelRelaySource);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("Perf36Counters.RecordRelaySession()"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordUpstreamRound(bytesRead, memoryLength)"));
            Assert.That(source, Does.Contain("Perf36Counters.RecordDownstreamRound(buffer.Length, segments)"));

            Assert.That(source, Does.Contain("var memory = output.GetMemory();"), "GetMemory() 调用形态被改动");
            Assert.That(source, Does.Not.Match(@"output\.GetMemory\([^)]"), "本轮不得给 GetMemory() 加 sizeHint（P9 重构不在本轮范围）");
            Assert.That(source, Does.Contain("output.Advance(bytesRead);"));
            Assert.That(source, Does.Contain("var flushResult = await output.FlushAsync(cancellationToken).ConfigureAwait(false);"));
        });
    }
}
