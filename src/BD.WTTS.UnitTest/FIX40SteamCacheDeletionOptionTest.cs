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
using System.Text.RegularExpressions;
using AppResources = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.UnitTest;

/// <summary>
/// FIX40：恢复「删除 Steam 账号时连同清理本地 Steam 缓存数据」的能力（单次确认 + 复选框，默认不勾选）
/// </summary>
/// <remarks>
/// <para>
/// M22 修掉了「第二个确认框点取消仍然删除账号」的缺陷，代价是 <c>isDeleteUserData: true</c> 这条路径
/// 彻底消失。这里把它恢复成同一个对话框里的复选框：仍然只确认一次，「取消」等于什么都不删除
/// （M22 的不变量），默认不勾选（默认只移除 loginusers.vdf 里的账号记录），勾选才连同
/// <c>userdata/&lt;id32&gt;</c>（游戏配置与创意工坊文件）一起递归删除。
/// </para>
/// <para>
/// 用例通过 <see cref="Ioc.Fallback"/> 注入假的 <see cref="IWindowManager"/> 与 <see cref="ISteamService"/>，
/// 真实调用 <see cref="SteamPlatformSwitcher.DeleteAccountInfo"/>：假对话框拿到生产代码构造的
/// <see cref="StackPanel"/>，读出复选框的初始状态与文案，再按用例模拟用户勾选 / 取消。
/// 账号仍在 <c>loginusers.vdf</c> 里（<c>GetRememberUserList</c> 返回它），因此不会触碰进程级单例
/// <see cref="SteamConnectService"/>。
/// </para>
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class FIX40SteamCacheDeletionOptionTest
{
    const long SteamId64 = 76561198000000001;
    const string SteamProgramPath = @"C:\Program Files (x86)\Steam\steam.exe";
    const string MovedSteamProgramPath = @"D:\Steam\steam.exe";

    readonly List<(long SteamId64, bool IsDeleteUserData)> deletions = new();

    Mock<ISteamService> steam = null!;
    FIX40FakeWindowManager windowManager = null!;
    SteamUser user = null!;
    SteamAccount account = null!;
    PlatformAccount platform = null!;

    [SetUp]
    public void SetUp()
    {
        deletions.Clear();
        windowManager = new FIX40FakeWindowManager();
        user = new SteamUser { SteamId64 = SteamId64, AccountName = "fix40" };
        account = new SteamAccount(user);
        platform = CreateSteamPlatform(account);

        steam = new Mock<ISteamService>();
        steam.Setup(x => x.SteamProgramPath).Returns(SteamProgramPath);
        // 账号仍在 loginusers.vdf 里，删除后不需要再从 SteamConnectService 的缓存里移除
        steam.Setup(x => x.GetRememberUserList()).Returns([user]);
        steam.Setup(x => x.DeleteLocalUserData(It.IsAny<SteamUser>(), It.IsAny<bool>()))
            .Callback<SteamUser, bool>((deletedUser, isDeleteUserData) =>
                deletions.Add((deletedUser.SteamId64, isDeleteUserData)));

        var monitor = new FIX40OptionsMonitor(new UISettings_());
        Ioc.Fallback = (type, _) => type switch
        {
            _ when type == typeof(IWindowManager) => windowManager,
            _ when type == typeof(ISteamService) => steam.Object,
            _ when type == typeof(IOptionsMonitor<UISettings_>) => monitor,
            _ when type == typeof(Microsoft.Extensions.Logging.ILoggerFactory) =>
                Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            _ => null,
        };

        Assert.That(platform.ExePath, Is.EqualTo(SteamProgramPath),
            "前置条件：平台账号读到的 Steam 路径必须来自测试替身。");
    }

    [TearDown]
    public void TearDown() => Ioc.Fallback = null;

    [Test]
    public async Task CancellingTheConfirmationDeletesNothing()
    {
        // 最坏情况：用户先勾选「同时删除缓存数据」再点取消
        windowManager.DialogResult = false;
        windowManager.UserChecksDeleteUserData = true;

        var deleted = await CreateSwitcher().DeleteAccountInfo(account, platform);

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.False, "取消必须等于不删除任何东西。");
            Assert.That(deletions, Is.Empty, "取消时不得调用 DeleteLocalUserData。");
            Assert.That(platform.Accounts, Has.Member(account), "取消时账号必须仍在列表里。");
            Assert.That(windowManager.DialogCount, Is.EqualTo(1), "只能弹一次确认。");
        });
    }

    [Test]
    public async Task ConfirmingWithoutCheckingTheBoxOnlyRemovesTheAccountRecord()
    {
        windowManager.DialogResult = true;
        windowManager.UserChecksDeleteUserData = false;

        var deleted = await CreateSwitcher().DeleteAccountInfo(account, platform);

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.True);
            Assert.That(deletions, Is.EqualTo(new[] { (SteamId64, false) }),
                "默认只能移除账号记录，必须保留 userdata/<id32>（游戏配置与创意工坊文件）。");
            Assert.That(platform.Accounts, Has.No.Member(account), "确认后账号记录必须从列表里移除。");
        });
    }

    [Test]
    public async Task ConfirmingWithTheBoxCheckedAlsoDeletesTheLocalSteamCache()
    {
        windowManager.DialogResult = true;
        windowManager.UserChecksDeleteUserData = true;

        var deleted = await CreateSwitcher().DeleteAccountInfo(account, platform);

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.True);
            Assert.That(deletions, Is.EqualTo(new[] { (SteamId64, true) }),
                "勾选后必须连同 userdata/<id32> 一起删除。");
            Assert.That(platform.Accounts, Has.No.Member(account), "确认后账号记录必须从列表里移除。");
        });
    }

    [Test]
    public async Task TheCheckBoxIsUncheckedByDefaultAndReusesTheExistingResources()
    {
        windowManager.DialogResult = true;

        await CreateSwitcher().DeleteAccountInfo(account, platform);

        Assert.Multiple(() =>
        {
            Assert.That(windowManager.DialogCount, Is.EqualTo(1), "删除账号只能弹一次确认。");
            Assert.That(windowManager.InitialIsChecked, Is.False, "复选框必须默认不勾选。");
            Assert.That(windowManager.CheckBoxContent, Is.EqualTo(AppResources.UserChange_DeleteUserDataTip),
                "复选框文案必须复用现有资源 Strings.UserChange_DeleteUserDataTip。");
            Assert.That(windowManager.QuestionText, Is.EqualTo(AppResources.UserChange_DeleteUserTip),
                "对话框正文必须仍然是原来的删除确认文案。");
            Assert.That(windowManager.IsCancelButton, Is.True, "必须提供取消按钮，取消等于不删除。");
            Assert.That(windowManager.IsDialog, Is.False, "确认框必须是页内弹窗，与其它确认一致。");
        });
    }

    [Test]
    public async Task NothingIsDeletedWhenTheSteamPathChangesWhileTheDialogIsOpen()
    {
        windowManager.DialogResult = true;
        windowManager.UserChecksDeleteUserData = true;
        windowManager.WhileDialogIsOpen = () => steam.Setup(x => x.SteamProgramPath).Returns(MovedSteamProgramPath);

        var deleted = await CreateSwitcher().DeleteAccountInfo(account, platform);

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.False, "确认期间 Steam 路径被改动时不能删除。");
            Assert.That(deletions, Is.Empty);
            Assert.That(platform.Accounts, Has.Member(account));
        });
    }

    [Test]
    public async Task NonSteamAccountsAreRejectedWithoutAsking()
    {
        var other = new Mock<IAccount>().Object;

        var deleted = await CreateSwitcher().DeleteAccountInfo(other, platform);

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.False);
            Assert.That(windowManager.DialogCount, Is.Zero, "非 Steam 账号不得弹删除确认。");
            Assert.That(deletions, Is.Empty);
        });
    }

    /// <summary>
    /// 对话框里的用户可见文案必须全部来自现有资源，不得硬编码（也就不需要新增 Strings.resx 条目）。
    /// </summary>
    [Test]
    public void TheDialogTextComesFromExistingResourcesOnly()
    {
        var source = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client.Plugins.GameAccount",
            "Services.Implementation", "SteamPlatformSwitcher.cs"));
        var method = ExtractMethod(source, "public async Task<bool> DeleteAccountInfo");

        Assert.Multiple(() =>
        {
            Assert.That(method, Does.Contain("Strings.UserChange_DeleteUserDataTip"),
                "复选框文案必须复用现有资源。");
            Assert.That(method, Does.Contain("Strings.UserChange_DeleteUserTip"),
                "确认正文必须复用现有资源。");
            Assert.That(Regex.IsMatch(StripComments(method), "\"[^\"]*[\\u4e00-\\u9fff][^\"]*\""), Is.False,
                "删除确认里不得出现硬编码的中文字符串字面量。");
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

    static string FindRepoFile(params string[] relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(relativePath));
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {Path.Combine(relativePath)}。");
    }

    /// <summary>
    /// 取从方法签名到文件末尾的源码（<c>DeleteAccountInfo</c> 是文件的最后一个方法）。
    /// </summary>
    static string ExtractMethod(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), $"源码里找不到 {signature}。");
        return source[start..];
    }

    static string StripComments(string text)
    {
        var withoutBlockComments = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(withoutBlockComments, @"//[^\r\n]*", string.Empty);
    }

    sealed class FIX40OptionsMonitor(UISettings_ value) : IOptionsMonitor<UISettings_>
    {
        public UISettings_ CurrentValue { get; } = value;

        public UISettings_ Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<UISettings_, string?> listener) => null;
    }

    sealed class FIX40FakeWindowManager : IWindowManager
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

        public bool? InitialIsChecked { get; private set; }

        public object? CheckBoxContent { get; private set; }

        public string? QuestionText { get; private set; }

        public bool IsCancelButton { get; private set; }

        public bool IsDialog { get; private set; }

        /// <summary>
        /// 对话框打开期间发生的副作用（例如 Steam 路径被改动）
        /// </summary>
        public Action? WhileDialogIsOpen { get; set; }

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
            IsCancelButton = isCancelButton;
            IsDialog = isDialog;

            if (pageContent is StackPanel panel)
            {
                foreach (var child in panel.Children)
                {
                    switch (child)
                    {
                        case CheckBox checkBox:
                            InitialIsChecked = checkBox.IsChecked;
                            CheckBoxContent = checkBox.Content;
                            if (UserChecksDeleteUserData)
                                checkBox.IsChecked = true;
                            break;
                        case TextBlock textBlock:
                            QuestionText = textBlock.Text;
                            break;
                    }
                }
            }

            WhileDialogIsOpen?.Invoke();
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
