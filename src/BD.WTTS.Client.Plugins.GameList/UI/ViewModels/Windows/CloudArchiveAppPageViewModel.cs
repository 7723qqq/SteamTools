using System.Xml.Linq;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class CloudArchiveAppPageViewModel : WindowViewModel
{
    public static string DisplayName => Strings.GameList_CloudArchiveManager;

    int AppId { get; }

    #region 云存档列表

    private readonly ReadOnlyObservableCollection<SteamRemoteFile>? _CloudArchivews;
    private readonly SourceList<SteamRemoteFile> _CloudArchivewSourceList;

    public ReadOnlyObservableCollection<SteamRemoteFile>? CloudArchivews => _CloudArchivews;

    public string CloudArchivewCountStr => string.Format(Strings.FileNumber, CloudArchivews?.Count ?? 0);

    #endregion

    [Reactive]
    public partial bool IsLoading { get; set; }

    [Reactive]
    public partial int UsedQutoa { get; set; }

    [Reactive]
    public partial int TotalQutoa { get; set; }

    public ICommand DownloadFile { get; set; }

    public ICommand DeleteFile { get; set; }

    public CloudArchiveAppPageViewModel(int appid)
    {
        Title = DisplayName;

        SteamConnectService.Current.Initialize(appid);

        if (SteamConnectService.Current.IsConnectToSteam == false)
        {
            _ = NotifyNotConnectedAndCloseAsync();
        }

        DownloadFile = ReactiveCommand.Create<SteamRemoteFile>(async remoteFile =>
        {
            var result = await FilePicker2.SaveAsync(new PickOptions
            {
                PickerTitle = "Download " + remoteFile.Name,
                InitialFileName = remoteFile.Name,
            });

            if (result != null)
            {
                try
                {
                    using var dest = result.OpenWrite();
                    var b = remoteFile.ReadAllBytes();
                    await dest.WriteAsync(b, 0, b.Length);
                    dest.Close();

                    Toast.Show(ToastIcon.Success, string.Format(Strings.Download_Success_FileNameTip, remoteFile.Name));
                }
                catch (Exception ex)
                {
                    Log.Error(nameof(CloudArchiveAppPageViewModel), ex, "Unable to download the cloud archive file.");
                    Toast.Show(ToastIcon.Error, string.Format(Strings.Download_Failed_FileNameTip, remoteFile.Name));
                }
            }
        });
        DeleteFile = ReactiveCommand.Create<SteamRemoteFile>(async remoteFile =>
        {
            var result = await MessageBox.ShowAsync(Strings.GameList_CloudArchiveDeleteTip, Title, MessageBox.Button.OKCancel);
            if (result.IsOK())
            {
                if (remoteFile.Delete())
                {
                    RefreshList();
                }
            }
        });
        _CloudArchivewSourceList = new SourceList<SteamRemoteFile>().AddTo(this);

        _CloudArchivewSourceList
            .Connect()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Sort(SortExpressionComparer<SteamRemoteFile>.Descending(x => x.Timestamp).ThenByAscending(x => x.Name))
            .Bind(out _CloudArchivews)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(CloudArchivewCountStr)))
            .AddTo(this);

        AppId = appid;
        string name = ISteamworksLocalApiService.Instance.GetAppData((uint)appid, "name");
        name ??= appid.ToString();
        Title = Constants.HARDCODED_APP_NAME + " | " + name;

        //ToastService.Current.Set(Strings.Achievement_LoadData);

        RefreshList();
    }

    public void RefreshList()
    {
        if (!IsLoading)
        {
            IsLoading = true;
            try
            {
                var results = ISteamworksLocalApiService.Instance.GetCloudArchiveFiles();
                _CloudArchivewSourceList.Clear();
                if (results.Any_Nullable())
                    _CloudArchivewSourceList.AddRange(results);

                ISteamworksLocalApiService.Instance.GetCloudArchiveQuota(out var totalBytes, out var availBytes);
                TotalQutoa = (int)(totalBytes / 1024 / 1024);
                UsedQutoa = (int)(_CloudArchivewSourceList.Items.Sum(x => x.Size) / 1024 / 1024);
            }
            catch (Exception ex)
            {
                // 本方法也会在构造函数中调用，读取失败既不能卡住加载状态，也不能让异常冒泡中断窗口创建
                Log.Error(nameof(CloudArchiveAppPageViewModel), ex, "Unable to read the cloud archive files.");
                Toast.Show(ToastIcon.Error, ex.Message);
            }
            finally
            {
                IsLoading = false;
            }
        }
    }

    public async void ClearAllFiles()
    {
        try
        {
            var result = await MessageBox.ShowAsync(Strings.GameList_CloudArchiveDeleteAllTip, Title, MessageBox.Button.OKCancel);
            if (result.IsOK())
            {
                foreach (var file in _CloudArchivewSourceList.Items)
                {
                    file.Delete();
                }
                RefreshList();
            }
        }
        catch (Exception ex)
        {
            ex.LogAndShowT(nameof(CloudArchiveAppPageViewModel));
        }
    }

    public async void UploadFile()
    {
        try
        {
            var result = await FilePicker2.PickMultipleAsync(new PickOptions
            {
                PickerTitle = "",
            });

            if (result != null)
            {
                foreach (var f in result)
                {
                    var file = new SteamRemoteFile(f.FileName.ToLowerInvariant());

                    try
                    {
                        byte[] data = await File.ReadAllBytesAsync(f.FullPath);
                        if (!file.WriteAllBytes(data))
                        {
                            throw new IOException("Upload File Write Failed");
                        }
                        Toast.Show(ToastIcon.Success, Strings.UploadSuccess);
                    }
                    catch (IOException)
                    {
                        Toast.Show(ToastIcon.Error, Strings.UploadFailed);
                    }
                }
            }

            RefreshList();
        }
        catch (Exception ex)
        {
            ex.LogAndShowT(nameof(CloudArchiveAppPageViewModel));
        }
    }

    async Task NotifyNotConnectedAndCloseAsync()
    {
        try
        {
            await MessageBox.ShowAsync(Strings.Achievement_Warning_1, Title, MessageBox.Button.OK);
            Close(false);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT(nameof(CloudArchiveAppPageViewModel));
        }
    }
}
