using BD.WTTS.Models;
using BD.WTTS.UI.ViewModels;
using WinAuth;

namespace BD.WTTS.UnitTest;

/// <summary>
/// <see cref="AuthenticatorImportPageViewModel"/> WinAuth 导入路径的行为测试（QUAL32）
/// </summary>
/// <remarks>
/// <para>
/// 任务书里点名的 <c>ImportFromWinAuthFile</c> 目前只有 46 行：M23 已经把逐行容错
/// （<c>ImportWinAuthLinesAsync</c>）与单行解析（<c>ParseWinAuthUrl</c>）拆了出去，
/// 真正超长的是 149 行的 <c>ParseWinAuthUrl</c>。本任务拆分的是后者，
/// 因此这里把它的每一条分支都冻结成行为断言。
/// </para>
/// <para>
/// 黄金值取自拆分前的实现：先让这些用例在未改动的生产代码上变绿，再开始抽取。
/// </para>
/// </remarks>
[TestFixture]
public sealed class QUAL32AuthenticatorImportTest
{
    const string Secret = "JBSWY3DPEHPK3PXP";

    static byte[] SecretBytes => Base32.GetInstance().Decode(Secret);

    [Test]
    public void TotpWithIssuerPrefixKeepsIssuerAndLabel()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://totp/Example:alice@example.com?secret={Secret}");

        var auth = dto.Value as GoogleAuthenticator;
        Assert.That(auth, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(dto.Name, Is.EqualTo("Example (alice@example.com)"));
            Assert.That(auth!.Issuer, Is.EqualTo("Example"));
            Assert.That(auth.SecretKey, Is.EqualTo(SecretBytes));
        });
    }

    [Test]
    public void GoogleIssuerIsClearedSoTheNameIsOnlyTheLabel()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://totp/Google:alice?secret={Secret}&issuer=Google");

        var auth = dto.Value as GoogleAuthenticator;
        Assert.That(auth, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(dto.Name, Is.EqualTo("alice"));
            Assert.That(auth!.Issuer, Is.Null, "issuer 为 Google 时不得写入 auth.Issuer");
        });
    }

    [Test]
    public void LabelWithoutIssuerUsesTheLabelAsName()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://totp/alice?secret={Secret}");

        Assert.That(dto.Name, Is.EqualTo("alice"));
        Assert.That(dto.Value.Issuer, Is.Null);
    }

    [Test]
    public void EmptyLabelAndIssuerFallBackToImported()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://totp/?secret={Secret}");

        Assert.That(dto.Name, Is.EqualTo("Imported"));
    }

    [Test]
    public void HotpReadsTheCounterAndKeepsTheIssuer()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://hotp/Example:alice?secret={Secret}&counter=5");

        var auth = dto.Value as HOTPAuthenticator;
        Assert.That(auth, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(dto.Name, Is.EqualTo("Example (alice)"));
            Assert.That(auth!.Counter, Is.EqualTo(5));
            Assert.That(auth.Issuer, Is.EqualTo("Example"));
            Assert.That(auth.SecretKey, Is.EqualTo(SecretBytes));
        });
    }

    [Test]
    public void SteamIssuerBuildsASteamAuthenticator()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://totp/Steam:alice?secret={Secret}&deviceid=DEV-1&data=DATA-1");

        var auth = dto.Value as SteamAuthenticator;
        Assert.That(auth, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(dto.Name, Is.EqualTo("alice"));
            Assert.That(auth!.DeviceId, Is.EqualTo("DEV-1"));
            Assert.That(auth.SteamData, Is.EqualTo("DATA-1"));
            Assert.That(auth.Serial, Is.EqualTo(string.Empty));
            Assert.That(auth.SecretKey, Is.EqualTo(SecretBytes));
        });
    }

    [Test]
    public void BattleNetIssuerUpperCasesTheSerial()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://totp/BattleNet:alice?secret={Secret}&serial=us-1234-5678-9012");

        var auth = dto.Value as BattleNetAuthenticator;
        Assert.That(auth, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(dto.Name, Is.EqualTo("alice"));
            Assert.That(auth!.Serial, Is.EqualTo("US-1234-5678-9012"));
            Assert.That(auth.SecretKey, Is.EqualTo(SecretBytes));
        });
    }

    [Test]
    public void PeriodDigitsAndAlgorithmAreApplied()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://hotp/Example:alice?secret={Secret}&counter=1&period=60&digits=8&algorithm=SHA256");

        var auth = dto.Value as HOTPAuthenticator;
        Assert.That(auth, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(auth!.Period, Is.EqualTo(60));
            Assert.That(auth.CodeDigits, Is.EqualTo(8));
            Assert.That(auth.HMACType, Is.EqualTo(HMACTypes.SHA256));
        });
    }

    [Test]
    public void ZeroPeriodAndDigitsAreIgnored()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://hotp/Example:alice?secret={Secret}&counter=1&period=0&digits=0");

        var auth = dto.Value as HOTPAuthenticator;
        Assert.That(auth, Is.Not.Null);
        Assert.Multiple(() =>
        {
            // 0 表示「未提供」，此时保留令牌自身的默认值
            Assert.That(auth!.Period, Is.EqualTo(AuthenticatorValueDTO.DEFAULT_PERIOD));
            Assert.That(auth.CodeDigits, Is.EqualTo(AuthenticatorValueDTO.DEFAULT_CODE_DIGITS));
            Assert.That(auth.HMACType, Is.EqualTo(HMACTypes.SHA1));
        });
    }

    [Test]
    public void HashBeforeTheQuestionMarkIsEscapedAndDecodedIntoTheLabel()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://totp/alice#frag?secret={Secret}");

        Assert.That(dto.Name, Is.EqualTo("alice#frag"));
    }

    [Test]
    public void PlusInTheLabelIsReplacedByASpace()
    {
        var dto = AuthenticatorImportPageViewModel.ParseWinAuthUrl(
            $"otpauth://totp/alice+bob?secret={Secret}");

        Assert.That(dto.Name, Is.EqualTo("alice bob"));
    }

    [TestCase("http://example.com", "Import only supports otpauth://")]
    [TestCase($"otpauth://foo/x?secret={Secret}", "Import only supports otpauth://totp/ or otpauth://hotp/")]
    [TestCase("otpauth://totp/x", "Authenticator does not contain secret")]
    [TestCase($"otpauth://hotp/x?secret={Secret}", "HOTP authenticator should have a counter")]
    [TestCase($"otpauth://totp/BattleNet:x?secret={Secret}", "Battle.net Authenticator does not have a serial")]
    [TestCase($"otpauth://totp/BattleNet:x?secret={Secret}&serial=bad", "Invalid serial for Battle.net Authenticator")]
    public void UnsupportedInputThrowsWithTheCurrentMessage(string line, string message)
    {
        var ex = Assert.Throws<ApplicationException>(() => AuthenticatorImportPageViewModel.ParseWinAuthUrl(line));
        Assert.That(ex!.Message, Is.EqualTo(message));
    }

    [Test]
    public void InvalidUriThrowsUriFormatException()
        => Assert.Throws<UriFormatException>(() => AuthenticatorImportPageViewModel.ParseWinAuthUrl("not a uri"));

    [Test]
    public async Task ImportSkipsBlankAndCommentLinesAndReportsRealLineNumbers()
    {
        var saved = new List<string>();
        var lines = new[]
        {
            "",
            "   ",
            "# comment",
            $"otpauth://hotp/Example:first?secret={Secret}&counter=1",
            "not-a-uri",
            $"otpauth://hotp/Example:second?secret={Secret}&counter=2",
        };

        var result = await AuthenticatorImportPageViewModel.ImportWinAuthLinesAsync(
            lines,
            dto =>
            {
                saved.Add(dto.Name);
                return Task.FromResult(true);
            });

        Assert.Multiple(() =>
        {
            Assert.That(result.Imported, Is.EqualTo(2));
            // 失败行号是文件中的真实行号（第 5 行），不是「已导入条数 + 1」
            Assert.That(result.FailedLines, Is.EqualTo(new[] { 5 }));
            Assert.That(saved, Is.EqualTo(new[] { "Example (first)", "Example (second)" }));
        });
    }

    [Test]
    public async Task ImportContinuesAfterASaveFailureAndRecordsThatLine()
    {
        var lines = new[]
        {
            $"otpauth://hotp/Example:first?secret={Secret}&counter=1",
            $"otpauth://hotp/Example:second?secret={Secret}&counter=2",
            $"otpauth://hotp/Example:third?secret={Secret}&counter=3",
        };

        var result = await AuthenticatorImportPageViewModel.ImportWinAuthLinesAsync(
            lines,
            dto => Task.FromResult(dto.Name != "Example (second)"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Imported, Is.EqualTo(2));
            Assert.That(result.FailedLines, Is.EqualTo(new[] { 2 }));
        });
    }

    [Test]
    public async Task BeforeSaveRunsForEveryParsedLineAndNotForSkippedOnes()
    {
        var beforeSave = new List<string>();
        var lines = new[]
        {
            "# comment",
            $"otpauth://hotp/Example:first?secret={Secret}&counter=1",
        };

        var result = await AuthenticatorImportPageViewModel.ImportWinAuthLinesAsync(
            lines,
            _ => Task.FromResult(true),
            dto => beforeSave.Add(dto.Name));

        Assert.Multiple(() =>
        {
            Assert.That(result.Imported, Is.EqualTo(1));
            Assert.That(beforeSave, Is.EqualTo(new[] { "Example (first)" }));
        });
    }

    [Test]
    public async Task SaveFailureOnTheLastLineStillReportsTheLineNumber()
    {
        var result = await AuthenticatorImportPageViewModel.ImportWinAuthLinesAsync(
            new[] { $"otpauth://hotp/Example:only?secret={Secret}&counter=1" },
            _ => Task.FromResult(false));

        Assert.Multiple(() =>
        {
            Assert.That(result.Imported, Is.EqualTo(0));
            Assert.That(result.FailedLines, Is.EqualTo(new[] { 1 }));
        });
    }
}
