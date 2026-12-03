namespace BD.WTTS.UnitTest;

/// <summary>
/// FIX38：客户端与插件的遗留缺陷
/// </summary>
/// <remarks>
/// <para>
/// 五项修复里只有第 1 项（<c>TestDownloadSpeedCoreAsync</c> 的 <c>HttpClient</c> 所有权）能用真实运行时断言驱动，
/// 因此这一项用行为断言（成功 / 失败 / 共享实例三条路径），其余四项用源码守卫：
/// <c>SteamServiceImpl2.KillSteamProcess</c> 依赖 IPC，<c>HttpReverseProxyMiddleware</c> 依赖 Yarp / Kestrel
/// （两者都链接不进测试程序集，<c>BD.WTTS.UnitTest.csproj</c> 也不在本任务 scope 内）。
/// </para>
/// <para>
/// 目标前缀缓存另外按源码逐行复刻同一套计数写法做等价性验证（计数与条目数一致、阈值与整批语义不变），
/// 它验证的是本轮采用的写法本身，不是生产代码的替身——生产代码的形态由源码守卫锁定。
/// </para>
/// </remarks>
[TestFixture]
public sealed class FIX38LeftoverDefectsTest
{
    #region 源码路径

    static readonly string[] NetworkTestServiceSource =
    [
        "src", "BD.WTTS.Client.Plugins.Accelerator", "Services.Implementation", "NetworkTestService.cs",
    ];

    static readonly string[] SettingsPropertyBaseSource =
    [
        "src", "BD.WTTS.Client", "Settings", "Infrastructure", "Abstractions", "SettingsPropertyBase.cs",
    ];

    static readonly string[] SteamServiceImpl2Source =
    [
        "src", "BD.WTTS.Client", "Services.Implementation", "Steam", "SteamServiceImpl2.cs",
    ];

    static readonly string[] MiddlewareSource =
    [
        "src", "BD.WTTS.Client.Plugins.Accelerator.ReverseProxy", "Services.Implementation", "HttpServer", "Middleware", "HttpReverseProxyMiddleware.cs",
    ];

    static readonly string[] DirectoryBuildTargetsSource =
    [
        "Directory.Build.targets",
    ];

    #endregion 源码路径

    #region 1. TestDownloadSpeedCoreAsync 的 HttpClient 泄漏

    static MethodInfo DownloadSpeedCoreMethod()
    {
        var method = typeof(NetworkTestService).GetMethod("TestDownloadSpeedCoreAsync",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null, "NetworkTestService.TestDownloadSpeedCoreAsync 不存在");
        return method!;
    }

    static HttpClient SharedDefaultHttpClient()
    {
        var field = typeof(NetworkTestService).GetField("sharedDefaultHttpClient",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, "NetworkTestService.sharedDefaultHttpClient 不存在");
        var value = field!.GetValue(null);
        Assert.That(value, Is.InstanceOf<HttpClient>(), "sharedDefaultHttpClient 应当是 HttpClient");
        return (HttpClient)value!;
    }

    static async Task<(bool Success, double? Rate)> InvokeDownloadSpeedCoreAsync(
        string url, Func<HttpClient>? httpClientFunc, CancellationToken cancellationToken)
    {
        var task = (Task)DownloadSpeedCoreMethod().Invoke(null, new object?[] { url, httpClientFunc, cancellationToken })!;
        await task.ConfigureAwait(false);
        return ((bool Success, double? Rate))task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    /// <summary>
    /// 用预取消的令牌探测 client 是否已被释放：已释放的 <see cref="HttpClient"/> 在 <c>CheckDisposed</c> 就同步抛
    /// <see cref="ObjectDisposedException"/>，仍然可用的 client 只会因为取消而结束，不会发出任何网络请求。
    /// </summary>
    static bool IsDisposed(HttpClient client)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try
        {
            client.GetAsync("http://127.0.0.1/", cts.Token).GetAwaiter().GetResult();
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    sealed class TrackingHandler(HttpStatusCode statusCode, byte[] payload) : HttpMessageHandler
    {
        int requestCount;

        public int RequestCount => Volatile.Read(ref requestCount);

        public bool IsDisposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref requestCount);
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new ByteArrayContent(payload),
            });
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 修复前 <c>ownedClient</c> 从未赋值，工厂自建的 <see cref="HttpClient"/> 永远不会被释放
    /// </summary>
    [Test]
    public async Task CustomHttpClientFromTheFactoryIsDisposedAfterASuccessfulDownload()
    {
        // 1 MB 正文：整包读取一定跨越多个计时刻度，速率换算不会撞上「时间不能小于 0」
        var handler = new TrackingHandler(HttpStatusCode.OK, new byte[1024 * 1024]);
        var client = new HttpClient(handler);

        var (success, rate) = await InvokeDownloadSpeedCoreAsync("http://localhost/", () => client, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(success, Is.True, "自定义 client 的下载应当成功");
            Assert.That(rate, Is.Not.Null);
            Assert.That(handler.RequestCount, Is.EqualTo(1));
            Assert.That(handler.IsDisposed, Is.True,
                "工厂自建的 HttpClient 必须在 finally 里释放，否则连接与套接字泄漏");
        });
    }

    [Test]
    public async Task CustomHttpClientFromTheFactoryIsDisposedWhenTheDownloadFails()
    {
        var handler = new TrackingHandler(HttpStatusCode.InternalServerError, Array.Empty<byte>());
        var client = new HttpClient(handler);

        var (success, rate) = await InvokeDownloadSpeedCoreAsync("http://localhost/", () => client, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(success, Is.False, "EnsureSuccessStatusCode 抛异常后返回失败");
            Assert.That(rate, Is.Null);
            Assert.That(handler.IsDisposed, Is.True, "失败路径同样必须释放自建 client");
        });
    }

    /// <summary>
    /// 工厂可以直接返回进程级共享实例（<c>TestDownloadSpeedAsync</c> 就是这样传的），
    /// 这时不能释放它，否则共享连接池会被关掉、后续所有测速都会抛 <see cref="ObjectDisposedException"/>。
    /// </summary>
    [Test]
    public async Task TheSharedHttpClientIsNeverDisposed()
    {
        var shared = SharedDefaultHttpClient();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var (success, _) = await InvokeDownloadSpeedCoreAsync("http://127.0.0.1/", () => shared, cts.Token);

        Assert.Multiple(() =>
        {
            Assert.That(success, Is.False, "预取消的令牌让请求在发出前就结束");
            Assert.That(IsDisposed(shared), Is.False, "工厂返回共享实例时不得释放它");
        });
    }

    [Test]
    public void DownloadSpeedCoreTakesOwnershipOnlyOfClientsItDidNotShare()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(NetworkTestServiceSource),
            "static async Task<(bool Success, double? Rate)> TestDownloadSpeedCoreAsync(");

        QUAL31Source.AssertInOrder(body, "下载测速的 client 所有权",
            ["var httpClient = httpClientFunc != null ? httpClientFunc() : sharedDefaultHttpClient;"],
            ["if (!ReferenceEquals(httpClient, sharedDefaultHttpClient))"],
            ["ownedClient = httpClient;"],
            ["try"],
            ["ownedClient?.Dispose();"]);

        Assert.Multiple(() =>
        {
            // 共享实例仍然原样传给下载测速，行为不变
            Assert.That(QUAL31Source.Statements(NetworkTestServiceSource), Does.Contain(
                "return await TestDownloadSpeedCoreAsync(downloadUrl, static () => sharedDefaultHttpClient, cancellationToken);"));
            // 上传测速那条路径没有 ownedClient，不在本轮范围
            Assert.That(QUAL31Source.Statements(NetworkTestServiceSource), Does.Contain(
                "static () => sharedDefaultHttpClient,"));
        });
    }

    #endregion 1. TestDownloadSpeedCoreAsync 的 HttpClient 泄漏

    #region 2. SettingsPropertyBase 的 #if DEBUG 空 switch

    [Test]
    public void SettingsPropertyBaseHasNoDebugOnlyEmptySwitch()
    {
        var statements = QUAL31Source.Statements(SettingsPropertyBaseSource);

        Assert.Multiple(() =>
        {
            Assert.That(statements, Does.Not.Contain("#if DEBUG"), "CanOnChange 里的 #if DEBUG 空 switch 已删除");
            Assert.That(statements, Does.Not.Contain("switch (propertyName)"), "空 switch 已删除");
            Assert.That(statements, Does.Not.Contain("case \"WindowSizePositions\":"), "空 case 已删除");
            Assert.That(statements, Does.Contain(
                "protected internal static bool CanOnChange<TSettings>(TSettings settings, string propertyName) where TSettings : new()"),
                "CanOnChange 本身不得被删掉");
            Assert.That(statements, Does.Contain("if (SaveNameStatus.TryGetValue(key, out var saveStatus) && saveStatus.HasValue)"),
                "保存状态判定逐字保留");
            Assert.That(statements, Does.Contain("SaveNameStatus[key] = saveStatus.Value ? false : null;"),
                "两次文件监听事件的处理逐字保留");
        });
    }

    sealed class Fix38DummySettings
    {
    }

    /// <summary>
    /// 删掉空 switch 不改变行为：没有保存状态时 <c>CanOnChange</c> 仍然返回 true
    /// </summary>
    [Test]
    public void CanOnChangeStillReturnsTrueForWindowSizePositions()
    {
        var method = typeof(BD.WTTS.Settings.Abstractions.SettingsPropertyBase).GetMethod("CanOnChange",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.That(method, Is.Not.Null, "SettingsPropertyBase.CanOnChange 不存在");

        var result = method!.MakeGenericMethod(typeof(Fix38DummySettings))
            .Invoke(null, new object?[] { new Fix38DummySettings(), "WindowSizePositions" });

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result, Is.EqualTo(true), "删掉空 switch 后行为不变");
        });
    }

    #endregion 2. SettingsPropertyBase 的 #if DEBUG 空 switch

    #region 3. SteamServiceImpl2.KillSteamProcess 的静默失败

    [Test]
    public void KillSteamProcessLogsEverySilentFailure()
    {
        // 方法体按 Code()（字符串字面量抹掉）取，避免日志文案里的花括号干扰大括号配平；
        // 日志文案本身按 Statements 逐字比对
        var statements = QUAL31Source.Statements(SteamServiceImpl2Source);
        var body = QUAL31Source.GetBody(QUAL31Source.Code(SteamServiceImpl2Source),
            "protected sealed override async ValueTask<bool> KillSteamProcess()");

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Not.Contain("return r ?? false;"), "静默返回已删除");
            Assert.That(body, Does.Contain("if (r != true)"), "null 与 false 都算失败");
            // 异常路径原本就有日志，不得被改掉
            Assert.That(body, Does.Contain("logger.LogError(e,"), "异常路径的日志逐字保留");
            Assert.That(statements, Does.Contain(
                "logger.LogError(\"KillSteamProcess fail, IPC KillProcesses returned {Result}.\", r == null ? \"null\" : \"false\");"),
                "结束进程失败必须写日志");
            // 不重复弹提示：M22 已在 SteamPlatformSwitcher 层给出用户可见提示
            Assert.That(statements, Does.Not.Contain("Toast"), "这里只补日志，不得弹提示");
            Assert.That(statements, Does.Not.Contain("MessageBox"), "这里只补日志，不得弹提示");
            Assert.That(statements, Does.Not.Contain("ShowAsync"), "这里只补日志，不得弹提示");
        });

        QUAL31Source.AssertInOrder(body, "结束 Steam 进程失败要写日志",
            ["var r = platformService.KillProcesses(processNames);"],
            ["if (r != true)"],
            ["logger.LogError("],
            ["return false;"]);
    }

    #endregion 3. SteamServiceImpl2.KillSteamProcess 的静默失败

    #region 4. destinationPrefixCache 的 Count 上限判断

    const int MaxDestinationPrefixCacheEntries = 1024;

    [Test]
    public void DestinationPrefixCacheBoundCheckNoLongerReadsConcurrentDictionaryCount()
    {
        var code = QUAL31Source.Code(MiddlewareSource);
        var body = QUAL31Source.GetBody(code, "string GetDestinationPrefix(string scheme, HostString host, Uri? destination)");

        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Not.Contain("destinationPrefixCache.Count"),
                "上限判断不得再读 ConcurrentDictionary.Count");
            Assert.That(code, Does.Not.Contain("destinationPrefixCache.Clear()"),
                "整批淘汰改为逐条 TryRemove + 递减计数，计数才不会因为并发插入漂移");
            Assert.That(code, Does.Contain("int destinationPrefixCacheCount;"), "随增删维护的计数");
            Assert.That(code, Does.Contain("const int MaxDestinationPrefixCacheEntries = 1024;"), "淘汰阈值不变");
            Assert.That(body, Does.Contain("if (Volatile.Read(ref destinationPrefixCacheCount) >= MaxDestinationPrefixCacheEntries)"));
            Assert.That(body, Does.Contain("if (destinationPrefixCache.TryAdd(key, prefix))"));
            Assert.That(body, Does.Contain("Interlocked.Increment(ref destinationPrefixCacheCount);"));
        });

        QUAL31Source.AssertInOrder(body, "目标前缀缓存的埋点与淘汰顺序",
            ["Perf36Counters.RecordDestinationPrefixLookup()"],
            ["Perf36Counters.RecordDestinationPrefixHit()"],
            ["Perf36Counters.RecordDestinationPrefixCountCall()"],
            ["if (Volatile.Read(ref destinationPrefixCacheCount) >= MaxDestinationPrefixCacheEntries)"],
            ["Perf36Counters.RecordDestinationPrefixClear()"],
            ["ClearDestinationPrefixCache()"],
            ["if (destinationPrefixCache.TryAdd(key, prefix))"],
            ["Interlocked.Increment(ref destinationPrefixCacheCount);"]);
    }

    [Test]
    public void DestinationPrefixCacheEvictionKeepsTheCounterInSync()
    {
        var code = QUAL31Source.Code(MiddlewareSource);
        var body = QUAL31Source.GetBody(code, "void ClearDestinationPrefixCache()");

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain("foreach (var pair in destinationPrefixCache)"));
            Assert.That(body, Does.Contain("if (destinationPrefixCache.TryRemove(pair))"));
            Assert.That(body, Does.Contain("Interlocked.Decrement(ref destinationPrefixCacheCount);"));
            // 没有 256 条上限：批量语义仍然是「一次清空全部条目」
            Assert.That(body, Does.Not.Contain("256"), "批量语义不变：一次清空整批，不设条数上限");
        });
    }

    /// <summary>
    /// 按生产源码逐行复刻的计数写法：验证「计数与条目数始终一致、阈值与整批语义不变」
    /// </summary>
    /// <remarks>
    /// 之所以不复刻 <c>Clear()</c> + 计数归零：并发的 <c>TryAdd</c> 只要落在两步之间，
    /// 计数就会与实际条目数漂移（偏小 → 缓存突破上限；偏大 → 提前淘汰）。
    /// 逐条 <c>TryRemove</c> + <c>Interlocked.Decrement</c>（M18 的 <c>TrimCache</c> 同一写法）不会漂移。
    /// </remarks>
    sealed class DestinationPrefixCacheReplica
    {
        public readonly ConcurrentDictionary<(string Scheme, string Host), string> Cache = new();

        int count;

        public int Count => Volatile.Read(ref count);

        public string GetOrAdd((string Scheme, string Host) key, string prefix)
        {
            if (Cache.TryGetValue(key, out var cached))
                return cached;

            if (Volatile.Read(ref count) >= MaxDestinationPrefixCacheEntries)
                Clear();

            if (Cache.TryAdd(key, prefix))
                Interlocked.Increment(ref count);
            return prefix;
        }

        void Clear()
        {
            foreach (var pair in Cache)
            {
                if (Cache.TryRemove(pair))
                    Interlocked.Decrement(ref count);
            }
        }
    }

    [Test]
    public void MaintainedCounterMatchesEntriesAndKeepsTheWholeBatchEviction()
    {
        var replica = new DestinationPrefixCacheReplica();

        for (var i = 0; i < MaxDestinationPrefixCacheEntries; i++)
            replica.GetOrAdd(("https", $"host{i}.example.com"), "https://x/");

        Assert.Multiple(() =>
        {
            Assert.That(replica.Cache.Count, Is.EqualTo(MaxDestinationPrefixCacheEntries), "达到上限前不淘汰");
            Assert.That(replica.Count, Is.EqualTo(MaxDestinationPrefixCacheEntries), "计数必须与条目数一致");
        });

        // 第 1025 个键触发一次整批清空：清空后只留下新插入的 1 条
        replica.GetOrAdd(("https", "extra.example.com"), "https://x/");

        Assert.Multiple(() =>
        {
            Assert.That(replica.Cache.Count, Is.EqualTo(1), "批量语义不变：一次清空全部条目");
            Assert.That(replica.Count, Is.EqualTo(1), "计数必须与条目数一致");
        });

        // 已存在的键命中缓存，不重复计数
        replica.GetOrAdd(("https", "extra.example.com"), "https://x/");
        Assert.Multiple(() =>
        {
            Assert.That(replica.Cache.Count, Is.EqualTo(1));
            Assert.That(replica.Count, Is.EqualTo(1), "命中缓存不得多计");
        });
    }

    [Test]
    public void ConcurrentWritersNeverDriftTheMaintainedCounter()
    {
        for (var round = 0; round < 16; round++)
        {
            var replica = new DestinationPrefixCacheReplica();

            // 预热到上限，让并发写入频繁撞上整批清空
            for (var i = 0; i < MaxDestinationPrefixCacheEntries; i++)
                replica.GetOrAdd(("https", $"seed{i}.example.com"), "https://x/");

            using var start = new ManualResetEventSlim(false);
            var tasks = new Task[8];
            for (var t = 0; t < tasks.Length; t++)
            {
                var offset = t * 1000;
                tasks[t] = Task.Run(() =>
                {
                    start.Wait();
                    for (var i = 0; i < 500; i++)
                        replica.GetOrAdd(("https", $"w{offset + i}.example.com"), "https://x/");
                });
            }
            start.Set();
            Task.WaitAll(tasks);

            Assert.Multiple(() =>
            {
                Assert.That(replica.Count, Is.EqualTo(replica.Cache.Count), $"第 {round} 轮：计数必须与条目数一致");
                Assert.That(replica.Count, Is.GreaterThanOrEqualTo(0), $"第 {round} 轮：计数不能为负");
            });
        }
    }

    #endregion 4. destinationPrefixCache 的 Count 上限判断

    #region 5. Directory.Build.targets 里针对已删除工程的死条件

    static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.targets")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new FileNotFoundException("从测试输出目录向上找不到仓库根。");
    }

    [Test]
    public void DirectoryBuildTargetsHasNoConditionForTheDeletedUpdateProject()
    {
        // targets 文件里的单引号会被源码守卫当成字符字面量抹掉，这里必须读原文
        var raw = QUAL31Source.Raw(DirectoryBuildTargetsSource);

        Assert.Multiple(() =>
        {
            Assert.That(raw, Does.Not.Contain("BD.WTTS.Client.Plugins.Update"),
                "M26 已删除该工程，针对它的条件恒真");
            Assert.That(raw, Does.Contain("'$(MSBuildProjectName)' != 'BD.WTTS.Client.Plugins.Accelerator.ReverseProxy'"),
                "其它排除条件不得被顺手删掉");
            Assert.That(raw, Does.Contain(
                "<Compile Include=\"$(MSBuildThisFileDirectory)src\\FluentAvaloniaAliases.cs\" Link=\"Properties\\FluentAvaloniaAliases.cs\" />"),
                "FluentAvaloniaAliases 的编译项逐字保留");
        });
    }

    /// <summary>
    /// 条件确实是死的：仓库里没有任何工程或解决方案再引用 <c>BD.WTTS.Client.Plugins.Update</c>
    /// </summary>
    [Test]
    public void NoProjectOrSolutionReferencesTheDeletedUpdateProject()
    {
        var root = FindRepoRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(static x => !x.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                               !x.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Append(Path.Combine(root, "WattToolkit.slnx"))
            .Where(static x => File.Exists(x))
            .ToArray();

        Assert.That(files, Is.Not.Empty, "应当至少扫描到解决方案与若干工程文件");

        var offenders = files
            .Where(static x => File.ReadAllText(x).Contains("BD.WTTS.Client.Plugins.Update", StringComparison.Ordinal))
            .Select(x => Path.GetRelativePath(root, x))
            .ToArray();

        Assert.That(offenders, Is.Empty,
            "这些文件又引用了已删除的 BD.WTTS.Client.Plugins.Update，Directory.Build.targets 的条件需要重新评估");
    }

    #endregion 5. Directory.Build.targets 里针对已删除工程的死条件
}
