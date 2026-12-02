using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class HideAppsPageViewModel : ViewModelBase
{
    [Reactive]
    public partial ObservableCollection<KeyValuePair<uint, string>> HideGameList { get; set; } = new();

    [Reactive]
    public partial bool IsHideGameListEmpty { get; set; }

    public ICommand RemoveHideAppCommand { get; }

    public HideAppsPageViewModel()
    {
        RemoveHideAppCommand = ReactiveCommand.Create<KeyValuePair<uint, string>>(RemoveHideApp_Click);
        CompositeDisposable.Add(GameLibrarySettings.HideGameList.Subscribe(_ => LoadData()));

        LoadData();
    }

    private void LoadData()
    {
        HideGameList = new ObservableCollection<KeyValuePair<uint, string>>(GameLibrarySettings.HideGameList.Value!);
        if (HideGameList.Count == 0)
            IsHideGameListEmpty = true;
        else
            IsHideGameListEmpty = false;
    }

    private void RemoveHideApp_Click(KeyValuePair<uint, string> keyValue)
    {
        if (GameLibrarySettings.HideGameList.ContainsKey(keyValue.Key))
        {
            GameLibrarySettings.HideGameList.Remove(keyValue.Key);
            HideGameList.Remove(keyValue);
        }

        // Task2.InBackground 是 async void，直接传异步方法会丢弃返回的任务，刷新失败将无人观察
        Task2.InBackground(async () =>
        {
            try
            {
                await SteamConnectService.Current.RefreshGamesListAsync();
            }
            catch (Exception ex)
            {
                ex.LogAndShowT(nameof(HideAppsPageViewModel));
            }
        });
    }
}
