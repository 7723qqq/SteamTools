namespace BD.WTTS.UnitTest;

/// <summary>
/// UX25 源码回归守卫。
/// <para>
/// 这些命令所在的程序集（GameList / SteamIdleCard / ArchiSteamFarmPlus）没有被测试工程引用，
/// 视图模型又依赖窗口、文件选择器、设置项等运行环境，无法在单元测试里构造；
/// 因此这里直接锁定源码里必须存在 / 必须不存在的写法，防止 UX25 修掉的缺陷被改回去。
/// 行为层面的语义由 <see cref="UX25CommandExceptionTest"/> 锁定。
/// </para>
/// </summary>
public sealed class UX25SourceRegressionTest
{
    static string ReadSource(params string[] relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(relativePath));
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {string.Join('/', relativePath)}。");
    }

    static readonly string[] OpenLinkUrlViewModels =
    [
        "src", "BD.WTTS.Client.Plugins.GameList", "UI", "ViewModels", "Pages", "GameListPageViewModel.cs",
    ];

    static readonly string[] IdleCardViewModel =
    [
        "src", "BD.WTTS.Client.Plugins.SteamIdleCard", "UI", "ViewModels", "IdleCardPageViewModel.cs",
    ];

    static readonly string[] AsfExePathViewModel =
    [
        "src", "BD.WTTS.Client.Plugins.ArchiSteamFarmPlus", "UI", "ViewModels", "ArchiSteamFarmExePathSettingsPageViewModel.cs",
    ];

    static readonly string[] AsfPlusViewModel =
    [
        "src", "BD.WTTS.Client.Plugins.ArchiSteamFarmPlus", "UI", "ViewModels", "ArchiSteamFarmPlusPageViewModel.cs",
    ];

    static readonly string[] AsfService =
    [
        "src", "BD.WTTS.Client.Plugins.ArchiSteamFarmPlus", "Services", "Mvvm", "ASFService.cs",
    ];

    static readonly string[] GlobalExceptionHandler =
    [
        "src", "BD.WTTS.Client", "Startup", "Startup.GlobalExceptionHandler.cs",
    ];

    /// <summary>
    /// <c>ReactiveCommand.Create&lt;string&gt;(async url =&gt; …)</c> 会绑定到 <c>Create&lt;TParam&gt;(Action&lt;TParam&gt;)</c>，
    /// 命令体是 async void：Browser2.OpenAsync 在 URL scheme 没有处理程序时同步抛出 Win32Exception，
    /// 会直接逃逸终止进程，ThrownExceptions 永远收不到。
    /// </summary>
    [Test]
    public void OpenLinkUrlCommandsUseCreateFromTaskAndSubscribeThrownExceptions()
    {
        foreach (var path in new[] { OpenLinkUrlViewModels, IdleCardViewModel, })
        {
            var source = ReadSource(path);
            var name = path[^1];

            Assert.Multiple(() =>
            {
                Assert.That(source, Does.Not.Contain("ReactiveCommand.Create<string>(async url =>"),
                    $"{name} 仍在用 async void 命令体");
                Assert.That(source, Does.Contain("ReactiveCommand.CreateFromTask<string>("),
                    $"{name} 没有把打开链接命令改成 CreateFromTask");
                Assert.That(source, Does.Contain("ThrownExceptions"),
                    $"{name} 的命令没有订阅 ThrownExceptions");
            });
        }
    }

    /// <summary>
    /// <c>ReactiveCommand.Create(ASFService.Current.SelectASFProgramLocationAsync)</c> 传入的是 <c>Func&lt;Task&gt;</c>，
    /// 会绑定到 <c>Create&lt;TResult&gt;(Func&lt;TResult&gt;)</c>：命令立即完成、返回的 Task 无人观察，失败完全静默。
    /// </summary>
    [Test]
    public void AsfPathAndDownloadCommandsUseCreateFromTask()
    {
        var source = ReadSource(AsfExePathViewModel);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("ReactiveCommand.Create(ASFService.Current.SelectASFProgramLocationAsync)"),
                "选择 ASF 路径的命令仍是 Func<Task> 类型退化");
            Assert.That(source, Does.Contain("ReactiveCommand.CreateFromTask(ASFService.Current.SelectASFProgramLocationAsync)"));
            Assert.That(source, Does.Contain("ReactiveCommand.CreateFromTask(DownloadASFAsync)"),
                "下载命令仍是 async void 命令体");
            Assert.That(source, Does.Contain("ThrownExceptions"));
        });
    }

    /// <summary>
    /// ASF 下载进度对话框：失败 / 取消时必须关闭，且「下载在对话框打开前就结束」也必须关闭，
    /// 否则模态框会永远停在进度条上（死路）。
    /// </summary>
    [Test]
    public void AsfDownloadDialogClosesOnFailureAndSupportsCancel()
    {
        var source = ReadSource(AsfExePathViewModel);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("CloseDialogWhenDownloadFinishedAsync"),
                "下载结束（成功 / 失败 / 取消）后没有关闭对话框");
            Assert.That(source, Does.Contain("if (download.IsCompleted)"),
                "对话框打开前下载就已结束时没有补一次关闭");
            Assert.That(source, Does.Contain("TaskDialogStandardResult.Cancel"),
                "下载对话框没有取消按钮");
            Assert.That(source, Does.Not.Contain("无法取消后再次开启下载"),
                "取消按钮仍被注释掉");
        });
    }

    [Test]
    public void AsfDownloadReturnsTaskAndSeparatesCancellationFromFailure()
    {
        var source = ReadSource(AsfService);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("public async void DownloadASFAsync("),
                "下载仍是 async void，调用方拿不到完成信号，无法关闭对话框");
            Assert.That(source, Does.Contain("public async Task DownloadASFAsync("));
            Assert.That(source, Does.Contain("catch (OperationCanceledException)"),
                "用户取消仍被当成下载失败提示");
            Assert.That(source, Does.Contain("overwriteFiles: true"),
                "取消或失败后重新下载会因已存在的解压文件抛 IOException");
        });
    }

    [Test]
    public void AsfPlusPageCommandsSubscribeThrownExceptions()
    {
        var source = ReadSource(AsfPlusViewModel);

        Assert.That(source, Does.Contain("ThrownExceptions"));
    }

    /// <summary>
    /// ReactiveUI 28 已移除 <c>RxApp.DefaultExceptionHandler</c>（<c>RxState.DefaultExceptionHandler</c> 只读，
    /// 只能通过 <c>ReactiveUIBuilder.WithExceptionHandler</c> 在第一次 BuildApp 时发布），
    /// 旧代码里的赋值写法编译不过；兜底改为只拦截 ReactiveUI 自己重新抛出的 UnhandledErrorException 并记录日志，
    /// 同时挂钩此前完全没有记录的未观察任务异常。
    /// </summary>
    [Test]
    public void GlobalExceptionHandlerLogsReactiveUiAndUnobservedTaskExceptions()
    {
        var source = ReadSource(GlobalExceptionHandler);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("RxApp.DefaultExceptionHandler ="),
                "ReactiveUI 28 已经没有 RxApp.DefaultExceptionHandler");
            Assert.That(source, Does.Contain("UnhandledErrorException"),
                "没有针对 ReactiveUI 默认处理器重新抛出的异常做兜底");
            Assert.That(source, Does.Contain("TaskScheduler.UnobservedTaskException"),
                "未观察的任务异常仍然没有记录");
        });
    }
}
