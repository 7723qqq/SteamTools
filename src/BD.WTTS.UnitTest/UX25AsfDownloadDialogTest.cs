using System.IO.FileFormats;
using System.Reflection;
using BD.WTTS.Client.Resources;
using BD.WTTS.UI.ViewModels;
using Moq;

namespace BD.WTTS.UnitTest;

/// <summary>
/// UX25：ASF 下载对话框失败 / 取消路径的行为测试
/// </summary>
/// <remarks>
/// <para>
/// M25 修掉的缺陷是「下载失败时模态对话框永远停在进度条上（死路）」：<c>DownloadASFAsync</c> 当时是
/// <c>async void</c>，调用方拿不到完成信号，只靠进度回调 <c>Report(100)</c> 关闭对话框，
/// 而失败路径永远不会 <c>Report(100)</c>。
/// </para>
/// <para>
/// 修复后 <c>DownloadASFAsync</c> 返回 <see cref="Task"/> 且内部处理全部异常（任务不会进入失败状态），
/// 调用方 <c>CloseDialogWhenDownloadFinishedAsync</c> 在下载结束后把 <c>Hide()</c> 派发到主线程。
/// 这里用真实的 <see cref="ASFService"/> 与真实的 <see cref="ArchiSteamFarmExePathSettingsPageViewModel"/>
/// 私有方法验证这两件事，不联网：
/// </para>
/// <list type="bullet">
/// <item>失败：让 <c>IHttpPlatformHelperService</c> 解析失败，下载在第一个请求之前就抛异常，
/// 任务仍须正常完成（调用方才能关闭对话框）并弹出错误提示；提示首行必须是本地化的
/// 「ASF 文件下载异常」，且不含堆栈。</item>
/// <item>取消：传入已取消的令牌，任务正常完成且不弹任何错误提示。</item>
/// <item>重试：失败后再次调用同样正常结束并再次提示。</item>
/// <item>对话框：下载结束后必须把关闭动作派发到主线程，且关闭流程本身不抛异常。</item>
/// </list>
/// <para>
/// 边界：<c>TaskDialog.Hide()</c> 在单元测试里没有宿主窗口，<c>CreateDownloadDialog</c> 又依赖
/// <c>AvaloniaWindowManagerImpl.GetWindowTopLevel()</c>（测试进程里没有 <c>App.Instance</c>），
/// 所以这里只验证「关闭动作被派发到主线程并执行」，对话框本身的构造与宿主交互仍由
/// <see cref="UX25SourceRegressionTest"/> 的源码守卫锁定。
/// </para>
/// <para>
/// 「可重试」这一项只覆盖了「发包前失败后可以再调一次」，**没有**触及 M25 用
/// <c>overwriteFiles: true</c> 修掉的「取消或失败后重新下载会因残留解压文件抛 IOException」：
/// 根因是 <c>sharedGitHubHttpClient</c> 是 <c>static readonly HttpClient</c>、没有可注入接缝，
/// 不改生产代码就写不出行为测试（按裁决不为测试给生产代码加接缝）。该子项仍由
/// <see cref="UX25SourceRegressionTest.AsfDownloadReturnsTaskAndSeparatesCancellationFromFailure"/>
/// 的 <c>Does.Contain("overwriteFiles: true")</c> 源码守卫锁定。
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class UX25AsfDownloadDialogTest
{
    #region 假实现

    sealed class RecordingToast : IToast
    {
        public List<(ToastIcon Icon, string Text)> Shown { get; } = new();

        public void Show(ToastIcon icon, string text, int? duration = null) => Shown.Add((icon, text));

        public void Show(ToastIcon icon, string text, ToastLength duration) => Shown.Add((icon, text));
    }

    sealed class RecordingMainThread : IMainThreadPlatformService
    {
        public List<Action> Dispatched { get; } = new();

        /// <summary>
        /// 故意报告「不在主线程」，让 <see cref="IMainThreadPlatformService.InvokeOnMainThreadAsync(Action, ThreadingDispatcherPriority)"/>
        /// 的默认实现走 <see cref="PlatformBeginInvokeOnMainThread"/>，这样「关闭动作被派发到主线程」是可观察的
        /// </summary>
        public bool PlatformIsMainThread => false;

        public void PlatformBeginInvokeOnMainThread(Action action, ThreadingDispatcherPriority priority = ThreadingDispatcherPriority.Normal)
        {
            Dispatched.Add(action);
            action();
        }
    }

    sealed class FakeHttpPlatformHelperService : IHttpPlatformHelperService
    {
        public string UserAgent => "SteamTools-UnitTest";

        public string AcceptImages => "image/*";

        public string AcceptLanguage => "zh-CN";

        public ImageFormat[] SupportedImageFormats => Array.Empty<ImageFormat>();

        public (string filePath, string mime)? TryHandleUploadFile(Stream fileStream) => null;

        public Task<bool> IsConnectedAsync() => Task.FromResult(false);
    }

    #endregion

    static readonly MethodInfo closeDialogMethod = typeof(ArchiSteamFarmExePathSettingsPageViewModel)
        .GetMethod("CloseDialogWhenDownloadFinishedAsync", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new MissingMethodException(nameof(ArchiSteamFarmExePathSettingsPageViewModel), "CloseDialogWhenDownloadFinishedAsync");

    /// <summary>
    /// 对话框类型（<c>FluentAvalonia.UI.Controls.TaskDialog</c>）在测试工程里没有编译期引用
    /// （FluentAvalonia 只作为 <c>BD.WTTS.Client.Avalonia</c> 的传递依赖进入输出目录），
    /// 所以直接从 <c>CloseDialogWhenDownloadFinishedAsync</c> 的第二个参数取类型并反射构造
    /// </summary>
    static readonly Type taskDialogType = closeDialogMethod.GetParameters()[1].ParameterType;

    static object CreateDialog() => Activator.CreateInstance(taskDialogType, nonPublic: true)
        ?? throw new InvalidOperationException($"无法构造 {taskDialogType.FullName}");

    /// <summary>
    /// <c>MainThread2</c> 会把第一次解析到的实现永久缓存进私有静态字段，测试之间必须复位，
    /// 否则本夹具注册的假实现会被上一个夹具的实现顶掉（反之亦然）
    /// </summary>
    static readonly FieldInfo mainThreadInterfaceField = typeof(MainThread2)
        .GetField("mInterface", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(nameof(MainThread2), "mInterface");

    RecordingToast toast = null!;
    RecordingMainThread mainThread = null!;

    /// <summary>
    /// 是否让 <c>IHttpPlatformHelperService</c> 解析失败；<c>false</c> 时 <c>Ioc.Get</c> 抛异常，
    /// 下载在发出第一个请求之前就进入 <c>catch (Exception ex)</c>
    /// </summary>
    bool httpHelperAvailable;

    [SetUp]
    public void SetupIocFallback()
    {
        toast = new RecordingToast();
        mainThread = new RecordingMainThread();
        httpHelperAvailable = true;

        mainThreadInterfaceField.SetValue(null, null);

        Ioc.Fallback = (type, _) => type switch
        {
            _ when type == typeof(IToast) => toast,
            _ when type == typeof(IMainThreadPlatformService) => mainThread,
            _ when type == typeof(ILoggerFactory) => NullLoggerFactory.Instance,
            _ when type == typeof(IArchiSteamFarmService) => new Mock<IArchiSteamFarmService>().Object,
            _ when type == typeof(IHttpPlatformHelperService) => httpHelperAvailable ? new FakeHttpPlatformHelperService() : null,
            _ => null,
        };
    }

    [TearDown]
    public void ResetIocFallback()
    {
        Ioc.Fallback = null;
        mainThreadInterfaceField.SetValue(null, null);
    }

    #region 下载服务

    /// <summary>
    /// 失败时任务仍须正常完成（不是 Faulted / Canceled），调用方才能 <c>await</c> 到结束并关闭对话框；
    /// 同时要有错误提示——首行必须是本地化的「ASF 文件下载异常」——且提示里不含堆栈帧
    /// </summary>
    [Test]
    public async Task AFailedDownloadStillCompletesAndReportsTheErrorWithoutTheStackTrace()
    {
        httpHelperAvailable = false;

        var download = ASFService.Current.DownloadASFAsync();
        await download;

        Assert.Multiple(() =>
        {
            Assert.That(download.IsCompletedSuccessfully, Is.True, "失败路径必须让任务正常完成，否则调用方永远等不到结束信号");
            Assert.That(toast.Shown, Has.Count.EqualTo(1), "失败必须给出一次错误提示");
        });

        var (icon, text) = toast.Shown[0];

        Assert.Multiple(() =>
        {
            Assert.That(icon, Is.EqualTo(ToastIcon.Error));
            Assert.That(text, Does.Contain(Strings.L10nAsf_Text098),
                "提示首行必须是本地化的「ASF 文件下载异常」；资源串曾被绑到 tag 形参，用户只能看到 \"DownloadASFAsync Error\"");
            // 这里注入的异常是 DI 解析失败的内部消息，不是用户可读文案；这条断言只证明
            // GetAllMessageCore 仍会在本地化首行之后追加各级 Exception.Message
            Assert.That(text, Does.Contain(nameof(IHttpPlatformHelperService)),
                "本地化首行之后仍应追加异常消息链");
            Assert.That(text, Does.Not.Match(@"(?m)^\s*at\s+\S"), "提示不应把堆栈帧弹给用户");
            Assert.That(text, Does.Not.Contain("--- End of"), "提示不应带堆栈分隔行");
        });
    }

    /// <summary>
    /// 用户取消不是错误：任务正常完成，且不得弹任何提示（取消前会弹「下载异常」）
    /// </summary>
    [Test]
    public async Task ACancelledDownloadCompletesWithoutAnyErrorToast()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var download = ASFService.Current.DownloadASFAsync(cancellationToken: cts.Token);
        await download;

        Assert.Multiple(() =>
        {
            Assert.That(download.IsCompletedSuccessfully, Is.True, "取消路径同样必须让任务正常完成");
            Assert.That(toast.Shown, Is.Empty, "用户主动取消不得弹下载异常");
        });
    }

    /// <summary>
    /// 失败后可以重试：再次调用同样正常结束并再次提示，不会因为上一次的残留状态而抛异常
    /// </summary>
    [Test]
    public async Task TheDownloadCanBeRetriedAfterAFailure()
    {
        httpHelperAvailable = false;

        for (var i = 0; i < 2; i++)
        {
            var download = ASFService.Current.DownloadASFAsync();
            await download;

            Assert.That(download.IsCompletedSuccessfully, Is.True, $"第 {i + 1} 次下载没有正常结束");
        }

        Assert.That(toast.Shown, Has.Count.EqualTo(2), "每次失败都应各自提示一次");
    }

    #endregion

    #region 对话框关闭

    /// <summary>
    /// 下载结束（这里是失败）后必须把关闭动作派发到主线程，且关闭流程本身不抛异常——
    /// 这正是 M25 之前缺失的完成信号
    /// </summary>
    [Test]
    public async Task TheDialogIsClosedOnTheMainThreadAfterAFailedDownload()
    {
        httpHelperAvailable = false;

        var cts = new CancellationTokenSource();
        var download = ASFService.Current.DownloadASFAsync(cancellationToken: cts.Token);
        await download;

        var dialog = CreateDialog();
        var close = (Task)closeDialogMethod.Invoke(null, [download, dialog, cts])!;
        await close;

        Assert.Multiple(() =>
        {
            Assert.That(close.IsCompletedSuccessfully, Is.True, "关闭流程不得抛异常");
            Assert.That(mainThread.Dispatched, Has.Count.EqualTo(1), "下载结束后必须把关闭动作派发到主线程");
        });
    }

    /// <summary>
    /// 下载在对话框打开之前就结束（网络不可用时立即失败）时，关闭流程同样必须执行
    /// </summary>
    [Test]
    public async Task TheDialogIsClosedWhenTheDownloadFinishedBeforeItWasShown()
    {
        httpHelperAvailable = false;

        var cts = new CancellationTokenSource();
        var download = ASFService.Current.DownloadASFAsync(cancellationToken: cts.Token);
        await download;

        Assert.That(download.IsCompleted, Is.True, "前置条件：下载已经结束");

        var dialog = CreateDialog();
        var close = (Task)closeDialogMethod.Invoke(null, [download, dialog, cts])!;
        await close;

        Assert.That(mainThread.Dispatched, Has.Count.EqualTo(1), "下载已结束时仍必须补一次关闭");
    }

    /// <summary>
    /// 取消下载后同样必须关闭对话框，而不是停在进度条上
    /// </summary>
    [Test]
    public async Task TheDialogIsClosedAfterACancelledDownload()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();

        var download = ASFService.Current.DownloadASFAsync(cancellationToken: cts.Token);
        await download;

        var dialog = CreateDialog();
        var close = (Task)closeDialogMethod.Invoke(null, [download, dialog, cts])!;
        await close;

        Assert.Multiple(() =>
        {
            Assert.That(mainThread.Dispatched, Has.Count.EqualTo(1), "取消后同样必须关闭对话框");
            Assert.That(toast.Shown, Is.Empty, "取消不得弹下载异常");
        });
    }

    /// <summary>
    /// 对照：下载还没结束时不得关闭对话框——否则「失败时关闭」这条修复就退化成「一开始就关」，
    /// 用户既看不到进度也得不到失败提示
    /// </summary>
    [Test]
    public async Task TheDialogIsNotClosedWhileTheDownloadIsStillRunning()
    {
        var pending = new TaskCompletionSource();
        var cts = new CancellationTokenSource();
        var dialog = CreateDialog();

        var close = (Task)closeDialogMethod.Invoke(null, [pending.Task, dialog, cts])!;

        await Task.Delay(200);

        Assert.Multiple(() =>
        {
            Assert.That(mainThread.Dispatched, Is.Empty, "下载还没结束就关闭了对话框");
            Assert.That(close.IsCompleted, Is.False, "关闭流程不应在下载结束前完成");
        });

        pending.SetResult();
        await close;

        Assert.That(mainThread.Dispatched, Has.Count.EqualTo(1), "下载结束后必须关闭对话框");
    }

    #endregion
}
