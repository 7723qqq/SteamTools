using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using BD.WTTS.Services.Implementation;
using BD.WTTS.UI;
using BD.WTTS.UI.ViewModels;
using BD.WTTS.UI.ViewModels.Abstractions;
using AvaNotificationType = Avalonia.Controls.Notifications.NotificationType;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 提示与对话框显示层回归测试（任务 UX21）
/// </summary>
/// <remarks>
/// <para>
/// 异常文本外泄的根因在只读子模块 <c>ref/Common</c>（<c>GetAllMessageCore</c> / <c>LogAndShowCore</c>），
/// 本任务在显示层消毒，这里锁定消毒规则、Toast 时长换算与 MessageBox 图标透传，防止回归。
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class UX21DisplayLayerTest
{
    readonly UX21FakeWindowManager windowManager = new();

    [SetUp]
    public void SetupIocFallback()
    {
        // WindowViewModel 的字段初始化会解析 IWindowManager，Ioc 未配置或未注册时走 Fallback
        Ioc.Fallback = (type, _) => type switch
        {
            _ when type == typeof(IWindowManager) => windowManager,
            _ when type == typeof(Microsoft.Extensions.Logging.ILoggerFactory) => Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            _ => null,
        };
    }

    [TearDown]
    public void ResetIocFallback() => Ioc.Fallback = null;

    #region 异常文本消毒

    [Test]
    public void StackFramesAndExceptionTypePrefixAreStripped()
    {
        const string text = """
            启动代理失败
            System.Net.Http.HttpRequestException: 连接被拒绝
               at BD.WTTS.Services.ProxyService.StartAsync() in C:\src\Proxy.cs:line 42
               at System.Runtime.CompilerServices.TaskAwaiter.ThrowForNonSuccess(Task task)
            """;

        Assert.That(DisplayLayerHelper.SanitizeText(text), Is.EqualTo("启动代理失败\n连接被拒绝"));
    }

    [Test]
    public void InnerExceptionMarkersAndStackTraceEndAreStripped()
    {
        const string text = """
            System.Exception: 外层失败
             ---> System.IO.IOException: 内层失败
               --- End of inner exception stack trace ---
               at BD.WTTS.Foo.Bar()
            """;

        Assert.That(DisplayLayerHelper.SanitizeText(text), Is.EqualTo("外层失败\n内层失败"));
    }

    /// <summary>
    /// <c>Log.LogAndShowCore</c> 在调用方没有传 msg 时会把 <c>"{memberName} Error"</c> 写成首行，
    /// 只有后面还有内容时才剥离，避免把单独一行的 "Network Error" 误删。
    /// </summary>
    [Test]
    public void MemberNameErrorPrefixIsStrippedOnlyWhenMoreLinesFollow()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DisplayLayerHelper.SanitizeText("RunOrStopAllButton_Click Error\n无法连接到 Steam"),
                Is.EqualTo("无法连接到 Steam"));
            Assert.That(DisplayLayerHelper.SanitizeText("Network Error"), Is.EqualTo("Network Error"));
        });
    }

    [Test]
    public void FrameSourceLinesAreStripped()
        => Assert.That(DisplayLayerHelper.SanitizeText("读取失败\n   in C:\\src\\Foo.cs:line 42"), Is.EqualTo("读取失败"));

    [Test]
    public void TextWithOnlyStackFramesBecomesEmpty()
        => Assert.That(DisplayLayerHelper.SanitizeText("   at Foo.Bar()\n   at Baz.Qux()"), Is.Empty);

    [Test]
    public void WindowsPathsKeepOnlyTheFileName()
        => Assert.That(DisplayLayerHelper.SanitizeText("无法写入 C:\\Users\\Administrator\\AppData\\Roaming\\Steam++\\Steam++.db"),
            Is.EqualTo("无法写入 …\\Steam++.db"));

    [Test]
    public void QuotedPathsWithSpacesKeepOnlyTheFileName()
        => Assert.That(DisplayLayerHelper.SanitizeText("Could not find file 'C:\\Program Files\\Steam\\config.vdf'."),
            Is.EqualTo("Could not find file '…\\config.vdf'."));

    [Test]
    public void PosixPathsKeepOnlyTheFileName()
        => Assert.That(DisplayLayerHelper.SanitizeText("读取 /home/user/.config/Steam++/x.json 失败"),
            Is.EqualTo("读取 …/x.json 失败"));

    [Test]
    public void ExceptionDumpKeepsTheFirstReadableLineAndRedactsPaths()
    {
        const string text = """
            读取配置失败
            System.IO.FileNotFoundException: Could not find file 'C:\Program Files\Steam++\config.json'.
               at System.IO.__Error.WinIOError(Int32 errorCode, String maybeFullPath)
            """;

        Assert.That(DisplayLayerHelper.SanitizeText(text),
            Is.EqualTo("读取配置失败\nCould not find file '…\\config.json'."));
    }

    [Test]
    public void UrlsAreNotRedacted()
        => Assert.That(DisplayLayerHelper.SanitizeText("请求 https://example.com/a/b 失败"),
            Is.EqualTo("请求 https://example.com/a/b 失败"));

    [Test]
    public void ActionableTextIsPreserved()
    {
        const string text = "端口 8080 被占用，请手动授权或更换端口。错误码: 0x80070005";
        Assert.That(DisplayLayerHelper.SanitizeText(text), Is.EqualTo(text));
    }

    [Test]
    public void LongTextIsCapped()
    {
        var result = DisplayLayerHelper.SanitizeText(new string('啊', 500));

        Assert.Multiple(() =>
        {
            Assert.That(result, Has.Length.LessThanOrEqualTo(DisplayLayerHelper.MaxTextLength + 1));
            Assert.That(result, Does.EndWith("…"));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void EmptyTextReturnsEmpty(string? text)
        => Assert.That(DisplayLayerHelper.SanitizeText(text), Is.Empty);

    #endregion

    #region Toast 时长透传

    [Test]
    public void NullDurationKeepsTheDefaultExpiration()
        => Assert.That(DisplayLayerHelper.ToExpiration(null), Is.Null);

    [TestCase(2000)]
    [TestCase(3500)]
    public void DurationIsConvertedToMilliseconds(int duration)
        => Assert.That(DisplayLayerHelper.ToExpiration(duration), Is.EqualTo(TimeSpan.FromMilliseconds(duration)));

    /// <summary>
    /// 非正数时长按 <see cref="TimeSpan.Zero"/>（不自动关闭）处理，
    /// 否则 <c>Task.Delay</c> 会在 <c>async void</c> 里抛异常终止进程。
    /// </summary>
    [TestCase(0)]
    [TestCase(-1)]
    public void NonPositiveDurationStaysOpen(int duration)
        => Assert.That(DisplayLayerHelper.ToExpiration(duration), Is.EqualTo(TimeSpan.Zero));

    /// <summary>
    /// <c>SnackbarManager</c> 用换算结果构造 <see cref="Notification"/>，
    /// <see langword="null"/> 时沿用 Avalonia 的 5 秒默认值（修复前所有提示都固定 5 秒）。
    /// </summary>
    [Test]
    public void ToastLengthValuesReachTheNotificationExpiration()
    {
        var longNotification = new Notification(null, "x", AvaNotificationType.Information, DisplayLayerHelper.ToExpiration((int)ToastLength.Long));
        var shortNotification = new Notification(null, "x", AvaNotificationType.Information, DisplayLayerHelper.ToExpiration((int)ToastLength.Short));
        var defaultNotification = new Notification(null, "x", AvaNotificationType.Information, DisplayLayerHelper.ToExpiration(null));

        Assert.Multiple(() =>
        {
            Assert.That(longNotification.Expiration, Is.EqualTo(TimeSpan.FromMilliseconds(3500)));
            Assert.That(shortNotification.Expiration, Is.EqualTo(TimeSpan.FromMilliseconds(2000)));
            Assert.That(defaultNotification.Expiration, Is.EqualTo(TimeSpan.FromSeconds(5)));
        });
    }

    #endregion

    #region MessageBox 图标

    [TestCase(MessageBox.Image.Error, true, false)]
    [TestCase(MessageBox.Image.Hand, true, false)]
    [TestCase(MessageBox.Image.Stop, true, false)]
    [TestCase(MessageBox.Image.Warning, false, true)]
    [TestCase(MessageBox.Image.Exclamation, false, true)]
    [TestCase(MessageBox.Image.None, false, false)]
    [TestCase(MessageBox.Image.Information, false, false)]
    public void SetIconMapsToWarningOrErrorAppearance(MessageBox.Image icon, bool isError, bool isWarning)
    {
        var viewModel = new MessageBoxWindowViewModel();
        viewModel.SetIcon(icon);

        Assert.Multiple(() =>
        {
            Assert.That(viewModel.Icon, Is.EqualTo(icon));
            Assert.That(viewModel.IsErrorIcon, Is.EqualTo(isError));
            Assert.That(viewModel.IsWarningIcon, Is.EqualTo(isWarning));
        });
    }

    #endregion

    #region MessageBox 显示层接线

    [Test]
    public async Task ShowAsyncSanitizesTextAndPassesIcon()
    {
        const string text = """
            启动代理失败
            System.Exception: 端口 8080 被占用
               at BD.WTTS.ProxyService.Start() in C:\src\Proxy.cs:line 42
            """;

        var result = await MessageBox.ShowAsync(text, "标题", MessageBox.Button.OKCancel, MessageBox.Image.Warning);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(MessageBox.Result.OK));
            Assert.That(windowManager.ShowTaskDialogCount, Is.EqualTo(1));
            Assert.That(windowManager.LastViewModel?.Content, Is.EqualTo("启动代理失败\n端口 8080 被占用"));
            Assert.That(windowManager.LastViewModel?.IsWarningIcon, Is.True);
            Assert.That(windowManager.LastViewModel?.IsErrorIcon, Is.False);
            Assert.That(windowManager.LastViewModel?.IsCancelcBtn, Is.True);
        });
    }

    /// <summary>
    /// 消毒后没有可展示内容时不弹空白对话框，按取消返回以免确认破坏性操作。
    /// </summary>
    [Test]
    public async Task ShowAsyncDoesNotShowAnEmptyDialog()
    {
        var result = await MessageBox.ShowAsync("   at Foo.Bar()\n   at Baz.Qux()", "标题");

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(MessageBox.Result.Cancel));
            Assert.That(windowManager.ShowTaskDialogCount, Is.Zero);
        });
    }

    #endregion

    sealed class UX21FakeWindowManager : IWindowManager
    {
        public int ShowTaskDialogCount { get; private set; }

        public MessageBoxWindowViewModel? LastViewModel { get; private set; }

        public bool DialogResult { get; set; } = true;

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
            LastViewModel = viewModel as MessageBoxWindowViewModel;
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
