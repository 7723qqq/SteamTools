using FluentAvalonia.UI.Controls;

namespace BD.WTTS.UI.ViewModels;

public partial class ArchiSteamFarmExePathSettingsPageViewModel : ViewModelBase
{
    public ICommand SelectProgramPath { get; }

    public ICommand DownloadASF { get; }

    public ArchiSteamFarmExePathSettingsPageViewModel()
    {
        // ReactiveCommand.Create 传入 Func<Task> 会绑定到 Create<TResult>(Func<TResult>)：
        // 命令立即完成、返回的 Task 无人观察，选择路径失败时完全静默，必须用 CreateFromTask。
        var selectProgramPath = ReactiveCommand.CreateFromTask(ASFService.Current.SelectASFProgramLocationAsync);
        var downloadASF = ReactiveCommand.CreateFromTask(DownloadASFAsync);

        // 命令体抛出的异常不会自己冒泡：ReactiveCommand 在 ThrownExceptions 没有任何订阅者时，
        // 会把异常交给 RxState.DefaultExceptionHandler，由它在主线程调度器上重新抛出并终止进程。
        ObserveThrownExceptions(selectProgramPath);
        ObserveThrownExceptions(downloadASF);

        SelectProgramPath = selectProgramPath;
        DownloadASF = downloadASF;

        void ObserveThrownExceptions(IHandleObservableErrors command)
            => CompositeDisposable.Add(command.ThrownExceptions.Subscribe(static ex => ex.LogAndShowT(nameof(ArchiSteamFarmExePathSettingsPageViewModel))));
    }

    async Task DownloadASFAsync()
    {
        var cts = new CancellationTokenSource();

        if (INotificationService.Instance.IsSupportNotifyDownload)
        {
            var notifyProgress = INotificationService.Instance.NotifyDownload(() => BD.WTTS.Client.Resources.Strings.L10nAsf_Text099, NotificationType.NewVersion);
            Toast.Show(ToastIcon.Info, BD.WTTS.Client.Resources.Strings.L10nAsf_Text100, ToastLength.Short);
            try
            {
                await ASFService.Current.DownloadASFAsync(progress: notifyProgress, cancellationToken: cts.Token);
            }
            finally
            {
                cts.Dispose();
            }
            return;
        }

        var (downloadDialog, progress) = CreateDownloadDialog(cts);
        var download = ASFService.Current.DownloadASFAsync(progress: progress, cancellationToken: cts.Token);
        // 下载结束（成功 / 失败 / 取消）时关闭对话框：失败时不会 Report(100)，
        // 只靠进度回调关闭会让模态框永远停在进度条上（死路）。
        _ = CloseDialogWhenDownloadFinishedAsync(download, downloadDialog, cts);
        // 下载可能在对框打开之前就结束（例如网络不可用时立即失败）：
        // 那种情况下完成回调里的 Hide() 找不到宿主会被静默忽略，对话框打开后必须补一次关闭。
        downloadDialog.Opened += (_, _) =>
        {
            if (download.IsCompleted)
                downloadDialog.Hide();
        };
        await downloadDialog.ShowAsync(true);
    }

    static async Task CloseDialogWhenDownloadFinishedAsync(Task download, TaskDialog downloadDialog, CancellationTokenSource cts)
    {
        try
        {
            await download.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // DownloadASFAsync 内部已处理全部异常，这里只防御它本身抛出的情况
            ex.LogAndShowT(nameof(ArchiSteamFarmExePathSettingsPageViewModel));
        }
        finally
        {
            cts.Dispose();
        }

        // Hide() 必须在 UI 线程调用，否则 CloseCore 里的 VerifyAccess 会抛异常
        await MainThread2.InvokeOnMainThreadAsync(() =>
        {
            try
            {
                downloadDialog.Hide();
            }
            catch (Exception ex)
            {
                ex.LogAndShowT(nameof(ArchiSteamFarmExePathSettingsPageViewModel));
            }
        });
    }

    private static (TaskDialog DownloadDialog, IProgress<float> Progress) CreateDownloadDialog(CancellationTokenSource cts)
    {
        var downloadDialog = new TaskDialog
        {
            Title = BD.WTTS.Client.Resources.Strings.L10nAsf_Text101,
            ShowProgressBar = true,
            IconSource = new SymbolIconSource { Symbol = Symbol.Download },
            SubHeader = BD.WTTS.Client.Resources.Strings.L10nAsf_Text102,
            Content = BD.WTTS.Client.Resources.Strings.L10nAsf_Text103,
            XamlRoot = AvaloniaWindowManagerImpl.GetWindowTopLevel(),
        };
        downloadDialog.Buttons.Add(new TaskDialogButton(BD.WTTS.Client.Resources.Strings.Cancel, TaskDialogStandardResult.Cancel));
        downloadDialog.Opened += (_, _) => { downloadDialog.SetProgressBarState(0, TaskDialogProgressState.Normal); };
        // 点「取消」时中断下载；令牌源可能已随下载结束释放，忽略那种情况
        downloadDialog.Closing += (_, e) =>
        {
            if (e.Result is not TaskDialogStandardResult.Cancel)
                return;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        };

        var progress = new Progress<float>();
        progress.ProgressChanged += (_, value) =>
        {
            // Value here report 1-100
            downloadDialog.Content = string.Format(BD.WTTS.Client.Resources.Strings.L10nAsf_Text104, value);
            downloadDialog.SetProgressBarState(value, TaskDialogProgressState.Normal);
        };

        return (downloadDialog, progress);
    }
}
