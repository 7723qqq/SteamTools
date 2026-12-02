using System.Reflection;
using System.Reactive.Concurrency;
using BD.Common.Services;
using BD.WTTS.Models;
using BD.WTTS.Repositories.Abstractions;
using BD.WTTS.UI.ViewModels;
using DynamicData;
using Moq;
using ReactiveUI.Reactive.Builder;
using WinAuth;

namespace BD.WTTS.UnitTest;

/// <summary>
/// AU11 令牌插件缺陷回归测试：云同步范围、旧版备份导入、HOTP 验证码复制。
/// </summary>
public sealed class AU11AuthenticatorPluginTest
{
    const string LegacyBackup = """
        <?xml version="1.0" encoding="utf-8"?>
        <Auth>
          <WinAuthAuthenticator type="WinAuth.GoogleAuthenticator"><name>first</name></WinAuthAuthenticator>
          <WinAuthAuthenticator type="WinAuth.GoogleAuthenticator"><name>second</name></WinAuthAuthenticator>
        </Auth>
        """;

    const string LegacyBackupWithUnknownType = """
        <?xml version="1.0" encoding="utf-8"?>
        <WinAuthAuthenticators>
          <WinAuthAuthenticator type="WinAuth.UnknownAuthenticator"><name>skipped</name></WinAuthAuthenticator>
          <WinAuthAuthenticator type="WinAuth.GoogleAuthenticator"><name>kept</name></WinAuthAuthenticator>
        </WinAuthAuthenticators>
        """;

    readonly FakeClipboard clipboard = new();
    readonly Mock<IAccountPlatformAuthenticatorRepository> repository = new();

    [OneTimeSetUp]
    public void InitializeReactiveUI()
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithMainThreadScheduler(ImmediateScheduler.Instance).BuildApp();
        // AuthenticatorHelper 与 Toast/剪贴板都在首次使用时通过 Ioc 解析服务。
        Ioc.Fallback = (type, _) => type switch
        {
            _ when type == typeof(IAccountPlatformAuthenticatorRepository) => repository.Object,
            _ when type == typeof(IClipboardPlatformService) => clipboard,
            _ when type == typeof(IToast) => Mock.Of<IToast>(),
            _ => null,
        };
    }

    [OneTimeTearDown]
    public void ResetIocFallback() => Ioc.Fallback = null;

    [Test]
    public void CloudSynchronizationSeesTokensHiddenByTheSearchFilter()
    {
        var vm = new AuthenticatorHomePageViewModel();
        var source = (SourceCache<AuthenticatorItemModel, ushort>)typeof(AuthenticatorHomePageViewModel)
            .GetField("AuthSource", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(vm)!;
        using var visible = NewItem(1, "visible token");
        using var hidden = NewItem(2, "other token");
        source.AddOrUpdate(new[] { visible, hidden });
        // 搜索谓词在名称不匹配时会走拼音服务，预先缓存空拼音数组即可只验证过滤范围本身。
        var pinyinCache = (Dictionary<string, string[]>)typeof(AuthenticatorHomePageViewModel)
            .GetField("dictPinYinArray", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(vm)!;
        pinyinCache["visible token"] = [];
        pinyinCache["other token"] = [];
        vm.SearchText = "visible";

        Assert.Multiple(() =>
        {
            // Auths 只包含匹配搜索词的行，云同步不能再以它为数据源。
            Assert.That(vm.Auths.Select(x => x.AuthData.Id), Is.EqualTo(new ushort[] { 1 }));
            Assert.That(vm.AllAuthenticators.Select(x => x.AuthData.Id), Is.EquivalentTo(new ushort[] { 1, 2 }));
        });
    }

    [Test]
    public async Task LegacyBackupImportsEveryToken()
    {
        var imported = new List<string?>();
        var count = await ReadLegacyBackupAsync(LegacyBackup, imported);

        Assert.Multiple(() =>
        {
            Assert.That(count, Is.EqualTo(2));
            Assert.That(imported, Is.EqualTo(new[] { "first", "second" }));
        });
    }

    [Test]
    public async Task LegacyBackupSkipsUnknownTypesWithoutStalling()
    {
        var imported = new List<string?>();
        var count = await ReadLegacyBackupAsync(LegacyBackupWithUnknownType, imported);

        Assert.Multiple(() =>
        {
            Assert.That(count, Is.EqualTo(1));
            Assert.That(imported, Is.EqualTo(new[] { "kept" }));
        });
    }

    [Test]
    public async Task CopyingAHotpCodeReadsItOnce()
    {
        var hotp = new HOTPAuthenticator { SecretKey = [1, 3, 5, 7, 9], Counter = 10 };
        using var item = new AuthenticatorItemModel(new AuthenticatorDTO { Id = 3, Name = "hotp", Value = hotp });

        await item.CopyCode();

        var copied = clipboard.Text;
        Assert.That(hotp.Counter, Is.EqualTo(11), "复制验证码时只应读取一次 CurrentCode。");
        hotp.Counter = 10;
        Assert.That(copied, Is.EqualTo(hotp.CurrentCode), "剪贴板里应当是校验过的那个验证码。");
    }

    [Test]
    public void RefreshingADisplayedHotpCodeDoesNotAdvanceItsCounter()
    {
        var hotp = new HOTPAuthenticator { SecretKey = [1, 3, 5, 7, 9], Counter = 10 };
        using var item = new AuthenticatorItemModel(new AuthenticatorDTO { Id = 4, Name = "hotp", Value = hotp });

        var first = item.ReadDisplayCode();
        // 界面每秒都会刷新一次，修复前每次刷新都会把计数器推进一次。
        var second = item.ReadDisplayCode();
        var third = item.ReadDisplayCode();

        Assert.Multiple(() =>
        {
            Assert.That(hotp.Counter, Is.EqualTo(11));
            Assert.That(second, Is.EqualTo(first));
            Assert.That(third, Is.EqualTo(first));
        });

        // 结束显示会话后必须重新计算，否则复制到的是过期的验证码。
        item.SetIsVisible(false);
        Assert.That(item.ReadDisplayCode(), Is.Not.EqualTo(first));
        Assert.That(hotp.Counter, Is.EqualTo(12));
    }

    [Test]
    public void TimeBasedCodesAreStillRecomputedOnEveryRefresh()
    {
        var totp = new TOTPAuthenticator { SecretKey = [1, 3, 5, 7, 9] };
        using var item = new AuthenticatorItemModel(new AuthenticatorDTO { Id = 5, Name = "totp", Value = totp });

        var first = item.ReadDisplayCode();
        totp.ServerTimeDiff += totp.Period * 1000L;
        var second = item.ReadDisplayCode();

        Assert.That(second, Is.Not.EqualTo(first), "TOTP 验证码不能被缓存，否则界面会一直显示同一个验证码。");
    }

    [Test]
    public void VerificationCodeKeepsTheSuppliedHotpCounterAndMatchesTheDevice()
    {
        var hotp = new HOTPAuthenticator { SecretKey = [1, 3, 5, 7, 9], Counter = 42 };

        var code = AuthenticatorGeneralImportPageViewModel.ReadVerificationCode(hotp);

        // 修复前读一次 CurrentCode 会把计数器推到 N+1，并显示 code(N+1)。
        Assert.That(hotp.Counter, Is.EqualTo(42), "核对用的验证码不能改写用户指定的计数器。");
        // 标准 HOTP 设备在计数器 N 显示 code(N)：拨到 N-1 让 WinAuth 自增到 N 后应得到同一个验证码。
        hotp.Counter = 41;
        Assert.That(hotp.CurrentCode, Is.EqualTo(code), "页面应显示设备在计数器 N 显示的验证码。");
    }

    [Test]
    public void VerificationCodeRestoresACounterOfZero()
    {
        var hotp = new HOTPAuthenticator { SecretKey = [1, 3, 5, 7, 9] };

        AuthenticatorGeneralImportPageViewModel.ReadVerificationCode(hotp);

        Assert.That(hotp.Counter, Is.EqualTo(0), "计数器为 0 时不能被留在 -1 或 1。");
    }

    [Test]
    public void VerificationCodeForTimeBasedTokensIsStillRecomputed()
    {
        var totp = new TOTPAuthenticator { SecretKey = [1, 3, 5, 7, 9] };

        var first = AuthenticatorGeneralImportPageViewModel.ReadVerificationCode(totp);
        totp.ServerTimeDiff += totp.Period * 1000L;
        var second = AuthenticatorGeneralImportPageViewModel.ReadVerificationCode(totp);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Not.Empty);
            Assert.That(second, Is.Not.EqualTo(first), "TOTP 验证码不能被缓存或改写。");
        });
    }

    [Test]
    public async Task GeneratingTheVerificationCodeLeavesTheCounterThatWillBeSaved()
    {
        using var vm = new AuthenticatorGeneralImportPageViewModel(AuthenticatorPlatform.HOTP)
        {
            SecretCode = "MFRGGZDFMZTWQ2LK",
            AuthType = AuthType.HOTP,
            CurrentCode = "42",
        };

        await vm.GenerateCode();

        // Import() 保存的就是这个实例，所以它携带的计数器必须仍是用户输入的 N。
        var value = (IAuthenticatorValueDTO?)typeof(AuthenticatorGeneralImportPageViewModel)
            .GetField("importAuthenticatorValueDto", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(vm);
        Assert.That(value, Is.InstanceOf<HOTPAuthenticator>());
        var saved = (HOTPAuthenticator)value!;
        Assert.That(saved.Counter, Is.EqualTo(42));

        // 用同一个实例算出设备在计数器 N 显示的 code(N)：拨到 N-1 让 WinAuth 自增回 N。
        saved.Counter = 41;
        var expected = saved.CurrentCode;
        saved.Counter = 42;
        Assert.That(vm.CurrentCode, Is.EqualTo(expected), "页面应显示设备在计数器 N 显示的验证码。");
    }

    static async Task<int> ReadLegacyBackupAsync(string xml, List<string?> imported)
    {
        var import = AuthenticatorImportPageViewModel.ReadWattToolKitV1XmlAsync(xml, dto =>
        {
            imported.Add(dto.Name);
            return Task.FromResult(true);
        });
        // 修复前遇到未知元素会停在同一节点上死循环，这里给出超时以便失败时能给出断言而不是挂死。
        var finished = await Task.WhenAny(import, Task.Delay(TimeSpan.FromSeconds(20)));
        Assert.That(finished, Is.SameAs(import), "旧版备份导入没有在超时时间内结束。");
        return await import;
    }

    static AuthenticatorItemModel NewItem(ushort id, string name) => new(new AuthenticatorDTO
    {
        Id = id,
        Name = name,
        Value = new GoogleAuthenticator { SecretKey = [1, 3, 5, 7, 9] },
    });

    sealed class FakeClipboard : IClipboardPlatformService
    {
        public string? Text { get; private set; }

        public bool PlatformHasText => Text != null;

        public Task PlatformSetTextAsync(string text)
        {
            Text = text;
            return Task.CompletedTask;
        }

        public Task<string> PlatformGetTextAsync() => Task.FromResult(Text ?? string.Empty);
    }
}
