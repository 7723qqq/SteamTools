// ReSharper disable once CheckNamespace
using BD.WTTS.Helpers;
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.Services;

partial class ProxyService
{
    const ProxyMode defaultProxyMode = ProxyMode.Hosts;
    const ushort httpsPort = 443;
    ProxyMode proxyMode = defaultProxyMode;

    static ProxyTokenCache? proxyTokenCache;
    static readonly SemaphoreSlim proxyTokenLock = new(1, 1);

    internal readonly record struct ProxyTokenCache(string Token, DateTimeOffset ExpiresAt, Guid UserId)
    {
        public bool IsValid(Guid userId, DateTimeOffset now)
            => UserId == userId && ExpiresAt > now.AddMinutes(5);
    }

    /// <summary>
    /// 启动代理服务
    /// </summary>
    /// <returns></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    async Task<OperateProxyServiceResult> StartProxyServiceAsync()
    {
        try
        {
            var result = await StartProxyServiceCoreAsync();
            return result;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    async Task<OperateProxyServiceResult> StartProxyServiceCoreAsync()
    {
        IReadOnlyCollection<AccelerateProjectDTO>? proxyDomains = EnableProxyDomains;
        bool isEnableScript = ProxySettings.IsEnableScript.Value;

        if (!proxyDomains.Any_Nullable())
        {
            // 没有勾选任何加速项时继续启动只会先弹一条警告、再弹「启动成功」，两条提示互相矛盾。
            // 只有「仅脚本」在当前代理模式下真的能工作时才保留启动，见 ShouldStartWithScriptsOnly。
            if (!ShouldStartWithScriptsOnly(isEnableScript, GetEffectiveProxyMode()))
                return Strings.CommunityFix_AccEmpty;
            Toast.Show(ToastIcon.Warning, Strings.CommunityFix_AccEmpty);
        }

        TrackStartProxyEvent();

        IReadOnlyCollection<ScriptIPCDTO>? scripts = default;
        var (isOnlyWorkSteamBrowser, proxyPort, proxyIp, isProxyGOG, onlyEnableProxyScript,
            enableHttpProxyToHttps, socks5ProxyEnable, socks5ProxyPortId, twoLevelAgentEnable,
            twoLevelAgentProxyType, twoLevelAgentIp, twoLevelAgentPortId, twoLevelAgentUserName,
            twoLevelAgentPassword, proxyDNS) = ReadStartProxyOptions();
        bool isSupportIpv6 = await RefreshIpv6Support();

        usesServerSideProxy = proxyDomains.Any_Nullable(s => s.ProxyType == ProxyType.ServerAccelerate || s.Items.Any_Nullable(x => x.ProxyType == ProxyType.ServerAccelerate));
        string? proxyToken = null;
        if (usesServerSideProxy)
        {
            proxyToken = await TryRequestServerSideProxyToken();
            // 服务端加速必须携带令牌，拿不到令牌时继续启动会得到「启动成功」但服务端加速完全不可用，
            // 因此这里直接中止并说明原因。
            if (string.IsNullOrEmpty(proxyToken))
                return GetServerSideProxyTokenErrorMessage();
        }

        if (ProxySettings.ProxyBeforeDNSCheck.Value)
        {
            await CheckProxyDnsServersAsync(proxyDNS);
        }

        Lazy<IPAddress> proxyIp_ = new(() => ReverseProxySettings.GetProxyIp(proxyIp));
        void SetProxyIp(IPAddress proxyIPAddress)
        {
            proxyIp_ = new(proxyIPAddress);
            proxyIp = proxyIPAddress.ToString();
        }

        if (isEnableScript)
        {
            scripts = await LoadScriptIpcDtosAsync();
        }

        ApplyDesktopPlatformOptions(ref isOnlyWorkSteamBrowser, ref isProxyGOG);

        // macOS\Linux 上目前因权限问题仅支持 0.0.0.0(IPAddress.Any)
        if ((OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            && IPAddress.IsLoopback(proxyIp_.Value))
        {
            SetProxyIp(IPAddress.Any);
        }

        //reverseProxyService.HostProxyPortId = ProxySettings.HostProxyPortId;

        this.RaisePropertyChanged(nameof(EnableProxyDomains));
        this.RaisePropertyChanged(nameof(EnableProxyScripts));

        switch (proxyMode)
        {
#if REMOVE_DNS_INTERCEPT
            case ProxyMode.DNSIntercept:
#endif
            case ProxyMode.Hosts:
                if (CheckHttpsPortInUse(proxyIp_) is { } httpsPortInUseError)
                    return httpsPortInUseError;
                break;

            case ProxyMode.System:
                if (OperatingSystem.IsWindows() &&
                    proxyIp_.Value.Equals(IPAddress.Any))
                {
                    SetProxyIp(IPAddress.Loopback);
                }
                break;

            case ProxyMode.PAC:
                if (OperatingSystem.IsWindows() &&
                    proxyIp_.Value.Equals(IPAddress.Any))
                {
                    SetProxyIp(IPAddress.Loopback);
                }
                break;
#if WINDOWS && !REMOVE_DNS_INTERCEPT
            case ProxyMode.DNSIntercept:
                {
                    await Mobius.Helpers.WinDivertInitHelper.InitializeAsync();
                }
                break;
#endif
        }

        if (!OperatingSystem.IsWindows() && IsRootCertificateMissing())
        {
            return Strings.Error_CheckRootCertificateFailed_;
        }

        ReverseProxySettings reverseProxySettings = new(proxyDomains, scripts,
            isEnableScript, isOnlyWorkSteamBrowser, proxyPort,
            proxyIp, proxyMode, isProxyGOG, onlyEnableProxyScript,
            enableHttpProxyToHttps, socks5ProxyEnable, socks5ProxyPortId,
            twoLevelAgentEnable, twoLevelAgentProxyType, twoLevelAgentIp,
            twoLevelAgentPortId, twoLevelAgentUserName, twoLevelAgentPassword, proxyDNS, isSupportIpv6, proxyToken);
        byte[] reverseProxySettings_ = Serializable.SMP2(reverseProxySettings);
        var startProxyResult = await reverseProxyService.StartProxyAsync(reverseProxySettings_);
        if (startProxyResult)
        {
            switch (proxyMode)
            {
                case ProxyMode.System:
                case ProxyMode.PAC:
                    if (await ConfigureSystemProxyAsync(proxyMode, proxyIp_, proxyPort) is { } systemProxyError)
                        return systemProxyError;
                    break;
                case ProxyMode.Hosts: // 启动加速服务后修改 Hosts 文件
                    if (await UpdateProxyHostsAsync(proxyDomains, proxyIp_, proxyIp, isEnableScript) is { } hostsError)
                        return hostsError;
                    break;
            }
            traySession = new(Stopwatch.GetTimestamp(),
                onlyEnableProxyScript || proxyDomains == null ? [] : proxyDomains.OrderBy(static project => project.Order)
                    .Select(static project => project.Name).ToArray(),
                ReadTrayTraffic);
            lastTokenRefresh = DateTimeOffset.UtcNow;
            StartTimer();
            return default;
        }
        else
        {
            return HandleStartProxyFailure(startProxyResult, enableHttpProxyToHttps, proxyPort);
        }
    }

    /// <summary>
    /// 启动加速前的埋点
    /// </summary>
    static void TrackStartProxyEvent()
    {
        TracepointHelper.TrackEvent("StartProxy", new Dictionary<string, string> {
            { "ProxyType", ProxySettings.ProxyMode.Value.ToString() },
            { "ProxyScriptStatus", ProxySettings.IsEnableScript.Value.ToString() },
        });
    }

    /// <summary>
    /// 读取启动代理服务所需的设置，并按原有顺序归一化端口、二级代理类型与 DNS
    /// </summary>
    /// <remarks>
    /// <c>proxyMode</c> 字段的复位保留在原来的相对位置，读取顺序与拆分前逐字一致。
    /// </remarks>
    (bool IsOnlyWorkSteamBrowser, ushort ProxyPort, string? ProxyIp, bool IsProxyGOG,
        bool OnlyEnableProxyScript, bool EnableHttpProxyToHttps, bool Socks5ProxyEnable,
        ushort Socks5ProxyPortId, bool TwoLevelAgentEnable, ExternalProxyType TwoLevelAgentProxyType,
        string? TwoLevelAgentIp, ushort TwoLevelAgentPortId, string? TwoLevelAgentUserName,
        string? TwoLevelAgentPassword, string ProxyDNS) ReadStartProxyOptions()
    {
        bool isOnlyWorkSteamBrowser = ProxySettings.IsOnlyWorkSteamBrowser.Value;
        ushort proxyPort = ProxySettings.SystemProxyPortId.Value == 0 ? ProxySettings.SystemProxyPortId.Default : ProxySettings.SystemProxyPortId.Value;
        string? proxyIp = ProxySettings.SystemProxyIp.Value;
        proxyMode = defaultProxyMode;
        bool isProxyGOG = ProxySettings.IsProxyGOG.Value;
        bool onlyEnableProxyScript = ProxySettings.OnlyEnableProxyScript.Value;
        bool enableHttpProxyToHttps = ProxySettings.EnableHttpProxyToHttps.Value;
        bool socks5ProxyEnable = ProxySettings.Socks5ProxyEnable.Value ||
            (OperatingSystem.IsAndroid() && // Android VPN 模式使用 tun2socks
                ProxySettings.ProxyModeValue == ProxyMode.VPN);
        ushort socks5ProxyPortId = ProxySettings.Socks5ProxyPortId.Value;
        if (!ModelValidatorProvider.IsPortId(socks5ProxyPortId))
            socks5ProxyPortId = IProxySettings.DefaultSocks5ProxyPortId;
        bool twoLevelAgentEnable = ProxySettings.TwoLevelAgentEnable.Value;
        ExternalProxyType twoLevelAgentProxyType = ProxySettings.TwoLevelAgentProxyType.Value;
        if (!twoLevelAgentProxyType.IsDefined())
            twoLevelAgentProxyType = IReverseProxyService.Constants.DefaultTwoLevelAgentProxyType;
        string? twoLevelAgentIp = ReverseProxySettings.GetTwoLevelAgentIp(ProxySettings.TwoLevelAgentIp.Value);
        ushort twoLevelAgentPortId = ProxySettings.TwoLevelAgentPortId.Value;
        if (!ModelValidatorProvider.IsPortId(twoLevelAgentPortId))
            twoLevelAgentPortId = IProxySettings.DefaultTwoLevelAgentPortId;
        string? twoLevelAgentUserName = ProxySettings.TwoLevelAgentUserName.Value;
        string? twoLevelAgentPassword = ProxySettings.TwoLevelAgentPassword.Value;
        ProxySettings.MigrateDnsServerList();
        string? proxyDNS = ProxySettings.ProxyMasterDns.Value;
        if (string.IsNullOrWhiteSpace(proxyDNS))
            proxyDNS = IDnsAnalysisService.DefaultResolverServerList;
        return (isOnlyWorkSteamBrowser, proxyPort, proxyIp, isProxyGOG, onlyEnableProxyScript,
            enableHttpProxyToHttps, socks5ProxyEnable, socks5ProxyPortId, twoLevelAgentEnable,
            twoLevelAgentProxyType, twoLevelAgentIp, twoLevelAgentPortId, twoLevelAgentUserName,
            twoLevelAgentPassword, proxyDNS);
    }

    /// <summary>
    /// 启动前检测设置里的 DNS 服务器是否可用
    /// </summary>
    async Task CheckProxyDnsServersAsync(string proxyDNS)
    {
        var servers = proxyDNS.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        if (!await CheckDnsServersAsync(servers, timeout.Token))
            Toast.Show(ToastIcon.Warning, Strings.L10nAccel_120);
    }

    /// <summary>
    /// 加载已启用脚本并映射为 IPC DTO
    /// </summary>
    async Task<IReadOnlyCollection<ScriptIPCDTO>?> LoadScriptIpcDtosAsync()
    {
        IReadOnlyCollection<ScriptIPCDTO>? scripts = default;
        await EnableProxyScripts.ContinueWith(e =>
        {
            scripts = e.Result?.Select(item => new ScriptIPCDTO(
                           item.LocalId,
                           item.CachePath,
                           item.MatchDomainNamesArray,
                           item.ExcludeDomainNames,
                           item.Order)
                      ).ToImmutableArray();
            //.Select(item =>
            //          new ScriptIPCDTO(
            //               item.LocalId,
            //               item.CachePath,
            //               item.MatchDomainNamesArray,
            //               item.ExcludeDomainNames)
            //          );
        });
        return scripts;
    }

    /// <summary>
    /// 桌面平台重新读取「仅 Steam 内置浏览器」「代理模式」与「加速 GOG」
    /// </summary>
    /// <remarks>
    /// 原代码整段位于桌面平台的 <c>#if</c> 之内，这里保留同样的条件编译，移动平台方法体为空。
    /// </remarks>
    void ApplyDesktopPlatformOptions(ref bool isOnlyWorkSteamBrowser, ref bool isProxyGOG)
    {
#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
#if MACCATALYST
                    if (OperatingSystem.IsMacOS())
#endif
        {
            isOnlyWorkSteamBrowser = ProxySettings.IsOnlyWorkSteamBrowser.Value;
            proxyMode = ProxySettings.ProxyMode.Value;
            if (!proxyMode.IsDefined())
                proxyMode = defaultProxyMode;
            isProxyGOG = ProxySettings.IsProxyGOG.Value;
        }
#endif
    }

    /// <summary>
    /// Hosts 模式下 443 端口是否被占用；被占用且不是 Linux 时返回提示文案，否则返回 <see langword="null"/>
    /// </summary>
    static string? CheckHttpsPortInUse(Lazy<IPAddress> proxyIp_)
    {
        var inUsePort = SocketHelper.IsUsePort(proxyIp_.Value, httpsPort);
        if (inUsePort)
        {
            if (!OperatingSystem.IsLinux())
            //{
            //    //if (string.IsNullOrWhiteSpace(Plugin.Instance.SubProcessPath))
            //    //{
            //    //}
            //    //    var processPath = Environment.ProcessPath;
            //    //    processPath.ThrowIsNull();
            //    //    var urlUnixHostAccess = string.Format(
            //    //        Constants.Urls.OfficialWebsite_UnixHostAccess_,
            //    //        WebUtility.UrlEncode(processPath));
            //    //    Browser2.Open(urlUnixHostAccess);
            //}
            //else
            {
                string? error_CommunityFix_StartProxyFaild443 = default;
                if (OperatingSystem.IsWindows())
                {
#pragma warning disable CA1416 // 验证平台兼容性
                    var p = SocketHelper.GetProcessByTcpPort(httpsPort);
#pragma warning restore CA1416 // 验证平台兼容性
                    if (p != null)
                    {
                        error_CommunityFix_StartProxyFaild443 =
                            Strings.CommunityFix_StartProxyFaild443___.Format(
                                httpsPort, p.ProcessName, p.Id);
                    }
                }
                error_CommunityFix_StartProxyFaild443 ??=
                    Strings.CommunityFix_StartProxyFaild443_.Format(httpsPort);
                return error_CommunityFix_StartProxyFaild443;
            }
        }
        return null;
    }

    /// <summary>
    /// 非 Windows 平台启动前检查根证书是否已安装
    /// </summary>
    bool IsRootCertificateMissing()
    {
        var checkRootCertificateCode = ICertificateManager.Constants.CheckRootCertificate(
              platformService,
              ICertificateManager.Constants.Instance);
        return checkRootCertificateCode != StartProxyResultCode.Ok;
    }

    /// <summary>
    /// 启动成功后把 System / PAC 模式写入系统代理设置；失败时回滚代理服务并返回提示文案
    /// </summary>
    /// <remarks>
    /// <paramref name="proxyIp_"/> 必须传 <see cref="Lazy{T}"/> 本身：<c>proxyIp_.Value</c> 要在 try 内求值，
    /// 否则 Lazy 工厂抛异常时不会回滚代理服务。
    /// </remarks>
    async Task<string?> ConfigureSystemProxyAsync(ProxyMode proxyMode, Lazy<IPAddress> proxyIp_, ushort proxyPort)
    {
        try
        {
            var configured = proxyMode == ProxyMode.System
                ? await platformService.SetAsSystemProxyAsync(true, proxyIp_.Value, proxyPort)
                : await platformService.SetAsSystemPACProxyAsync(true, $"http://{proxyIp_.Value}:{proxyPort}/pac");
            if (!configured)
            {
                await reverseProxyService.StopProxyAsync();
                return proxyMode == ProxyMode.System ? Strings.CommunityFix_SetAsSystemProxyFail : Strings.CommunityFix_SetAsSystemPACProxyFail;
            }
        }
        catch
        {
            await reverseProxyService.StopProxyAsync();
            throw;
        }
        return null;
    }

    /// <summary>
    /// 由加速项生成要写入 hosts 的域名映射
    /// </summary>
    /// <remarks>
    /// 监听域名形如 <c>host ip</c> 时取反序（域名为键、IP 为值），否则域名映射到 <paramref name="localhost"/>。
    /// </remarks>
    internal static Dictionary<string, string> BuildHostsEntries(
        IEnumerable<AccelerateProjectDTO> proxyDomains, string localhost)
    {
        return proxyDomains.SelectMany(s =>
        {
            if (s == null) return default!;

            return s.ListeningDomainNamesArray.Select(host =>
            {
                if (host.Contains(' '))
                {
                    var h = host.Split(' ');
                    return new KeyValuePair<string, string>(h[1], h[0]);
                }
                return new KeyValuePair<string, string>(host, localhost);
            });
        }).ToDictionaryIgnoreRepeat(x => x.Key, y => y.Value);
    }

    /// <summary>
    /// 启动成功后写入 hosts；失败时回滚代理服务并返回提示文案
    /// </summary>
    async Task<string?> UpdateProxyHostsAsync(
        IReadOnlyCollection<AccelerateProjectDTO>? proxyDomains,
        Lazy<IPAddress> proxyIp_,
        string? proxyIp,
        bool isEnableScript)
    {
        if (proxyDomains.Any_Nullable())
        {
            var localhost = IPAddress.Any.Equals(proxyIp_.Value) ?
                IPAddress.Loopback.ToString() : proxyIp!;
            var hosts = BuildHostsEntries(proxyDomains, localhost);
            if (isEnableScript)
            {
                hosts.TryAdd(IReverseProxyService.Constants.LocalDomain, localhost);
            }
            var updateHostsResult = await hostsFileService.UpdateHosts(hosts);
            if (updateHostsResult.ResultType != OperationResultType.Success)
            {
                if (OperatingSystem2.IsMacOS() || OperatingSystem2.IsLinux())
                {
                    Browser2.Open(Constants.Urls.OfficialWebsite_UnixHostAccess);
                    //platformService.RunShell($" \\cp \"{Path.Combine(IOPath.CacheDirectory, "hosts")}\" \"{platformService.HostsFilePath}\"");
                }
                await reverseProxyService.StopProxyAsync();
                return Strings.OperationHostsError_.Format(updateHostsResult.Message);
            }
        }
        return null;
    }

    /// <summary>
    /// 启动失败后的处理：按失败码给出可行动的提示，证书类失败交给 <see cref="CertificateFailurePresenter"/>
    /// </summary>
    OperateProxyServiceResult HandleStartProxyFailure(
        StartProxyResult startProxyResult,
        bool enableHttpProxyToHttps,
        ushort proxyPort)
    {
        var ports = proxyMode == ProxyMode.Hosts
                ? (enableHttpProxyToHttps ? "443、80" : "443")
                : proxyPort.ToString();
        if (startProxyResult.Code == StartProxyResultCode.BindPortError)
        {
            if (!string.IsNullOrWhiteSpace(Plugin.Instance.SubProcessPath))
            {
                Process.Start("pkexec", new string[] { "setcap", "cap_net_bind_service=+eip", Plugin.Instance.SubProcessPath }).WaitForExit();
            }
            //新线程等待 IPC 错误返回后 Kill 自己 Linux 修改权限需要重新启动
            reverseProxyService.Exit();
            return GetStartProxyErrorMessage(StartProxyResultCode.BindPortError, ports)!;
        }

        if (IsCertificateFailureCode(startProxyResult.Code))
            return new OperateProxyServiceResult("Certificate operation failed.", CertificateError: startProxyResult.Code);

        // 失败原因只写日志：Toast 只能给用户一句可行动的提示，
        // 不能把内部失败码与整条异常堆栈弹出来。
        Log.Error(nameof(ProxyService),
            $"StartProxy failed, code: {startProxyResult.Code}, detail: {startProxyResult.Exception}",
            "启动加速服务失败");
        return GetStartProxyErrorMessage(startProxyResult.Code, ports) ?? Strings.CommunityFix_OnRunCatch;
    }

    /// <summary>
    /// 是否为证书相关失败（含已废弃但旧子进程仍可能返回的 <see cref="StartProxyResultCode.SetupRootCertificateFail"/>）
    /// </summary>
    static bool IsCertificateFailureCode(StartProxyResultCode code)
    {
#pragma warning disable CS0618 // 旧版子进程仍可能返回已废弃的证书失败码
        if (code == StartProxyResultCode.SetupRootCertificateFail) return true;
#pragma warning restore CS0618
        return CertificateFailurePresenter.IsCertificateFailure(code);
    }

    /// <summary>
    /// 按失败码生成启动失败的提示文案
    /// </summary>
    /// <param name="code">启动代理失败码</param>
    /// <param name="ports">当前加速模式下需要监听的端口</param>
    /// <returns>证书类失败返回 <see langword="null"/>，交由 <see cref="CertificateFailurePresenter"/> 单独弹窗</returns>
    internal static string? GetStartProxyErrorMessage(StartProxyResultCode code, string ports)
    {
        if (IsCertificateFailureCode(code)) return null;
        return code switch
        {
            StartProxyResultCode.BindPortError => Strings.Error_BindPortError_.Format(ports),
            StartProxyResultCode.ListenerBindFailed => string.Format(Strings.L10nAccel_121, ports),
            StartProxyResultCode.IpcCallFailOrDefault => Strings.L10nAccel_068,
            // ICU 检测失败、设置反序列化失败与未处理异常各自有专属资源串（FIX43 补齐），
            // 提示只给用户可行动的一句话，不拼接内部枚举名，也不把异常堆栈弹给用户
            StartProxyResultCode.IcuTestFail => Strings.CommunityFix_IcuTestFail,
            StartProxyResultCode.DeserializeReverseProxySettingsFail => Strings.CommunityFix_DeserializeSettingsFail,
            StartProxyResultCode.Exception => Strings.CommunityFix_StartProxyUnhandledException,
            // 未知失败码（将来新增的枚举值）统一提示「启动网络加速失败」，具体失败码写入日志
            _ => Strings.CommunityFix_OnRunCatch,
        };
    }

    /// <summary>
    /// 服务端加速令牌获取失败时的提示：未登录时提示先登录，已登录时提示检查网络
    /// </summary>
    /// <remarks>
    /// 已登录分支原先复用 <c>Strings.CommunityFix_ItemsEmpty</c>（「获取加速信息失败」类文案），
    /// 与「令牌获取失败」的实际原因不符，FIX43 换成专属资源串 <c>Strings.CommunityFix_ServerProxyTokenFailed</c>。
    /// </remarks>
    internal static string GetServerSideProxyTokenErrorMessage() =>
        (UserService.Current.User?.Id ?? Guid.Empty) == Guid.Empty
            ? Strings.Error_PleaseLoginWattToolKit
            : Strings.CommunityFix_ServerProxyTokenFailed;

    /// <summary>
    /// 当前生效的代理模式：取设置值，设置值无效时回退到默认模式（与启动流程中桌面平台取值方式一致）
    /// </summary>
    static ProxyMode GetEffectiveProxyMode()
    {
        var mode = ProxySettings.ProxyMode.Value;
        return mode.IsDefined() ? mode : defaultProxyMode;
    }

    /// <summary>
    /// 未勾选任何加速项时，是否仍应为了脚本注入而启动代理服务
    /// </summary>
    /// <remarks>
    /// 脚本注入的唯一入口是 <see cref="IReverseProxyService.Constants.LocalDomain"/>，
    /// 而 Hosts 模式下该域名只有在存在加速项时才会写进 hosts（见本文件 Hosts 分支），
    /// 因此 Hosts 模式下「仅脚本」启动既没有加速也没有脚本注入，只会先弹警告再弹「启动成功」。
    /// 只有 System / PAC 等系统代理接管全部流量的模式才真的需要这个例外。
    /// </remarks>
    /// <param name="isEnableScript">是否启用脚本</param>
    /// <param name="proxyMode">当前生效的代理模式</param>
    internal static bool ShouldStartWithScriptsOnly(bool isEnableScript, ProxyMode proxyMode) =>
        isEnableScript && proxyMode != ProxyMode.Hosts;

    /// <summary>
    /// 停止代理服务
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    async Task<OperateProxyServiceResult> StopProxyServiceAsync(bool isExit = false, bool isRecovery = false)
    {
        try
        {
            var result = await StopProxyServiceCoreAsync(isExit, isRecovery);
            return result;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    async Task<OperateProxyServiceResult> StopProxyServiceCoreAsync(bool isExit, bool isRecovery)
    {
        bool callSet = true;
#if WINDOWS
        if (isExit && !platformService.IsAdministrator)
        {
            // Windows 平台非管理员权限进程退出时候忽略，由管理员进程退出时执行清空系统代理配置
            callSet = false;
        }
#endif
        switch (proxyMode) // 先停止接入代理流量
        {
#if REMOVE_DNS_INTERCEPT
            case ProxyMode.DNSIntercept:
#endif
            case ProxyMode.Hosts:
                var needClear = hostsFileService.ContainsHostsByTag();
                if (needClear)
                {
                    var removeHostsResult = await hostsFileService.RemoveHostsByTag();
                    if (removeHostsResult.ResultType != OperationResultType.Success)
                    {
                        // 退出时候不打开浏览器
                        if (!isExit && (OperatingSystem.IsMacOS() ||
                            (OperatingSystem.IsLinux() && !platformService.IsAdministrator)))
                        {
                            Browser2.Open(Constants.Urls.OfficialWebsite_UnixHostAccess);
                        }

                        // 还原 Hosts 失败阻止停止代理，因停止可能会导致写入部分 hosts 文件中的域名无法访问
                        if (!isExit)
                        {
                            return Strings.OperationHostsError_.Format(removeHostsResult.Message);
                        }
                    }
                }
                break;

            case ProxyMode.System:
                if (callSet)
                {
                    await platformService.SetAsSystemProxyAsync(false);
                }
                break;

            case ProxyMode.PAC:
                if (callSet)
                {
                    await platformService.SetAsSystemPACProxyAsync(false);
                }
                break;
#if WINDOWS && !REMOVE_DNS_INTERCEPT
            case ProxyMode.DNSIntercept:
                {
                    // 停止时也调用初始化
                    await Mobius.Helpers.WinDivertInitHelper.InitializeAsync();
                }
                break;
#endif
        }
#if MACOS
        await reverseProxyService.StopProxyAsync(); // 停止代理服务
#else
        await reverseProxyService.StopProxyAsync(); // 停止代理服务
#endif
        if (!isRecovery)
            StopTimer(); // 停止 UI 计时器
        traySession = null;
        return default;
    }

    /// <summary>
    /// 尝试获取服务端代理token
    /// </summary>
    /// <returns></returns>
    async Task<string?> TryRequestServerSideProxyToken()
    {
        var userId = UserService.Current.User?.Id ?? Guid.Empty;
        var cached = proxyTokenCache;
        if (cached is { } value && value.IsValid(userId, DateTimeOffset.UtcNow))
        {
            await TryUpdateServerSideProxyTokenAsync(value.Token);
            return value.Token;
        }

        await proxyTokenLock.WaitAsync();
        try
        {
            cached = proxyTokenCache;
            if (cached is { } current && current.IsValid(userId, DateTimeOffset.UtcNow))
            {
                await TryUpdateServerSideProxyTokenAsync(current.Token);
                return current.Token;
            }

            using CancellationTokenSource cts = new();
            cts.CancelAfter(TimeSpan.FromSeconds(4.99D));
            var resp = await IMicroServiceClient.Instance.Account
                .GenerateServerSideProxyToken(cts.Token);

            if (resp != null &&
                !string.IsNullOrEmpty(resp.Content?.AccessToken) &&
                resp.Content.ExpiresIn > DateTimeOffset.UtcNow)
            {
                var token = resp.Content.AccessToken;
                proxyTokenCache = new ProxyTokenCache(
                    token, resp.Content.ExpiresIn, userId);
                await TryUpdateServerSideProxyTokenAsync(token);
                return token;
            }
        }
        catch (OperationCanceledException)
        {
            // 请求令牌超时：调用方会中止启动并提示用户，这里只记录原因，不弹原始异常
            Log.Error(nameof(ProxyService), "Requesting the server-side proxy token timed out.", "获取服务端加速令牌超时");
        }
        catch (Exception ex)
        {
            // 调用方会中止启动并提示用户，这里只记录原因，避免再弹一条原始异常提示
            Log.Error(nameof(ProxyService), ex, "Failed to request the server-side proxy token.");
        }
        finally
        {
            proxyTokenLock.Release();
        }

        return cached is { } fallback && fallback.UserId == userId
            ? fallback.Token
            : null;
    }

    async Task TryUpdateServerSideProxyTokenAsync(string token)
    {
        try
        {
            if (reverseProxyService.ProxyRunning)
                reverseProxyService.UpdateServerSideProxyToken(token);
        }
        catch (Exception ex)
        {
            Log.Error(nameof(ProxyService), ex, "Failed to update the server-side proxy token.");
        }
    }

    /// <summary>
    /// 操作代理服务返回结果
    /// </summary>
    /// <param name="Error"></param>
    readonly record struct OperateProxyServiceResult(string? Error, Exception? Exception = null, StartProxyResultCode? CertificateError = null)
    {
        public static implicit operator OperateProxyServiceResult(string error) => new(error);

        public static implicit operator OperateProxyServiceResult(Exception exception) => new(exception.Message, exception);

        /// <summary>
        /// 将返回结果使用 Toast 显示并且返回当前应设置的代理状态
        /// </summary>
        /// <returns></returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public async Task<bool> OnStartedShowToastReturnProxyStatus()
        {
            bool proxyStatus;
            if (string.IsNullOrWhiteSpace(Error))
            {
                Toast.Show(ToastIcon.Success, Strings.CommunityFix_StartProxySuccess);
                proxyStatus = true;
            }
            else if (CertificateError is { } certificateError)
            {
                await CertificateFailurePresenter.ShowAsync(certificateError);
                proxyStatus = false;
            }
            else if (Exception != null)
            {
                Exception.LogAndShowT(nameof(ProxyService));
                proxyStatus = false;
            }
            else
            {
                Toast.Show(ToastIcon.Error, Error);
                proxyStatus = false;
            }
            return proxyStatus;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool OnStopedShowToastReturnProxyStatus()
        {
            bool proxyStatus = default;
            if (!string.IsNullOrWhiteSpace(Error))
            {
                Toast.Show(ToastIcon.Error, Error);
                proxyStatus = true;
            }
            else if (Exception != null)
            {
                Exception.LogAndShowT(nameof(ProxyService));
                proxyStatus = true;
            }
            return proxyStatus;
        }
    }

    static async Task<bool> CheckDnsServersAsync(IEnumerable<string> servers, CancellationToken cancellationToken)
    {
        const string testDomain = "dnscheck-test.steampp.net";
        foreach (var server in servers)
        {
            if (cancellationToken.IsCancellationRequested)
                break;
            try
            {
                var (_, addresses) = server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? await INetworkTestService.Instance.TestDNSOverHttpsAsync(testDomain, server, cancellationToken: cancellationToken)
                    : await INetworkTestService.Instance.TestDNSAsync(testDomain,
                        string.Equals(server, "System Default", StringComparison.OrdinalIgnoreCase) ? "System Default" : server,
                        53, cancellationToken: cancellationToken);
                if (addresses.Length > 0)
                    return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error(nameof(StartOrStopProxyService), ex.ToString(), "DNS检测出错");
            }
        }
        return false;
    }
}
