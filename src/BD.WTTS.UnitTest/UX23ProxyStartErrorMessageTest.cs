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
            Assert.That(message, Is.EqualTo(Strings.CommunityFix_OnRunCatch));
            Assert.That(message, Does.Not.Contain("System."));
            Assert.That(message, Does.Not.Contain("Exception"));
        });
    }
}
