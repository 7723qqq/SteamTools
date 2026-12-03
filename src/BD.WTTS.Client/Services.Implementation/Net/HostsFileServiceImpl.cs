#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
using static BD.WTTS.Services.IHostsFileService;
using AppResources = BD.WTTS.Client.Resources.Strings;
#endif

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

internal sealed class HostsFileServiceImpl
#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
    : IHostsFileService, IDisposable
#endif
{
#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)

    readonly IPlatformService s;
    readonly object lockObj = new();
    IHostsFileService? _privilegedThis;
#if WINDOWS
    FileSystemWatcher? watcher;
    readonly ConcurrentDictionary<string, string> updateHostsValue = new();

    void StartWatcher()
    {
        if (WindowsPlatformServiceImpl.IsPrivilegedProcess)
        {
            watcher?.Dispose();
            var hostsDirectoryName = Path.GetDirectoryName(s.HostsFilePath);
            var hostsFileName = Path.GetFileName(s.HostsFilePath);
            watcher = new FileSystemWatcher(hostsDirectoryName.ThrowIsNull())
            {
                EnableRaisingEvents = true,
                NotifyFilter = NotifyFilters.Attributes
                              | NotifyFilters.CreationTime
                              | NotifyFilters.DirectoryName
                              | NotifyFilters.FileName
                              | NotifyFilters.LastWrite
                              | NotifyFilters.Size,
                Filter = hostsFileName,
            };
            watcher.Changed += Watcher_Changed;
            watcher.Deleted += Watcher_Deleted;
        }
    }
#endif

    const string TAG = "HostsFileS";

    async ValueTask<IHostsFileService?> GetPrivilegedThisAsync()
    {
#if WINDOWS
        if (Startup.Instance.IsMainProcess && !WindowsPlatformServiceImpl.IsPrivilegedProcess)
        {
            if (_privilegedThis == null)
            {
                var ipc = IPCMainProcessService.Instance;
                _privilegedThis = await ipc.GetServiceAsync<IHostsFileService>(IPlatformService.IPCRoot.moduleName);
            }
            return _privilegedThis;
        }
#endif
        return null;
    }

    public HostsFileServiceImpl(IPlatformService s)
    {
        this.s = s;
    }

#if WINDOWS
    int isWatcherOverlapHostsing;
    DateTime lastWatcherOverlapHostsTime;
    CancellationTokenSource? lastWatcherOverlapHostsTimeCTS;

    async Task WatcherOverlapHosts()
    {
        if (watcher == null || Interlocked.CompareExchange(ref isWatcherOverlapHostsing, 1, 0) != 0)
            return;

        try
        {
            if (!updateHostsValue.IsEmpty)
            {
                if (lastWatcherOverlapHostsTime != default && (DateTime.Now - lastWatcherOverlapHostsTime) < TimeSpan.FromSeconds(2.65d))
                {
                    var cts = new CancellationTokenSource();
                    var prev = Interlocked.Exchange(ref lastWatcherOverlapHostsTimeCTS, cts);
                    if (prev != null)
                    {
                        try
                        {
                            prev.Cancel();
                        }
                        finally
                        {
                            prev.Dispose();
                        }
                    }
                    try
                    {
                        await Task.Delay(Random2.Next(550, 850), cts.Token);
                    }
                    catch (TaskCanceledException)
                    {
                        return;
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    finally
                    {
                        if (ReferenceEquals(Interlocked.CompareExchange(ref lastWatcherOverlapHostsTimeCTS, null, cts), cts))
                        {
                            cts.Dispose();
                        }
                    }
                }

                lastWatcherOverlapHostsTime = DateTime.Now;
                if (watcher == null)
                    return;
                HandleHosts(isUpdateOrRemove: true, updateHostsValue);
            }
        }
        finally
        {
            Interlocked.Exchange(ref isWatcherOverlapHostsing, 0);
        }
    }

    async void Watcher_Deleted(object sender, FileSystemEventArgs e)
    {
        try
        {
            await WatcherOverlapHosts();
        }
        catch (Exception ex)
        {
            Log.Error(TAG, ex, nameof(Watcher_Deleted));
        }
    }

    async void Watcher_Changed(object sender, FileSystemEventArgs e)
    {
        try
        {
            await WatcherOverlapHosts();
        }
        catch (Exception ex)
        {
            Log.Error(TAG, ex, nameof(Watcher_Changed));
        }
    }
#endif

    public void Dispose()
    {
#if WINDOWS
        var w = watcher;
        watcher = null;
        if (w != null)
        {
            w.Changed -= Watcher_Changed;
            w.Deleted -= Watcher_Deleted;
            w.Dispose();
        }
        var cts = Interlocked.Exchange(ref lastWatcherOverlapHostsTimeCTS, null);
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
#endif
    }

    #region Mark

    internal const string MarkStart = "# Steam++ Start";
    internal const string MarkEnd = "# Steam++ End";
    internal const string BackupMarkStart = "# Steam++ Backup Start";
    internal const string BackupMarkEnd = "# Steam++ Backup End";

    /// <summary>
    /// 根据行切割数组获取标记值
    /// </summary>
    /// <param name="line_split_array"></param>
    /// <returns></returns>
    static string? GetMarkValue(string[] line_split_array)
    {
        if (line_split_array.Length == 3 || line_split_array.Length == 4)
        {
            var value = string.Join(' ', line_split_array);
            if (line_split_array.Length == 3)
            {
                if (string.Equals(value, MarkStart, StringComparison.OrdinalIgnoreCase))
                {
                    return MarkStart;
                }
                if (string.Equals(value, MarkEnd, StringComparison.OrdinalIgnoreCase))
                {
                    return MarkEnd;
                }
            }
            else /*if (array.Length == 4)*/
            {
                if (string.Equals(value, BackupMarkStart, StringComparison.OrdinalIgnoreCase))
                {
                    return BackupMarkStart;
                }
                if (string.Equals(value, BackupMarkEnd, StringComparison.OrdinalIgnoreCase))
                {
                    return BackupMarkEnd;
                }
            }
        }
        return default;
    }

    #endregion

    #region FileVerify

    /// <summary>
    /// 最大支持文件大小，50MB
    /// </summary>
    const long MaxFileLength = 52428800;

    /// <summary>
    /// 尝试开始操作前
    /// </summary>
    /// <param name="message"></param>
    /// <param name="fileInfo"></param>
    /// <param name="removeReadOnly"></param>
    /// <param name="checkReadOnly"></param>
    /// <param name="checkMaxLength"></param>
    /// <returns></returns>
    bool TryOperation([NotNullWhen(false)] out string? message,
        [NotNullWhen(true)] out FileInfo? fileInfo,
        out bool removeReadOnly,
        bool checkReadOnly = false,
        bool checkMaxLength = true)
    {
        try
        {
            message = null;
            removeReadOnly = false;
            fileInfo = new FileInfo(s.HostsFilePath);
            if (!fileInfo.Exists)
            {
                try
                {
                    using var stream = fileInfo.Create();
                    s.WriteDefaultHostsContent(stream);
                    return true;
                }
                catch (Exception ex)
                {
                    message = ex.GetAllMessage();
                    return false;
                }
            }
            //if (fileInfo.IsReadOnly&&(OperatingSystem2.IsMacOS() || (OperatingSystem2.IsLinux() && !s.IsAdministrator)))
            //{
            //    var editPath = Path.Combine(IOPath.CacheDirectory, "hosts");
            //    var editInfo = new FileInfo(editPath);
            //    if (editInfo.Exists)
            //        editInfo.Delete();
            //    fileInfo.CopyTo(editPath);
            //    editInfo.Refresh();
            //    fileInfo = editInfo;
            //}
            if (checkMaxLength)
            {
                if (fileInfo.Length > MaxFileLength)
                {
                    message = AppResources.FileSizeTooLarge;
                    return false;
                }
            }
            if (checkReadOnly)
            {
                if (fileInfo.IsReadOnly)
                {
                    try
                    {
                        fileInfo.IsReadOnly = false;
                    }
                    catch
                    {
                        message = (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) ?
                            AppResources.FileAttributeIsReadOnlyModifyFailSeeWebPage_.Format(Constants.Urls.OfficialWebsite_UnixHostAccess) :
                            AppResources.FileAttributeIsReadOnlyModifyFailTryBakDelAgain;
                        return false;
                    }
                    removeReadOnly = true;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            removeReadOnly = false;
            fileInfo = null;
            message = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 设置文件只读属性
    /// </summary>
    /// <param name="fileInfo"></param>
    static void SetReadOnly(FileInfo fileInfo)
    {
        try
        {
            var attr = fileInfo.Attributes;
            if (!attr.HasFlag(FileAttributes.ReadOnly))
            {
                attr |= FileAttributes.ReadOnly;
                fileInfo.Attributes = attr;
            }
        }
        catch
        {
        }
    }

    #endregion

    #region Handle

    static string[] GetLineSplitArray(string line_value) => line_value.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    internal static bool IsV1Format(string[] line_split_array) => line_split_array.Length == 3 && line_split_array[2] == "#Steam++";

    enum HandleLineResult
    {
        /// <summary>
        /// 当前行格式不正确，不处理直接写入
        /// </summary>
        IncorrectFormatNoneHandleWrite_W_False,

        /// <summary>
        /// 当前行格式正确，开始处理
        /// </summary>
        CorrectFormatStartHandle,

        /// <summary>
        /// 当前行格式不正确，不处理也不写入
        /// </summary>
        IncorrectFormatNoneHandleNoWrite_Null,

        /// <summary>
        /// 重复项
        /// </summary>
        Duplicate,
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool? Convert(HandleLineResult handleLineResult)
    {
        return handleLineResult switch
        {
            HandleLineResult.IncorrectFormatNoneHandleWrite_W_False => false,
            HandleLineResult.CorrectFormatStartHandle => true,
            HandleLineResult.IncorrectFormatNoneHandleNoWrite_Null => null,
            _ => throw new ArgumentOutOfRangeException(nameof(handleLineResult), handleLineResult, null),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static HandleLineResult HandleLineV2(int line_num, HashSet<string> domains, string line_value, out string[] line_split_array, Func<string[], bool?>? func = null)
    {
        static bool Contains(HashSet<string> hs, string value) => !hs.Add(value);
        return HandleLineV2(Contains, line_num, domains, line_value, out line_split_array, func);
    }

    /// <summary>
    /// 处理一行数据
    /// <para><see langword="false"/> 当前行格式不正确，不处理直接写入</para>
    /// <para><see langword="true"/> 当前行格式正确，开始处理</para>
    /// <para><see langword="null"/> 当前行格式不正确，不处理也不写入</para>
    /// </summary>
    /// <param name="contains"></param>
    /// <param name="line_num"></param>
    /// <param name="domains"></param>
    /// <param name="line_value"></param>
    /// <param name="line_split_array"></param>
    /// <param name="func"></param>
    /// <returns></returns>
    static HandleLineResult HandleLineV2<T>(Func<T, string, bool> contains, int line_num, T domains, string line_value, out string[] line_split_array, Func<string[], bool?>? func = null)
    {
        line_split_array = GetLineSplitArray(line_value);
        if (func != null)
        {
            var r = func.Invoke(line_split_array);
            if (!r.HasValue) return HandleLineResult.IncorrectFormatNoneHandleNoWrite_Null;
            if (!r.Value) return HandleLineResult.IncorrectFormatNoneHandleWrite_W_False;
        }
        if (line_split_array.Length < 2) return HandleLineResult.IncorrectFormatNoneHandleWrite_W_False;
        if (line_split_array[0].StartsWith('#')) return HandleLineResult.IncorrectFormatNoneHandleWrite_W_False;
        if (line_split_array.Length > 2 && !line_split_array[2].StartsWith('#')) return HandleLineResult.IncorrectFormatNoneHandleWrite_W_False;
        if (IsV1Format(line_split_array)) return HandleLineResult.IncorrectFormatNoneHandleNoWrite_Null; // Compat V1
        if (contains != null && contains(domains, line_split_array[1])) return HandleLineResult.Duplicate;
        return HandleLineResult.CorrectFormatStartHandle;
    }

    IOperationResult HandleHosts(bool isUpdateOrRemove, IReadOnlyDictionary<string, string>? hosts = null)
    {
        var result = HandleHosts(isUpdateOrRemove, hosts, out var codeHandleHostsFileException);
        if (codeHandleHostsFileException == HandleHostsFileException.Code_CommunityFix_Hosts_MarkDuplicate_)
        {
            //Toast.Show(ToastIcon.Warning, "");
            File.Copy(s.HostsFilePath, $"{s.HostsFilePath}.spp.bak", true);
#if WINDOWS
            watcher?.Dispose();
            watcher = null;
#endif
            s.WriteDefaultHostsContent();
            result = HandleHosts(isUpdateOrRemove, hosts, out var _);
        }

        return result;
    }

    IOperationResult HandleHosts(bool isUpdateOrRemove, IReadOnlyDictionary<string, string>? hosts, out int codeHandleHostsFileException)
    {
        codeHandleHostsFileException = 0;
        lock (lockObj)
        {
            var result = new OperationResult(OperationResultType.Error, AppResources.Hosts_WirteError);
            if (!TryOperation(out var errmsg, out var fileInfo, out var removeReadOnly, checkReadOnly: true))
            {
                result.Message = errmsg;
                return result;
            }

            try
            {
                var state = new HostsFileParseState(isUpdateOrRemove, hosts);
                if (isUpdateOrRemove && !state.HasHosts) throw new InvalidOperationException();

                var encoding = GetEncoding();
                var result_read = TryReadHosts(() => fileInfo.OpenText(encoding), nameof(HandleHosts));
                if (result_read.ResultType != OperationResultType.Success) return result_read;
                using (var fileReader = result_read.AppendData)
                {
                    fileReader.ThrowIsNull();
                    ReadHostsFileLines(fileReader, state);
                }

                var contents = BuildHostsContents(state);
                File.WriteAllText(fileInfo.FullName, contents, encoding);

                result.ResultType = OperationResultType.Success;
                result.Message = AppResources.Hosts_UpdateSuccess;
            }
            catch (Exception ex)
            {
                Log.Error(TAG, ex, "UpdateHosts catch.");
                result.ResultType = OperationResultType.Error;
                result.AppendData = ex;
                if (ex is HandleHostsFileException hfex)
                {
                    codeHandleHostsFileException = hfex.Code;
                    result.Message = hfex.Message;
                }
                else if (ex is UnauthorizedAccessException || ex is SecurityException)
                {
                    result.Message = AppResources.FileUnauthorized;
                }
                else
                {
                    result.Message = ex.GetAllMessage();
                }
                return result;
            }

            if (removeReadOnly) SetReadOnly(fileInfo);
            return result;
        }
    }

    /// <summary>
    /// 逐行读取 hosts 文件，把每行的处理结果累积到 <paramref name="state"/>
    /// </summary>
    static void ReadHostsFileLines(StreamReader fileReader, HostsFileParseState state)
    {
        int line_num = 0;
        while (true)
        {
            line_num++;

            var line_value = fileReader.ReadLine();
            if (line_value == null) break;

            if (state.ProcessLine(line_num, line_value))
            {
                state.StringBuilder.AppendLine(line_value);
                state.LastLineValue = line_value;
            }
            else
            {
                // 被跳过的行不占用行号
                line_num--;
            }
        }
    }

    /// <summary>
    /// 按解析结果生成要写回 hosts 文件的内容
    /// </summary>
    static string BuildHostsContents(HostsFileParseState state)
    {
        var stringBuilder = state.StringBuilder;

        if (state.IsUpdateOrRemove)
        {
            foreach (var item in state.Hosts!)
            {
                state.InsertMarkDatas[item.Key] = item.Value;
            }
        }

        if (state.IsRestore)
        {
            Restore(state, state.BackupDatas);
        }
        else
        {
            var any_insert_mark_datas = state.InsertMarkDatas.Any();

            var restore_backup_datas = any_insert_mark_datas ? state.BackupDatas.Where(x => !state.InsertMarkDatas.ContainsKey(x.Key)) : state.BackupDatas;
            Restore(state, restore_backup_datas); // 恢复备份数据

            if (any_insert_mark_datas) // 插入新增数据
            {
                stringBuilder.AppendLine();
                stringBuilder.AppendLine(MarkStart);
                foreach (var item in state.InsertMarkDatas)
                {
                    stringBuilder.AppendFormat("{0} {1}", item.Value, item.Key);
                    stringBuilder.AppendLine();
                }
                stringBuilder.AppendLine(MarkEnd);
            }

            var any_backup_insert_mark_datas = state.BackupInsertMarkDatas.Any();
            var insert_or_remove_backup_datas = any_insert_mark_datas ? state.BackupDatas.Where(x => state.InsertMarkDatas.ContainsKey(x.Key)) : state.BackupDatas;
            if (any_backup_insert_mark_datas) insert_or_remove_backup_datas = insert_or_remove_backup_datas.Where(x => !state.BackupInsertMarkDatas.ContainsKey(x.Key));
            if (any_backup_insert_mark_datas || insert_or_remove_backup_datas.Any()) // 插入备份数据
            {
                stringBuilder.AppendLine();
                stringBuilder.AppendLine(BackupMarkStart);
                if (any_backup_insert_mark_datas)
                {
                    foreach (var item in state.BackupInsertMarkDatas) // #{line_num} {line_value}
                    {
                        AppendBackupLine(stringBuilder, item.Value.line_num, item.Value.line_value);
                    }
                }
                foreach (var item in insert_or_remove_backup_datas) // #{line_num} {line_value}
                {
                    AppendBackupLine(stringBuilder, item.Value.line_num, item.Value.line_value);
                }
                stringBuilder.AppendLine(BackupMarkEnd);
            }
        }

        return stringBuilder.ToString();
    }

    /// <summary>
    /// 写入一条备份区记录
    /// </summary>
    /// <remarks>
    /// 必须保留行号前缀，否则该行会变成备份区内未注释的生效记录，
    /// 并且下一次解析时会被当作备份区内的无效行直接丢弃，导致原始记录丢失。
    /// </remarks>
    static void AppendBackupLine(StringBuilder stringBuilder, int line_num, string line_value)
    {
        stringBuilder.Append('#');
        stringBuilder.Append(line_num);
        stringBuilder.Append(' ');
        stringBuilder.AppendLine(line_value);
    }

    /// <summary>
    /// 把备份区数据恢复到原来的位置
    /// </summary>
    static void Restore(HostsFileParseState state, IEnumerable<KeyValuePair<string, (int line_num, string line_value)>> datas)
    {
        // 非还原模式下遍历的是 backup_datas 本身，恢复时会从中移除条目，必须先复制一份
        if (!state.IsRestore && datas == state.BackupDatas) datas = new List<KeyValuePair<string, (int line_num, string line_value)>>(datas);
        foreach (var item in datas)
        {
            var line_index = state.StringBuilder.GetLineIndex(item.Value.line_num - 1);
            var line_value = item.Value.line_value;
            if (line_index >= 0)
            {
                state.StringBuilder.Insert(line_index, $"{line_value}{Environment.NewLine}");
            }
            else
            {
                state.StringBuilder.AppendLine(line_value);
            }
            if (!state.IsRestore) state.BackupDatas.Remove(item.Key);
        }
    }

    /// <summary>
    /// 单次 <see cref="HandleHosts(bool, IReadOnlyDictionary{string, string}?, out int)"/> 解析的累积状态
    /// </summary>
    sealed class HostsFileParseState
    {
        public HostsFileParseState(bool isUpdateOrRemove, IReadOnlyDictionary<string, string>? hosts)
        {
            IsUpdateOrRemove = isUpdateOrRemove;
            Hosts = hosts;
        }

        public bool IsUpdateOrRemove { get; }

        public IReadOnlyDictionary<string, string>? Hosts { get; }

        public bool HasHosts => Hosts.Any_Nullable();

        /// <summary>
        /// 没有要修改的项且不是更新操作，即还原模式
        /// </summary>
        public bool IsRestore => !HasHosts && !IsUpdateOrRemove;

        public StringBuilder StringBuilder { get; } = new();

        public HashSet<string> MarkLength { get; } = new(); // mark 标志

        public HashSet<string> Domains { get; } = new(); // 域名唯一检查

        public Dictionary<string, string> InsertMarkDatas { get; } = new(); // 直接插入标记区数据

        public Dictionary<string, (int line_num, string line_value)> BackupInsertMarkDatas { get; } = new(); // 备份插入标记区数据，项已存在的情况下

        public Dictionary<string, (int line_num, string line_value)> BackupDatas { get; } = new(); // 备份区域数据

        public string? LastLineValue { get; set; }

        /// <summary>
        /// <see cref="HandleLineV2(int, HashSet{string}, string, out string[], Func{string[], bool?}?)"/> 的 func 回调：
        /// 识别标记行，并在备份区内收集原始行
        /// </summary>
        public bool? ProcessLineFunc(string[] line_split_array)
        {
            if (MarkLength.Contains(BackupMarkStart) && !MarkLength.Contains(BackupMarkEnd))
            {
                if (line_split_array.Length >= 2 && line_split_array[0].StartsWith('#') && int.TryParse(line_split_array[0].TrimStart('#'), out var bak_line_num)) // #{line_num} {line_value}
                {
                    var bak_line_split_array = line_split_array.AsSpan()[1..];
                    if (bak_line_split_array.Length >= 2)
                    {
                        BackupDatas.TryAdd(bak_line_split_array[1], (bak_line_num, string.Join(' ', bak_line_split_array.ToArray())));
                    }
                }
                return null;
            }

            var mark = GetMarkValue(line_split_array);
            if (mark == null) return true;
            if (mark == MarkEnd && !MarkLength.Contains(MarkStart)) return null;
            if (mark == BackupMarkEnd && !MarkLength.Contains(BackupMarkStart)) return null;
            if ((mark == MarkStart || mark == BackupMarkStart) && LastLineValue != null && string.IsNullOrWhiteSpace(LastLineValue))
            {
                var removeLen = LastLineValue.Length + Environment.NewLine.Length;
                StringBuilder.Remove(StringBuilder.Length - removeLen, removeLen);
            }
            if (!MarkLength.Add(mark))
            {
                throw new HandleHostsFileException(AppResources.CommunityFix_Hosts_MarkDuplicate_.Format(mark)) { Code = HandleHostsFileException.Code_CommunityFix_Hosts_MarkDuplicate_ };
            }
            return null;
        }

        /// <summary>
        /// 处理一行数据，返回该行是否需要原样写入
        /// </summary>
        public bool ProcessLine(int line_num, string line_value)
        {
            var is_effective_value_v2 = HandleLineV2(line_num, Domains, line_value, out var line_split_array, ProcessLineFunc);
            if (is_effective_value_v2 != HandleLineResult.Duplicate)
            {
                var is_effective_value = Convert(is_effective_value_v2);
                if (!is_effective_value.HasValue) return false;
                if (!is_effective_value.Value) return true; // 当前行是无效值，直接写入
            }

            var ip = line_split_array[0];
            var domain = line_split_array[1];
            var match_domain = HasHosts && Hosts!.ContainsKey(domain); // 与要修改的项匹配
            if (MarkLength.Contains(MarkStart) && !MarkLength.Contains(MarkEnd)) // 在标记区域内
            {
                if (match_domain)
                {
                    if (IsUpdateOrRemove) // 更新值
                    {
                        ip = Hosts![domain];
                    }
                    else // 删除值
                    {
                        return false;
                    }
                }
                InsertMarkDatas[domain] = ip;
                return false;
            }
            else // 在标记区域外
            {
                if (match_domain)
                {
                    if (IsUpdateOrRemove) // 更新值
                    {
                        InsertMarkDatas[domain] = ip;
                    }
                    BackupInsertMarkDatas[domain] = (line_num, line_value);
                    return false;
                }
            }

            return true;
        }
    }

    #endregion

    public void OpenFile() => s.OpenFileByTextReader(s.HostsFilePath);

    public void OpenFileDir() => s.OpenFolder(s.HostsFilePath);

    public async Task<bool> ResetFile()
    {
        if (Startup.Instance.IsMainProcess)
        {
            var r = await MessageBox.ShowAsync(
                AppResources.CommunityFix_ResetHostsFileTip,
                AppResources.Warning,
                button: MessageBox.Button.OKCancel,
                rememberChooseKey: MessageBox.DontPromptType.ResetHostsFile);
            // 用户取消时没有重置任何内容，不能报告成功
            if (!r.IsOK())
                return false;

            try
            {
                var isOk = true;
                var privilegedThis = await GetPrivilegedThisAsync();
                if (privilegedThis != null)
                {
                    isOk = await privilegedThis.ResetFile();
                }
                else
                {
#if WINDOWS
                    watcher?.Dispose();
                    watcher = null;
#endif
                    s.WriteDefaultHostsContent();
                }

                if (isOk)
                    Toast.Show(ToastIcon.Success, AppResources.CommunityFix_ResetHostsFileOk);
                else
                    // 提权进程没有成功写入时只返回 false，具体原因由提权进程记录到日志
                    Toast.Show(ToastIcon.Error, AppResources.CommunityFix_ResetHostsFileCatchTip_.Format(AppResources.FileUnauthorized));
                return isOk;
            }
            catch (Exception e)
            {
                Log.Error(TAG, e, nameof(ResetFile));
                Toast.Show(ToastIcon.Error, AppResources.CommunityFix_ResetHostsFileCatchTip_.Format(e.Message));
                return false;
            }
        }
        else
        {
            try
            {
                s.WriteDefaultHostsContent();
                return true;
            }
            catch (Exception e)
            {
                // 提权进程写入失败必须返回 false：主进程据此提示失败，此前恒返回 true 会把失败报告成成功
                Log.Error(TAG, e, nameof(ResetFile));
                return false;
            }
        }
    }

    /// <summary>
    /// 获取 hosts 文件编码
    /// </summary>
    /// <returns></returns>
    Encoding GetEncoding() => GeneralSettings.HostsFileEncodingType.Value switch
    {
        EncodingType.ANSICodePage => s.Default,
        EncodingType.UTF8 => Encoding.Default,
        EncodingType.UTF8WithBOM => Encoding.UTF8,
        _ => OperatingSystem.IsWindows() ? Encoding.UTF8 : Encoding.Default,
    };

    static Dictionary<string, string> ReadHostsAllLines(StreamReader? fileReader)
    {
        Dictionary<string, string> dict = new();
        if (fileReader == null) return dict;
        int index = 0;
        static bool Contains(Dictionary<string, string> d, string v) => d.ContainsKey(v);
        while (true)
        {
            index++;
            var line = fileReader.ReadLine();
            if (line == null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var is_effective_value_v2 = HandleLineV2(Contains, index, dict, line, out var array);
            if (is_effective_value_v2 == HandleLineResult.Duplicate)
            {
                dict[array[1]] = array[0];
            }
            else
            {
                var is_effective_value = Convert(is_effective_value_v2);
                if (!is_effective_value.HasValue || !is_effective_value.Value) continue;
                dict.Add(array[1], array[0]);
            }
        }
        return dict;
    }

    public OperationResult<List<(string ip, string domain)>> ReadHostsAllLines()
    {
        lock (lockObj)
        {
            static IEnumerable<(string ip, string domain)> ReadHostsAllLines_(StreamReader? fileReader)
            {
                var value = ReadHostsAllLines(fileReader);
                return value.Select(x => (x.Value, x.Key));
            }
            OperationResult<List<(string ip, string domain)>> result;
            if (!TryOperation(out var errmsg, out var fileInfo, out var _))
            {
                result = new(OperationResultType.Error, errmsg);
                return result;
            }
            try
            {
                var result_read = TryReadHosts(() => fileInfo.OpenText(GetEncoding()), nameof(HandleHosts));
                if (result_read.ResultType != OperationResultType.Success)
                {
                    return result = new(result_read.ResultType, result_read.Message);
                }
                using var fileReader = result_read.AppendData;
                result = new()
                {
                    AppendData = new(ReadHostsAllLines_(fileReader)),
                    ResultType = OperationResultType.Success,
                    Message = AppResources.Hosts_ReadSuccess,
                };
            }
            catch (Exception ex)
            {
                Log.Error(TAG, ex, "ReadHostsAllLines catch.");
                result = new(OperationResultType.Error, ex.GetAllMessage());
            }
            return result;
        }
    }

    public IOperationResult<Dictionary<string, string>> ReadHostsAllLinesV2()
    {
        lock (lockObj)
        {
            OperationResult<Dictionary<string, string>> result;
            if (!TryOperation(out var errmsg, out var fileInfo, out var _))
            {
                result = new(OperationResultType.Error, errmsg);
                return result;
            }
            try
            {
                var result_read = TryReadHosts(() => fileInfo.OpenText(GetEncoding()), nameof(HandleHosts));
                if (result_read.ResultType != OperationResultType.Success)
                {
                    return result = new(result_read.ResultType, result_read.Message);
                }
                using var fileReader = result_read.AppendData;
                result = new()
                {
                    AppendData = ReadHostsAllLines(fileReader),
                    ResultType = OperationResultType.Success,
                    Message = AppResources.Hosts_ReadSuccess,
                };
            }
            catch (Exception ex)
            {
                Log.Error(TAG, ex, "ReadHostsAllLinesV2 catch.");
                result = new(OperationResultType.Error, ex.GetAllMessage());
            }
            return result;
        }
    }

    static OperationResult GetOperationResultByIpcResult(OperationResult? result)
    {
        if (result == null)
            return new OperationResult
            {
                ResultType = OperationResultType.Error,
                Message = "Ipc call error",
            };
        return result;
    }

    public async Task<OperationResult> UpdateHosts(string ip, string domain)
    {
        var privilegedThis = await GetPrivilegedThisAsync();
        if (privilegedThis != null)
        {
            var r = await privilegedThis.UpdateHosts(ip, domain);
            return GetOperationResultByIpcResult(r);
        }
        var dict = new Dictionary<string, string>
            {
                { domain, ip },
            };
        var r2 = await UpdateHosts(dict);
        return r2;
    }

    public async Task<OperationResult> UpdateHosts(IEnumerable<(string ip, string domain)> hosts)
    {
        var privilegedThis = await GetPrivilegedThisAsync();
        if (privilegedThis != null)
        {
            var r = await privilegedThis.UpdateHosts(hosts);
            return GetOperationResultByIpcResult(r);
        }
        //var value = hosts.ToDictionary(k => k.domain, v => v.ip);
        var value = new Dictionary<string, string>();
        foreach (var (ip, domain) in hosts)
            value.TryAdd(domain, ip);
        var r2 = await UpdateHosts(value);
        return r2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static OperationResult Convert(IOperationResult result)
    {
        if (result is OperationResult operationResult)
            return operationResult;
        return new OperationResult(result);
    }

    public async Task<OperationResult> UpdateHosts(IReadOnlyDictionary<string, string> hosts)
    {
        var privilegedThis = await GetPrivilegedThisAsync();
        if (privilegedThis != null)
        {
            var r = await privilegedThis.UpdateHosts(hosts);
            return GetOperationResultByIpcResult(r);
        }

#if WINDOWS
        updateHostsValue.Clear();
        foreach (var item in hosts)
        {
            updateHostsValue.TryAdd(item.Key, item.Value);
        }
#endif

        var result = HandleHosts(isUpdateOrRemove: true, hosts);
#if WINDOWS
        StartWatcher();
#endif
        return Convert(result);
    }

    public async Task<OperationResult> RemoveHosts(string ip, string domain)
    {
        var privilegedThis = await GetPrivilegedThisAsync();
        if (privilegedThis != null)
        {
            var r = await privilegedThis.RemoveHosts(ip, domain);
            return GetOperationResultByIpcResult(r);
        }
        var hosts = new Dictionary<string, string>
            {
                { domain, ip },
            };
        var result = HandleHosts(isUpdateOrRemove: false, hosts);
        return Convert(result);
    }

    public async Task<OperationResult> RemoveHosts(string domain) => await RemoveHosts(string.Empty, domain);

    public async Task<OperationResult> RemoveHostsByTag()
    {
        var privilegedThis = await GetPrivilegedThisAsync();
        if (privilegedThis != null)
        {
            var r = await privilegedThis.RemoveHostsByTag();
            return GetOperationResultByIpcResult(r);
        }
#if WINDOWS
        watcher?.Dispose();
        watcher = null;
#endif
        var result = HandleHosts(isUpdateOrRemove: false);
        return Convert(result);
    }

    static IOperationResult<T> TryReadHosts<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(Func<T> func, string methodName)
    {
        try
        {
            var r = func();
            return new OperationResult<T>(OperationResultType.Success, string.Empty, r);
        }
        catch (IOException ex)
        {
            Log.Error(TAG, ex, "TryReadHosts fail, methodName: {0}.", methodName);
            return new OperationResult<T>(OperationResultType.Error, AppResources.CommunityFix_ReadHosts_IOException);
        }
    }

    public bool ContainsHostsByTag()
    {
        try
        {
            var filePath = s.HostsFilePath;
            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Exists && fileInfo.Length <= MaxFileLength)
            {
                var result = TryReadHosts(() => File.ReadAllLines(filePath, GetEncoding()), nameof(ContainsHostsByTag));
                if (result.ResultType == OperationResultType.Success)
                {
                    var lines = result.AppendData;
                    if (lines.Reverse().Any(x => x.StartsWith(MarkEnd)))
                    {
                        return true;
                    }
                }
                else
                {
                    Toast.Show(ToastIcon.Error, AppResources.OperationHostsError_.Format(result.Message));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(TAG, ex, "ContainsHostsByTag fail.");
            Toast.Show(ToastIcon.Error, AppResources.OperationHostsError_.Format(ex.GetAllMessage()));
        }
        return false;
    }

    bool mOnExitRestoreHosts;
    readonly AsyncLock mOnExitRestoreHostsLock = new();

    public async Task OnExitRestoreHosts()
    {
        using (await mOnExitRestoreHostsLock.LockAsync())
        {
            if (mOnExitRestoreHosts) return;
            await RemoveHostsByTag();
            mOnExitRestoreHosts = true;
        }
    }

#if DEBUG
    static FileStream? mOccupyHostsFileStream;

    public async Task<bool> OccupyHosts()
    {
        var isOK = true;
        var privilegedThis = await GetPrivilegedThisAsync();
        if (privilegedThis != null)
        {
            // Ipc 调用失败时将返回默认值
            isOK = await privilegedThis.OccupyHosts();
        }
        mOccupyHostsFileStream = new FileStream(s.HostsFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return isOK;
    }
#endif

    sealed class HandleHostsFileException : Exception
    {
        public const int Code_CommunityFix_Hosts_MarkDuplicate_ = 5;

        public HandleHostsFileException(string message) : base(message)
        {

        }

        public int Code { get; init; }
    }

#endif
}