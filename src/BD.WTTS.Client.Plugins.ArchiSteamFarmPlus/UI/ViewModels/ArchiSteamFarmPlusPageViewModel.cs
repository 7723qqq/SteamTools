using BD.WTTS.UI.Views.Controls;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class ArchiSteamFarmPlusPageViewModel
{
    public ArchiSteamFarmPlusPageViewModel()
    {
        var selectASFExePath = ReactiveCommand.CreateFromTask(ASFService.Current.SelectASFProgramLocationAsync);

        var openWebUIConsole = ReactiveCommand.Create(() => ASFService.Current.OpenBrowser(null));

        var openASFBrowser = ReactiveCommand.Create<string>(ASFService.Current.OpenBrowser);

        var runOrStop = ReactiveCommand.CreateFromTask(() => RunASFActionAsync(ASFService.Current.ToggleASFAsync));

        // 命令体抛出的异常不会自己冒泡：ReactiveCommand 在 ThrownExceptions 没有任何订阅者时，
        // 会把异常交给 RxState.DefaultExceptionHandler，由它在主线程调度器上重新抛出并终止进程。
        ObserveThrownExceptions(selectASFExePath);
        ObserveThrownExceptions(openWebUIConsole);
        ObserveThrownExceptions(openASFBrowser);
        ObserveThrownExceptions(runOrStop);

        CompositeDisposable.Add(runOrStop);
        SelectASFExePath = selectASFExePath;
        OpenWebUIConsole = openWebUIConsole;
        OpenASFBrowser = openASFBrowser;
        RunOrStop = runOrStop;

        void ObserveThrownExceptions(IHandleObservableErrors command)
            => CompositeDisposable.Add(command.ThrownExceptions.Subscribe(static ex => ex.LogAndShowT(nameof(ArchiSteamFarmPlusPageViewModel))));
    }

    public override async void Activation()
    {
        base.Activation();
        try
        {
            if (string.IsNullOrEmpty(ASFSettings.ArchiSteamFarmExePath.Value))
            {
                await MainThread2.InvokeOnMainThreadAsync(async () =>
                {
                    var model = new ArchiSteamFarmExePathSettingsPageViewModel();
                    await IWindowManager.Instance.ShowTaskDialogAsync(model,
                        title: BDStrings.ASF_Settings,
                        pageContent: new ArchiSteamFarmExePathSettingsPage(),
                        isCancelButton: true,
                        cancelCloseAction: () =>
                        {
                            var cancel = !File.Exists(ASFSettings.ArchiSteamFarmExePath.Value);
                            if (cancel)
                                Toast.Show(ToastIcon.Error, BDStrings.ASF_SelectASFExePath);
                            return cancel;
                        });
                });
            }

            if (ASFSettings.AutoRunArchiSteamFarm.Value && !string.IsNullOrEmpty(ASFSettings.ArchiSteamFarmExePath.Value))
                await RunASFActionAsync(ASFService.Current.InitASFAsync);
        }
        catch (Exception ex)
        {
            // 生命周期回调为 async void，异常逃逸会终止进程
            ex.LogAndShowT();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                // 停止流程内的 await 会捕获 UI 上下文，在 UI 线程上直接等待会互相等待造成死锁，
                // 放到线程池上执行即可避免捕获 UI 上下文。
                // 已接受的限制：这里仍会同步等待，ASF 正在运行且没有其它启动/停止流程在进行时，
                // 最长阻塞约 3 秒（StopAsync 里等待 ASF 优雅退出的预算），典型情况只是一次 IPC 往返。
                // 不能改成不等待：StopAsync 一开始就清空进程号与启动路径，Plugin.OnExit 的兜底结束
                // 会失效，页签关闭后立刻退出应用会留下仍在运行的 ASF 进程。
                Task.Run(ASFService.Current.StopASFAsync).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                ex.LogAndShowT();
            }
        }
        base.Dispose(disposing);
    }

    static async Task RunASFActionAsync(Func<Task> action)
    {
        try
        {
            await Task.Run(action);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }

    public string? IPCUrl => ASFService.Current.IPCUrl;
}