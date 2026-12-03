using BD.WTTS.Models;
using BD.WTTS.UI.ViewModels;

namespace BD.WTTS.UnitTest;

/// <summary>
/// WinAuth 令牌导入逐行容错与行号提示的回归测试（UX23 #15）
/// </summary>
/// <remarks>
/// <para>
/// 旧实现的 try 在 foreach 之外，任一行抛异常即停止后续所有行；保存失败时静默 return；
/// 第二条提示写的是「at line」却拼了 <c>ex.Message</c> 而不是行号。
/// </para>
/// <para>
/// 用例只使用 HOTP 与 Steam 链接：<c>GoogleAuthenticator.Enroll</c> 会调用 <c>Sync()</c> 请求
/// Google 服务器，测试不允许访问网络。
/// </para>
/// </remarks>
[TestFixture]
public sealed class UX23AuthenticatorImportTest
{
    const string hotpUrl = "otpauth://hotp/Example:alice@example.com?secret=JBSWY3DPEHPK3PXP&counter=1";
    const string steamUrl = "otpauth://totp/Steam:alice?secret=JBSWY3DPEHPK3PXP&deviceid=android";

    [Test]
    public void ParseWinAuthUrlReadsIssuerAndLabel()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(hotpUrl);

        Assert.Multiple(() =>
        {
            Assert.That(dto.Name, Is.EqualTo("Example (alice@example.com)"));
            Assert.That(dto.Value, Is.Not.Null);
        });
    }

    [Test]
    public void ParseWinAuthUrlRejectsUnsupportedSchemesAndHosts()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => AuthenticatorImportPageViewModel.ParseWinAuthUrl("https://example.com/?secret=JBSWY3DPEHPK3PXP"),
                Throws.TypeOf<ApplicationException>());
            Assert.That(() => AuthenticatorImportPageViewModel.ParseWinAuthUrl("otpauth://unknown/a?secret=JBSWY3DPEHPK3PXP"),
                Throws.TypeOf<ApplicationException>());
            Assert.That(() => AuthenticatorImportPageViewModel.ParseWinAuthUrl("otpauth://totp/a"),
                Throws.TypeOf<ApplicationException>());
            Assert.That(() => AuthenticatorImportPageViewModel.ParseWinAuthUrl("not-a-uri"),
                Throws.TypeOf<UriFormatException>());
        });
    }

    [Test]
    public async Task AnInvalidLineDoesNotStopTheRestOfTheFileAndReportsTheRealLineNumber()
    {
        var lines = new[]
        {
            "# comment",     // 1 注释，跳过
            hotpUrl,         // 2 有效
            "not-a-uri",     // 3 无效
            string.Empty,    // 4 空行，跳过
            steamUrl,        // 5 有效
        };

        var saved = new List<string>();
        var result = await AuthenticatorImportPageViewModel.ImportWinAuthLinesAsync(
            lines,
            dto =>
            {
                saved.Add(dto.Name!);
                return Task.FromResult(true);
            });

        Assert.Multiple(() =>
        {
            Assert.That(result.Imported, Is.EqualTo(2), "单行失败不能中止整份文件");
            Assert.That(result.FailedLines, Is.EqualTo(new[] { 3 }), "失败行号必须是文件中的真实行号");
            Assert.That(saved, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task ASaveFailureIsRecordedAndTheRemainingLinesAreStillImported()
    {
        var lines = new[] { hotpUrl, steamUrl, hotpUrl };

        var index = 0;
        var result = await AuthenticatorImportPageViewModel.ImportWinAuthLinesAsync(
            lines,
            _ => Task.FromResult(++index != 2));

        Assert.Multiple(() =>
        {
            Assert.That(result.Imported, Is.EqualTo(2));
            Assert.That(result.FailedLines, Is.EqualTo(new[] { 2 }));
        });
    }

    [Test]
    public async Task BlankAndCommentLinesAreSkippedWithoutBeingCountedAsFailures()
    {
        var lines = new[] { string.Empty, "   ", "# comment", hotpUrl };

        var result = await AuthenticatorImportPageViewModel.ImportWinAuthLinesAsync(
            lines,
            _ => Task.FromResult(true));

        Assert.Multiple(() =>
        {
            Assert.That(result.Imported, Is.EqualTo(1));
            Assert.That(result.FailedLines, Is.Empty);
        });
    }

    [Test]
    public async Task BeforeSaveRunsForEveryImportedLine()
    {
        var lines = new[] { hotpUrl, steamUrl };
        var synced = 0;

        var result = await AuthenticatorImportPageViewModel.ImportWinAuthLinesAsync(
            lines,
            _ => Task.FromResult(true),
            _ => synced++);

        Assert.Multiple(() =>
        {
            Assert.That(result.Imported, Is.EqualTo(2));
            Assert.That(synced, Is.EqualTo(2));
        });
    }
}
