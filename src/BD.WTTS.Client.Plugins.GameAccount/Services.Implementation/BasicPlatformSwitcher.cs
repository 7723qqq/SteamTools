using SJsonSerializer = System.Text.Json.JsonSerializer;
using Newtonsoft.Json.Linq;
using System.Text.Json.Nodes;
using AppResources = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.Services.Implementation;

public sealed class BasicPlatformSwitcher : IPlatformSwitcher
{
    readonly IPlatformService platformService;

    public BasicPlatformSwitcher(IPlatformService platformService)
    {
        this.platformService = platformService;
    }

    async ValueTask<bool> BasicCopyInAccount(string accId, PlatformAccount platform)
    {
        var allIds = JTokenHelper.ReadDict(platform.IdsJsonPath);
        // 账号 Id 已不在 ids.json 中（或账号名不是安全的目录名）时不能复制，否则会写入缓存目录之外
        if (!allIds.TryGetValue(accId, out var accName) ||
            !AccountNameHelper.TryGetAccountCachePath(platform.PlatformLoginCache, accName, out var localCachePath))
        {
            Toast.Show(ToastIcon.Error, AppResources.Error_CannotFindAccountFile_.Format(platform.FullName));
            return false;
        }

        _ = Directory.CreateDirectory(localCachePath);

        if (platform.LoginFiles == null)
        {
            Toast.Show(ToastIcon.Error, AppResources.Error_CannotFindAccountFile_.Format(platform.FullName));
            return false;
        }

        if (string.IsNullOrEmpty(platform.UniqueIdPath))
        {
            Toast.Show(ToastIcon.Error, AppResources.Error_CannotFindAccountFile_.Format(platform.FullName));
            return false;
        }

        // Get unique ID from IDs file if unique ID is a registry key. Set if exists.
#if WINDOWS
        if (platform.UniqueIdType is UniqueIdType.REGKEY && !string.IsNullOrEmpty(platform.UniqueIdPath))
        {
            var uniqueId = JTokenHelper.ReadDict(platform.IdsJsonPath).FirstOrDefault(x => x.Value == accName).Key;
            var regPath = platform.UniqueIdPath.StartsWith("REG:", StringComparison.Ordinal)
                ? platform.UniqueIdPath[4..]
                : platform.UniqueIdPath;

            if (!string.IsNullOrEmpty(uniqueId) && !IRegistryService.Instance.SetRegistryKey(regPath, uniqueId)) // Remove "REG:" and read data
            {
                Toast.Show(ToastIcon.Info, AppResources.Info_AccountAlreadyLogin);
                return false;
            }
        }
#endif

        var regJson = platform.UniqueIdPath.StartsWith("REG:") ? JTokenHelper.ReadRegJson(platform.RegJsonPath(accName)) : new Dictionary<string, string>();

        foreach (var (accFile, savedFile) in platform.LoginFiles)
        {
            // The "file" is a registry key
#if WINDOWS
            if (accFile.StartsWith("REG:"))
            {
                if (!regJson.ContainsKey(accFile))
                {
                    Toast.Show(ToastIcon.Error, AppResources.Error_ReadRegistryFailed);
                    continue;
                }

                var regValue = regJson[accFile] ?? "";

                if (!IRegistryService.Instance.SetRegistryKey(accFile[4..], regValue)) // Remove "REG:" and read data
                {
                    Toast.Show(ToastIcon.Error, AppResources.Error_WriteRegistryFailed);
                    return false;
                }
                continue;
            }
#endif

            // The "file" is a JSON value
            if (accFile.StartsWith("JSON"))
            {
                JToken? jToken = null;
                JTokenHelper.TryReadJsonFile(Path.Join(localCachePath, savedFile), ref jToken);

                var path = IOPath.ExpandEnvironmentVariables(accFile, platform.FolderPath).Split("::")[1];
                var selector = accFile.Split("::")[2];
                if (!JTokenHelper.ReplaceVarInJsonFile(path, selector, jToken))
                {
                    //Toast.Show(ToastIcon.Error, AppResources.Error_ModifyJsonFileFailed);
                    Log.Error(nameof(BasicPlatformSwitcher), $"Failed to modify JSON file: {path}");
                    //return false;
                }
                continue;
            }

            // FILE OR FOLDER
            PathHelper.HandleFileOrFolder(accFile, savedFile, localCachePath, true, platform.FolderPath);
        }

        return true;
    }

    public async ValueTask<bool> SwapToAccount(IAccount? account, PlatformAccount platform)
    {
        //LoadAccountIds();

        // 结束进程失败时 KillPlatformProcess 已经给出提示，这里只需中止，不能再继续切换并报告成功
        var killResult = await KillPlatformProcess(platform);
        if (!killResult)
            return false;

        // Add currently logged in account if there is a way of checking unique ID.
        // If saved, and has unique key: Update
        if (platform.UniqueIdPath is not null)
        {
            var uniqueId = GetUniqueId(platform);

            // UniqueId Found >> Save!
            if (File.Exists(platform.IdsJsonPath))
            {
                if (!string.IsNullOrEmpty(uniqueId) && platform.Accounts.Any_Nullable(acc => acc.AccountId == uniqueId))
                {
                    if (account?.AccountId == uniqueId)
                    {
                        RunPlatformProcess(platform, true);
                        Toast.Show(ToastIcon.Info, AppResources.Info_AlreadyTheCurrentAccount);
                        return false;
                    }
                    await CurrnetUserAdd(platform.Accounts.First(acc => acc.AccountId == uniqueId).AccountName ?? "Unknown", platform);
                }
            }
        }

        // Clear current login
        await ClearCurrentLoginUser(platform);

        // Copy saved files in
        if (!string.IsNullOrEmpty(account?.AccountId))
        {
            if (!await BasicCopyInAccount(account.AccountId, platform)) return false;
            //Globals.AddTrayUser(platform.SafeName, $"+{platform.PrimaryId}:" + accId, accName, BasicSettings.TrayAccNumber); // Add to Tray list, using first Identifier
        }

        //if (BasicSettings.AutoStart)
        // 启动失败时 RunPlatformProcess 已经给出提示，不能再返回 true 让界面弹「切换成功」
        var runResult = RunPlatformProcess(platform, false);

        //if (accName != "" && BasicSettings.AutoStart && AppSettings.MinimizeOnSwitch) _ = AppData.InvokeVoidAsync("hideWindow");

        //NativeFuncs.RefreshTrayArea();
        //_ = AppData.InvokeVoidAsync("updateStatus", Lang["Done"]);
        //AppStats.IncrementSwitches(CurrentPlatform.SafeName);

        //try
        //{
        //    BasicSettings.LastAccName = accId;
        //    BasicSettings.LastAccTimestamp = Globals.GetUnixTimeInt();
        //    if (BasicSettings.LastAccName != "") _ = AppData.InvokeVoidAsync("highlightCurrentAccount", BasicSettings.LastAccName);
        //}
        //catch (Exception)
        //{
        //    //
        //}
        return runResult;
    }

    public async ValueTask<bool> ClearCurrentLoginUser(PlatformAccount platform)
    {
        var result = await ClearCurrentLoginUserCore(platform);
        return result;
    }

    async ValueTask<bool> ClearCurrentLoginUserCore(PlatformAccount platform)
    {
        // Foreach file/folder/reg in Platform.ClearPaths

        // 平台没有声明需要清除的登录文件时不能解引用，否则切换账号会在结束进程后抛空引用
        foreach (var accFile in platform.ClearPaths ?? Enumerable.Empty<string>())
        {
            if (!await DeleteFileOrFolder(accFile, platform))
                return false;
        }

        var uniqueIdFile = IOPath.ExpandEnvironmentVariables(platform.UniqueIdPath, platform.FolderPath);

        if (platform.UniqueIdType is UniqueIdType.JSON_SELECT or UniqueIdType.JSON_SELECT_FIRST or UniqueIdType.JSON_SELECT_LAST)
        {
            var path = uniqueIdFile.Split("::")[0];
            var selector = uniqueIdFile.Split("::")[1];
            JTokenHelper.ReplaceVarInJsonFile(path, selector, string.Empty);
        }

        if (platform.UniqueIdType != UniqueIdType.CREATE_ID_FILE) return true;

        // Unique ID file --> This needs to be deleted for a new instance
        IPlatformService.Instance.FileTryDelete(uniqueIdFile);

        return true;
    }

    async ValueTask<bool> DeleteFileOrFolder(string accFile, PlatformAccount platform)
    {
        // The "file" is a registry key
#if WINDOWS
        if (accFile.StartsWith("REG:"))
        {
            // If set to clear LoginCache for account before adding (Enabled by default):
            if (platform.IsRegDeleteOnClear)
            {
                if (IRegistryService.Instance.DeleteRegistryKey(accFile[4..])) return true;
            }
            else
            {
                if (IRegistryService.Instance.SetRegistryKey(accFile[4..])) return true;
            }
            Toast.Show(ToastIcon.Error, AppResources.Error_WriteRegistryFailed);
            return false;
        }
#endif

        // The "file" is a JSON value
        if (accFile.StartsWith("JSON"))
        {
            if (accFile.StartsWith("JSON_SELECT"))
            {
                var path = IOPath.ExpandEnvironmentVariables(accFile.Split("::")[1]);
                var selector = accFile.Split("::")[2];
                JTokenHelper.ReplaceVarInJsonFile(path, selector, "");
                return true;
            }
        }

        // Handle wildcards
        if (accFile.Contains('*'))
        {
            var folder = IOPath.ExpandEnvironmentVariables(Path.GetDirectoryName(accFile) ?? "", platform.FolderPath);
            var file = Path.GetFileName(accFile);

            // Handle "...\\*" folder.
            if (file == "*")
            {
                if (!Directory.Exists(Path.GetDirectoryName(folder)))
                    return true;
                if (!PathHelper.RecursiveDelete(folder, false))
                    Toast.Show(ToastIcon.Warning, AppResources.Error_DelFileFailedRunning);
                return true;
            }

            // Handle "...\\*.log" or "...\\file_*", etc.
            // This is NOT recursive - Specify folders manually in JSON
            if (!Directory.Exists(folder)) return true;
            foreach (var f in Directory.GetFiles(folder, file))
                IPlatformService.Instance.FileTryDelete(f);

            return true;
        }

        var fullPath = IOPath.ExpandEnvironmentVariables(accFile, platform.FolderPath);
        // Is folder? Recursive copy folder
        if (Directory.Exists(fullPath))
        {
            if (!PathHelper.RecursiveDelete(fullPath, true))
                Toast.Show(ToastIcon.Warning, AppResources.Error_DelFileFailedRunning);
            return true;
        }

        // Is file? Delete file
        var isDelete = IPlatformService.Instance.FileTryDelete(fullPath);
        if (!isDelete)
        {
            Toast.Show(ToastIcon.Warning, AppResources.Error_DelFileFailedRunning);
        }
        return true;
    }

    bool KillPlatformProcessCore(PlatformAccount platform)
    {
        var processNames = GetProcessNames(platform);
        if (processNames != null)
        {
            var processes = processNames.Select(static x =>
            {
                try
                {
                    var process = Process.GetProcessesByName(x);
                    return process;
                }
                catch
                {
                    return Array.Empty<Process>();
                }
            }).SelectMany(static x => x).ToArray();

            static ApplicationException? KillProcess(Process? process)
            {
                if (process == null)
                    return default;
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                        process.WaitForExit();
                    }
                }
                catch (Exception ex)
                {
                    return new ApplicationException(
                        $"KillProcesses fail, name: {process?.ProcessName}", ex);
                }
                return default;
            }

            try
            {
                if (processes.Any())
                {
                    var tasks = processes.Select(x =>
                    {
                        return Task.Run(() =>
                        {
                            return KillProcess(x);
                        });
                    }).ToArray();
                    Task.WaitAll(tasks);

                    var innerExceptions = tasks.Select(x => x.Result!)
                        .Where(x => x != null).ToArray();
                    if (innerExceptions.Any())
                    {
                        throw new AggregateException(
                            "KillProcess fail", innerExceptions);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(nameof(BasicPlatformSwitcher), ex, nameof(KillPlatformProcess));
                Toast.Show(ToastIcon.Error,
                    AppResources.Error_EndProcessFailed_.Format(platform.FullName));
                return false;
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
        }

        return true;
    }

    static string[]? GetProcessNames(PlatformAccount platform)
    {
        IEnumerable<string>? processNames_ = platform.ExesToEnd;
        if (processNames_ != null)
        {
            processNames_ = processNames_.Select(x =>
            {
                try
                {
                    return x.Split(FileEx.EXE, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()!;
                }
                catch
                {

                }
                return default!;
            }).Where(x => !string.IsNullOrWhiteSpace(x));

            var processNames = processNames_.ToArray();
            return processNames;
        }

        return null;
    }

#if WINDOWS
    public async ValueTask<bool> KillPlatformProcess(PlatformAccount platform)
    {
        if (WindowsPlatformServiceImpl.IsPrivilegedProcess)
        {
            return KillPlatformProcessCore(platform);
        }

        var processNames = GetProcessNames(platform);
        if (!processNames.Any_Nullable())
            return true;

        try
        {
            var platformService = await IPlatformService.IPCRoot.Instance;
            if (platformService.KillProcesses(processNames) == true)
                return true;
        }
        catch (Exception e)
        {
            Log.Error(nameof(BasicPlatformSwitcher), e, "KillPlatformProcess fail.");
        }

        // 与本进程直接结束进程（KillPlatformProcessCore）的失败提示保持一致，
        // 否则非提权进程走 IPC 结束失败时用户完全收不到反馈
        Toast.Show(ToastIcon.Error, AppResources.Error_EndProcessFailed_.Format(platform.FullName));
        return false;
    }
#else
    public ValueTask<bool> KillPlatformProcess(PlatformAccount platform)
    {
        var result = KillPlatformProcessCore(platform);
        return ValueTask.FromResult(result);
    }
#endif

    public bool RunPlatformProcess(PlatformAccount platform, bool isAdmin)
    {
        if (string.IsNullOrEmpty(platform.ExePath))
        {
            // 没有可执行文件路径时启动不了平台，不能静默返回 false
            Toast.Show(ToastIcon.Error, AppResources.Error_IncorrectPlatformPathSelection_.Format(platform.FullName));
            return false;
        }
        try
        {
            using var _ = Process2.Start(platform.ExePath, platform.ExeExtraArgs, useShellExecute: true);
        }
        catch (Exception ex)
        {
            Log.Error(nameof(BasicPlatformSwitcher), ex, nameof(RunPlatformProcess));
            Toast.Show(ToastIcon.Error, AppResources.Error_StartProcessFailed_.Format(platform.FullName));
            return false;
        }
        return true;
    }

    public async ValueTask NewUserLogin(PlatformAccount platform)
    {
        await SwapToAccount(null, platform);
    }

    public string GetCurrentAccountId(PlatformAccount platform)
    {
        try
        {
            var uniqueId = GetUniqueId(platform);
        }
        catch (Exception)
        {
            //
        }

        return "";
    }

    public async ValueTask<bool> CurrnetUserAdd(string name, PlatformAccount platform)
    {
        // 平台没有声明唯一 Id 的读取方式时无法保存当前账号，原先静默返回 false
        if (string.IsNullOrEmpty(platform.UniqueIdPath))
        {
            Toast.Show(ToastIcon.Error, AppResources.Error_CannotFindAccountFile_.Format(platform.FullName));
            return false;
        }

        // 账号名会被用作缓存目录名，并在删除账号时被递归删除，必须是单个安全的目录名
        if (!AccountNameHelper.TryGetAccountCachePath(platform.PlatformLoginCache, name, out var localCachePath))
        {
            Toast.Show(ToastIcon.Error, AppResources.Plugin_IllegalAuthor);
            return false;
        }

        if (platform.IsExitBeforeInteract)
        {
            // 结束进程失败时 KillPlatformProcess 已经给出提示
            var killResult = await KillPlatformProcess(platform);
            if (!killResult)
                return false;
        }

        //Directory.Delete(localCachePath, true);

        //处理name中的特殊参数
        //var specialString = "";
        //if (name.Contains(":{"))
        //{
        //    var index = name.IndexOf(":{", StringComparison.Ordinal)! + 1;
        //    specialString = name[index..];
        //    name = name.Split(":{")[0];
        //}

        //_ = Directory.CreateDirectory(localCachePath);

        if (!platform.LoginFiles.Any_Nullable())
        {
            Toast.Show(ToastIcon.Warning, AppResources.Error_CannotFindAccountFile_.Format(platform.FullName));
            return false;
        }

        if (!TryGetUniqueId(platform, out var uniqueId))
            return false;

        // Handle special args in username
        //var hadSpecialProperties = ProcessSpecialAccName(specialString, accName, uniqueId);

        var regJson = platform.UniqueIdPath.StartsWith("REG:") ? JTokenHelper.ReadDict(platform.RegJsonPath(name)) : new Dictionary<string, string>();

        foreach (var (accFile, savedFile) in platform.LoginFiles)
        {
            if (!TryHandleLoginFile(accFile, savedFile, platform, localCachePath, regJson))
                return false;
        }

        JTokenHelper.SaveRegJson(regJson, platform.RegJsonPath(name));

        var allIds = JTokenHelper.ReadDict(platform.IdsJsonPath);
        allIds[uniqueId] = name;
        File.WriteAllText(platform.IdsJsonPath, SJsonSerializer.Serialize(allIds, GameAccountJsonContext.Default.AccountDictionary));
        return true;
    }

    /// <summary>
    /// 读取平台唯一 Id；唯一 Id 文件不存在时按平台配置创建，读取不到时提示并返回 <see langword="false"/>
    /// </summary>
    bool TryGetUniqueId(PlatformAccount platform, [NotNullWhen(true)] out string? uniqueId)
    {
        uniqueId = GetUniqueId(platform);

        if (uniqueId == "" && platform.UniqueIdType is UniqueIdType.CREATE_ID_FILE)
        {
            // Unique ID file, and does not already exist: Therefore create!
            var uniqueIdFile = IOPath.ExpandEnvironmentVariables(platform.UniqueIdPath, platform.FolderPath);
            uniqueId = Random2.GenerateRandomString(16);
            if (!string.IsNullOrEmpty(uniqueIdFile))
                File.WriteAllText(uniqueIdFile, uniqueId);
        }

        if (string.IsNullOrEmpty(uniqueId))
        {
            Toast.Show(ToastIcon.Warning, AppResources.Error_CannotFindAccountFile_.Format(platform.FullName));
            return false;
        }

        return true;
    }

    /// <summary>
    /// 保存单个登录文件（注册表项 / JSON 值 / 文件或文件夹）
    /// </summary>
    /// <returns>是否继续处理其余登录文件</returns>
    static bool TryHandleLoginFile(string accFile, string savedFile, PlatformAccount platform, string localCachePath, Dictionary<string, string> regJson)
    {
#if WINDOWS
        if (accFile.StartsWith("REG:"))
        {
            // Remove "REG:    " and read data
            if (Registry2.TryReadRegistryKey(accFile[4..], out var response))
            {
                // Write registry value to provided file
                if (response is string s) regJson[accFile] = s;
                else if (response is byte[] ba) regJson[accFile] = $"(hex) {ba.ToHexString()}";
                else Log.Error(nameof(BasicPlatformSwitcher), $"Unexpected registry type encountered (2)! {response?.GetType()}");
            }
            return true;
        }
#endif

        if (accFile.StartsWith("JSON"))
            return TryHandleJsonLoginFile(accFile, savedFile, platform, localCachePath);

        // FILE OR FOLDER
        if (PathHelper.HandleFileOrFolder(accFile, savedFile, localCachePath, false, platform.FolderPath)) return true;

        if (platform.AllFilesRequired)
        {
            // Could not find file/folder
            Toast.Show(ToastIcon.Error, AppResources.Error_CannotFindAccountFile_.Format(accFile));
            return false;
        }

        Log.Warn(nameof(CurrnetUserAdd), $"{accFile} Could not find file/folder");
        return true;
    }

    /// <summary>
    /// 保存 JSON 类型的登录文件
    /// </summary>
    /// <remarks>
    /// 非 <c>JSON_SELECT_</c> 分支不会创建账号缓存目录，目录不存在时保存会抛
    /// <see cref="DirectoryNotFoundException"/>；这是拆分前就有的行为。
    /// </remarks>
    static bool TryHandleJsonLoginFile(string accFile, string savedFile, PlatformAccount platform, string localCachePath)
    {
        var path = IOPath.ExpandEnvironmentVariables(accFile, platform.FolderPath).Split("::")[1];
        var selector = accFile.Split("::")[2];

        JToken? js = null;
        JTokenHelper.TryReadJsonFile(path, ref js);
        if (js == null)
            return true;

        var originalValue = TrySelectJsonToken(js, selector, platform);
        if (originalValue == null)
            return true;

        // Save if it's JUST getting the value
        if (!accFile.StartsWith("JSON_SELECT_"))
        {
            JTokenHelper.SaveJsonFile(Path.Combine(localCachePath, savedFile), originalValue);
            return true;
        }

        // Otherwise, if it's selecting a part of it
        var firstResult = accFile.StartsWith("JSON_SELECT_FIRST");
        var delimiter = firstResult
            ? accFile.Split("JSON_SELECT_FIRST")[1].Split("::")[0]
            : accFile.Split("JSON_SELECT_LAST")[1].Split("::")[0];

        var originalValueString = originalValue.ToString();
        if (string.IsNullOrEmpty(originalValueString))
            return true;
        originalValueString = IOPath.CleanPathIlegalCharacter(firstResult ? originalValueString.Split(delimiter).First() : originalValueString.Split(delimiter).Last());

        IOPath.DirCreateByNotExists(localCachePath);
        JTokenHelper.SaveJsonFile(Path.Combine(localCachePath, savedFile), originalValueString);
        return true;
    }

    /// <summary>
    /// 从 JSON 中选出要保存的值；选择器匹配多项时按平台规则取其一
    /// </summary>
    static JToken? TrySelectJsonToken(JToken js, string selector, PlatformAccount platform)
    {
        JToken? originalValue = null;

        try
        {
            originalValue = js.SelectToken(selector);
        }
        catch (Exception ex)
        {
            Log.Error(nameof(CurrnetUserAdd), ex, $"Failed to select token: {selector}");
        }

        if (originalValue == null)
        {
            // 尝试以数组形式再次寻找
            try
            {
                var tokens = js.SelectTokens(selector);

                //暂时将就写一个临时的战网处理方法解决问题
                if (platform.Platform == ThirdpartyPlatform.BattleNet)
                {
                    originalValue = tokens.FirstOrDefault(x =>
                    {
                        var temp = x.Parent?.Parent?.Parent?.Parent?["Path"]?.Value<string>();
                        var temp2 = platform.FolderPath;
                        if (temp != null && temp2 != null)
                            return string.Equals(
                                temp.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                                temp2.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                                StringComparison.OrdinalIgnoreCase);
                        return false;
                    });
                }
                originalValue ??= tokens.FirstOrDefault();
            }
            catch (Exception ex)
            {
                Log.Error(nameof(CurrnetUserAdd), ex, $"Failed to select tokens: {selector}");
            }
        }

        return originalValue;
    }

    public string? GetUniqueId(PlatformAccount platform)
    {
#if WINDOWS
        if (platform.UniqueIdType is UniqueIdType.REGKEY &&
            !string.IsNullOrEmpty(platform.UniqueIdPath))
        {
            var r = Registry2.ReadRegistryKey(platform.UniqueIdPath[4..]);
            if (r == null)
                return null;

            switch (r)
            {
                case string s:
                    return s;
                case byte[] b:
                    return Hashs.String.SHA256(b);
                default:
                    Log.Warn(nameof(BasicPlatformSwitcher), $"{platform.FullName} Unexpected registry type encountered (1)! {r.GetType()}");
                    return null;
            }
        }
#endif

        if (string.IsNullOrEmpty(platform.UniqueIdPath))
            return null;

        var uniqueIdPath = IOPath.ExpandEnvironmentVariables(platform.UniqueIdPath, platform.FolderPath);

        if (string.IsNullOrEmpty(uniqueIdPath))
            return null;

        var uniqueId = "";

        if (platform.UniqueIdType is UniqueIdType.CREATE_ID_FILE)
        {
            return File.Exists(uniqueIdPath) ? File.ReadAllText(uniqueIdPath) : uniqueId;
        }

        if (uniqueId == "" && platform.UniqueIdType is UniqueIdType.JSON_SELECT or UniqueIdType.JSON_SELECT_FIRST or UniqueIdType.JSON_SELECT_LAST)
        {
            JToken? js = null;
            string searchFor;
            if (uniqueId == "" && platform.UniqueIdType is UniqueIdType.JSON_SELECT)
            {
                JTokenHelper.TryReadJsonFile(uniqueIdPath.Split("::")[0], ref js);
                searchFor = uniqueIdPath.Split("::")[1];
                uniqueId = IOPath.CleanPathIlegalCharacter((string?)js?.SelectToken(searchFor));
                return uniqueId;
            }

            string? delimiter;
            var firstResult = true;
            if (platform.UniqueIdType is UniqueIdType.JSON_SELECT_FIRST)
            {
                delimiter = platform.UniqueIdRegex;
            }
            else
            {
                delimiter = platform.UniqueIdRegex;
                firstResult = false;
            }

            JTokenHelper.TryReadJsonFile(uniqueIdPath.Split("::")[0], ref js);
            searchFor = uniqueIdPath.Split("::")[1];
            var res = (string?)js?.SelectToken(searchFor);
            if (res is null)
                return "";
            uniqueId = IOPath.CleanPathIlegalCharacter(firstResult ? res.Split(delimiter).First() : res.Split(delimiter).Last());
            return uniqueId;
        }

        if (!string.IsNullOrEmpty(uniqueIdPath) && (File.Exists(uniqueIdPath) || uniqueIdPath.Contains('*')))
        {
            if (!string.IsNullOrEmpty(platform.UniqueIdRegex))
            {
                uniqueId = IOPath.CleanPathIlegalCharacter(RegexHelper.RegexSearchFileOrFolder(uniqueIdPath, platform.UniqueIdRegex)); // Get unique ID from Regex, but replace any illegal characters.
            }
            else if (platform.UniqueIdType is UniqueIdType.FILE_MD5) // TODO: TEST THIS! -- This is used for static files that do not change throughout the lifetime of an account login.
            {
                var filePath = uniqueIdPath.Contains('*')
                    ? Directory.GetFiles(Path.GetDirectoryName(uniqueIdPath) ?? string.Empty, Path.GetFileName(uniqueIdPath)).First()
                    : uniqueIdPath;
                using var fileStream = IOPath.OpenRead(filePath);
                fileStream.ThrowIsNull();
                uniqueId = fileStream.Length != 0 ? Hashs.String.MD5(fileStream) : "0";
            }
        }
        else if (uniqueId != "")
            uniqueId = string.IsNullOrEmpty(uniqueId) ? string.Empty : Hashs.String.SHA512(uniqueId);

        return uniqueId;
    }

    public Task<IEnumerable<IAccount>?> GetUsers(PlatformAccount platform, Action? refreshUsers = null)
    {
        List<BasicAccount>? accounts = null;
        var localCachePath = platform.PlatformLoginCache;

        if (!Directory.Exists(localCachePath))
            return Task.FromResult<IEnumerable<IAccount>?>(accounts);

        var idsFile = Path.Combine(localCachePath, "ids.json");

        var accountRemarks = Ioc.Get_Nullable<IPartialGameAccountSettings>()?.AccountRemarks;
        var accList = File.Exists(idsFile) ? JTokenHelper.ReadDict(idsFile).ToList() : null;

        if (accList.Any_Nullable())
        {
            accounts = new();

            // Order
            //accList = OrderAccounts(accList, $"{localCachePath}\\order.json");

            foreach (var item in accList)
            {
                var account = new BasicAccount(item.Key)
                {
                    //AccountId = item.Key,
                    AccountName = item.Value,
                    PlatformName = platform.FullName,
                    Platform = platform.Platform,
                };
                if (accountRemarks?.TryGetValue($"{platform.FullName}-{account.AccountId}", out var remark) == true && !string.IsNullOrEmpty(remark))
                    account.AliasName = remark;
                if (!string.IsNullOrEmpty(account.AccountName))
                {
                    // Handle account image
                    var imagePath = Path.Combine(platform.PlatformLoginCache, account.AccountName, "avatar.png");
                    if (File.Exists(imagePath))
                    {
                        account.ImagePath = imagePath;
                    }
                }

                accounts.Add(account);
            }
        }

        return Task.FromResult<IEnumerable<IAccount>?>(accounts);
    }

    public bool SetPlatformPath(PlatformAccount platform)
    {
        return false;
    }

    public async Task<bool> DeleteAccountInfo(IAccount account, PlatformAccount platform)
    {
        var result = await MessageBox.ShowAsync(Strings.UserChange_DeleteUserTip, button: MessageBox.Button.OKCancel);
        if (result == MessageBox.Result.OK)
        {
            // Remove ID from list of ids
            if (File.Exists(platform.IdsJsonPath))
            {
                var allIds = JTokenHelper.ReadDict(platform.IdsJsonPath);
                //if (accNameIsId)
                //{
                //    var accId = accName;
                //    accName = allIds[accName];
                //    _ = allIds.Remove(accId);
                //}
                //else
                // 账号已不在 ids.json 中时只清理缓存目录，不能因找不到键而抛异常中断删除
                if (allIds.Remove(account.AccountId))
                    File.WriteAllText(platform.IdsJsonPath, SJsonSerializer.Serialize(allIds, GameAccountJsonContext.Default.AccountDictionary));
            }

            // Remove cached files
            // 账号名不是安全的目录名时不能拼接路径，否则会递归删除缓存目录之外的用户目录
            if (AccountNameHelper.TryGetAccountCachePath(platform.PlatformLoginCache, account.AccountName, out var cachePath))
            {
                // 缓存目录删不掉时账号记录已经从 ids.json 移除，但残留文件要提示用户
                if (!PathHelper.RecursiveDelete(cachePath, false))
                    Toast.Show(ToastIcon.Warning, AppResources.Error_DelFileFailedRunning);

                // Remove image
                IPlatformService.Instance.FileTryDelete(Path.Combine(cachePath, "avatar.png"));
            }

            platform.Accounts?.Remove(account);
            return true;
        }
        return false;
    }
}
