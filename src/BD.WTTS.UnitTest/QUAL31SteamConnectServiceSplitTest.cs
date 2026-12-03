using BD.SteamClient.Models;
using BD.SteamClient.Services;
using BD.WTTS.Services;
using DynamicData;
using Moq;
using ReactiveUI.Reactive.Builder;
using System.Reflection;
using System.Reactive.Concurrency;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL31：<c>SteamConnectService.cs</c> 拆分超长方法的行为与顺序基线
/// </summary>
/// <remarks>
/// <para>
/// 行为断言覆盖被抽取的块：下载状态比较、下载监听回调、记住的账号列表读取，以及
/// 「空库存 + 有效会话才会清空游戏列表」这条容易被抽取改坏的边界。
/// </para>
/// <para>
/// 顺序与语句块守卫覆盖 <c>RefreshGamesListAsync</c>、<c>LoadGameListAsync</c>、
/// <c>RefreshSteamUsers</c> 与 <c>Initialize</c>。
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class QUAL31SteamConnectServiceSplitTest
{
    static readonly string[] Source =
    [
        "src", "BD.WTTS.Client", "Services", "Mvvm", "Steam", "SteamConnectService.cs",
    ];

    const long SteamId = 76561198000000001;

    [OneTimeSetUp]
    public void InitializeReactiveUI() => RxAppBuilder.CreateReactiveUIBuilder()
        .WithMainThreadScheduler(ImmediateScheduler.Instance).BuildApp();

    #region 行为基线

    /// <summary>
    /// 下载状态比较：完全相同时不刷新，任一字段变化时整组拷贝
    /// </summary>
    [Test]
    public void CopyDownloadStateOnlyCopiesWhenSomethingChanged()
    {
        var method = typeof(SteamConnectService).GetMethod("CopyDownloadState",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(method, Is.Not.Null);

        var target = new SteamApp(1);
        var same = new SteamApp(1);
        Assert.That(method!.Invoke(null, [target, same]), Is.False, "状态相同时不应触发刷新");

        var changed = new SteamApp(1)
        {
            InstalledDir = @"C:\games\one",
            State = 4,
            SizeOnDisk = 4096,
            LastOwner = 7,
            BytesToDownload = 10,
            BytesDownloaded = 5,
            BytesToStage = 3,
            BytesStaged = 2,
            LastUpdated = new DateTime(2026, 1, 2, 3, 4, 5),
        };

        Assert.That(method.Invoke(null, [target, changed]), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(target.InstalledDir, Is.EqualTo(changed.InstalledDir));
            Assert.That(target.State, Is.EqualTo(changed.State));
            Assert.That(target.SizeOnDisk, Is.EqualTo(changed.SizeOnDisk));
            Assert.That(target.LastOwner, Is.EqualTo(changed.LastOwner));
            Assert.That(target.BytesToDownload, Is.EqualTo(changed.BytesToDownload));
            Assert.That(target.BytesDownloaded, Is.EqualTo(changed.BytesDownloaded));
            Assert.That(target.BytesToStage, Is.EqualTo(changed.BytesToStage));
            Assert.That(target.BytesStaged, Is.EqualTo(changed.BytesStaged));
            Assert.That(target.LastUpdated, Is.EqualTo(changed.LastUpdated));
        });
    }

    /// <summary>
    /// 下载监听：下载中标记监听、下载结束后移出监听集合（集合保持非空，避免触发真实的系统休眠）
    /// </summary>
    [Test]
    public void DownloadWatcherCallbacksTrackAndReleaseWatchedApps()
    {
        Action<SteamApp>? changed = null;
        Action<uint>? removed = null;
        var steam = CreateSteam();
        steam.Setup(x => x.GetDownloadingAppList()).Returns([]);
        steam.Setup(x => x.StartWatchSteamDownloading(It.IsAny<Action<SteamApp>>(), It.IsAny<Action<uint>>()))
            .Callback<Action<SteamApp>, Action<uint>>((onChanged, onRemoved) =>
            {
                changed = onChanged;
                removed = onRemoved;
            });
        using var service = new SteamConnectService(steam.Object, CreateLocal().Object, CreateWeb().Object);

        service.IsWatchSteamDownloading = true;
        Assert.That(changed, Is.Not.Null, "启用下载监听时必须向 Steam 服务注册回调");

        // 保留一个额外的监听项，让集合不会变空（变空会调用 WatchDownloadingComplete 真的让系统休眠）
        service.WatchDownloadingSteamAppIds.Add(42);
        service.WatchDownloadingSteamAppIds.Add(43);

        var downloading = new SteamApp(42) { Name = "Downloading", State = 2 };
        changed!(downloading);
        Assert.Multiple(() =>
        {
            Assert.That(downloading.IsWatchDownloading, Is.True);
            Assert.That(service.DownloadApps.Items.Select(x => x.AppId), Is.EqualTo(new uint[] { 42 }));
        });

        var finished = new SteamApp(42) { Name = "Downloading", State = 0 };
        changed!(finished);
        Assert.Multiple(() =>
        {
            Assert.That(service.WatchDownloadingSteamAppIds, Is.EquivalentTo(new uint[] { 43 }));
            Assert.That(service.DownloadApps.Items.Select(x => x.AppId), Is.EqualTo(new uint[] { 42 }));
        });

        removed!(42);
        Assert.That(service.DownloadApps.Items, Is.Empty);
    }

    /// <summary>
    /// 记住的账号列表：普通读取与「必须读取成功」两种入口
    /// </summary>
    [Test]
    public void RefreshSteamUsersReadsTheRememberedAccountList()
    {
        var steam = CreateSteam();
        steam.Setup(x => x.GetRememberUserList()).Returns([new SteamUser { SteamId64 = 11 }]);
        using var service = new SteamConnectService(steam.Object, CreateLocal().Object, CreateWeb().Object);

        service.RefreshSteamUsers();

        Assert.That(service.SteamUsers.Items.Select(x => x.SteamId64), Is.EqualTo(new long[] { 11 }));
    }

    [Test]
    public void RefreshSteamUsersCanRequireASuccessfulRead()
    {
        var steam = CreateSteam();
        var users = new List<SteamUser> { new() { SteamId64 = 12 } };
        steam.Setup(x => x.TryGetRememberUserList(out users)).Returns(true);
        using var service = new SteamConnectService(steam.Object, CreateLocal().Object, CreateWeb().Object);

        service.RefreshSteamUsers(requireReadSuccess: true);
        Assert.That(service.SteamUsers.Items.Select(x => x.SteamId64), Is.EqualTo(new long[] { 12 }));

        var unreadable = new List<SteamUser>();
        steam.Setup(x => x.TryGetRememberUserList(out unreadable)).Returns(false);
        Assert.Throws<IOException>(() => service.RefreshSteamUsers(requireReadSuccess: true));
    }

    /// <summary>
    /// 有效会话读到空库存时清空游戏列表；没有有效会话时保留旧列表
    /// </summary>
    [Test]
    public async Task EmptyInventoryOnlyClearsTheListWithALiveSession()
    {
        var steam = CreateSteam();
        steam.Setup(x => x.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(x => x.GetDownloadingAppList()).Returns([]);
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var local = CreateLocal();
        local.Setup(x => x.OwnsApps(It.IsAny<IEnumerable<SteamApp>>())).Returns<IEnumerable<SteamApp>>(apps => apps);
        using var service = new SteamConnectService(steam.Object, local.Object, CreateWeb().Object);

        service.SteamApps.AddOrUpdate(new SteamApp(10) { Name = "Old" });
        await service.RefreshGamesListAsync(showToast: false);

        Assert.That(service.SteamApps.Items, Is.Empty, "有效会话读到空库存时必须清空列表");
        Assert.That(service.IsLoadingGameList, Is.False);
        Assert.That(local.Object, Is.Not.Null);
    }

    [Test]
    public async Task EmptyInventoryWithoutALiveSessionKeepsTheCachedList()
    {
        var steam = CreateSteam();
        steam.Setup(x => x.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(x => x.GetDownloadingAppList()).Returns([]);
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var local = CreateLocal();
        local.Setup(x => x.Initialize()).Returns(false);
        using var service = new SteamConnectService(steam.Object, local.Object, CreateWeb().Object);

        service.SteamApps.AddOrUpdate(new SteamApp(10) { Name = "Cached" });
        await service.RefreshGamesListAsync(showToast: false);

        Assert.That(service.SteamApps.Items.Select(x => x.AppId), Is.EqualTo(new uint[] { 10 }),
            "没有有效会话时，磁盘缓存读空不能证明游戏库为空");
    }

    static Mock<ISteamService> CreateSteam()
    {
        var steam = new Mock<ISteamService>();
        steam.SetupGet(x => x.IsRunningSteamProcess).Returns(true);
        steam.Setup(x => x.GetSteamProcessPid()).Returns(100);
        return steam;
    }

    static Mock<ISteamworksLocalApiService> CreateLocal()
    {
        var local = new Mock<ISteamworksLocalApiService>();
        local.Setup(x => x.Initialize()).Returns(true);
        local.Setup(x => x.GetSteamId64()).Returns(SteamId);
        local.Setup(x => x.GetIPCountry()).Returns("CN");
        local.Setup(x => x.GetServerRealTime()).Returns(1700000000U);
        return local;
    }

    static Mock<ISteamworksWebApiService> CreateWeb()
    {
        var web = new Mock<ISteamworksWebApiService>();
        web.Setup(x => x.GetUserInfo(It.IsAny<long>())).ReturnsAsync((long id) => new SteamUser { SteamId64 = id });
        return web;
    }

    #endregion 行为基线

    #region 顺序与语句块守卫

    /// <summary>
    /// <c>RefreshGamesListAsync</c>：登记 → 取锁 → 加载 → 收尾的顺序不变
    /// </summary>
    [Test]
    public void RefreshGamesListKeepsItsOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(Source),
            "internal async Task RefreshGamesListAsync(bool showToast)");

        QUAL31Source.AssertInOrder(body, "RefreshGamesListAsync",
            ["gameListRequested = true", "TryBeginGameListRefresh"],
            ["gameListGate.WaitAsync"],
            ["LoadGameListAsync"],
            ["gameListGate.Release()", "EndGameListRefresh"]);
    }

    /// <summary>
    /// <c>LoadGameListAsync</c>：取原生会话 → 记录会话 → 读编辑 → 分批读取 → 会话复核 → 收尾的顺序不变
    /// </summary>
    [Test]
    public void LoadGameListKeepsItsOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(Source),
            "async Task<bool> LoadGameListAsync(CancellationTokenSource cancellation)");

        QUAL31Source.AssertInOrder(body, "LoadGameListAsync",
            ["steamClientGate.WaitAsync", "AcquireNativeSteamSessionAsync"],
            ["gameListProcessId = processId", "RecordGameListSession"],
            ["stmService.GetAppInfoEdits()"],
            ["ReadAppInfosInBatchesAsync"],
            ["CheckSession(force: true)"],
            ["InitializeDownloadGameList()", "FinalizeGameList"]);
    }

    /// <summary>
    /// <c>RefreshSteamUsers</c>：读取列表 → 清空 → 写入 → 备注与 JumpList 的顺序不变
    /// </summary>
    [Test]
    public void RefreshSteamUsersKeepsItsOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(Source),
            "public void RefreshSteamUsers(bool requireReadSuccess = false)");

        QUAL31Source.AssertInOrder(body, "RefreshSteamUsers",
            ["stmService.GetRememberUserList()", "ReadRememberUserList"],
            ["SteamUsers.Clear()"],
            ["SteamUsers.AddOrUpdate(list)"],
            ["SteamUsers.Refresh()", "ApplyRemarksAndJumpList"]);
    }

    /// <summary>
    /// <c>Initialize</c>：一次性守卫 → 启动 Steam → 轮询 → 连接成功后的副作用 → 3 秒退避的顺序不变
    /// </summary>
    [Test]
    public void InitializeKeepsItsOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(Source), "public void Initialize()");

        QUAL31Source.AssertInOrder(body, "Initialize",
            ["ObjectDisposedException.ThrowIf(disposedValue, this)"],
            ["connectionMonitorStarted"],
            ["stmService.GetSteamProcessPid()"],
            ["TryInitializeSteamConnectionAsync"],
            ["INotificationService.Instance.Notify", "OnSteamConnectionEstablished"],
            ["Task.Delay(3000)"]);
    }

    /// <summary>
    /// 分批发布游戏列表的语句逐字保留（含取消与所有权校验）
    /// </summary>
    [Test]
    public void GameBatchPublishingIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "分批发布游戏列表",
            "CheckSession();",
            "var owned = hasLiveSession ? new List<SteamApp>(batch.Count) : null;",
            "foreach (var app in hasLiveSession ? swLocalService.OwnsApps(batch) : batch)",
            "{",
            "    if (modifications.TryGetValue(app.AppId, out var edit))",
            "        app.ApplyAppInfoEdit(edit);",
            "    owned?.Add(app);",
            "}",
            "lock (gameListSync)",
            "{",
            "    token.ThrowIfCancellationRequested();",
            "    if (!ReferenceEquals(gameListCancellation, cancellation))",
            "        throw new OperationCanceledException(token);");
    }

    /// <summary>
    /// 会话复核（500ms 节流 + 进程号 / 账号变化即取消）逐字保留
    /// </summary>
    [Test]
    public void SessionCheckIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "会话复核",
            "void CheckSession(bool force = false)",
            "{",
            "    token.ThrowIfCancellationRequested();",
            "    var now = Environment.TickCount64;",
            "    if (!force && now < nextSessionCheck) return;",
            "    nextSessionCheck = now + 500;",
            "    if (stmService.GetSteamProcessPid() != processId ||",
            "        (hasLiveSession && swLocalService.GetSteamId64() != steamId))",
            "        throw new OperationCanceledException();",
            "}");
    }

    /// <summary>
    /// 收尾：只有有效会话才能用空库存覆盖列表，且必须刷新下载列表
    /// </summary>
    [Test]
    public void GameListFinalizationIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "游戏列表收尾",
            "if (replaceOldGames && hasLiveSession) SteamApps.Clear();",
            "InitializeDownloadGameList();",
            "return !replaceOldGames || hasLiveSession;");
    }

    /// <summary>
    /// 账号备注与 JumpList 的构造逐字保留
    /// </summary>
    [Test]
    public void AccountRemarksAndJumpListArePreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "账号备注与 JumpList",
            "var accountRemarks = Ioc.Get_Nullable<IPartialGameAccountSettings>()?.AccountRemarks;",
            "#if WINDOWS",
            "List<(string title, string applicationPath, string iconResourcePath, string arguments, string description,",
            "    string customCategory)>? jumplistData = new();",
            "#endif",
            "foreach (var user in SteamUsers.Items)",
            "{",
            "    if (accountRemarks?.TryGetValue(\"Steam-\" + user.SteamId64, out var remark) == true &&",
            "        !string.IsNullOrEmpty(remark))",
            "        user.Remark = remark;",
            "#if WINDOWS",
            "    {",
            "        var title = user.SteamNickName ?? user.SteamId64.ToString(CultureInfo.InvariantCulture);",
            "        if (!string.IsNullOrEmpty(user.Remark))",
            "        {",
            "            title = user.SteamNickName + \"(\" + user.Remark + \")\";",
            "        }",
            "        var processPath = Environment.ProcessPath;",
            "        processPath.ThrowIsNull();",
            "        if (!string.IsNullOrEmpty(user.AccountName))",
            "        {",
            "            jumplistData!.Add((title,",
            "                applicationPath: processPath,",
            "                iconResourcePath: processPath,",
            "                arguments: $\"-clt steam -account {user.AccountName}\",",
            "                description: AppResources.UserChange_BtnTootlip,",
            "                customCategory: AppResources.UserFastChange));",
            "        }",
            "    }",
            "#endif",
            "}",
            "#if WINDOWS",
            "if (jumplistData.Any())",
            "{",
            "    MainThread2.BeginInvokeOnMainThread(async () =>",
            "    {",
            "        var s = IJumpListService.Instance;",
            "        await s.AddJumpItemsAsync(jumplistData);",
            "    });",
            "}",
            "#endif",
            "SteamUsers.Refresh();");
    }

    /// <summary>
    /// 原生会话读取的关键语句不得丢失（会话代次、进程号复核、客户端释放与闸门释放）
    /// </summary>
    [Test]
    public void NativeSessionReadKeepsItsStatements()
    {
        var statements = QUAL31Source.Statements(Source);

        Assert.Multiple(() =>
        {
            Assert.That(statements, Does.Contain("pathGeneration = Volatile.Read(ref steamPathGeneration);"));
            Assert.That(statements, Does.Contain("if (processId == 0 || IsConnectToSteam || !steamClientGate.Wait(0))"));
            Assert.That(statements, Does.Contain("if (!IsDisposedClient) DisposeSteamClient();"));
            Assert.That(statements, Does.Contain("if (!swLocalService.Initialize()) return false;"));
            Assert.That(statements, Does.Contain("if (id <= 0 || id == SteamIdConvert.UndefinedId) return false;"));
            Assert.That(statements, Does.Contain("if (pathGeneration != Volatile.Read(ref steamPathGeneration) ||"));
            Assert.That(statements, Does.Contain("if (ShouldRefreshGameList(processId, id))"));
            Assert.That(statements, Does.Contain("try { DisposeSteamClient(); }"));
            Assert.That(statements, Does.Contain("finally { steamClientGate.Release(); }"));
        });
    }

    #endregion 顺序与语句块守卫
}
