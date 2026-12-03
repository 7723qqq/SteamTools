using Avalonia.Controls;
using BD.WTTS.Services;
using BD.WTTS.Settings;
using BD.WTTS.UI;
using BD.WTTS.UI.ViewModels;
using BD.WTTS.UI.ViewModels.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.RegularExpressions;

namespace BD.WTTS.UnitTest;

/// <summary>
/// UX35 回归测试：MessageBox "不再提醒"（记住选择）与撤销入口
/// </summary>
/// <remarks>
/// <para>
/// 基线里 <c>IsShowRememberChoose</c> / <c>RememberChoose</c> 在所有 axaml 中零命中，
/// <c>ShowTaskDialogAsync</c> 渲染的页脚复选框也没有绑定到视图模型，
/// 因此 <c>UISettings.MessageBoxDontPrompts</c> 永远不会被写入，"不再提醒"完全失效。
/// </para>
/// <para>
/// 这里锁定两件事：机制本身（勾选后第二次不再弹窗、清除后重新弹窗），
/// 以及安全边界（不可逆 / 风险告知类确认不得被静默跳过，白名单默认拒绝）。
/// 机制用例通过临时把一个零引用的枚举成员加入白名单来驱动真实代码路径，
/// <see cref="TearDown"/> 里还原，不会影响生产策略。
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class UX35MessageBoxRememberChooseTest
{
    /// <summary>
    /// 仅用于在测试里驱动"允许记住"分支的合成键
    /// </summary>
    /// <remarks>
    /// 故意取一个不在枚举里的值：生产永远不会把它加入白名单，
    /// 因此 <see cref="TearDown"/> 的还原不会误删生产策略条目，也不会与未来的枚举成员冲突。
    /// </remarks>
    const MessageBox.DontPromptType AllowedForTest = (MessageBox.DontPromptType)int.MaxValue;

    UX35FakeWindowManager windowManager = new();
    bool autoSaveBackup;
    readonly List<MessageBox.DontPromptType> allowedByTest = new();

    [SetUp]
    public void SetupIocFallback()
    {
        // NUnit 默认每个夹具共用一个实例，计数类断言必须每个用例重置
        windowManager = new UX35FakeWindowManager();

        // WindowViewModel 的字段初始化会解析 IWindowManager，UISettings 的静态属性会解析 IOptionsMonitor
        var monitor = new UX35OptionsMonitor(new UISettings_());
        Ioc.Fallback = (type, _) => type switch
        {
            _ when type == typeof(IWindowManager) => windowManager,
            _ when type == typeof(IOptionsMonitor<UISettings_>) => monitor,
            _ when type == typeof(Microsoft.Extensions.Logging.ILoggerFactory) => Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            _ => null,
        };

        // 测试绝不能写回用户的设置文件
        autoSaveBackup = UISettings.MessageBoxDontPrompts.AutoSave;
        UISettings.MessageBoxDontPrompts.AutoSave = false;
        UISettings.MessageBoxDontPrompts.Clear();
    }

    [TearDown]
    public void ResetIocFallback()
    {
        foreach (var key in allowedByTest)
        {
            MessageBox.rememberChooseAllowList.Remove(key);
        }
        allowedByTest.Clear();

        UISettings.MessageBoxDontPrompts.Clear();
        UISettings.MessageBoxDontPrompts.AutoSave = autoSaveBackup;
        Ioc.Fallback = null;
    }

    void AllowForTest(MessageBox.DontPromptType key)
    {
        MessageBox.rememberChooseAllowList.Add(key);
        allowedByTest.Add(key);
    }

    #region 安全边界：不可逆 / 风险告知类确认不得被静默跳过

    [Test]
    public void NoDontPromptTypeIsAllowedByDefault()
    {
        var keys = Enum.GetValues<MessageBox.DontPromptType>();
        Assert.That(keys, Is.Not.Empty);

        foreach (var key in keys)
        {
            Assert.That(MessageBox.IsRememberChooseAllowed(key), Is.False,
                $"{key} 不得被\"不再提醒\"跳过：白名单默认拒绝，放开前必须先确认它背后不是不可逆操作或风险告知。");
        }
    }

    [Test]
    public void TheTwoLiveCallSitesAreNotRememberable()
    {
        Assert.Multiple(() =>
        {
            // 清空整个 hosts 文件且没有备份（不可逆数据丢失）
            Assert.That(MessageBox.IsRememberChooseAllowed(MessageBox.DontPromptType.ResetHostsFile), Is.False);
            // 风险告知而非普通确认，后果在应用之外且无法撤销
            Assert.That(MessageBox.IsRememberChooseAllowed(MessageBox.DontPromptType.UnLockAchievement), Is.False);
        });
    }

    [Test]
    public async Task DeniedKeyAlwaysAsksEvenWhenTheSettingAlreadyContainsIt()
    {
        // 模拟用户手工改设置文件或旧版本遗留的值
        UISettings.MessageBoxDontPrompts.Add(MessageBox.DontPromptType.ResetHostsFile);

        var result = await MessageBox.ShowAsync("重置 Hosts 文件", "警告",
            MessageBox.Button.OKCancel, rememberChooseKey: MessageBox.DontPromptType.ResetHostsFile);

        Assert.Multiple(() =>
        {
            Assert.That(windowManager.ShowTaskDialogCount, Is.EqualTo(1), "不可逆操作必须每次都询问。");
            Assert.That(windowManager.LastIsRememberChooseFooter, Is.False, "不得渲染\"不再提醒\"复选框。");
            Assert.That(windowManager.LastViewModel?.IsShowRememberChoose, Is.False);
            Assert.That(result, Is.EqualTo(MessageBox.Result.OK));
        });
    }

    [Test]
    public async Task DeniedKeyIsNeverWrittenEvenWhenTheViewModelIsChecked()
    {
        // 故意不看 isRememberChooseFooter：即使视图模型被置位（纵深防御），也不得写入
        windowManager.UserChecksRememberChoose = true;

        var result = await MessageBox.ShowAsync("解锁成就风险提示", "警告",
            MessageBox.Button.OKCancel, rememberChooseKey: MessageBox.DontPromptType.UnLockAchievement);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(MessageBox.Result.OK));
            Assert.That(UISettings.MessageBoxDontPrompts.Contains(MessageBox.DontPromptType.UnLockAchievement), Is.False,
                "不在白名单里的类型一律不写入设置。");
        });
    }

    [Test]
    public async Task WithoutARememberKeyNoFooterIsRequested()
    {
        var result = await MessageBox.ShowAsync("普通提示", "标题");

        Assert.Multiple(() =>
        {
            Assert.That(windowManager.ShowTaskDialogCount, Is.EqualTo(1));
            Assert.That(windowManager.LastIsRememberChooseFooter, Is.False);
            Assert.That(windowManager.LastViewModel?.IsShowRememberChoose, Is.False);
            Assert.That(result, Is.EqualTo(MessageBox.Result.OK));
        });
    }

    #endregion

    #region 机制：勾选后第二次不再弹窗、清除后重新弹窗

    [Test]
    public async Task CheckingTheBoxMakesTheSecondCallSkipTheDialog()
    {
        AllowForTest(AllowedForTest);
        windowManager.UserChecksRememberChoose = true;

        var first = await MessageBox.ShowAsync("捐助提示", "标题",
            MessageBox.Button.OKCancel, rememberChooseKey: AllowedForTest);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(MessageBox.Result.OK));
            Assert.That(windowManager.ShowTaskDialogCount, Is.EqualTo(1));
            Assert.That(windowManager.LastIsRememberChooseFooter, Is.True, "允许记住的类型必须请求渲染复选框。");
            Assert.That(windowManager.LastViewModel?.IsShowRememberChoose, Is.True);
            Assert.That(UISettings.MessageBoxDontPrompts.Contains(AllowedForTest), Is.True, "勾选后必须写入设置。");
        });

        var second = await MessageBox.ShowAsync("捐助提示", "标题",
            MessageBox.Button.OKCancel, rememberChooseKey: AllowedForTest);

        Assert.Multiple(() =>
        {
            Assert.That(second, Is.EqualTo(MessageBox.Result.OK), "已记住的选择直接返回确认结果。");
            Assert.That(windowManager.ShowTaskDialogCount, Is.EqualTo(1), "第二次不得再弹窗。");
        });
    }

    [Test]
    public async Task ClearingTheRememberedChoicesMakesThePromptAskAgain()
    {
        AllowForTest(AllowedForTest);
        windowManager.UserChecksRememberChoose = true;

        await MessageBox.ShowAsync("捐助提示", "标题", MessageBox.Button.OKCancel, rememberChooseKey: AllowedForTest);
        Assert.That(UISettings.MessageBoxDontPrompts.Contains(AllowedForTest), Is.True, "前提不成立：勾选后应当已写入设置。");

        // 撤销入口：设置界面与本用例共用同一个清空入口
        MessageBox.ClearRememberChoose();
        Assert.That(UISettings.MessageBoxDontPrompts.Contains(AllowedForTest), Is.False, "清除后设置里不得残留已记住的项。");

        windowManager.UserChecksRememberChoose = false;
        var again = await MessageBox.ShowAsync("捐助提示", "标题",
            MessageBox.Button.OKCancel, rememberChooseKey: AllowedForTest);

        Assert.Multiple(() =>
        {
            Assert.That(windowManager.ShowTaskDialogCount, Is.EqualTo(2), "清除后必须重新询问。");
            Assert.That(windowManager.LastIsRememberChooseFooter, Is.True);
            Assert.That(again, Is.EqualTo(MessageBox.Result.OK));
        });
    }

    [Test]
    public async Task CancellingTheDialogNeverRemembersTheChoice()
    {
        AllowForTest(AllowedForTest);
        windowManager.UserChecksRememberChoose = true;
        windowManager.DialogResult = false;

        var result = await MessageBox.ShowAsync("捐助提示", "标题",
            MessageBox.Button.OKCancel, rememberChooseKey: AllowedForTest);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(MessageBox.Result.Cancel));
            Assert.That(UISettings.MessageBoxDontPrompts.Contains(AllowedForTest), Is.False, "取消时什么都不写。");
        });
    }

    [Test]
    public async Task NotCheckingTheBoxKeepsAskingEveryTime()
    {
        AllowForTest(AllowedForTest);
        windowManager.UserChecksRememberChoose = false;

        await MessageBox.ShowAsync("捐助提示", "标题", MessageBox.Button.OKCancel, rememberChooseKey: AllowedForTest);
        await MessageBox.ShowAsync("捐助提示", "标题", MessageBox.Button.OKCancel, rememberChooseKey: AllowedForTest);

        Assert.Multiple(() =>
        {
            Assert.That(windowManager.ShowTaskDialogCount, Is.EqualTo(2));
            Assert.That(UISettings.MessageBoxDontPrompts.Contains(AllowedForTest), Is.False);
        });
    }

    #endregion

    #region 接线：页脚复选框写回视图模型、设置界面暴露撤销入口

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

    [Test]
    public void TheFooterCheckBoxWritesTheChoiceBackToTheViewModel()
    {
        var source = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client.Avalonia",
            "Services.Implementation", "UI", "Views", "Windows", "AvaloniaWindowManagerImpl.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("isRememberChooseFooter"));
            // 基线缺陷：复选框只设置了 Content，勾选状态到不了视图模型，"不再提醒"永远不生效
            Assert.That(Regex.IsMatch(source, @"RememberChoose\s*=\s*checkBox\.IsChecked\s*==\s*true"), Is.True,
                "页脚复选框必须把勾选状态写回 MessageBoxWindowViewModel.RememberChoose。");
        });
    }

    [Test]
    public void TheSettingsPageExposesTheUndoEntry()
    {
        var axaml = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client.Avalonia",
            "UI", "Views", "Pages", "Settings", "Settings_UI.axaml"));
        var codeBehind = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client.Avalonia",
            "UI", "Views", "Pages", "Settings", "Settings_UI.axaml.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(axaml, Does.Contain("ResetMessageBoxDontPrompts_Click"));
            // 只能复用已有资源，不得新增 Strings.resx 条目
            Assert.That(axaml, Does.Contain("Strings.RememberChooseNotToAskAgain"));
            Assert.That(axaml, Does.Contain("Strings.ResetAll"));
            Assert.That(codeBehind, Does.Contain("MessageBox.ClearRememberChoose()"),
                "设置界面的撤销入口必须清空已记住的\"不再提醒\"。");
        });
    }

    #endregion

    sealed class UX35OptionsMonitor(UISettings_ value) : IOptionsMonitor<UISettings_>
    {
        public UISettings_ CurrentValue { get; } = value;

        public UISettings_ Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<UISettings_, string?> listener) => null;
    }

    sealed class UX35FakeWindowManager : IWindowManager
    {
        public int ShowTaskDialogCount { get; private set; }

        public MessageBoxWindowViewModel? LastViewModel { get; private set; }

        public bool LastIsRememberChooseFooter { get; private set; }

        public bool DialogResult { get; set; } = true;

        /// <summary>
        /// 模拟用户在页脚勾选"不再提醒"
        /// </summary>
        public bool UserChecksRememberChoose { get; set; }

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
            ShowTaskDialogCount++;
            LastIsRememberChooseFooter = isRememberChooseFooter;
            if (viewModel is MessageBoxWindowViewModel messageBoxViewModel)
            {
                LastViewModel = messageBoxViewModel;
                if (UserChecksRememberChoose)
                {
                    messageBoxViewModel.RememberChoose = true;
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
