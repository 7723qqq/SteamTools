using static BD.WTTS.Services.IAppUpdateService;
using AppResources = BD.WTTS.Client.Resources.Strings;
using FailCode = BD.WTTS.Enums.AppUpdateFailCode;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

public abstract class AppUpdateServiceBaseImpl : ReactiveObject, IAppUpdateService
{
    protected const string TAG = "AppUpdateS";
    protected readonly IMicroServiceClient client;
    protected readonly AppSettings settings;
    protected readonly IToast toast;
    protected readonly IApplication application;
    protected readonly INotificationService notification;

    public ICommand StartUpdateCommand { get; }

    /// <summary>
    /// 取消正在进行的更新包下载
    /// </summary>
    public ICommand CancelUpdateCommand { get; }

    public bool ShowNewVersionWindowOnMainOpen { get; protected set; }

    protected virtual async Task ShowNewVersionWindowAsync()
    {
        await MainThread2.InvokeOnMainThreadAsync(async () =>
        {
            var result = await MessageBox.ShowAsync(NewVersionInfoDesc,
                NewVersionInfoTitle,
                MessageBox.Button.OKCancel);
            if (result.IsOK())
            {
                StartUpdateCommand.Invoke();
            }
        });
    }

    protected virtual void ShowNewVersionNotifyAsync()
    {
        notification.Notify(
            AppResources.NewVersionUpdateNotifyText_.Format(NewVersionInfo?.Version),
            NotificationType.NewVersion);
    }

    public virtual async void OnMainOpenTryShowNewVersionWindow()
    {
        try
        {
            if (ShowNewVersionWindowOnMainOpen)
            {
                ShowNewVersionWindowOnMainOpen = false;
                await ShowNewVersionWindowAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error(TAG, ex, nameof(OnMainOpenTryShowNewVersionWindow));
        }
    }

    protected abstract bool HasActiveWindow();

    public AppUpdateServiceBaseImpl(
        IApplication application,
        INotificationService notification,
        IToast toast,
        IMicroServiceClient client,
        IOptions<AppSettings> options)
    {
        this.toast = toast;
        this.client = client;
        this.application = application;
        this.notification = notification;
        settings = options.Value;
        StartUpdateCommand = ReactiveCommand.Create(StartUpdate);
        CancelUpdateCommand = ReactiveCommand.Create(CancelUpdate);
    }

    protected virtual Version OSVersion => Environment.OSVersion.Version;

    public virtual bool IsSupportedServerDistribution
    {
        get
        {
#if WINDOWS
            if (DesktopBridge.IsRunningAsUwp) return false;
            return true;
#else
            return false;
#endif
        }
    }

    public bool IsExistUpdate { get; protected set; }

    AppVersionDTO? _NewVersionInfo;

    public AppVersionDTO? NewVersionInfo
    {
        get => _NewVersionInfo;
#if DEBUG
        set
#else
        protected set
#endif
        {
            _NewVersionInfo = value;
            this.RaisePropertyChanged(nameof(NewVersionInfoDesc));
            this.RaisePropertyChanged(nameof(NewVersionInfoTitle));
        }
    }

    public string NewVersionInfoDesc
    {
        get
        {
            var value = NewVersionInfo?.ReleaseNote;
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;
            var lines = value.Split(';');
            return string.Join(Environment.NewLine, lines);
        }
    }

    public string NewVersionInfoTitle => AppResources.NewVersionUpdateTitle__.Format(NewVersionInfo?.Version, AssemblyInfo.Trademark);

    /// <summary>
    /// 当存在新的版本时，重写此方法实现弹窗提示用户 
    /// </summary>
    protected virtual async void OnExistNewVersion()
    {
        try
        {
            var hasActiveWindow = HasActiveWindow();
            if (hasActiveWindow)
            {
                await ShowNewVersionWindowAsync();
            }
            else
            {
                ShowNewVersionWindowOnMainOpen = true;
                ShowNewVersionNotifyAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error(TAG, ex, nameof(OnExistNewVersion));
        }
    }

    static bool isCheckUpdateing;

    public async Task CheckUpdateAsync(bool force, bool showIsExistUpdateFalse = true)
    {
        if (!force && IsExistUpdate)
        {
            if (NewVersionInfo.HasValue())
            {
                OnExistNewVersion();
                return;
            }
            else
            {
                IsExistUpdate = false;
            }
        }

        if (isCheckUpdateing) return;
        isCheckUpdateing = true;
        try
        {
            var platform = DeviceInfo2.Platform();
            var deviceIdiom = DeviceInfo2.Idiom();
            if (deviceIdiom == DeviceIdiom.Tablet && platform == Platform.Apple)
            {
                deviceIdiom = DeviceIdiom.Phone;
            }
            var osVersion = OSVersion;
            var architecture = OperatingSystem2.IsWindows() ?
                RuntimeInformation.ProcessArchitecture :
                RuntimeInformation.OSArchitecture;
            var deploymentMode = application.DeploymentMode;
            var rsp = await client.Version.CheckUpdate(
                platform, deviceIdiom,
                osVersion,
                architecture,
                deploymentMode);
            if (rsp.IsSuccess)
            {
                static bool IsNewVersion(AppVersionDTO? value)
                {
                    if (value.HasValue())
                    {
                        if (value.Version != AssemblyInfo.FileVersion)
                        {
                            if (Version.TryParse(value.Version, out var newVersion) &&
                                Version.TryParse(AssemblyInfo.FileVersion, out var thisVersion))
                            {
                                if (newVersion <= thisVersion)
                                {
                                    return false;
                                }
                            }
                            return true;
                        }
                    }
                    return false;
                }

                if (!IsNewVersion(rsp.Content))
                {
                    IsExistUpdate = false;
                    if (showIsExistUpdateFalse) toast.Show(ToastIcon.None, AppResources.IsExistUpdateFalse);
                }
                else
                {
                    IsExistUpdate = true;
                    NewVersionInfo = rsp.Content;
                    OnExistNewVersion();
                }
            }
            else
            {
                // ServerApiClient 错误已由全局处理
            }
        }
        finally
        {
            isCheckUpdateing = false;
        }
    }

    static bool isDownloading;

    /// <summary>
    /// 当前正在进行的下载的取消源，没有下载进行时为 <see langword="null"/>
    /// </summary>
    static CancellationTokenSource? downloadCts;

    /// <summary>
    /// 取消正在进行的更新包下载
    /// </summary>
    /// <remarks>
    /// 取消不是失败：不提示错误、不打开浏览器，只复位界面状态并清理未完成的缓存文件。
    /// </remarks>
    protected void CancelUpdate()
    {
        try
        {
            downloadCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 下载已结束并释放取消源，无需处理
        }
    }

    /// <summary>
    /// 是否支持断点续传
    /// </summary>
    const bool isSupportedResume = false;

    bool _IsNotStartUpdateing = true;

    public bool IsNotStartUpdateing
    {
        get => _IsNotStartUpdateing;
        protected set => this.RaiseAndSetIfChanged(ref _IsNotStartUpdateing, value);
    }

    float _ProgressValue;

    public float ProgressValue
    {
        get => _ProgressValue;
        protected set => this.RaiseAndSetIfChanged(ref _ProgressValue, value);
    }

    string _ProgressString = string.Empty;

    public string ProgressString
    {
        get => _ProgressString;
        protected set => this.RaiseAndSetIfChanged(ref _ProgressString, value);
    }

    protected void OnReportDownloading3(float value, int current, int count) => OnReport(value, AppResources.Downloading3__.Format(MathF.Round(value, 2), current, count));

    protected void OnReportCalcHashing3(float value, int current, int count) => OnReport(value, AppResources.CalcHashing3__.Format(MathF.Round(value, 2), current, count));

    protected void OnReportDownloading(float value) => OnReport(value, AppResources.Downloading_.Format(MathF.Round(value, 2)));

    protected void OnReportCalcHashing(float value) => OnReport(value, AppResources.CalcHashing_.Format(MathF.Round(value, 2)));

    protected void OnReportDecompressing(float value) => OnReport(value, AppResources.Decompressing_.Format(MathF.Round(value, 2)));

    protected void OnReport(float value = 0f) => OnReport(value, string.Empty);

    protected IProgress<float>? progress;

    protected virtual void OnReport(float value, string str)
    {
        ProgressValue = value;
        ProgressString = str;

        if (notification.IsSupportNotifyDownload)
        {
            if (value == 0)
            {
                progress?.Report(100f);
                progress = notification.NotifyDownload(() => ProgressString,
                    NotificationType.NewVersion);
            }
            else if (value == 100f)
            {
                progress?.Report(100f);
                progress = null;
            }
            else
            {
                progress?.Report(value);
            }
        }
    }

    bool UpdatePackVerification(string filePath, string sha256, int current = 0, int count = 0)
    {
        void OnReportCalcHashing_(float value) => OnReportCalcHashing(value);
        void OnReportCalcHashing3_(float value) => OnReportCalcHashing3(value, current, count);

        Action<float> onReportCalcHashing = current > 0 && count > 0 ? OnReportCalcHashing3_ : OnReportCalcHashing_;
        onReportCalcHashing(0);
        try
        {
            using var fs = File.OpenRead(filePath);
            var sha256_ = Hashs.String.SHA256(fs);  // 改为带进度的哈希计算
            var value = string.Equals(sha256_, sha256, StringComparison.OrdinalIgnoreCase);
            onReportCalcHashing(100f);
            return value;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    static string GetSingleFileUrl(string fileId) =>
        string.Format(Constants.Urls.OfficialWebsite_UploadsPublishFiles, fileId);

    static string GetPackFileUrl(string fileName) =>
        string.Format(Constants.Urls.OfficialWebsite_UploadsPublish, fileName);

    /// <summary>
    /// 下载更新包文件到本地缓存
    /// </summary>
    protected async void DownloadUpdate()
    {
        var isCallOverwriteUpgrade = false;
        CancellationTokenSource? cts = null;

        if (isDownloading)
            return;

        isDownloading = true;
        try
        {
            // async void 中未捕获的异常会终止进程，平台不支持时按下载失败提示用户
            if (!IsSupportedServerDistribution)
                throw new PlatformNotSupportedException();

            cts = new CancellationTokenSource();
            Interlocked.Exchange(ref downloadCts, cts);
            var downloadToken = cts.Token;

            var newVersionInfo = NewVersionInfo;
            if (newVersionInfo.HasValue())
            {
                isCallOverwriteUpgrade = await DownloadUpdateCoreAsync(newVersionInfo!, downloadToken);
            }
        }
        catch (OperationCanceledException) when (cts is { IsCancellationRequested: true })
        {
            // 用户取消下载：不是失败，不提示错误、不打开浏览器
            Log.Info(TAG, "The update download was cancelled by the user.");
            OnReport(100f);
        }
        catch (Exception ex)
        {
            Log.Error(TAG, ex, nameof(DownloadUpdate));
            Fail(FailCode.DownloadUpdateFail);
        }
        finally
        {
            isDownloading = false;
            if (cts != null && ReferenceEquals(Interlocked.CompareExchange(ref downloadCts, null, cts), cts))
            {
                cts.Dispose();
            }
            if (!isCallOverwriteUpgrade)
            {
                IsNotStartUpdateing = true;
            }
        }
    }

    /// <summary>
    /// 提示更新失败
    /// </summary>
    /// <remarks>
    /// 失败时不再自动打开浏览器：每次失败都弹浏览器会打断用户正在做的事，
    /// 失败码已经通过 Toast 给出，需要排查时由用户自行访问官网。
    /// </remarks>
    void Fail(FailCode failCode, params string[] args)
    {
        var error = failCode.ToString2(args);
        toast.Show(ToastIcon.Error, error);
        OnReport(100f);
    }

    /// <summary>
    /// 下载并校验更新包，校验通过时开始覆盖安装
    /// </summary>
    /// <param name="newVersionInfo">新版本信息</param>
    /// <param name="downloadToken">贯穿下载的取消令牌</param>
    /// <returns>是否已经开始覆盖安装</returns>
    async Task<bool> DownloadUpdateCoreAsync(AppVersionDTO newVersionInfo, CancellationToken downloadToken)
    {
        if (newVersionInfo.DisableAutomateUpdate)
        {
            OpenInAppStore();
            return false;
        }

        var isAndroid = OperatingSystem.IsAndroid();
        var isDesktop = IApplication.IsDesktop();
        if (!isAndroid && !isDesktop)
        {
            OpenInAppStore();
            return false;
        }

        var download = GetDownloadByPlatform(newVersionInfo, isAndroid, isDesktop);
        if (!download.HasValue()) // 压缩包格式是否正确
        {
            OpenInAppStore();
            return false;
        }

        OnReport();

        var packFileName = GetPackName(newVersionInfo, isDirOrFile: true);
        var packFilePath = Path.Combine(GetPackCacheDirPath(!isSupportedResume), packFileName);
        if (File.Exists(packFilePath)) // 存在压缩包文件
        {
            if (string.IsNullOrWhiteSpace(download!.SHA256) || UpdatePackVerification(packFilePath, download.SHA256)) // (已有文件)哈希验证成功，进行覆盖安装
            {
                OverwriteUpgrade(packFilePath, isIncrement: false, downloadType: download.DownloadType);
                return true;
            }

            // 验证文件失败，删除源文件，将会重新下载
            try
            {
                File.Delete(packFilePath);
            }
            catch (Exception ex)
            {
                Log.Error(TAG, ex, "全量更新已有缓存文件验证失败，删除源文件时错误");
                Fail(FailCode.UpdatePackCacheHashInvalidDeleteFileFail_, packFilePath);
                return false;
            }
            toast.Show(ToastIcon.Error, AppResources.UpdatePackCacheHashInvalidDeleteFileTrue);
        }

        if (!TryGetRequestUri(newVersionInfo, download!, out var requestUri))
            return false;

        var cacheFilePath = packFilePath + FileEx.DownloadCache;
        OnReportDownloading(0f);
        var rsp = await client.Download(
            isAnonymous: true,
            requestUri: requestUri,
            cacheFilePath,
            new Progress<float>(OnReportDownloading),
            downloadToken);
        OnReportDownloading(100f);

        if (downloadToken.IsCancellationRequested)
        {
            // 用户取消：清理未完成的缓存文件，不提示失败
            IOPath.FileTryDelete(cacheFilePath);
            return false;
        }

        if (!rsp.IsSuccess) // 下载失败，可能服务器崩了
        {
            Fail(FailCode.DownloadUpdateFail);
            return false;
        }

        File.Move(cacheFilePath, packFilePath);

        if (string.IsNullOrWhiteSpace(download!.SHA256) || UpdatePackVerification(packFilePath, download.SHA256)) // (下载文件)哈希验证成功，进行覆盖安装
        {
            OverwriteUpgrade(packFilePath, isIncrement: false, downloadType: download.DownloadType);
            return true;
        }

        Fail(FailCode.UpdatePackVerificationFail);
        return false;
    }

    /// <summary>
    /// 按平台选取更新包下载项
    /// </summary>
    AppVersionDTODownload? GetDownloadByPlatform(AppVersionDTO newVersionInfo, bool isAndroid, bool isDesktop)
    {
        if (newVersionInfo.Downloads == null)
            return null;

        if (isAndroid)
        {
            CloudFileType apk = (CloudFileType)265;
            return GetByDownloadChannelSettings(
                newVersionInfo.Downloads.Where(x => x.DownloadType == apk));
        }
        else if (isDesktop)
        {
            var download = GetByDownloadChannelSettings(
                newVersionInfo.Downloads.Where(x => x.DownloadType == CloudFileType.SevenZip));
            download ??= GetByDownloadChannelSettings(
                newVersionInfo.Downloads.Where(x => x.DownloadType == CloudFileType.TarGzip));
            return download;
        }
        else
        {
            throw new PlatformNotSupportedException();
        }
    }

    /// <summary>
    /// 计算更新包下载地址；平台或 CPU 架构枚举超出范围时提示失败并返回 <see langword="false"/>
    /// </summary>
    bool TryGetRequestUri(AppVersionDTO newVersionInfo, AppVersionDTODownload download, [NotNullWhen(true)] out string? requestUri)
    {
        requestUri = null;

        var fileEx = GetPackFileEx(newVersionInfo, download);
        if (fileEx == string.Empty)
        {
            Fail(FailCode.UpdateEnumOutOfRange);
            return false;
        }

        if (!TryGetFilePlatform(newVersionInfo, out var filePlatform))
        {
            Fail(FailCode.UpdateEnumOutOfRange);
            return false;
        }

        if (!TryGetFileArch(newVersionInfo, out var fileArch))
        {
            Fail(FailCode.UpdateEnumOutOfRange);
            return false;
        }

        if (string.IsNullOrWhiteSpace(download.DownloadUrl))
        {
            var downloadFileName = $"{filePlatform}-{fileArch}_{newVersionInfo.Version}{fileEx}";
            requestUri = GetPackFileUrl(downloadFileName);
        }
        else if (String2.IsHttpUrl(download.DownloadUrl))
        {
            requestUri = download.DownloadUrl;
        }
        else
        {
            requestUri = GetSingleFileUrl(download.DownloadUrl!);
        }
        return true;
    }

    /// <summary>
    /// 更新包文件扩展名，无法确定时返回空字符串
    /// </summary>
    static string GetPackFileEx(AppVersionDTO newVersionInfo, AppVersionDTODownload download) => newVersionInfo.Platform switch
    {
        Platform.Android => FileEx.APK,
        Platform.Windows or Platform.Linux or Platform.Apple => download.DownloadType switch
        {
            CloudFileType.TarGzip => FileEx.TAR_GZ,
            CloudFileType.SevenZip => FileEx._7Z,
            _ => string.Empty,
        },
        _ => string.Empty,
    };

    /// <summary>
    /// 更新包文件名中的平台部分
    /// </summary>
    static bool TryGetFilePlatform(AppVersionDTO newVersionInfo, [NotNullWhen(true)] out string? filePlatform)
    {
        switch (newVersionInfo.Platform)
        {
            case Platform.Windows:
                filePlatform = "win";
                return true;
            case Platform.Linux:
                filePlatform = "linux";
                return true;
            case Platform.Android:
                filePlatform = "android";
                return true;
            default:
                filePlatform = null;
                return false;
        }
    }

    /// <summary>
    /// 更新包文件名中的 CPU 架构部分
    /// </summary>
    static bool TryGetFileArch(AppVersionDTO newVersionInfo, [NotNullWhen(true)] out string? fileArch)
    {
        switch (newVersionInfo.SupportedAbis)
        {
            case ArchitectureFlags.X86:
                fileArch = "x86";
                return true;
            case ArchitectureFlags.X64:
                fileArch = "x64";
                return true;
            case ArchitectureFlags.Arm64:
                fileArch = "arm64";
                return true;
            case ArchitectureFlags.Arm:
                fileArch = "arm";
                return true;
            case 0:
                fileArch = null;
                return false;
            default:
                fileArch = ((int)newVersionInfo.SupportedAbis).ToString();
                return true;
        }
    }

    /// <summary>
    /// 覆盖更新，根据更新包解压覆盖文件
    /// <para>Android：打开apk包即可</para>
    /// <para>isIncrement==<see langword="true"/> 增量更新，value值为下载缓存所在文件夹路径</para>
    /// <para>isIncrement==<see langword="false"/> 全量更新，value值为压缩包文件名</para>
    /// </summary>
    /// <param name="value"></param>
    /// <param name="isIncrement"></param>
    /// <param name="downloadType"></param>
    protected virtual async void OverwriteUpgrade(string value, bool isIncrement, CloudFileType downloadType = default)
    {
        try
        {
            if (isIncrement) // 增量更新
            {
                OverwriteUpgradePrivate(value);
            }
            else // 全量更新
            {
                var dirPath = Path.Combine(IOPath.BaseDirectory, Path.GetFileNameWithoutExtension(value));

                if (Directory.Exists(dirPath))
                {
                    Directory.Delete(dirPath, true);
                }

                var isOK = await Task.Run(() =>
                {
                    try
                    {
                        return downloadType switch
                        {
                            CloudFileType.TarGzip
                                => TarGZipHelper.Unpack(value, dirPath,
                                    progress: new Progress<float>(OnReportDecompressing),
                                    maxProgress: 100f),
                            CloudFileType.SevenZip
                                => ISevenZipHelper.Instance.Unpack(value, dirPath,
                                    progress: new Progress<float>(OnReportDecompressing),
                                    maxProgress: 100f),
                            _ => false,
                        };
                    }
                    catch (Exception ex)
                    {
                        Log.Error(TAG, ex, "Compressed unpack catch.");
                        return false;
                    }
                });
                if (isOK)
                {
                    OnReport(100f);
                    IOPath.FileTryDelete(value);
                    OverwriteUpgradePrivate(dirPath);
                }
                else
                {
                    toast.Show(ToastIcon.Error, AppResources.UpdateUnpackFail);
                    OnReport(100f);
                    IsNotStartUpdateing = true;
                }
            }
        }
        catch (Exception ex)
        {
            // async void 中未捕获的异常会终止进程，且此时 DownloadUpdate 已认为升级已开始，
            // 必须在此复位，否则界面会一直停留在「更新中」状态。
            Log.Error(TAG, ex, nameof(OverwriteUpgrade));
            OnReport(100f);
            IsNotStartUpdateing = true;
        }

        static async void OverwriteUpgradePrivate(string dirPath)
        {
            try
            {
                var path = dirPath.TrimEnd(Path.DirectorySeparatorChar);
                var sha384Data = IAppUpdateService.ComputeUpdatePackageSha384(path);
                var platformService = await IPlatformService.IPCRoot.Instance;
                platformService.SetUpdatePackageInfo(path, sha384Data);
            }
            catch (Exception ex)
            {
                Log.Error(TAG, ex, nameof(OverwriteUpgradePrivate));
            }
        }
    }

    /// <summary>
    /// 在应用商店中打开
    /// </summary>
    protected virtual async void OpenInAppStore()
    {
        try
        {
#if WINDOWS
            if (DesktopBridge.IsRunningAsUwp)
            {
                await Browser2.OpenAsync(Constants.Urls.MicrosoftStoreProtocolLink);
                return;
            }
#endif
            await Browser2.OpenAsync(Constants.Urls.OfficialWebsite);
        }
        catch (Exception ex)
        {
            // async void 中未捕获的异常会终止进程
            Log.Error(TAG, ex, nameof(OpenInAppStore));
        }
    }

#if DEBUG
    public
#endif
    void StartUpdate()
    {
        // 下载进行中再次触发时直接返回：DownloadUpdate 会因 isDownloading 早退，
        // 此时若仍把 IsNotStartUpdateing 置为 false，界面会在本次下载结束（其 finally 复位）之前
        // 一直显示「更新中」；而条件不满足时还会额外打开一次应用商店。
        if (isDownloading) return;

        if (IsSupportedServerDistribution &&
            NewVersionInfo.HasValue() &&
            !NewVersionInfo!.DisableAutomateUpdate)
        {
            IsNotStartUpdateing = false;
            DownloadUpdate();
        }
        else
        {
            OpenInAppStore();
        }
    }

    /// <summary>
    /// 当前应用设置的更新渠道
    /// </summary>
    [Obsolete]
    public static UpdateChannelType UpdateChannelType
    {
        get
        {
            var channel = GeneralSettings.UpdateChannel.Value;
            //switch (channel)
            //{
            //    case UpdateChannelType.GitHub:
            //    case UpdateChannelType.Gitee:
            //    case UpdateChannelType.Official:
            //        break;
            //    default:
            //        channel = ResourceService.IsChineseSimplified ?
            //            UpdateChannelType.Gitee : UpdateChannelType.GitHub;
            //        break;
            //}
            return channel;
        }
    }

    [Obsolete]
    protected virtual AppVersionDTODownload? GetByDownloadChannelSettings(IEnumerable<AppVersionDTODownload> downloads)
    {
        // 应该将首选渠道传入 API 请求，返回中取首个
        var channel = UpdateChannelType;
        return downloads.FirstOrDefault(x => x.HasValue() && x.DownloadChannelType == channel)
            ?? downloads.FirstOrDefault(x => x.HasValue());
    }
}
