using BD.WTTS.Client.Resources;
using BD.WTTS.Services;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL31：<c>ProxyService.Operate.cs</c> / <c>ProxyService.cs</c> 拆分超长方法的行为与顺序基线
/// </summary>
/// <remarks>
/// <para>
/// 拆分前先把这些用例跑绿，拆分后每批都必须继续是绿的。守卫分两类：
/// 顺序守卫（<see cref="QUAL31Source.AssertInOrder"/>）锁定 <c>StartProxyServiceCoreAsync</c> 等方法的
/// 操作先后关系；语句块快照（<see cref="QUAL31Source.AssertBlock"/>）锁定被搬走的语句逐字未变。
/// </para>
/// <para>
/// M23 已合并的三处修复（失败码文案映射、服务端令牌获取失败中止、未勾选任何加速项不再假成功）
/// 在这里单独钉住，抽取时不得回退。
/// </para>
/// </remarks>
[TestFixture]
public sealed class QUAL31ProxyServiceSplitTest
{
    static readonly string[] OperateSource =
    [
        "src", "BD.WTTS.Client.Plugins.Accelerator", "Services", "Mvvm", "ProxyService.Operate.cs",
    ];

    static readonly string[] ServiceSource =
    [
        "src", "BD.WTTS.Client.Plugins.Accelerator", "Services", "Mvvm", "ProxyService.cs",
    ];

    const string StartProxySignature = "async Task<OperateProxyServiceResult> StartProxyServiceCoreAsync()";

    /// <summary>
    /// 启动流程的操作顺序：空选择守卫 → 埋点 → 读取设置 → IPv6 → 服务端令牌 → DNS 检测 → 脚本
    /// → 平台覆盖 → 回环地址 → 属性通知 → 端口占用 → 根证书 → 序列化 → 启动 → 系统代理 / hosts → 托盘会话
    /// </summary>
    [Test]
    public void StartProxyServiceCoreKeepsItsOperationOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(OperateSource), StartProxySignature);

        QUAL31Source.AssertInOrder(body, "StartProxyServiceCoreAsync",
            ["EnableProxyDomains"],
            ["ShouldStartWithScriptsOnly(isEnableScript, GetEffectiveProxyMode())"],
            ["Strings.CommunityFix_AccEmpty"],
            ["TracepointHelper.TrackEvent", "TrackStartProxyEvent"],
            ["ProxySettings.SystemProxyPortId", "ReadStartProxyOptions"],
            ["RefreshIpv6Support()"],
            ["TryRequestServerSideProxyToken()"],
            ["GetServerSideProxyTokenErrorMessage()"],
            ["ProxySettings.ProxyBeforeDNSCheck"],
            ["EnableProxyScripts", "LoadScriptIpcDtosAsync"],
            ["SetProxyIp(IPAddress.Any)"],
            ["RaisePropertyChanged(nameof(EnableProxyDomains))"],
            ["SocketHelper.IsUsePort", "CheckHttpsPortInUse"],
            ["ICertificateManager.Constants.CheckRootCertificate", "IsRootCertificateMissing"],
            ["Serializable.SMP2"],
            ["reverseProxyService.StartProxyAsync"],
            ["platformService.SetAsSystemProxyAsync(true", "ConfigureSystemProxyAsync"],
            ["hostsFileService.UpdateHosts", "UpdateProxyHostsAsync"],
            ["traySession = new("],
            ["StartTimer()"],
            ["GetStartProxyErrorMessage", "HandleStartProxyFailure"]);
    }

    /// <summary>
    /// M23 三处修复不得回退
    /// </summary>
    [Test]
    public void M23FixesSurviveTheSplit()
    {
        var code = QUAL31Source.Code(OperateSource);

        Assert.Multiple(() =>
        {
            // #7：未勾选任何加速项时只在脚本注入真正可用的模式下才继续启动
            Assert.That(code, Does.Contain("if (!ShouldStartWithScriptsOnly(isEnableScript, GetEffectiveProxyMode()))"));
            Assert.That(code, Does.Contain("return Strings.CommunityFix_AccEmpty;"));
            Assert.That(code, Does.Contain("Toast.Show(ToastIcon.Warning, Strings.CommunityFix_AccEmpty);"));

            // 服务端令牌拿不到时中止启动，而不是继续启动后提示成功
            Assert.That(code, Does.Contain("usesServerSideProxy = proxyDomains.Any_Nullable("));
            Assert.That(code, Does.Contain("proxyToken = await TryRequestServerSideProxyToken();"));
            Assert.That(code, Does.Contain("if (string.IsNullOrEmpty(proxyToken))"));
            Assert.That(code, Does.Contain("return GetServerSideProxyTokenErrorMessage();"));

            // 失败码文案映射仍然只写日志、不弹内部失败码
            Assert.That(code, Does.Contain("GetStartProxyErrorMessage(startProxyResult.Code, ports) ?? Strings.CommunityFix_OnRunCatch;"));
            Assert.That(code, Does.Contain("CertificateError: startProxyResult.Code"));
        });
    }

    /// <summary>
    /// 443 端口占用分支：语句逐字保留（含 CA1416 抑制与 Linux 不返回错误的分支）
    /// </summary>
    [Test]
    public void HttpsPortInUseBlockIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(OperateSource), "443 端口占用分支",
            "var inUsePort = SocketHelper.IsUsePort(proxyIp_.Value, httpsPort);",
            "if (inUsePort)",
            "{",
            "    if (!OperatingSystem.IsLinux())",
            "    {",
            "        string? error_CommunityFix_StartProxyFaild443 = default;",
            "        if (OperatingSystem.IsWindows())",
            "        {",
            "#pragma warning disable CA1416",
            "            var p = SocketHelper.GetProcessByTcpPort(httpsPort);",
            "#pragma warning restore CA1416",
            "            if (p != null)",
            "            {",
            "                error_CommunityFix_StartProxyFaild443 =",
            "                    Strings.CommunityFix_StartProxyFaild443___.Format(",
            "                        httpsPort, p.ProcessName, p.Id);",
            "            }",
            "        }",
            "        error_CommunityFix_StartProxyFaild443 ??=",
            "            Strings.CommunityFix_StartProxyFaild443_.Format(httpsPort);",
            "        return error_CommunityFix_StartProxyFaild443;",
            "    }",
            "}");
    }

    /// <summary>
    /// 系统代理 / PAC 配置分支：<c>proxyIp_.Value</c> 必须在 try 内求值，否则 Lazy 工厂抛异常时不会回滚代理服务
    /// </summary>
    [Test]
    public void SystemProxyConfigurationBlockIsPreservedVerbatim()
    {
        var statements = QUAL31Source.Statements(OperateSource);

        QUAL31Source.AssertBlockAfter(statements, "系统代理 / PAC 配置分支",
            "var startProxyResult = await reverseProxyService.StartProxyAsync(reverseProxySettings_);",
            "try",
            "{",
            "    var configured = proxyMode == ProxyMode.System",
            "        ? await platformService.SetAsSystemProxyAsync(true, proxyIp_.Value, proxyPort)",
            "        : await platformService.SetAsSystemPACProxyAsync(true, $\"http://{proxyIp_.Value}:{proxyPort}/pac\");",
            "    if (!configured)",
            "    {",
            "        await reverseProxyService.StopProxyAsync();",
            "        return proxyMode == ProxyMode.System ? Strings.CommunityFix_SetAsSystemProxyFail : Strings.CommunityFix_SetAsSystemPACProxyFail;",
            "    }",
            "}",
            "catch",
            "{",
            "    await reverseProxyService.StopProxyAsync();",
            "    throw;",
            "}");

        // 抽取成方法时必须把 Lazy 本身传进去，不能在 try 之外求值
        var code = QUAL31Source.Code(OperateSource);
        if (code.Contains("ConfigureSystemProxyAsync", StringComparison.Ordinal))
        {
            Assert.That(code, Does.Match(@"ConfigureSystemProxyAsync\([^)]*Lazy<IPAddress>"),
                "系统代理配置方法必须接收 Lazy<IPAddress>，保证 proxyIp_.Value 仍在 try 内求值");
        }
    }

    /// <summary>
    /// hosts 写入分支：域名映射（<c>host ip</c> 形式取反序）与失败回滚逐字保留
    /// </summary>
    [Test]
    public void HostsWriteBlockIsPreservedVerbatim()
    {
        var statements = QUAL31Source.Statements(OperateSource);

        QUAL31Source.AssertBlock(statements, "hosts 域名映射",
            "proxyDomains.SelectMany(s =>",
            "{",
            "    if (s == null) return default!;",
            "    return s.ListeningDomainNamesArray.Select(host =>",
            "    {",
            "        if (host.Contains(' '))",
            "        {",
            "            var h = host.Split(' ');",
            "            return new KeyValuePair<string, string>(h[1], h[0]);",
            "        }",
            "        return new KeyValuePair<string, string>(host, localhost);",
            "    });",
            "}).ToDictionaryIgnoreRepeat(x => x.Key, y => y.Value);");

        QUAL31Source.AssertBlock(statements, "hosts 写入失败回滚",
            "var updateHostsResult = await hostsFileService.UpdateHosts(hosts);",
            "if (updateHostsResult.ResultType != OperationResultType.Success)",
            "{",
            "    if (OperatingSystem2.IsMacOS() || OperatingSystem2.IsLinux())",
            "    {",
            "        Browser2.Open(Constants.Urls.OfficialWebsite_UnixHostAccess);",
            "    }",
            "    await reverseProxyService.StopProxyAsync();",
            "    return Strings.OperationHostsError_.Format(updateHostsResult.Message);",
            "}");
    }

    /// <summary>
    /// 启动失败分支：端口文案、BindPortError 的 setcap、证书失败与日志顺序逐字保留
    /// </summary>
    [Test]
    public void StartFailureBlockIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(OperateSource), "启动失败分支",
            "var ports = proxyMode == ProxyMode.Hosts",
            "        ? (enableHttpProxyToHttps ? \"443、80\" : \"443\")",
            "        : proxyPort.ToString();",
            "if (startProxyResult.Code == StartProxyResultCode.BindPortError)",
            "{",
            "    if (!string.IsNullOrWhiteSpace(Plugin.Instance.SubProcessPath))",
            "    {",
            "        Process.Start(\"pkexec\", new string[] { \"setcap\", \"cap_net_bind_service=+eip\", Plugin.Instance.SubProcessPath }).WaitForExit();",
            "    }",
            "    reverseProxyService.Exit();",
            "    return GetStartProxyErrorMessage(StartProxyResultCode.BindPortError, ports)!;",
            "}",
            "if (IsCertificateFailureCode(startProxyResult.Code))",
            "    return new OperateProxyServiceResult(\"Certificate operation failed.\", CertificateError: startProxyResult.Code);",
            "Log.Error(nameof(ProxyService),",
            "    $\"StartProxy failed, code: {startProxyResult.Code}, detail: {startProxyResult.Exception}\",",
            "    \"启动加速服务失败\");",
            "return GetStartProxyErrorMessage(startProxyResult.Code, ports) ?? Strings.CommunityFix_OnRunCatch;");
    }

    /// <summary>
    /// 启动前的 DNS 检测分支逐字保留
    /// </summary>
    [Test]
    public void ProxyBeforeDnsCheckBlockIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(OperateSource), "启动前 DNS 检测",
            "var servers = proxyDNS.Split(new[] { '\\r', '\\n' }, StringSplitOptions.RemoveEmptyEntries)",
            "    .Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();",
            "using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));",
            "if (!await CheckDnsServersAsync(servers, timeout.Token))",
            "    Toast.Show(ToastIcon.Warning, Strings.L10nAccel_120);");
    }

    /// <summary>
    /// 脚本 IPC DTO 映射逐字保留（含 <c>ContinueWith</c> 形态）
    /// </summary>
    [Test]
    public void ScriptIpcDtoMappingIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(OperateSource), "脚本 IPC DTO 映射",
            "await EnableProxyScripts.ContinueWith(e =>",
            "{",
            "    scripts = e.Result?.Select(item => new ScriptIPCDTO(",
            "                   item.LocalId,",
            "                   item.CachePath,",
            "                   item.MatchDomainNamesArray,",
            "                   item.ExcludeDomainNames,",
            "                   item.Order)",
            "              ).ToImmutableArray();",
            "});");
    }

    /// <summary>
    /// 读取设置与归一化（端口 / 二级代理类型 / DNS 回退）逐字保留
    /// </summary>
    [Test]
    public void StartProxyOptionReadsArePreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(OperateSource), "启动设置读取与归一化",
            "bool isOnlyWorkSteamBrowser = ProxySettings.IsOnlyWorkSteamBrowser.Value;",
            "ushort proxyPort = ProxySettings.SystemProxyPortId.Value == 0 ? ProxySettings.SystemProxyPortId.Default : ProxySettings.SystemProxyPortId.Value;",
            "string? proxyIp = ProxySettings.SystemProxyIp.Value;",
            "proxyMode = defaultProxyMode;",
            "bool isProxyGOG = ProxySettings.IsProxyGOG.Value;",
            "bool onlyEnableProxyScript = ProxySettings.OnlyEnableProxyScript.Value;",
            "bool enableHttpProxyToHttps = ProxySettings.EnableHttpProxyToHttps.Value;",
            "bool socks5ProxyEnable = ProxySettings.Socks5ProxyEnable.Value ||",
            "    (OperatingSystem.IsAndroid() &&",
            "        ProxySettings.ProxyModeValue == ProxyMode.VPN);",
            "ushort socks5ProxyPortId = ProxySettings.Socks5ProxyPortId.Value;",
            "if (!ModelValidatorProvider.IsPortId(socks5ProxyPortId))",
            "    socks5ProxyPortId = IProxySettings.DefaultSocks5ProxyPortId;",
            "bool twoLevelAgentEnable = ProxySettings.TwoLevelAgentEnable.Value;",
            "ExternalProxyType twoLevelAgentProxyType = ProxySettings.TwoLevelAgentProxyType.Value;",
            "if (!twoLevelAgentProxyType.IsDefined())",
            "    twoLevelAgentProxyType = IReverseProxyService.Constants.DefaultTwoLevelAgentProxyType;",
            "string? twoLevelAgentIp = ReverseProxySettings.GetTwoLevelAgentIp(ProxySettings.TwoLevelAgentIp.Value);",
            "ushort twoLevelAgentPortId = ProxySettings.TwoLevelAgentPortId.Value;",
            "if (!ModelValidatorProvider.IsPortId(twoLevelAgentPortId))",
            "    twoLevelAgentPortId = IProxySettings.DefaultTwoLevelAgentPortId;",
            "string? twoLevelAgentUserName = ProxySettings.TwoLevelAgentUserName.Value;",
            "string? twoLevelAgentPassword = ProxySettings.TwoLevelAgentPassword.Value;",
            "ProxySettings.MigrateDnsServerList();",
            "string? proxyDNS = ProxySettings.ProxyMasterDns.Value;",
            "if (string.IsNullOrWhiteSpace(proxyDNS))",
            "    proxyDNS = IDnsAnalysisService.DefaultResolverServerList;");
    }

    /// <summary>
    /// 桌面平台覆盖（仅桌面构建生效）逐字保留
    /// </summary>
    [Test]
    public void DesktopPlatformOverrideBlockIsPreservedVerbatim()
    {
        var statements = QUAL31Source.Statements(OperateSource);

        // 第一行在设置读取里也出现过，所以从唯一的第二行开始做连续性断言
        QUAL31Source.AssertBlock(statements, "桌面平台覆盖",
            "proxyMode = ProxySettings.ProxyMode.Value;",
            "if (!proxyMode.IsDefined())",
            "    proxyMode = defaultProxyMode;",
            "isProxyGOG = ProxySettings.IsProxyGOG.Value;");

        Assert.That(statements, Does.Contain("isOnlyWorkSteamBrowser = ProxySettings.IsOnlyWorkSteamBrowser.Value;"),
            "桌面平台覆盖里的 IsOnlyWorkSteamBrowser 重新读取被改动");
    }

    /// <summary>
    /// <c>InitializeAsync</c>：四段初始化的先后与「失败即中止」不变
    /// </summary>
    [Test]
    public void InitializeAsyncKeepsItsStepOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(ServiceSource), "public async Task InitializeAsync()");

        QUAL31Source.AssertInOrder(body, "InitializeAsync",
            ["RegisterProxyTraySwitch()"],
            ["InitializeAccelerateAsync"],
            ["InitializeScriptAsync"],
            ["RefreshIpv6Support"],
            ["IsProgramStartupRunProxy()", "StartProxyOnProgramStartupAsync"],
            ["IsInitialized = true;"]);
    }

    /// <summary>
    /// <c>MaintainProxyAsync</c>：令牌刷新 → 运行判定 → 掉线标记 → 退避 → 恢复的顺序不变
    /// </summary>
    [Test]
    public void MaintainProxyKeepsItsRecoveryOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(ServiceSource), "async Task MaintainProxyAsync(DateTimeOffset now)");

        QUAL31Source.AssertInOrder(body, "MaintainProxyAsync",
            ["lastTokenRefresh = now", "RefreshServerSideProxyTokenIfNeededAsync"],
            ["reverseProxyService.ProxyRunning", "IsProxyRunningSafely"],
            ["ProxyStatus = false"],
            ["autoRecoveryPending = true"],
            ["lastRecovery = now", "RecoverProxyAsync"]);

        // 恢复流程本身被搬进 RecoverProxyAsync，这里逐字钉住它的语句
        QUAL31Source.AssertBlock(QUAL31Source.Statements(ServiceSource), "代理自动恢复",
            "var stopResult = await StopProxyServiceAsync(isRecovery: true);",
            "if (!string.IsNullOrWhiteSpace(stopResult.Error))",
            "{",
            "    IncreaseRecoveryBackoff();",
            "    return;",
            "}",
            "var startResult = await StartProxyServiceAsync();",
            "var newStatus = await startResult.OnStartedShowToastReturnProxyStatus();",
            "await MainThread2.InvokeOnMainThreadAsync(() => ProxyStatus = newStatus);",
            "autoRecoveryPending = !newStatus;",
            "if (newStatus)",
            "{",
            "    recoveryBackoff = TimeSpan.FromSeconds(30);",
            "    lastTokenRefresh = DateTimeOffset.UtcNow;",
            "}",
            "else",
            "{",
            "    IncreaseRecoveryBackoff();",
            "}");

        QUAL31Source.AssertBlockAfter(QUAL31Source.Statements(ServiceSource), "令牌定时刷新",
            "async Task RefreshServerSideProxyTokenIfNeededAsync(DateTimeOffset now)",
            "if (ProxyStatus &&",
            "    usesServerSideProxy &&",
            "    now - lastTokenRefresh >= TimeSpan.FromMinutes(1))",
            "{",
            "    lastTokenRefresh = now;",
            "    await TryRequestServerSideProxyToken();",
            "}");
    }

    /// <summary>
    /// <c>InitializeAccelerateAsync</c>：服务端 → 本地缓存 → 还原启用状态的顺序不变
    /// </summary>
    [Test]
    public void InitializeAccelerateKeepsItsLoadOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(ServiceSource), "public async Task InitializeAccelerateAsync()");

        QUAL31Source.AssertInOrder(body, "InitializeAccelerateAsync",
            ["accelerateLoadLock.WaitAsync()"],
            ["ProxyDomains.Clear()"],
            ["client.All()", "LoadAccelerateFromServerAsync"],
            ["LoadOrSaveLocalAccelerate()"],
            ["RestoreAccelerateEnableAllIds(items, enableItems)", "RestoreAccelerateEnableStatus"],
            ["IsLoadingAccelerate = false"]);
    }

    /// <summary>
    /// <c>DownloadScript</c>：加载标记、下载、构建、替换 / 新增与 finally 复位顺序不变
    /// </summary>
    [Test]
    public void DownloadScriptKeepsItsOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(ServiceSource), "public async void DownloadScript(ScriptDTO model)");

        QUAL31Source.AssertInOrder(body, "DownloadScript",
            ["model.IsLoading = true"],
            ["scriptManager.DownloadScriptAsync(model.UpdateLink)"],
            ["scriptManager.AddScriptAsync("],
            ["ProxyScripts.Replace(basicsItem, build.Content)", "ApplyDownloadedScript"],
            ["model.IsLoading = false"]);
    }

    /// <summary>
    /// <c>FixNetwork</c>：还原 hosts → Windows 网络重置 → 成功提示的顺序不变
    /// </summary>
    [Test]
    public void FixNetworkKeepsItsOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(ServiceSource), "public async void FixNetwork()");

        QUAL31Source.AssertInOrder(body, "FixNetwork",
            ["OnExitRestoreHosts()"],
            ["platformService.SetAsSystemProxyAsync(false)", "ResetWindowsNetworkAsync"],
            ["Toast.Show(ToastIcon.Success, Strings.FixNetworkComplete)"]);
    }

    /// <summary>
    /// 启用加速项的递归过滤逐字保留（子项部分选中时复制一份并过滤子项）
    /// </summary>
    [Test]
    public void EnabledProxyDomainFilterIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(ServiceSource), "启用加速项递归过滤",
            "return new AccelerateProjectDTO",
            "{",
            "    Name = item.Name,",
            "    Port = item.Port,",
            "    MatchDomainNames = item.MatchDomainNames,",
            "    ForwardDomainNames = item.ForwardDomainNames,",
            "    IgnoreSSLCertVerification = item.IgnoreSSLCertVerification,",
            "    FakeServerName = item.FakeServerName,",
            "    ProxyType = item.ProxyType,",
            "    ListenDomainNames = item.ListenDomainNames,",
            "    Checked = item.Checked,",
            "    Id = item.Id,",
            "    Order = item.Order,",
            "    FakeUserAgent = item.FakeUserAgent,",
            "    Version = item.Version,",
            "    ThreeStateEnable = item.ThreeStateEnable,",
            "    Items = item.Items.Where(x => x.ThreeStateEnable != false).ToList()",
            "};");
    }

    /// <summary>
    /// 服务端令牌失败提示的两个分支映射：未登录 → 提示先登录，已登录 → 专属的令牌获取失败文案
    /// </summary>
    /// <remarks>
    /// FIX43 把已登录分支从 <c>Strings.CommunityFix_ItemsEmpty</c>（与实际原因不符）换成
    /// <c>Strings.CommunityFix_ServerProxyTokenFailed</c>，断言强度不变：两个分支仍然各自钉住确切资源键。
    /// </remarks>
    [Test]
    public void ServerSideProxyTokenErrorMessageKeepsBothBranches()
    {
        var code = QUAL31Source.Code(OperateSource);

        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Contain("(UserService.Current.User?.Id ?? Guid.Empty) == Guid.Empty"));
            Assert.That(code, Does.Contain("? Strings.Error_PleaseLoginWattToolKit"));
            Assert.That(code, Does.Contain(": Strings.CommunityFix_ServerProxyTokenFailed;"));
            Assert.That(Strings.Error_PleaseLoginWattToolKit, Is.Not.Null.And.Not.Empty);
            Assert.That(Strings.CommunityFix_ServerProxyTokenFailed, Is.Not.Null.And.Not.Empty);
        });
    }

    #region 抽取出的纯函数行为

    /// <summary>
    /// 有子项时复制一份并过滤掉未启用的子项；没有子项时原样返回
    /// </summary>
    [Test]
    public void FilterEnabledItemsCopiesOnlyProjectsWithChildren()
    {
        var enabled = new AccelerateProjectDTO { Name = "enabled", ThreeStateEnable = true };
        var disabled = new AccelerateProjectDTO { Name = "disabled", ThreeStateEnable = false };
        var parent = new AccelerateProjectDTO
        {
            Name = "parent",
            Port = 8080,
            MatchDomainNames = "a.test",
            ForwardDomainNames = "b.test",
            IgnoreSSLCertVerification = true,
            FakeServerName = "sni.test",
            ProxyType = ProxyType.Redirect,
            ListenDomainNames = "listen.test",
            Checked = true,
            Id = Guid.NewGuid(),
            Order = 3,
            FakeUserAgent = "ua",
            Version = "1.0",
            ThreeStateEnable = null,
            Items = [enabled, disabled],
        };

        var filtered = ProxyService.FilterEnabledItems(parent);

        Assert.Multiple(() =>
        {
            Assert.That(filtered, Is.Not.SameAs(parent));
            Assert.That(filtered.Name, Is.EqualTo("parent"));
            Assert.That(filtered.Port, Is.EqualTo(8080));
            Assert.That(filtered.MatchDomainNames, Is.EqualTo("a.test"));
            Assert.That(filtered.ForwardDomainNames, Is.EqualTo("b.test"));
            Assert.That(filtered.IgnoreSSLCertVerification, Is.True);
            Assert.That(filtered.FakeServerName, Is.EqualTo("sni.test"));
            Assert.That(filtered.ProxyType, Is.EqualTo(ProxyType.Redirect));
            Assert.That(filtered.ListenDomainNames, Is.EqualTo("listen.test"));
            Assert.That(filtered.Checked, Is.True);
            Assert.That(filtered.Id, Is.EqualTo(parent.Id));
            Assert.That(filtered.Order, Is.EqualTo(3));
            Assert.That(filtered.FakeUserAgent, Is.EqualTo("ua"));
            Assert.That(filtered.Version, Is.EqualTo("1.0"));
            // ThreeStateEnable 的赋值会被 DTO 自身的 Checked 联动改写（拆分前就是如此），
            // 因此这里不断言它的最终值，改由语句块快照锁定 `ThreeStateEnable = item.ThreeStateEnable`
            Assert.That(filtered.Items!.Select(x => x.Name), Is.EqualTo(new[] { "enabled" }));
        });

        var leaf = new AccelerateProjectDTO { Name = "leaf", Items = null };
        Assert.That(ProxyService.FilterEnabledItems(leaf), Is.SameAs(leaf));
    }

    /// <summary>
    /// hosts 域名映射：<c>host ip</c> 形式取反序，其余映射到本机地址，重复域名保留第一条
    /// </summary>
    [Test]
    public void BuildHostsEntriesMapsListeningDomainsToTheLocalhost()
    {
        var domains = new[]
        {
            new AccelerateProjectDTO { Name = "first", ListenDomainNames = "a.test;1.2.3.4 b.test" },
            new AccelerateProjectDTO { Name = "second", ListenDomainNames = "a.test;c.test" },
        };

        var hosts = ProxyService.BuildHostsEntries(domains, "127.0.0.1");

        Assert.Multiple(() =>
        {
            // "1.2.3.4 b.test" 取反序：域名做键、IP 做值
            Assert.That(hosts["b.test"], Is.EqualTo("1.2.3.4"));
            // 普通监听域名映射到本机地址
            Assert.That(hosts["c.test"], Is.EqualTo("127.0.0.1"));
            // 重复域名保留第一条
            Assert.That(hosts["a.test"], Is.EqualTo("127.0.0.1"));
            Assert.That(hosts, Has.Count.EqualTo(3));
        });
    }

    #endregion 抽取出的纯函数行为
}
