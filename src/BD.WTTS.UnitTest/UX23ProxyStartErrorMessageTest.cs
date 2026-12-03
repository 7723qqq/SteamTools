using BD.WTTS.Client.Resources;
using BD.WTTS.Services;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 加速启动失败文案映射的回归测试（UX23 ★5）
/// </summary>
/// <remarks>
/// <para>
/// 旧实现把所有未单独处理的失败码都套用「权限不足或端口{0}被占用」，并拼接拼写错误的
/// <c>StaartProxyErrorCode:</c> 与内部枚举名；<see cref="StartProxyResultCode.Exception"/> 分支
/// 更是把 <c>startProxyResult.Exception?.ToString()</c>（整条异常堆栈）直接作为 Toast 文案。
/// </para>
/// </remarks>
[TestFixture]
public sealed class UX23ProxyStartErrorMessageTest
{
    const string ports = "443";

    [Test]
    public void NoFailureCodeProducesInternalIdentifiersOrStackTraces()
    {
        foreach (var code in Enum.GetValues<StartProxyResultCode>())
        {
            var message = ProxyService.GetStartProxyErrorMessage(code, ports);

            if (message is null)
            {
                // 证书类失败必须交给 CertificateFailurePresenter 单独弹窗
#pragma warning disable CS0618 // 旧版子进程仍可能返回已废弃的证书失败码
                var isCertificateFailure = CertificateFailurePresenter.IsCertificateFailure(code) ||
                    code == StartProxyResultCode.SetupRootCertificateFail;
#pragma warning restore CS0618
                Assert.That(isCertificateFailure, Is.True, $"{code} 返回 null 但不是证书类失败");
                continue;
            }

            Assert.Multiple(() =>
            {
                Assert.That(message, Is.Not.Null.And.Not.Empty, $"{code} 必须有提示文案");
                Assert.That(message, Does.Not.Contain("Staart"), $"{code} 不应再出现拼写错误的 Staart");
                Assert.That(message, Does.Not.Contain("StartProxyErrorCode"), $"{code} 不应暴露内部标识");
                Assert.That(message, Does.Not.Contain(code.ToString()), $"{code} 不应把内部枚举名暴露给用户");
                // 堆栈行形如 "   at Namespace.Type.Method(...)"
                Assert.That(message, Does.Not.Match(@"(?m)^\s*at\s+\S"),
                    $"{code} 不应把异常堆栈弹给用户");
            });
        }
    }

    [Test]
    public void PortListenerAndIpcFailuresKeepDistinctMessages()
    {
        var bindPort = ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.BindPortError, ports);
        var listener = ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.ListenerBindFailed, ports);
        var ipc = ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.IpcCallFailOrDefault, ports);

        Assert.Multiple(() =>
        {
            Assert.That(Strings.Error_BindPortError_, Is.Not.Null.And.Not.Empty);
            Assert.That(Strings.L10nAccel_121, Is.Not.Null.And.Not.Empty);
            Assert.That(Strings.L10nAccel_068, Is.Not.Null.And.Not.Empty);

            Assert.That(bindPort, Is.EqualTo(Strings.Error_BindPortError_.Format(ports)));
            Assert.That(listener, Is.EqualTo(string.Format(Strings.L10nAccel_121, ports)));
            Assert.That(ipc, Is.EqualTo(Strings.L10nAccel_068));

            // 端口被占用、监听失败、无法连接加速服务是三种不同原因，文案不能互相套用
            Assert.That(bindPort, Is.Not.EqualTo(listener));
            Assert.That(ipc, Is.Not.EqualTo(bindPort));
            Assert.That(ipc, Is.Not.EqualTo(listener));
        });
    }

    [Test]
    public void CertificateFailuresAreLeftToTheCertificatePresenter()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.TrustRootCertificateFail, ports), Is.Null);
            Assert.That(ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.GenerateCertificateFail, ports), Is.Null);
            Assert.That(ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.KeyIsolationServiceDisabled, ports), Is.Null);
            Assert.That(ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.CertificateOperationFailed, ports), Is.Null);
        });
    }

    [Test]
    public void UnhandledExceptionFailureDoesNotLeakTheExceptionText()
    {
        var message = ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.Exception, ports);

        Assert.Multiple(() =>
        {
            Assert.That(message, Is.Not.Null.And.Not.Empty);
            // FIX43：未处理异常改用专属资源串（原先与未知失败码共用 CommunityFix_OnRunCatch），
            // 断言强度不变：仍然钉住这个失败码对应的确切资源
            Assert.That(message, Is.EqualTo(Strings.CommunityFix_StartProxyUnhandledException));
            Assert.That(message, Does.Not.Contain("System."));
            Assert.That(message, Does.Not.Contain("Exception"));
        });
    }

    /// <summary>
    /// FIX43：ICU 检测失败与设置反序列化失败各自有专属资源串，不再与未知失败码共用通用文案
    /// </summary>
    [Test]
    public void IcuAndSettingsDeserializationFailuresUseTheirOwnResources()
    {
        var icu = ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.IcuTestFail, ports);
        var deserialize = ProxyService.GetStartProxyErrorMessage(StartProxyResultCode.DeserializeReverseProxySettingsFail, ports);

        Assert.Multiple(() =>
        {
            Assert.That(Strings.CommunityFix_IcuTestFail, Is.Not.Null.And.Not.Empty);
            Assert.That(Strings.CommunityFix_DeserializeSettingsFail, Is.Not.Null.And.Not.Empty);

            Assert.That(icu, Is.EqualTo(Strings.CommunityFix_IcuTestFail));
            Assert.That(deserialize, Is.EqualTo(Strings.CommunityFix_DeserializeSettingsFail));

            // 三种原因必须给出三种不同的提示，且都不再退化成通用文案
            Assert.That(icu, Is.Not.EqualTo(Strings.CommunityFix_OnRunCatch));
            Assert.That(deserialize, Is.Not.EqualTo(Strings.CommunityFix_OnRunCatch));
            Assert.That(icu, Is.Not.EqualTo(deserialize));
        });
    }

    /// <summary>
    /// 未勾选任何加速项时的「仅脚本」例外只能覆盖脚本注入真正能工作的模式（#7）
    /// </summary>
    /// <remarks>
    /// Hosts 模式下脚本注入入口 <c>local.steampp.net</c> 只有在存在加速项时才会写进 hosts，
    /// 因此默认模式下继续启动只会先弹「没有启用任何加速项！！」再弹「启动成功」。
    /// </remarks>
    [Test]
    public void HostsModeNeverStartsWithScriptsOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxyService.ShouldStartWithScriptsOnly(isEnableScript: true, ProxyMode.Hosts), Is.False,
                "Hosts 模式下既没有加速也没有脚本注入，必须中止启动");
            Assert.That(ProxyService.ShouldStartWithScriptsOnly(isEnableScript: false, ProxyMode.Hosts), Is.False);
        });
    }

    [Test]
    public void SystemAndPacModesKeepTheScriptsOnlyStart()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxyService.ShouldStartWithScriptsOnly(isEnableScript: true, ProxyMode.System), Is.True,
                "系统代理接管全部流量，仅脚本模式仍可用");
            Assert.That(ProxyService.ShouldStartWithScriptsOnly(isEnableScript: true, ProxyMode.PAC), Is.True);
            Assert.That(ProxyService.ShouldStartWithScriptsOnly(isEnableScript: false, ProxyMode.System), Is.False);
            Assert.That(ProxyService.ShouldStartWithScriptsOnly(isEnableScript: false, ProxyMode.PAC), Is.False);
        });
    }
}
