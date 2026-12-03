using Avalonia.Controls;
using BD.SteamClient.Models;
using BD.SteamClient.Services;
using BD.WTTS.Models;
using BD.WTTS.Services;
using BD.WTTS.Services.Implementation;
using BD.WTTS.Settings;
using BD.WTTS.UI.ViewModels;
using BD.WTTS.UI.ViewModels.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Runtime.CompilerServices;
using AppResources = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.UnitTest;

/// <summary>
/// FIX43：删除账号对话框里的「不可恢复」警告行
/// </summary>
/// <remarks>
/// <para>
/// M40 恢复的复选框文案（<c>Strings.UserChange_DeleteUserDataTip</c>）点名了会被删除的内容，但没有明说
/// 删除不可恢复。FIX43 新增正式资源串 <c>Strings.UserChange_DeleteUserDataIrreversible</c>，
/// 以独立警告行接进同一个对话框（放在确认正文之前），复选框 <c>Content</c> 与确认正文都不变。
/// </para>
/// <para>
/// 这里用假的 <see cref="IWindowManager"/> 拿到生产代码构造的 <see cref="StackPanel"/>，
/// 断言警告行的位置与文案，并同时钉住 M40 的行为不变量（默认不勾选、取消等于不删除、勾选才连同缓存删除）。
/// </para>
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class FIX43DeleteAccountIrreversibleWarningTest
{
    const long SteamId64 = 76561198000000002;
    const string SteamProgramPath = @"C:\Program Files (x86)\Steam\steam.exe";

    readonly List<(long SteamId64, bool IsDeleteUserData)> deletions = new();

    Mock<ISteamService> steam = null!;
    FIX43FakeWindowManager windowManager = null!;
    SteamUser user = null!;
    SteamAccount account = null!;
    PlatformAccount platform = null!;

    [SetUp]
    public void SetUp()
    {
        deletions.Clear();
        windowManager = new FIX43FakeWindowManager();
        user = new SteamUser { SteamId64 = SteamId64, AccountName = "fix43" };
        account = new SteamAccount(user);
        platform = CreateSteamPlatform(account);

        steam = new Mock<ISteamService>();
        steam.Setup(x => x.SteamProgramPath).Returns(SteamProgramPath);
        // 账号仍在 loginusers.vdf 里，删除后不需要再从 SteamConnectService 的缓存里移除
        steam.Setup(x => x.GetRememberUserList()).Returns([user]);
        steam.Setup(x => x.DeleteLocalUserData(It.IsAny<SteamUser>(), It.IsAny<bool>()))
            .Callback<SteamUser, bool>((deletedUser, isDeleteUserData) =>
                deletions.Add((deletedUser.SteamId64, isDeleteUserData)));

        var monitor = new FIX43OptionsMonitor(new UISettings_());
        Ioc.Fallback = (type, _) => type switch
        {
            _ when type == typeof(IWindowManager) => windowManager,
            _ when type == typeof(ISteamService) => steam.Object,
            _ when type == typeof(IOptionsMonitor<UISettings_>) => monitor,
            _ when type == typeof(Microsoft.Extensions.Logging.ILoggerFactory) =>
                Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            _ => null,
        };
    }

    [TearDown]
    public void TearDown() => Ioc.Fallback = null;

    [Test]
    public async Task TheDialogShowsTheIrreversibleWarningAboveTheQuestion()
    {
        windowManager.DialogResult = true;

        await CreateSwitcher().DeleteAccountInfo(account, platform);

        var panel = windowManager.PageContent as StackPanel;
        Assert.That(panel, Is.Not.Null, "删除确认必须仍然是页内弹窗里的 StackPanel。");

        Assert.Multiple(() =>
        {
            Assert.That(panel!.Children, Has.Count.EqualTo(3), "警告行、确认正文与复选框，缺一不可。");

            var warning = panel.Children[0] as TextBlock;
            var question = panel.Children[1] as TextBlock;
            var checkBox = panel.Children[2] as CheckBox;

            Assert.That(warning?.Text, Is.EqualTo(AppResources.UserChange_DeleteUserDataIrreversible),
                "警告行必须使用新增的「不可恢复」资源串。");
            Assert.That(question?.Text, Is.EqualTo(AppResources.UserChange_DeleteUserTip),
                "确认正文必须仍然是 M40 的删除确认文案。");
            Assert.That(checkBox?.Content, Is.EqualTo(AppResources.UserChange_DeleteUserDataTip),
                "复选框文案必须保持 M40 的资源串不变。");
            Assert.That(checkBox?.IsChecked, Is.False, "复选框必须默认不勾选。");
            Assert.That(windowManager.DialogCount, Is.EqualTo(1), "删除账号只能弹一次确认。");
        });
    }

    [Test]
    public async Task CancellingStillDeletesNothing()
    {
        windowManager.DialogResult = false;
        windowManager.UserChecksDeleteUserData = true;

        var deleted = await CreateSwitcher().DeleteAccountInfo(account, platform);

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.False, "取消必须等于不删除任何东西。");
            Assert.That(deletions, Is.Empty, "取消时不得调用 DeleteLocalUserData。");
            Assert.That(platform.Accounts, Has.Member(account), "取消时账号必须仍在列表里。");
        });
    }

    [Test]
    public async Task ConfirmingWithoutTheBoxStillOnlyRemovesTheAccountRecord()
    {
        windowManager.DialogResult = true;
        windowManager.UserChecksDeleteUserData = false;

        var deleted = await CreateSwitcher().DeleteAccountInfo(account, platform);

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.True);
            Assert.That(deletions, Is.EqualTo(new[] { (SteamId64, false) }),
                "默认只能移除账号记录，必须保留 userdata/<id32>。");
            Assert.That(platform.Accounts, Has.No.Member(account));
        });
    }

    [Test]
    public async Task ConfirmingWithTheBoxStillAlsoDeletesTheLocalSteamCache()
    {
        windowManager.DialogResult = true;
        windowManager.UserChecksDeleteUserData = true;

        var deleted = await CreateSwitcher().DeleteAccountInfo(account, platform);

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.True);
            Assert.That(deletions, Is.EqualTo(new[] { (SteamId64, true) }),
                "勾选后必须连同 userdata/<id32> 一起删除。");
            Assert.That(platform.Accounts, Has.No.Member(account));
        });
    }

    SteamPlatformSwitcher CreateSwitcher() => new(steam.Object);

    static PlatformAccount CreateSteamPlatform(params IAccount[] accounts)
    {
        // PlatformAccount 的构造函数依赖 Ioc 里的插件切换器集合，这里只需要 ExePath 与 Accounts
        var platform = (PlatformAccount)RuntimeHelpers.GetUninitializedObject(typeof(PlatformAccount));
        typeof(PlatformAccount).GetProperty(nameof(PlatformAccount.Platform))!
            .SetValue(platform, ThirdpartyPlatform.Steam);
        typeof(PlatformAccount).GetProperty(nameof(PlatformAccount.Accounts))!
            .SetValue(platform, new ObservableCollection<IAccount>(accounts));
        return platform;
    }

    sealed class FIX43OptionsMonitor(UISettings_ value) : IOptionsMonitor<UISettings_>
    {
        public UISettings_ CurrentValue { get; } = value;

        public UISettings_ Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<UISettings_, string?> listener) => null;
    }

    sealed class FIX43FakeWindowManager : IWindowManager
    {
        public int DialogCount { get; private set; }

        /// <summary>
        /// 模拟用户点「确定」（true）还是「取消」（false）
        /// </summary>
        public bool DialogResult { get; set; } = true;

        /// <summary>
        /// 模拟用户在对话框里勾选「同时删除本地 Steam 缓存数据」
        /// </summary>
        public bool UserChecksDeleteUserData { get; set; }

        public object? PageContent { get; private set; }

        public Task<bool> ShowTaskDialogAsync<TPageViewModel>(
            TPageViewModel viewModel,
            string title = "",
            string? header = null,
            string? subHeader = null,
            bool isDialog = false,
            bool showProgressBar = false,
            bool isRememberChooseFooter = false,
            bool isOkButton = true,
            bool isCancelButton = false,
            bool isRetryButton = false,
            object? pageContent = null,
            string? okButtonText = null,
            string? retryButtonText = null,
            string? moreInfoText = null,
            Func<bool>? cancelCloseAction = null,
            bool disableScroll = false,
            bool wide = false)
            where TPageViewModel : ViewModelBase
        {
            DialogCount++;
            PageContent = pageContent;

            if (pageContent is StackPanel panel)
            {
                foreach (var child in panel.Children)
                {
                    if (child is CheckBox checkBox && UserChecksDeleteUserData)
                        checkBox.IsChecked = true;
                }
            }

            return Task.FromResult(DialogResult);
        }

        public Task ShowAsync<TWindowViewModel>(AppEndPoint appEndPoint, TWindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = false, bool isParent = true)
            where TWindowViewModel : WindowViewModel, new() => throw new NotSupportedException();

        public Task ShowAsync(Type typeWindowViewModel, AppEndPoint appEndPoint, WindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = false, bool isParent = true)
            => throw new NotSupportedException();

        public Task ShowAsync(AppEndPoint appEndPoint, WindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = false, bool isParent = true)
            => throw new NotSupportedException();

        public Task<bool> ShowDialogAsync<TWindowViewModel>(AppEndPoint appEndPoint, TWindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = true, bool isParent = true)
            where TWindowViewModel : WindowViewModel, new() => throw new NotSupportedException();

        public Task ShowDialogAsync(Type typeWindowViewModel, AppEndPoint appEndPoint, WindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = true)
            => throw new NotSupportedException();

        public Task ShowDialogAsync(AppEndPoint appEndPoint, WindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = true)
            => throw new NotSupportedException();
    }
}
