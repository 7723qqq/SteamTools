using System.Text;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL32 拆分结果的结构守卫
/// </summary>
/// <remarks>
/// <para>
/// 行为不变由另外四个 QUAL32 用例集锁定；这里锁定「确实拆开了」，
/// 以及抽取过程中没有把 M22 / M23 / M24 已合并的修复一起搬丢。
/// </para>
/// <para>
/// 方法长度与嵌套深度用源码扫描得出：先剥离注释与字符串字面量，再对大括号配对。
/// </para>
/// </remarks>
[TestFixture]
public sealed class QUAL32RefactorStructureTest
{
    static string FindRepoFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {relativePath}。");
    }

    static string ReadRaw(string relativePath) => File.ReadAllText(FindRepoFile(relativePath));

    static string ReadStripped(string relativePath)
        => StripCommentsAndStrings(ReadRaw(relativePath));

    /// <summary>
    /// 剥离行注释、块注释与字符串/字符字面量，保留换行以便统计行数
    /// </summary>
    static string StripCommentsAndStrings(string source)
    {
        var sb = new StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i = Math.Min(i + 2, source.Length);
                continue;
            }

            // 字符串字面量：普通 / 逐字 / 插值（含 $@ 与 @$ 两种前缀顺序）
            var prefixLength = 0;
            while (i + prefixLength < source.Length && (source[i + prefixLength] == '$' || source[i + prefixLength] == '@'))
                prefixLength++;
            if (i + prefixLength < source.Length && source[i + prefixLength] == '"')
            {
                var verbatim = source.AsSpan(i, prefixLength).Contains('@');
                i += prefixLength + 1;
                while (i < source.Length)
                {
                    if (source[i] == '\\' && !verbatim)
                    {
                        i += 2;
                        continue;
                    }
                    if (source[i] == '"')
                    {
                        if (verbatim && i + 1 < source.Length && source[i + 1] == '"')
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    if (source[i] == '\n') break;
                    i++;
                }
                sb.Append("\"\"");
                continue;
            }

            if (c == '\'')
            {
                i++;
                while (i < source.Length && source[i] != '\'')
                {
                    if (source[i] == '\\') i++;
                    i++;
                }
                i++;
                sb.Append("''");
                continue;
            }

            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    static int LineOf(string text, int index)
    {
        var line = 1;
        for (var i = 0; i < index && i < text.Length; i++)
            if (text[i] == '\n') line++;
        return line;
    }

    /// <summary>
    /// 量出某个方法的行数与最大大括号嵌套深度（方法体自身的 <c>{</c> 记为第 1 层）
    /// </summary>
    static (int lines, int maxDepth) MeasureMethod(string stripped, string signature)
    {
        var start = stripped.IndexOf(signature, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), $"找不到方法签名：{signature}");

        var open = stripped.IndexOf('{', start);
        Assert.That(open, Is.GreaterThan(start), $"方法签名后没有方法体：{signature}");

        var depth = 0;
        var maxDepth = 0;
        var end = -1;
        for (var i = open; i < stripped.Length; i++)
        {
            if (stripped[i] == '{')
            {
                depth++;
                maxDepth = Math.Max(maxDepth, depth);
            }
            else if (stripped[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    end = i;
                    break;
                }
            }
        }

        Assert.That(end, Is.GreaterThan(open), $"方法体大括号不配对：{signature}");
        return (LineOf(stripped, end) - LineOf(stripped, start) + 1, maxDepth);
    }

    static void AssertMethod(string relativePath, string signature, int maxLines, int maxDepth)
    {
        var (lines, depth) = MeasureMethod(ReadStripped(relativePath), signature);
        Assert.Multiple(() =>
        {
            Assert.That(lines, Is.LessThanOrEqualTo(maxLines),
                $"{relativePath} 的 {signature} 仍有 {lines} 行（上限 {maxLines}）");
            Assert.That(depth, Is.LessThanOrEqualTo(maxDepth),
                $"{relativePath} 的 {signature} 仍有 {depth} 层嵌套（上限 {maxDepth}）");
        });
    }

    [Test]
    public void HandleHostsIsSplitIntoSmallPieces()
        => AssertMethod(
            "src/BD.WTTS.Client/Services.Implementation/Net/HostsFileServiceImpl.cs",
            "IOperationResult HandleHosts(bool isUpdateOrRemove, IReadOnlyDictionary<string, string>? hosts, out int codeHandleHostsFileException)",
            maxLines: 60,
            maxDepth: 5);

    [Test]
    public void DownloadUpdateIsSplitIntoSmallPieces()
        => AssertMethod(
            "src/BD.WTTS.Client/Services.Implementation/App/AppUpdateServiceBaseImpl.cs",
            "protected async void DownloadUpdate()",
            maxLines: 60,
            maxDepth: 5);

    [Test]
    public void ParseWinAuthUrlIsSplitIntoSmallPieces()
        => AssertMethod(
            "src/BD.WTTS.Client.Plugins.Authenticator/UI/ViewModels/AuthenticatorImportPageViewModel.cs",
            "internal static AuthenticatorDTO ParseWinAuthUrl(string line)",
            maxLines: 60,
            maxDepth: 5);

    [Test]
    public void CurrnetUserAddIsSplitIntoSmallPieces()
        => AssertMethod(
            "src/BD.WTTS.Client.Plugins.GameAccount/Services.Implementation/BasicPlatformSwitcher.cs",
            "public async ValueTask<bool> CurrnetUserAdd(string name, PlatformAccount platform)",
            maxLines: 80,
            maxDepth: 5);

    [Test]
    public void GetServiceAsyncIsShallow()
        => AssertMethod(
            "src/BD.WTTS.Client/Services.Implementation/IPC/IPCMainProcessServiceImpl.cs",
            "public async ValueTask<T?> GetServiceAsync<T>(string moduleName) where T : class",
            maxLines: 40,
            maxDepth: 5);

    [Test]
    public void HostsFileServiceKeepsItsExtractedHelpersAndDropsTheGotoLoop()
    {
        var source = ReadStripped("src/BD.WTTS.Client/Services.Implementation/Net/HostsFileServiceImpl.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("goto append"), "行处理已改为返回是否写入，goto 标签应已移除");
            Assert.That(source, Does.Not.Contain("goto skip"));
            Assert.That(source, Does.Contain("sealed class HostsFileParseState"));
            Assert.That(source, Does.Contain("static void ReadHostsFileLines("));
            Assert.That(source, Does.Contain("static string BuildHostsContents("));
            Assert.That(source, Does.Contain("static void AppendBackupLine("));
            Assert.That(source, Does.Contain("static void Restore("));
            // 标记重复时必须先备份再重试
            Assert.That(source, Does.Contain("File.Copy(s.HostsFilePath,"));
            Assert.That(source, Does.Contain("HandleHostsFileException.Code_CommunityFix_Hosts_MarkDuplicate_"));
        });
    }

    [Test]
    public void AppUpdateServiceKeepsTheCancellationAndNoBrowserOnFailureFixes()
    {
        var source = ReadStripped("src/BD.WTTS.Client/Services.Implementation/App/AppUpdateServiceBaseImpl.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("goto end"), "提前退出已改为 return，goto end 应已移除");
            Assert.That(source, Does.Contain("async Task<bool> DownloadUpdateCoreAsync("));
            Assert.That(source, Does.Contain("AppVersionDTODownload? GetDownloadByPlatform("));
            Assert.That(source, Does.Contain("bool TryGetRequestUri("));
            Assert.That(source, Does.Contain("static string GetPackFileEx("));
            Assert.That(source, Does.Contain("static bool TryGetFilePlatform("));
            Assert.That(source, Does.Contain("static bool TryGetFileArch("));
            // M23：取消令牌贯穿下载、取消清理未完成缓存、失败不再自动打开浏览器
            Assert.That(source, Does.Contain("downloadToken"));
            Assert.That(source, Does.Contain("IOPath.FileTryDelete(cacheFilePath)"));
            Assert.That(source, Does.Contain("catch (OperationCanceledException) when (cts is { IsCancellationRequested: true })"));
            Assert.That(source, Does.Contain("if (!isCallOverwriteUpgrade)"));
        });
    }

    [Test]
    public void AuthenticatorImportKeepsItsExtractedHelpers()
    {
        var source = ReadStripped("src/BD.WTTS.Client.Plugins.Authenticator/UI/ViewModels/AuthenticatorImportPageViewModel.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("static IEnumerable<string> ReadUrlsByFilePath("));
            Assert.That(source, Does.Contain("static string EscapeHashBeforeQuery("));
            Assert.That(source, Does.Contain("static (string issuer, string label) GetLabelAndIssuer("));
            Assert.That(source, Does.Contain("static string GetRequiredSecret("));
            Assert.That(source, Does.Contain("static (AuthenticatorValueDTO auth, string issuer) CreateAuthenticator("));
            Assert.That(source, Does.Contain("static void ApplyQueryOptions("));
            Assert.That(source, Does.Contain("static string GetAuthenticatorName("));
            // M23：逐行容错与真实行号
            Assert.That(source, Does.Contain("internal static async Task<WinAuthImportResult> ImportWinAuthLinesAsync("));
            Assert.That(source, Does.Contain("failedLines.Add(linenumber)"));
        });
    }

    [Test]
    public void BasicPlatformSwitcherKeepsItsExtractedHelpersAndFailureMessages()
    {
        var source = ReadStripped("src/BD.WTTS.Client.Plugins.GameAccount/Services.Implementation/BasicPlatformSwitcher.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("bool TryGetUniqueId(PlatformAccount platform,"));
            Assert.That(source, Does.Contain("static bool TryHandleLoginFile("));
            Assert.That(source, Does.Contain("static bool TryHandleJsonLoginFile("));
            Assert.That(source, Does.Contain("static JToken? TrySelectJsonToken("));
            // M22：结束进程失败与启动失败必须中止并提示
            Assert.That(source, Does.Contain("var killResult = await KillPlatformProcess(platform);"));
            Assert.That(source, Does.Contain("AppResources.Error_EndProcessFailed_.Format(platform.FullName)"));
            Assert.That(source, Does.Contain("AppResources.Error_StartProcessFailed_.Format(platform.FullName)"));
        });
    }

    [Test]
    public void IpcMainProcessKeepsTheRestartFlowAndItsGuards()
    {
        var source = ReadStripped("src/BD.WTTS.Client/Services.Implementation/IPC/IPCMainProcessServiceImpl.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("void AttachPeerEventHandlers(PeerProxy peer, string moduleName)"));
            Assert.That(source, Does.Contain("async Task OnPeerConnectionBrokenAsync(PeerProxy peer, string moduleName)"));
            Assert.That(source, Does.Contain("static async Task StopSubProcessAsync(Process subProcess)"));
            // 同一 peer 只订阅一次；被释放或提供者为空时跳过
            Assert.That(source, Does.Contain("peerHashCodes.TryAdd(peer.GetHashCode(), 0)"));
            Assert.That(source, Does.Contain("if (disposedValue || ipcProvider == null)"));
            // 结束旧子进程的等待上限、强制结束与句柄释放
            Assert.That(source, Does.Contain("new CancellationTokenSource(3700)"));
            Assert.That(source, Does.Contain("subProcess.KillEntireProcessTree()"));
            Assert.That(source, Does.Contain("subProcess.Dispose()"));
            // 重启闸门
            Assert.That(source, Does.Contain("restartLocks.GetOrAdd(moduleName, static _ => new SemaphoreSlim(1, 1))"));
            Assert.That(source, Does.Contain("restartGate.Release()"));
            // M24：空 catch 的说明注释不得在抽取中丢失（注释已被扫描器剥离，这里读原文）
            Assert.That(ReadRaw("src/BD.WTTS.Client/Services.Implementation/IPC/IPCMainProcessServiceImpl.cs"),
                Does.Contain("进程句柄已失效时读取 HasExited 会抛异常"));
        });
    }
}
