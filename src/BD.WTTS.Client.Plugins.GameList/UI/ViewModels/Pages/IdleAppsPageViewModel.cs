using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class IdleAppsPageViewModel : ViewModelBase
{
    readonly ISteamService SteamTool = ISteamService.Instance;

    public static string DisplayName => Strings.GameList_IdleGamesManger;

    public ICommand RunStopBtnCommand { get; }

    public ICommand DeleteButtonCommand { get; }

    public IdleAppsPageViewModel()
    {
        CompositeDisposable.Add(GameLibrarySettings.AFKAppList.Subscribe(_ => Refresh_Click(), false));

        RunStopBtnCommand = ReactiveCommand.Create<SteamApp>(RunStopBtn_Click);
        DeleteButtonCommand = ReactiveCommand.Create<SteamApp>(DeleteButton_Click);

        Refresh_Click();
    }

    [Reactive]
    public partial bool RunLoaingState { get; set; }

    [Reactive]

    public partial bool RunState { get; set; }

    [Reactive]
    public partial string? RuningCountTxt { get; set; }

    [Reactive]
    public partial ObservableCollection<SteamApp> IdleGameList { get; set; } = new();

    public async void DeleteAllButton_Click()
    {
        try
        {
            var result = await MessageBox.ShowAsync(Strings.GameList_DeleteAll, button: MessageBox.Button.OKCancel);
            if (!result.IsOK()) return;

            var afkAppList = GameLibrarySettings.AFKAppList.Value;
            if (afkAppList == null) return;

            // 逐个结束挂机进程并统计失败：此前整个循环包在一个 try 里，中途抛异常后仍然清空列表与设置并提示成功，
            // 结果是残留挂机进程 + 「移除成功」。
            string? failedName = null;
            foreach (var item in afkAppList)
            {
                try
                {
                    SteamConnectService.Current.StopIdleApp(item.Key);
                }
                catch (Exception ex)
                {
                    Log.Error(nameof(IdleAppsPageViewModel), ex, "Could not stop the idle app.");
                    failedName ??= item.Value ?? item.Key.ToString();
                }
            }

            if (failedName != null)
            {
                // 仍有挂机进程没有结束：保留列表与设置，只提示失败原因，不提示成功。
                // 已结束的进程会在下次刷新时显示为未运行。
                Toast.Show(ToastIcon.Error, Strings.Error_EndProcessFailed_.Format(failedName));
                return;
            }

            MainThread2.BeginInvokeOnMainThread(() =>
            {
                IdleGameList.Clear();
                RunState = false;
                // 复用上面已确认非空的实例，避免在闭包里再次解引用可能为空的设置值
                afkAppList.Clear();
                GameLibrarySettings.AFKAppList.RaiseValueChanged();
                Toast.Show(ToastIcon.Success, Strings.GameList_DeleteSuccess);
            });
        }
        catch (Exception ex)
        {
            // 对话框或结束进程失败时不能让 async void 冒泡终止进程
            ex.LogAndShowT(nameof(IdleAppsPageViewModel));
        }
    }

    public async void DeleteButton_Click(SteamApp app)
    {
        try
        {
            var result = await MessageBox.ShowAsync(Strings.GameList_DeleteItem, button: MessageBox.Button.OKCancel);
            if (result.IsOK())
            {
                if (GameLibrarySettings.AFKAppList.Value != null)
                {
                    var item = GameLibrarySettings.AFKAppList.Value.ContainsKey(app.AppId);
                    if (item)
                    {
                        SteamConnectService.Current.StopIdleApp(app.AppId);
                        app.Process = null;
                        MainThread2.BeginInvokeOnMainThread(() =>
                        {
                            IdleGameList.Remove(app);
                            ChangeRunTxt();
                            GameLibrarySettings.AFKAppList.Value.Remove(app.AppId);
                            GameLibrarySettings.AFKAppList.RaiseValueChanged();
                            Toast.Show(ToastIcon.Success, Strings.GameList_DeleteSuccess);
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // 对话框或结束进程失败时不能让 async void 冒泡终止进程
            ex.LogAndShowT(nameof(IdleAppsPageViewModel));
        }
    }

    public void ChangeRunTxt(bool title = false)
    {
        var count = IdleGameList.Count(x => x.Process != null);
        RuningCountTxt = Strings.GameList_RuningCount.Format(count, IdleGameList.Count);
        RunState = count > 0;
        if (title)
        {
            var titleStr = Strings.GameList_IdleGamesManger + Strings.GameList_ListCount.Format(IdleGameList.Count, SteamConnectService.SteamAFKMaxCount);
        }
    }

    public async void RunOrStopAllButton_Click()
    {
        // 整个方法体都在 try 内：Steam 未运行时的提示框同样可能失败，
        // async void 的异常抛回 UI 线程后只会记录并终止进程
        try
        {
            if (!SteamTool.IsRunningSteamProcess)
            {
                await MessageBox.ShowAsync(Strings.SteamNotRuning, button: MessageBox.Button.OK);
                return;
            }
            if (RunLoaingState)
            {
                Toast.Show(ToastIcon.Warning, Strings.GameList_LoaingTips);
                return;
            }

            RunLoaingState = true;
            try
            {
                var start = !RunState;
                for (var index = 0; index < IdleGameList.Count; index++)
                {
                    var app = IdleGameList[index];
                    if (start)
                        IdleGameList[index] = SteamConnectService.Current.StartIdleApp(app);
                    else
                    {
                        SteamConnectService.Current.StopIdleApp(app.AppId);
                        app.Process = null;
                    }
                }
                Toast.Show(ToastIcon.Success, Strings.GameList_OperationSuccess);
            }
            finally
            {
                RunLoaingState = false;
                ChangeRunTxt();
            }
        }
        catch (Exception ex)
        {
            ex.LogAndShowT(nameof(IdleAppsPageViewModel));
        }
    }

    public async void RunStopBtn_Click(SteamApp app)
    {
        try
        {
            if (SteamTool.IsRunningSteamProcess)
            {
                var current = SteamConnectService.Current.ToggleIdleApp(app);
                var index = IdleGameList.IndexOf(app);
                if (index >= 0 && !ReferenceEquals(app, current)) IdleGameList[index] = current;

                ChangeRunTxt();
                Toast.Show(ToastIcon.Success, Strings.GameList_OperationSuccess);
            }
            else
            {
                await MessageBox.ShowAsync(Strings.SteamNotRuning, button: MessageBox.Button.OK);
            }
        }
        catch (Exception ex)
        {
            // 启动或结束挂机进程失败时不能让 async void 冒泡终止进程
            ex.LogAndShowT(nameof(IdleAppsPageViewModel));
        }
    }

    /// <summary>
    /// 等待 Steam 游戏库加载完成的最长时间，超时后按当前已加载的数据继续，避免无限静默等待
    /// </summary>
    static readonly TimeSpan gameListLoadingTimeout = TimeSpan.FromSeconds(30);

    bool isRefreshing;

    public async void Refresh_Click()
    {
        // 该方法同时被设置变更订阅与界面命令调用，异常不能让 async void 冒泡终止进程
        if (isRefreshing) return;
        isRefreshing = true;
        // 复用启停用的加载态：界面已有对应的进度指示，刷新期间不再静默等待
        RunLoaingState = true;
        try
        {
            var list = new ObservableCollection<SteamApp>();
            if (GameLibrarySettings.AFKAppList.Any_Nullable())
            {
                var waiting = Stopwatch.StartNew();
                while (SteamConnectService.Current.IsLoadingGameList)
                {
                    if (waiting.Elapsed >= gameListLoadingTimeout)
                    {
                        Log.Warn(nameof(IdleAppsPageViewModel),
                            "Timed out waiting for the Steam game list to finish loading.");
                        break;
                    }
                    await Task.Delay(500);
                }

                foreach (var item in GameLibrarySettings.AFKAppList.Value!)
                {
                    if (SteamConnectService.Current.TryGetRunningIdleApp(item.Key, out var running))
                    {
                        list.Add(running!);
                        continue;
                    }
                    var cached = SteamConnectService.Current.SteamApps.Lookup(item.Key);
                    var app = cached.HasValue ? cached.Value : new SteamApp(item.Key) { Name = item.Value };
                    app.Process = null;
                    list.Add(app);
                }
            }
            IdleGameList = list;
            ChangeRunTxt(true);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT(nameof(IdleAppsPageViewModel));
        }
        finally
        {
            isRefreshing = false;
            RunLoaingState = false;
        }
    }
}
