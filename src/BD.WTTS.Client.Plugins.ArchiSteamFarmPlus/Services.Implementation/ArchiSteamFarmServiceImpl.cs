#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
using ASFStrings = ArchiSteamFarm.Localization.Strings;
using AppResources = BD.WTTS.Client.Resources.Strings;
using ArchiSteamFarm.IPC;
using Newtonsoft.Json.Linq;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

public partial class ArchiSteamFarmServiceImpl : ReactiveObject, IArchiSteamFarmService
{
    const string TAG = "ArchiSteamFarmS";

    private readonly AsyncLock @lock = new AsyncLock();

    private bool isFirstStart = true;

    private bool _IsReadPasswordLine;

    private static readonly HttpClient sharedHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
    });

    private bool _IsWaitUserInput;
    private bool _exitHandlersAttached;
    private CancellationTokenSource? _outputReadCts;

    protected readonly IArchiSteamFarmWebApiService webApiService = IArchiSteamFarmWebApiService.Instance;

    public ArchiSteamFarmServiceImpl()
    {
    }

    public static int? ASFProcessId { get; private set; }

    /// <summary>
    /// 启动 ASF 进程时使用的可执行文件路径，用于退出时确认进程号对应的进程仍然是 ASF
    /// </summary>
    public static string? ASFProcessExecuteFilePath { get; private set; }

    public Process? ASFProcess { get; set; }

    public event Action<string>? OnConsoleWirteLine;

    public TaskCompletionSource<string>? ReadLineTask { get; set; }

    public bool IsReadPasswordLine
    {
        get => _IsReadPasswordLine;
        set => this.RaiseAndSetIfChanged(ref _IsReadPasswordLine, value);
    }

    public Version CurrentVersion => SharedInfo.Version;

    public async Task ShellMessageInput(string data)
    {
        if (ASFProcess is not null)
        {
            if (_IsWaitUserInput) // 等待用户输入
            {
                var sw = ASFProcess.StandardInput;
                sw.WriteLine(data);
            }
            else // ASF 命令
            {
                // The slash is a console alias, not part of the ASF protocol. Leave raw prompted input untouched.
                if (data.StartsWith('/'))
                {
                    var command = data.AsSpan(1).TrimStart();
                    if (command.IsEmpty) return;
                    data = string.Concat("!", command);
                }

                var result = await ExecuteCommandAsync(data);
                if (!string.IsNullOrEmpty(result))
                    OnConsoleWirteLine?.Invoke(Environment.NewLine + result);
            }
        }
    }

    public async Task<(bool IsSuccess, string IPCUrl)> StartAsync(string[]? args = null)
    {
        try
        {
            if (isFirstStart)
            {
                await ReadEncryptionKeyAsync();
                isFirstStart = false;
            }

            (var isSuccess, var ipcUrl) = await StartProcessAsync();
            if (!isSuccess && !isFirstStart)
                throw new ArgumentException();
            else
                return (ASF.IsReady = isSuccess, ipcUrl);
        }
        catch (Exception e)
        {
            e.LogAndShowT(TAG, msg: "ASF Start Fail.");
            await StopAsync().ConfigureAwait(false);
            return (false, string.Empty);
        }
    }

    #region StartProcess

    private async Task<(bool IsSuccess, string Message)> StartProcessAsync()
    {
        var isStartSuccess = false;
        var ipcUrl = string.Empty;

        var executeFilePath = SharedInfo.ASFExecuteFilePath;
        if (ASFProcess != null || string.IsNullOrEmpty(executeFilePath))
        {
            Toast.Show(ToastIcon.Error, BDStrings.ASF_SelectASFExePath);
            return (isStartSuccess, ipcUrl);
        }

        if (ASFSettings.CheckArchiSteamFarmExe && !await CheckFileConsistence()) // 检查文件是否被篡改
        {
            Toast.Show(ToastIcon.Error, BDStrings.ASF_ExecuteFileUnsafe);
            return (isStartSuccess, ipcUrl);
        }

        ipcUrl = GetIPCUrl();
        webApiService.SetIPCUrl(ipcUrl); // 设置 IPC 接口地址

        KillASFProcess(); // 杀死未关闭的 ASF 进程

        ASFProcess = StartAsync(executeFilePath);
        ASFProcessId = ASFProcess?.Id;
        ASFProcessExecuteFilePath = executeFilePath;

        _outputReadCts?.Cancel();
        _outputReadCts?.Dispose();
        _outputReadCts = new CancellationTokenSource();
        _ = ReadOutPutDataAsync(_outputReadCts.Token);
        if (!_exitHandlersAttached)
        {
            AppDomain.CurrentDomain.ProcessExit += ExitHandler;
            AppDomain.CurrentDomain.UnhandledException += ExitHandler;
            _exitHandlersAttached = true;
        }

        ASFProcess!.ErrorDataReceived += ErrorDataReceivedHandler;
        ASFProcess.BeginErrorReadLine();

        using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (
            !(isStartSuccess = SocketHelper.IsUsePort(IPAddress.Loopback, CurrentIPCPortValue)) &&
            !cancellationTokenSource.IsCancellationRequested)
        {
            await Task.Delay(1000);
            continue;
        }
        return (isStartSuccess, ipcUrl);

        Process? StartAsync(string fileName)
        {
            var options = new ProcessStartInfo(fileName);
            options.CreateNoWindow = true;
            options.UseShellExecute = false;
            options.RedirectStandardOutput = true;
            options.RedirectStandardInput = true;
            options.RedirectStandardError = true;
            options.ArgumentList.Add("--PROCESS-REQUIRED");
            if (!string.IsNullOrEmpty(EncryptionKey))
            {
                options.ArgumentList.Add("--CRYPTKEY");
                options.ArgumentList.Add(EncryptionKey);
            }
            return Process.Start(options);
        }
    }

    private void KillASFProcess()
    {
        var processName = Path.GetFileNameWithoutExtension(SharedInfo.ASFExecuteFilePath);
        var fullExePath = Path.GetFullPath(SharedInfo.ASFExecuteFilePath);
        var process_list = Process.GetProcessesByName(processName);
        foreach (var x in process_list)
        {
            using (x)
            {
                try
                {
                    var fileName = x.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(fileName) &&
                        string.Equals(Path.GetFullPath(fileName), fullExePath, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!x.HasExited)
                            x.Kill();
                    }
                }
                catch
                {
                    // 读取 MainModule 或结束进程可能因权限不足/进程已退出而失败，
                    // 同名进程里只有路径匹配的那个需要结束，其余跳过即可
                }
            }
        }
    }

    private async Task<bool> CheckFileConsistence()
    {
        var isConsistence = false;
        if (File.Exists(SharedInfo.ASFExecuteFilePath))
        {
            try
            {
                var versionInfo = FileVersionInfo.GetVersionInfo(SharedInfo.ASFExecuteFilePath);

                var fileName = "ASF-win-x64.zip";
                var downloadUrl = $"https://github.com/JustArchiNET/ArchiSteamFarm/releases/download/{versionInfo.FileVersion}/{fileName}";
                var savePath = Path.Combine(Plugin.Instance.AppDataDirectory, $"ASF-{versionInfo.FileVersion}", fileName);
                var saveDir = Path.GetDirectoryName(savePath)!;

                var destination_asfPath = Path.Combine(saveDir, Path.GetFileName(SharedInfo.ASFExecuteFilePath));
                if (!File.Exists(destination_asfPath))
                {
                    Directory.CreateDirectory(saveDir);
                    if (await DownloadASFRelease(downloadUrl, savePath))
                        ZipFile.ExtractToDirectory(savePath, saveDir);
                    else
                        Toast.Show(ToastIcon.Error, BD.WTTS.Client.Resources.Strings.L10nAsf_Text096);
                }

                if (CalculateFileHash(SharedInfo.ASFExecuteFilePath) == CalculateFileHash(destination_asfPath))
                    isConsistence = true;
            }
            catch (Exception)
            {
                // 读取版本信息、下载、解压或计算哈希任一步失败都按「文件不一致」处理，返回 false
            }

        }
        return isConsistence;

        string CalculateFileHash(string filePath)
        {
            using (var hasher = SHA256.Create())
            using (var stream = new BufferedStream(File.OpenRead(filePath), 1200000))
            {
                byte[] hashBytes = hasher.ComputeHash(stream);
                return BitConverter.ToString(hashBytes).Replace("-", "");
            }
        }

        async Task<bool> DownloadASFRelease(string downloadUrl, string savePath)
        {
            try
            {
                using HttpResponseMessage response = await sharedHttpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);

                // Ensure a successful response before proceeding
                response.EnsureSuccessStatusCode();

                using (var fileStream = new FileStream(savePath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await response.Content.CopyToAsync(fileStream);
                }
            }
            catch (Exception ex)
            {
                Log.Error(TAG, ex, nameof(DownloadASFRelease));
                return false;
            }
            return true;
        }
    }

    private void ExitHandler(object? sender, EventArgs eventArgs)
    {
        StopAsync().GetAwaiter().GetResult();
        ASFService.Current.SteamBotsSourceList.Clear();
    }

    /// <summary>
    /// 标准错误流读到结尾（<see cref="DataReceivedEventArgs.Data"/> 为 <see langword="null"/>）表示 ASF 进程已退出。
    /// 每一行标准错误输出同样会触发该事件，不能一律当成进程退出，
    /// 否则 ASF 只要往标准错误写一行日志就会被停止。
    /// </summary>
    private void ErrorDataReceivedHandler(object? sender, DataReceivedEventArgs e)
    {
        if (e.Data is not null)
            return;

        ExitHandler(sender, e);
    }

    private async Task ReadOutPutDataAsync(CancellationToken cancellationToken)
    {
        var process = ASFProcess;
        if (process == null)
            return;

        using StreamReader sr = process.StandardOutput;
        var buffer = ArrayPool<char>.Shared.Rent(4096);
        var sb = new StringBuilder();
        try
        {
            while (ASFProcess is not null && !cancellationToken.IsCancellationRequested)
            {
                using var promptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                promptCts.CancelAfter(TimeSpan.FromSeconds(3));
                int readCount;
                try
                {
                    readCount = await sr.ReadAsync(buffer.AsMemory(), promptCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    if (sb.Length > 0)
                    {
                        var pending = sb.ToString();
                        sb.Clear();
                        OnConsoleWirteLine?.Invoke(pending);
                        _IsWaitUserInput = true;
                    }
                    if (ASF.IsReady)
                        ASFService.Current.RefreshBots();
                    continue;
                }

                _IsWaitUserInput = false;
                if (readCount == 0)
                {
                    if (sb.Length > 0)
                    {
                        OnConsoleWirteLine?.Invoke(sb.ToString());
                        sb.Clear();
                    }
                    break;
                }

                for (var i = 0; i < readCount; i++)
                {
                    var ch = buffer[i];
                    sb.Append(ch);
                    if (ch == '\n')
                    {
                        OnConsoleWirteLine?.Invoke(sb.ToString());
                        sb.Clear();
                    }
                    else if (ch == '\r' && (i + 1 >= readCount || buffer[i + 1] != '\n'))
                    {
                        OnConsoleWirteLine?.Invoke(sb.ToString());
                        sb.Clear();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 停止 ASF 时取消读取属于预期，结束读取循环即可
        }
        catch (ObjectDisposedException)
        {
            // 停止流程已释放进程与输出流，结束读取循环即可
        }
        catch (Exception ex)
        {
            Log.Error(TAG, ex, nameof(ReadOutPutDataAsync));
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }
    #endregion

    public async Task StopAsync()
    {
        ASF.IsReady &= false;
        ReadLineTask?.TrySetResult("");
        _IsWaitUserInput = false;
        var cts = Interlocked.Exchange(ref _outputReadCts, null);
        if (cts != null)
        {
            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }
        }
        var process = ASFProcess;
        ASFProcess = null;
        // 进程已停止，进程号不能继续保留，否则进程号被系统回收复用后会被误杀
        ASFProcessId = null;
        ASFProcessExecuteFilePath = null;
        if (process != null)
        {
            process.ErrorDataReceived -= ErrorDataReceivedHandler;
            try
            {
                await Task.WhenAny(webApiService.ASF.Exit(), Task.Delay(TimeSpan.FromSeconds(3)));
                if (!process.HasExited)
                    process.Kill();
            }
            catch
            {
                // 进程可能已退出或已无权限访问，停止流程不能因此中断，finally 仍会释放进程对象
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    public async Task RestartAsync()
    {
        Toast.Show(ToastIcon.Info, AppResources.ASF_Restarting, ToastLength.Short);

        var s = ASFService.Current;
        if (s.IsASFRuning)
        {
            await s.StopASFCoreAsync(false);
        }
        await s.InitASFCoreAsync(false);

        Toast.Show(ToastIcon.Success, AppResources.ASF_Restarted, ToastLength.Short);
    }

    LogLevel MinimumLevel => IApplication.LoggerMinLevel;

    public async Task<string?> ExecuteCommandAsync(string command)
    {
        (var isSuccess, _) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return string.Empty;

        var request = new CommandRequest(command);
        var r = await webApiService.Command.CommandPost(request);
        return r.IsSuccess ? r.Content : null;
    }

    public async Task<IReadOnlyDictionary<string, Bot>?> GetReadOnlyAllBots()
    {
        (var isSuccess, var rsp) = VerifyApiReady<IReadOnlyDictionary<string, Bot>?>();
        if (!isSuccess) return rsp.Content;

        var r = await webApiService.Bot.BotGet("asf");
        var bots = r.Content;
        //if (bots is not null)
        //    foreach (var bot in bots.Values)
        //    {
        //        bot.AvatarUrl = GetAvatarUrl(bot);
        //    }
        return bots;
    }

    public async Task<bool> SaveBot(string botName, BotConfig botConfig)
    {
        (var isSuccess, _) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return isSuccess;

        var request = new BotRequest() { BotConfig = botConfig };
        var r = await webApiService.Bot.BotPost(botName, request);
        return r.IsSuccess;
    }

    public async Task<GlobalConfig?> GetGlobalConfig()
    {
        (var isSuccess, _) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return null;

        var r = await webApiService.ASF.Get();
        return r.IsSuccess ? r.Content?.GlobalConfig : null;
    }

    public async Task<bool> SaveGlobalConfig(GlobalConfig config)
    {
        (var isSuccess, _) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return isSuccess;

        var request = new ASFRequest() { GlobalConfig = config };
        var r = await webApiService.ASF.Post(request);
        if (r.IsSuccess)
            Toast.Show(ToastIcon.Info, "SaveGlobalConfig  " + r.IsSuccess);
        return r.IsSuccess;
    }

    string IPCRootUrl { get => $"http://{IPAddress.Loopback}:{CurrentIPCPortValue}"; }

    public string GetIPCUrl()
    {
        var ipcUrl = new Uri(IPCRootUrl);
        string absoluteConfigDirectory = Path.Combine(SharedInfo.HomeDirectory, SharedInfo.ConfigDirectory);
        string customConfigPath = Path.Combine(absoluteConfigDirectory, SharedInfo.IPCConfigFile);
        if (File.Exists(customConfigPath))
        {
            var jsonObj = JObject.Parse(File.ReadAllText(customConfigPath));
            var urlSection = jsonObj.SelectToken("Kestrel.Endpoints.Http.Url")?.Value<string>();
            // 配置被改动导致节点缺失或 URL 无法解析时不能静默跳过：
            // IPC 地址与 ASF 实际监听端口不一致会让端口等待空转到超时，并且没有任何提示
            if (string.IsNullOrEmpty(urlSection))
            {
                Log.Warn(TAG, $"IPC.config 缺少 Kestrel.Endpoints.Http.Url，未改写 IPC 地址: {customConfigPath}");
            }
            else
            {
                try
                {
                    var url = new Uri(urlSection!);
                    if (url.AbsoluteUri != ipcUrl.AbsoluteUri)
                    {
                        // 空安全访问，节点缺失时记录警告而不是抛 NullReferenceException
                        if (jsonObj["Kestrel"]?["Endpoints"]?["Http"] is JObject httpObj)
                        {
                            httpObj["Url"] = ipcUrl.OriginalString;
                            File.WriteAllText(customConfigPath, jsonObj.ToString());
                        }
                        else
                        {
                            Log.Warn(TAG, $"IPC.config 缺少 Kestrel.Endpoints.Http 节点，未改写 IPC 地址: {customConfigPath}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn(TAG, ex, $"IPC.config 中的 IPC 地址无法解析，未改写: {customConfigPath}");
                }
            }
        }
        else
        {
            var iPCConfig = new IPCConfig(ipcUrl);
            File.WriteAllText(customConfigPath, System.Text.Json.JsonSerializer.Serialize(iPCConfig, ArchiSteamFarmJsonContext.Default.IPCConfig));
        }
        CurrentIPCPortValue = ipcUrl.Port;
        return ipcUrl.OriginalString;
    }

    private int _currentIpcPortValue;

    public int CurrentIPCPortValue
    {
        get
        {
            if (_currentIpcPortValue == default)
            {
                _currentIpcPortValue = ASFSettings.IPCPortId.Value;

                if (ASFSettings.IPCPortOccupiedRandom.Value)
                {
                    if (SocketHelper.IsUsePort(IPAddress.Loopback, _currentIpcPortValue))
                    {
                        _currentIpcPortValue = SocketHelper.GetRandomUnusedPort(IPAddress.Loopback);
                        return _currentIpcPortValue;
                    }
                }
            }
            return _currentIpcPortValue;
        }

        set
        {
            _currentIpcPortValue = value;
        }
    }

    const string ASF_CRYPTKEY = "ASF_CRYPTKEY";
    const string ASF_CRYPTKEY_DEF_VALUE = nameof(ArchiSteamFarm);

    public string? EncryptionKey { get; set; }

    public async Task SetEncryptionKeyAsync()
    {
        var result = await TextBoxWindowViewModel.ShowDialogAsync(new TextBoxWindowViewModel
        {
            Title = AppResources.ASF_SetCryptKey,
            Placeholder = ASF_CRYPTKEY,
            InputType = TextBoxWindowViewModel.TextBoxInputType.Password,
        });
        var isUseDefaultCryptKey = string.IsNullOrEmpty(result) || result == ASF_CRYPTKEY_DEF_VALUE;
        if (!isUseDefaultCryptKey)
        {
            await ISecureStorage.Instance.SetAsync(ASF_CRYPTKEY, result);
        }
        else
        {
            await ISecureStorage.Instance.RemoveAsync(ASF_CRYPTKEY);
            result = ASF_CRYPTKEY_DEF_VALUE;
        }
        EncryptionKey = result;
        Toast.Show(ToastIcon.Success, BDStrings.ASF_EffectiveAfterRestart);
    }

    /// <summary>
    /// 尝试读取已保存的自定义密钥并应用
    /// </summary>
    /// <returns></returns>
    private async Task ReadEncryptionKeyAsync()
    {
        if (!string.IsNullOrEmpty(EncryptionKey))
        {
            // 当前运行中已设置了自定义密钥，则跳过
            return;
        }
        var result = await ISecureStorage.Instance.GetAsync(ASF_CRYPTKEY);
        if (!string.IsNullOrEmpty(result))
            EncryptionKey = result;
    }

    public async Task<IApiRsp> BotResumeAsync(string botNames, CancellationToken cancellationToken = default)
    {
        (var isSuccess, var rsp) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return rsp;
        return await webApiService.Bot.ResumePost(botNames, cancellationToken);
    }

    public async Task<IApiRsp> BotPauseAsync(string botNames, BotPauseRequest request, CancellationToken cancellationToken = default)
    {
        (var isSuccess, var rsp) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return rsp;
        return await webApiService.Bot.PausePost(botNames, request, cancellationToken);
    }

    public async Task<IApiRsp> BotStopAsync(string botNames, CancellationToken cancellationToken = default)
    {
        (var isSuccess, var rsp) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return rsp;
        return await webApiService.Bot.StopPost(botNames, cancellationToken);
    }

    public async Task<IApiRsp> BotStartAsync(string botNames, CancellationToken cancellationToken = default)
    {
        (var isSuccess, var rsp) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return rsp;
        return await webApiService.Bot.StartPost(botNames, cancellationToken);
    }

    public async Task<IApiRsp<IReadOnlyDictionary<string, GamesToRedeemInBackgroundResponse>>> BotGetUsedAndUnusedKeysAsync(string botNames, CancellationToken cancellationToken = default)
    {
        (var isSuccess, var rsp) = VerifyApiReady<IReadOnlyDictionary<string, GamesToRedeemInBackgroundResponse>>();
        if (!isSuccess) return rsp;
        return await webApiService.Bot.GamesToRedeemInBackgroundGet(botNames, cancellationToken);
    }

    public async Task<IApiRsp> BotRedeemKeyAsync(string botNames, BotGamesToRedeemInBackgroundRequest request, CancellationToken cancellationToken = default)
    {
        (var isSuccess, var rsp) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return rsp;
        return await webApiService.Bot.GamesToRedeemInBackgroundPost(botNames, request, cancellationToken);
    }

    public async Task<IApiRsp> BotResetRedeemedKeysRecordAsync(string botNames, CancellationToken cancellationToken = default)
    {
        (var isSuccess, var rsp) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return rsp;
        return await webApiService.Bot.GamesToRedeemInBackgroundDelete(botNames, cancellationToken);
    }

    public async Task<IApiRsp> BotDeleteAsync(string botNames, CancellationToken cancellationToken = default)
    {
        (var isSuccess, var rsp) = VerifyApiReady<GenericResponse>();
        if (!isSuccess) return rsp;
        return await webApiService.Bot.BotDelete(botNames, cancellationToken);
    }

    private (bool isSuccess, IApiRsp<TResponseBody?>? apiRsp) VerifyApiReady<TResponseBody>()
    {
        string? ipc_error = null;
        if (!ASFService.Current.IsASFRuning)
        {
            ipc_error = BDStrings.ASF_RequirRunASF;
        }
        else if (!ASF.IsReady)
        {
            // IPC 未启动前无法获取正确的端口号，会导致拼接的 URL 值不正确
            ipc_error = BDStrings.ASF_IPCIsReadyFalse;
        }
        if (ipc_error != null)
        {
            Toast.Show(ToastIcon.Error, ipc_error);
            return (false, ApiRspHelper.Fail<TResponseBody>(ipc_error));
        }
        return (true, null);
    }
}

#endif