using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BD.WTTS.Client.Resources;

namespace BD.WTTS.UnitTest;

/// <summary>
/// Linux 证书失败提示不得把整条异常堆栈弹给用户的回归测试与全仓库源码守卫（UX37）
/// </summary>
/// <remarks>
/// <para>
/// 旧实现是 <c>Toast.Show(ToastIcon.Error, string.Format(Strings.L10nCore_Certificate{Check,Install,Remove}Error, e))</c>
/// （<c>#if LINUX</c> 的三处 catch）。<c>string.Format</c> 对异常实参调用 <see cref="object.ToString"/>，
/// 整条堆栈（方法名、参数签名、源文件路径与行号）会弹给用户；这三处 catch 原本也完全不写日志。
/// 现在三处都先 <c>Log.Error</c> 写完整异常，再只把 <see cref="Exception.Message"/> 交给显示层。
/// </para>
/// <para>
/// 三处调用点在 <c>#if LINUX</c> 里，测试工程引用的 Windows TFM 不编译它们，
/// 因此行为断言只能复刻生产表达式（证明 <c>e.Message</c> 已经足够），
/// 真正的回归防线是源码守卫：扫描 <c>src/</c> 内每个带命名异常变量的 catch 块，
/// 断言没有任何一处把异常对象直接交给格式化方法或显示层。
/// </para>
/// <para>
/// 守卫的边界：它只能看见 catch 块里的直接写法，看不到"先把文本存进变量、离开 catch 之后再传给显示层"
/// 的间接形态，也不做数据流分析；非插值字符串字面量里的 <c>{e}</c> 会被当作插值误报
/// （当前 <c>src/</c> 内没有这种写法）。扫描器解析不了的文件会让
/// <see cref="TheSourceGuardCanParseEveryScannedFile"/> 失败，而不是静默跳过。
/// </para>
/// <para>
/// 守卫同时覆盖 <c>LogAndShow*</c>：<c>ref/Common</c> 的 <c>GetAllMessageCore</c> 在调用方传了 args 时走
/// <c>sb.AppendFormat(msg, args)</c>，<c>LogAndShowCore</c> 又把整段文本直接送进 Toast / MessageBox，
/// 所以把异常对象作为 <c>LogAndShow*</c> 的格式实参同样会外泄堆栈。异常作为扩展方法接收者
/// （<c>ex.LogAndShowT(...)</c>）或作为静态形态的第一个实参（<c>Toast.LogAndShowT(ex, ...)</c> 的
/// <c>Exception? e</c> 参数）都不是格式实参，不算外泄。
/// </para>
/// </remarks>
[TestFixture]
public sealed class UX37LinuxCertificateStackLeakTest
{
    const string CertificateFilePath = "src/BD.WTTS.Client/Services.Implementation/Platform/Linux/LinuxPlatformServiceImpl.Certificate.cs";

    static readonly string[] certificateErrorResources =
    {
        nameof(Strings.L10nCore_CertificateCheckError),
        nameof(Strings.L10nCore_CertificateInstallError),
        nameof(Strings.L10nCore_CertificateRemoveError),
    };

    /// <summary>
    /// catch 块内 <c>LogAndShow*</c> 调用数量的下限，防止扫描器失效后守卫变成空转
    /// </summary>
    /// <remarks>
    /// 实测 115 处（<c>src/</c> 共 131 处调用，其中 16 处是构造函数 / 命令订阅里的 lambda 参数，
    /// 不在 catch 块内，守卫无法把它们归属到某个异常变量）
    /// </remarks>
    const int MinLogAndShowCallsInCatchBlocks = 110;

    /// <summary>
    /// <c>src/</c>（不含测试工程）内 <c>LogAndShow*</c> 调用点数量的下限
    /// </summary>
    /// <remarks>
    /// 实测 131 处（源码里另有 2 处只在注释中提及、1 处被注释掉的调用，剥离注释后不计入）
    /// </remarks>
    const int MinLogAndShowCallsInSrc = 125;

    #region 行为断言（复刻生产表达式）

    /// <summary>
    /// 三个证书错误资源串仍然只有一个 <c>{0}</c> 占位，提示文案不依赖新增资源条目
    /// </summary>
    [Test]
    public void TheCertificateErrorResourcesStillUseTheSinglePlaceholder()
    {
        foreach (var name in certificateErrorResources)
        {
            var resource = GetResource(name);

            Assert.Multiple(() =>
            {
                Assert.That(resource, Is.Not.Null.And.Not.Empty, $"{name} 不应为空");
                Assert.That(resource, Does.Contain("{0}"), $"{name} 应保留 {{0}} 占位");
                Assert.That(Regex.Matches(resource, @"\{\d+\}").Count, Is.EqualTo(1),
                    $"{name} 只应有一个占位，改动不得新增占位");
            });
        }
    }

    /// <summary>
    /// 真实运行时异常（带堆栈、嵌套异常、async 重抛）经只取 <see cref="Exception.Message"/> 的构造后不含任何堆栈成分
    /// </summary>
    [TestCase("sync")]
    [TestCase("nested")]
    [TestCase("asyncRethrow")]
    public void TheShownTextNeverCarriesTheStackTrace(string fixture)
    {
        var e = CreateFixture(fixture);

        // 先确认夹具确实带堆栈：否则下面的断言是假信心
        var leaked = string.Format(Strings.L10nCore_CertificateCheckError, e);
        Assert.That(leaked, Does.Match(@"(?m)^\s*at\s+\S"), $"{fixture} 夹具没有堆栈帧，用例无法证明问题");

        foreach (var name in certificateErrorResources)
        {
            var message = string.Format(GetResource(name), e.Message);

            Assert.Multiple(() =>
            {
                Assert.That(message, Does.Contain(e.Message), $"{name} / {fixture} 必须保留用户可读的异常消息");
                Assert.That(message, Does.Not.Match(@"(?m)^\s*at\s+\S"), $"{name} / {fixture} 不应把堆栈帧弹给用户");
                Assert.That(message, Does.Not.Contain("--- End of"), $"{name} / {fixture} 不应带堆栈分隔行");
                Assert.That(message, Does.Not.Contain(nameof(UX37LinuxCertificateStackLeakTest)),
                    $"{name} / {fixture} 不应带源文件路径或方法名");
                Assert.That(message, Does.Not.Contain(nameof(InvalidOperationException)),
                    $"{name} / {fixture} 不应带异常类型名");
                Assert.That(message, Does.Not.Contain("\n"), $"{name} / {fixture} 只应是单行文本");
            });
        }
    }

    #endregion

    #region 三处调用点

    /// <summary>
    /// 证书检测 / 安装 / 删除三处 catch：提示只放 <c>e.Message</c>，完整异常先写日志
    /// </summary>
    [Test]
    public void CertificateCallSitesLogTheFullExceptionAndShowTheMessageOnly()
    {
        var blocks = ScanFile(CertificateFilePath)
            .Where(x => x.BlankedBody.Contains("Toast.Show(", StringComparison.Ordinal))
            .ToArray();

        Assert.That(blocks, Has.Length.EqualTo(3),
            "IsCertificateInstalledCore / TrustRootCertificateCore / RemoveCertificate 各应有一处失败提示");

        var usedResources = new List<string>();

        foreach (var block in blocks)
        {
            var name = block.ExceptionName;
            var body = block.BlankedBody;

            var shown = Regex.Match(body, @"Toast\.Show\(\s*ToastIcon\.Error\s*,\s*string\.Format\(\s*Strings\.(?<res>\w+)\s*,\s*(?<arg>[\w.]+)\s*\)\s*\)");
            Assert.That(shown.Success, Is.True,
                $"{block.File} 的 catch ({name}) 应弹出 string.Format(Strings.<资源>, <只含消息的实参>)");

            usedResources.Add(shown.Groups["res"].Value);

            Assert.Multiple(() =>
            {
                Assert.That(shown.Groups["arg"].Value, Is.EqualTo($"{name}.Message"),
                    $"catch ({name}) 只能把 {name}.Message 交给显示层");
                // 完整异常（带堆栈）必须进日志，且写在提示之前
                Assert.That(Regex.IsMatch(body, $@"Log\.Error\([^;]*,\s*{Regex.Escape(name)}\s*,"),
                    $"catch ({name}) 应把完整异常写入日志");
                Assert.That(
                    body.IndexOf("Log.Error(", StringComparison.Ordinal),
                    Is.LessThan(body.IndexOf("Toast.Show(", StringComparison.Ordinal)),
                    $"catch ({name}) 应先写日志再弹提示");
                // 异常对象只允许交给 Log.Error（完整异常写日志），不得交给任何格式化方法
                Assert.That(body, Does.Not.Match($@"\b\w*Format\s*\([^;]*(?<![\w.]){Regex.Escape(name)}(?![\w.:])"),
                    $"catch ({name}) 不应把异常对象作为格式化方法的实参");
            });
        }

        Assert.That(usedResources, Is.EquivalentTo(certificateErrorResources),
            "三处提示应分别使用检测 / 安装 / 删除三个资源串");
    }

    #endregion

    #region 全仓库源码守卫

    /// <summary>
    /// <c>src/</c> 内任何 catch 块都不得把异常对象交给格式化方法或显示层
    /// </summary>
    [Test]
    public void NoCatchBlockInSrcHandsTheExceptionObjectToAFormatterOrTheDisplayLayer()
    {
        var (blocks, _) = ScanSrc();

        Assert.That(blocks, Is.Not.Empty, "扫描不到任何带命名异常变量的 catch 块，守卫是空转");

        var findings = new List<string>();
        foreach (var block in blocks)
        {
            findings.AddRange(FindViolations(block));
        }

        Assert.That(findings, Is.Empty, "以下 catch 块把异常对象交给了格式化方法或显示层：" + Environment.NewLine + string.Join(Environment.NewLine, findings));
    }

    /// <summary>
    /// 扫描器必须能解析每一个被扫描的文件，否则守卫会对这些文件静默失效
    /// </summary>
    [Test]
    public void TheSourceGuardCanParseEveryScannedFile()
    {
        var (blocks, unparsed) = ScanSrc();

        Assert.Multiple(() =>
        {
            Assert.That(unparsed, Is.Empty,
                "扫描器解析不了这些文件（注释 / 字符串字面量剥离或括号配对失败），守卫对它们无效：" + Environment.NewLine + string.Join(Environment.NewLine, unparsed));
            Assert.That(blocks.Count, Is.GreaterThan(100), "catch 块数量异常偏少，扫描器可能失效");
            Assert.That(blocks.Any(x => x.File == CertificateFilePath), Is.True,
                "扫描器应覆盖到 Linux 证书实现");
        });
    }

    /// <summary>
    /// <c>src/</c> 内任何 catch 块都不得把异常对象作为 <c>LogAndShow*</c> 的格式实参
    /// </summary>
    /// <remarks>
    /// <c>ref/Common</c> 的 <c>GetAllMessageCore</c> 在调用方传了 args 时走 <c>sb.AppendFormat(msg, args)</c>，
    /// <c>LogAndShowCore</c> 又把整段文本直接送进 Toast / MessageBox，所以把异常对象作为
    /// <c>LogAndShow*</c> 的格式实参与 <c>string.Format</c> 一样会外泄堆栈。
    /// 现有调用全部是「异常作为接收者」或「异常作为静态形态的第一个实参（<c>Exception? e</c> 参数）」，
    /// 两种形态都不是格式实参，因此扩展后必须仍然零命中。
    /// </remarks>
    [Test]
    public void NoCatchBlockInSrcHandsTheExceptionObjectToLogAndShowFormatArguments()
    {
        var (blocks, unparsed) = ScanSrc();

        Assert.That(unparsed, Is.Empty,
            "扫描器解析不了这些文件（注释 / 字符串字面量剥离或括号配对失败），守卫对它们无效：" + Environment.NewLine + string.Join(Environment.NewLine, unparsed));

        var callsInCatchBlocks = 0;
        var findings = new List<string>();
        foreach (var block in blocks)
        {
            callsInCatchBlocks += logAndShowCallRegex.Matches(block.BlankedBody).Count;
            findings.AddRange(FindLogAndShowViolations(block));
        }

        Assert.Multiple(() =>
        {
            Assert.That(findings, Is.Empty,
                "以下 catch 块把异常对象交给了 LogAndShow*：" + Environment.NewLine + string.Join(Environment.NewLine, findings));
            Assert.That(callsInCatchBlocks, Is.GreaterThanOrEqualTo(MinLogAndShowCallsInCatchBlocks),
                $"catch 块内的 LogAndShow* 调用只有 {callsInCatchBlocks} 处，扫描器可能失效");
        });
    }

    /// <summary>
    /// 守卫必须真的看过现有调用：<c>src/</c>（不含测试工程）里的 <c>LogAndShow*</c> 调用点数量
    /// </summary>
    [Test]
    public void TheSourceGuardSeesEveryLogAndShowCallSiteInSrc()
    {
        var root = FindRepoRoot();
        var srcDirectory = Path.Combine(root, "src");
        var calls = 0;

        foreach (var file in EnumerateSourceFiles(srcDirectory))
        {
            var blanked = BlankCommentsAndLiterals(File.ReadAllText(file));
            calls += logAndShowCallRegex.Matches(blanked).Count;
        }

        Assert.That(calls, Is.GreaterThanOrEqualTo(MinLogAndShowCallsInSrc),
            $"src/ 内只找到 {calls} 处 LogAndShow* 调用，扫描器可能失效");
    }

    /// <summary>
    /// 阳性对照：这些写法确实会把异常对象交给 <c>LogAndShow*</c> 的格式实参，守卫必须报出来
    /// </summary>
    [TestCase("ex.LogAndShowT(TAG, msg: \"失败 {0}\", args: ex)")]
    [TestCase("Toast.LogAndShowT(TAG, msg: \"失败 {0}\", args: ex)")]
    [TestCase("Toast.LogAndShowT(null, TAG, LogLevel.Error, \"\", \"失败 {0}\", ex)")]
    [TestCase("Toast.LogAndShowT(e: null, TAG, LogLevel.Error, \"\", \"失败 {0}\", ex)")]
    [TestCase("ex.LogAndShowT(TAG, msg: ex.ToString())")]
    [TestCase("ex.LogAndShowT(TAG, msg: $\"{ex}\")")]
    public void TheSourceGuardDetectsTheExceptionAsALogAndShowFormatArgument(string call)
    {
        var findings = ScanSyntheticCatchBlock(call).SelectMany(FindLogAndShowViolations).ToArray();

        Assert.That(findings, Is.Not.Empty, $"守卫漏报了：{call}");
    }

    /// <summary>
    /// 阴性对照：异常作为接收者、或作为静态形态的第一个实参（<c>Exception? e</c> 参数）都不是格式实参，不得误报
    /// </summary>
    [TestCase("ex.LogAndShowT()")]
    [TestCase("ex.LogAndShowT(nameof(C))")]
    [TestCase("ex.LogAndShowT(TAG, msg: $\"{nameof(C)} fail.\")")]
    [TestCase("ex.LogAndShowT(TAG, msg: ex.Message)")]
    [TestCase("Toast.LogAndShowT(ex)")]
    [TestCase("Toast.LogAndShowT(ex, TAG)")]
    [TestCase("Toast.LogAndShowT(ex, nameof(C), msg: failureMessage)")]
    [TestCase("Toast.LogAndShowT(e: ex, TAG)")]
    [TestCase("ExceptionExtensions.LogAndShow(ex, null, TAG)")]
    public void TheSourceGuardDoesNotReportTheExceptionAsTheLogAndShowReceiverOrFirstArgument(string call)
    {
        var findings = ScanSyntheticCatchBlock(call).SelectMany(FindLogAndShowViolations).ToArray();

        Assert.That(findings, Is.Empty, $"守卫误报了：{call} → {string.Join(" / ", findings)}");
    }

    /// <summary>
    /// 把一行调用包进一个带命名异常变量的 catch 块，让扫描器按生产代码的路径解析
    /// </summary>
    static List<CatchBlock> ScanSyntheticCatchBlock(string call)
    {
        const string template = """
            class C
            {
                void M()
                {
                    try { }
                    catch (Exception ex)
                    {
                        __CALL__;
                    }
                }
            }
            """;

        var source = template.Replace("__CALL__", call);
        var blanked = BlankCommentsAndLiterals(source);

        Assert.That(IsBalanced(blanked), Is.True, "夹具源码括号不配对，扫描器无法解析");

        var unparsed = new List<string>();
        var blocks = EnumerateCatchBlocks("synthetic.cs", source, blanked, unparsed);

        Assert.That(unparsed, Is.Empty, "扫描器解析不了夹具源码");
        Assert.That(blocks, Has.Count.EqualTo(1), "夹具应当只产生一个 catch 块");

        return blocks;
    }

    #endregion

    #region 扫描器

    sealed class CatchBlock
    {
        public required string File { get; init; }
        public required string ExceptionName { get; init; }
        /// <summary>注释与字符串字面量已替换为空白后的块体，长度与原文一致</summary>
        public required string BlankedBody { get; init; }
        /// <summary>原始块体，用于识别字符串插值</summary>
        public required string OriginalBody { get; init; }
    }

    sealed class Frame
    {
        public bool IsString { get; init; }
        public bool IsHole { get; init; }
        public bool Interpolated { get; init; }
        public bool Verbatim { get; init; }
        public int RawQuotes { get; init; }
        public int BraceDepth { get; set; }
    }

    static readonly Regex catchRegex = new(@"\bcatch\s*\(", RegexOptions.Compiled);
    static readonly Regex catchNameRegex = new(@"^\s*\S+\s+(?<name>[A-Za-z_]\w*)\s*$", RegexOptions.Compiled);
    static readonly Regex displayCallRegex = new(@"(?:Toast\s*\.\s*Show|MessageBox\s*\.\s*Show\w*)\s*\(", RegexOptions.Compiled);
    static readonly Regex formatCallRegex = new(@"\b\w*Format\s*\(", RegexOptions.Compiled);

    /// <summary>
    /// <c>LogAndShow*</c> 调用；<c>recv</c> 是可选的接收者（<c>ex.</c> 扩展方法形态 / <c>Toast.</c> 静态形态）
    /// </summary>
    static readonly Regex logAndShowCallRegex = new(@"(?<recv>[A-Za-z_]\w*\s*\.\s*)?(?<name>\w*LogAndShow\w*)\s*\(", RegexOptions.Compiled);

    static (List<CatchBlock> Blocks, List<string> Unparsed) ScanSrc()
    {
        var root = FindRepoRoot();
        var srcDirectory = Path.Combine(root, "src");
        var blocks = new List<CatchBlock>();
        var unparsed = new List<string>();

        foreach (var file in EnumerateSourceFiles(srcDirectory))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var source = File.ReadAllText(file);
            var blanked = BlankCommentsAndLiterals(source);

            if (!IsBalanced(blanked))
            {
                unparsed.Add(relative);
                continue;
            }

            blocks.AddRange(EnumerateCatchBlocks(relative, source, blanked, unparsed));
        }

        return (blocks, unparsed.Distinct().ToList());
    }

    static List<CatchBlock> ScanFile(string relativePath)
    {
        var root = FindRepoRoot();
        var source = File.ReadAllText(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var blanked = BlankCommentsAndLiterals(source);
        var unparsed = new List<string>();

        Assert.That(IsBalanced(blanked), Is.True, $"扫描器解析不了 {relativePath}");

        return EnumerateCatchBlocks(relativePath, source, blanked, unparsed);
    }

    static IEnumerable<string> EnumerateSourceFiles(string srcDirectory)
    {
        foreach (var file in Directory.EnumerateFiles(srcDirectory, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(srcDirectory, file);
            var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            // 测试工程里故意构造外泄文本；obj / bin 是生成物
            if (segments.Any(x => (x is "obj" or "bin") || string.Equals(x, "BD.WTTS.UnitTest", StringComparison.Ordinal)))
                continue;

            yield return file;
        }
    }

    static List<CatchBlock> EnumerateCatchBlocks(string relativePath, string source, string blanked, List<string> unparsed)
    {
        var result = new List<CatchBlock>();

        foreach (Match match in catchRegex.Matches(blanked))
        {
            var parenOpen = blanked.IndexOf('(', match.Index);
            var parenClose = FindBalanced(blanked, parenOpen, '(', ')');
            if (parenClose < 0)
            {
                unparsed.Add(relativePath);
                continue;
            }

            var nameMatch = catchNameRegex.Match(blanked, parenOpen + 1, parenClose - parenOpen - 1);
            if (!nameMatch.Success)
                continue; // catch (Exception) 没有异常变量

            var cursor = parenClose + 1;
            while (cursor < blanked.Length && char.IsWhiteSpace(blanked[cursor]))
                cursor++;

            if (cursor + 4 <= blanked.Length && string.CompareOrdinal(blanked, cursor, "when", 0, 4) == 0)
            {
                var whenOpen = blanked.IndexOf('(', cursor);
                var whenClose = FindBalanced(blanked, whenOpen, '(', ')');
                if (whenClose < 0)
                {
                    unparsed.Add(relativePath);
                    continue;
                }

                cursor = whenClose + 1;
                while (cursor < blanked.Length && char.IsWhiteSpace(blanked[cursor]))
                    cursor++;
            }

            if (cursor >= blanked.Length || blanked[cursor] != '{')
                continue;

            var bodyEnd = FindBalanced(blanked, cursor, '{', '}');
            if (bodyEnd < 0)
            {
                unparsed.Add(relativePath);
                continue;
            }

            var length = bodyEnd - cursor - 1;
            result.Add(new CatchBlock
            {
                File = relativePath,
                ExceptionName = nameMatch.Groups["name"].Value,
                BlankedBody = blanked.Substring(cursor + 1, length),
                OriginalBody = source.Substring(cursor + 1, length),
            });
        }

        return result;
    }

    static IEnumerable<string> FindViolations(CatchBlock block)
    {
        var name = Regex.Escape(block.ExceptionName);
        // 裸标识符：前后都不是标识符字符或成员访问；后面紧跟 ':' 视为命名实参，不算
        var bare = new Regex($@"(?<![\w.]){name}(?![\w.:])");
        var members = new Regex($@"\b{name}\s*\.\s*(?:ToString|StackTrace)\b");
        var interpolated = new Regex($@"\{{\s*{name}\s*[,}}:]*\}}");

        foreach (Match call in displayCallRegex.Matches(block.BlankedBody))
        {
            var open = block.BlankedBody.IndexOf('(', call.Index);
            var close = FindBalanced(block.BlankedBody, open, '(', ')');
            if (close < 0)
                continue;

            var blankedArgs = block.BlankedBody.Substring(open + 1, close - open - 1);
            var originalArgs = block.OriginalBody.Substring(open + 1, close - open - 1);

            // 裸标识符只在该调用自身的实参位置才算外泄：
            // GetEnvironmentCheckErrorMessage(e) 这类"只取消息"的辅助方法不算
            if (HasBareIdentifierOutsideNestedCalls(blankedArgs, bare))
                yield return Describe(block, "把异常对象直接传给显示层", originalArgs);
            else if (members.IsMatch(blankedArgs))
                yield return Describe(block, "把异常对象的 ToString()/StackTrace 传给显示层", originalArgs);
            else if (interpolated.IsMatch(originalArgs))
                yield return Describe(block, "把异常对象插值进显示层文本", originalArgs);
        }

        foreach (Match call in formatCallRegex.Matches(block.BlankedBody))
        {
            var open = block.BlankedBody.IndexOf('(', call.Index);
            var close = FindBalanced(block.BlankedBody, open, '(', ')');
            if (close < 0)
                continue;

            var blankedArgs = block.BlankedBody.Substring(open + 1, close - open - 1);
            if (HasBareIdentifierOutsideNestedCalls(blankedArgs, bare))
                yield return Describe(block, "把异常对象作为格式化方法的实参",
                    block.OriginalBody.Substring(open + 1, close - open - 1));
        }

        foreach (var finding in FindLogAndShowViolations(block))
            yield return finding;
    }

    /// <summary>
    /// <c>LogAndShow*</c> 把格式实参交给 <c>ref/Common</c> 的 <c>GetAllMessageCore</c>：
    /// 调用方传了 args 时走 <c>sb.AppendFormat(msg, args)</c>，随后 <c>LogAndShowCore</c> 把整段文本
    /// 直接送进 <c>Toast.Show</c> / <c>MessageBox</c>，所以把异常对象作为格式实参同样会外泄堆栈。
    /// </summary>
    static IEnumerable<string> FindLogAndShowViolations(CatchBlock block)
    {
        var name = Regex.Escape(block.ExceptionName);
        var bare = new Regex($@"(?<![\w.]){name}(?![\w.:])");
        var members = new Regex($@"\b{name}\s*\.\s*(?:ToString|StackTrace)\b");
        var interpolated = new Regex($@"\{{\s*{name}\s*[,}}:]*\}}");

        foreach (Match call in logAndShowCallRegex.Matches(block.BlankedBody))
        {
            // 匹配以 '(' 结尾，call.Index + call.Length - 1 就是实参列表的左括号
            var open = call.Index + call.Length - 1;
            var close = FindBalanced(block.BlankedBody, open, '(', ')');
            if (close < 0)
                continue;

            var blankedArgs = block.BlankedBody.Substring(open + 1, close - open - 1);
            var originalArgs = block.OriginalBody.Substring(open + 1, close - open - 1);

            // 扩展方法形态（ex.LogAndShowT(...)）：接收者就是异常，实参全是 tag / level / memberName / msg / args，
            // 任何一处出现异常对象都会经 AppendFormat 或直接拼接进入显示文本。
            // 静态形态（Toast.LogAndShowT(ex, ...) / ExceptionExtensions.LogAndShow(e, ...)）：
            // 第一个实参是 Exception? e 参数（只用于写日志与取各级 Message），不是格式实参，必须跳过，
            // 否则现有 132 处调用会全部误报。
            if (!IsExtensionOnException(call, block.ExceptionName))
            {
                var leading = LeadingExceptionArgument(block.ExceptionName).Match(blankedArgs);
                if (leading.Success)
                {
                    blankedArgs = blankedArgs[leading.Length..];
                    originalArgs = originalArgs[leading.Length..];
                }
            }

            if (HasBareIdentifierOutsideNestedCalls(blankedArgs, bare))
                yield return Describe(block, "把异常对象作为 LogAndShow* 的格式实参", originalArgs);
            else if (members.IsMatch(blankedArgs))
                yield return Describe(block, "把异常对象的 ToString()/StackTrace 作为 LogAndShow* 的实参", originalArgs);
            else if (interpolated.IsMatch(originalArgs))
                yield return Describe(block, "把异常对象插值进 LogAndShow* 的显示文本", originalArgs);
        }
    }

    /// <summary>
    /// 接收者是否就是 catch 的异常变量（<c>ex.LogAndShowT(...)</c>）
    /// </summary>
    static bool IsExtensionOnException(Match call, string exceptionName)
    {
        var receiver = call.Groups["recv"].Value;
        if (receiver.Length == 0)
            return false;

        var identifier = receiver.TrimEnd().TrimEnd('.').TrimEnd();
        return string.Equals(identifier, exceptionName, StringComparison.Ordinal);
    }

    /// <summary>
    /// 静态形态调用里作为第一个实参的异常（<c>Toast.LogAndShowT(ex, ...)</c> / <c>Toast.LogAndShowT(e: ex, ...)</c>）
    /// </summary>
    static Regex LeadingExceptionArgument(string exceptionName)
        => new($@"^\s*(?:e\s*:\s*)?{Regex.Escape(exceptionName)}\s*(?:,|$)", RegexOptions.Compiled);

    /// <summary>
    /// 实参文本里是否存在不在嵌套调用内部的裸标识符
    /// </summary>
    static bool HasBareIdentifierOutsideNestedCalls(string args, Regex bare)
    {
        for (var match = bare.Match(args); match.Success; match = match.NextMatch())
        {
            var depth = 0;
            for (var i = 0; i < match.Index; i++)
            {
                if (args[i] is '(' or '[')
                    depth++;
                else if (args[i] is ')' or ']')
                    depth--;
            }

            if (depth <= 0)
                return true;
        }

        return false;
    }

    static string Describe(CatchBlock block, string what, string args)
        => $"{block.File} 的 catch ({block.ExceptionName}) {what}：{Regex.Replace(args, @"\s+", " ").Trim()}";

    static int FindBalanced(string text, int openIndex, char open, char close)
    {
        if (openIndex < 0 || openIndex >= text.Length || text[openIndex] != open)
            return -1;

        var depth = 0;
        for (var i = openIndex; i < text.Length; i++)
        {
            if (text[i] == open)
            {
                depth++;
            }
            else if (text[i] == close)
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }

        return -1;
    }

    static bool IsBalanced(string text)
    {
        var depth = 0;
        foreach (var c in text)
        {
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth < 0)
                    return false;
            }
        }

        return depth == 0;
    }

    /// <summary>
    /// 把注释、字符字面量与字符串字面量替换为等长空白（换行保留），
    /// 使括号配对只在代码上进行；插值字符串的 <c>{...}</c> 洞按代码处理，嵌套字符串同样被剥离
    /// </summary>
    static string BlankCommentsAndLiterals(string source)
    {
        var n = source.Length;
        var buffer = new char[n];
        source.CopyTo(0, buffer, 0, n);

        var stack = new Stack<Frame>();
        stack.Push(new Frame { IsString = false, IsHole = false });

        var i = 0;
        while (i < n)
        {
            var top = stack.Peek();
            var c = source[i];

            if (top.IsString)
            {
                if (top.RawQuotes > 0)
                {
                    if (c == '"')
                    {
                        var run = CountQuotes(source, i);
                        Blank(buffer, i, run);
                        i += run;
                        if (run >= top.RawQuotes)
                            stack.Pop();
                        continue;
                    }

                    buffer[i] = c == '\n' ? '\n' : ' ';
                    i++;
                    continue;
                }

                if (!top.Verbatim && c == '\\' && i + 1 < n)
                {
                    Blank(buffer, i, 2);
                    i += 2;
                    continue;
                }

                if (top.Interpolated && c == '{' && i + 1 < n && source[i + 1] == '{')
                {
                    Blank(buffer, i, 2);
                    i += 2;
                    continue;
                }

                if (top.Interpolated && c == '}' && i + 1 < n && source[i + 1] == '}')
                {
                    Blank(buffer, i, 2);
                    i += 2;
                    continue;
                }

                if (top.Interpolated && c == '{')
                {
                    buffer[i] = ' ';
                    i++;
                    stack.Push(new Frame { IsString = false, IsHole = true });
                    continue;
                }

                if (c == '"')
                {
                    if (top.Verbatim && i + 1 < n && source[i + 1] == '"')
                    {
                        Blank(buffer, i, 2);
                        i += 2;
                        continue;
                    }

                    buffer[i] = ' ';
                    i++;
                    stack.Pop();
                    continue;
                }

                if (c == '\n' && !top.Verbatim)
                {
                    // 未闭合的普通字符串：按行截断，避免把后面的代码整片吞掉
                    buffer[i] = '\n';
                    i++;
                    stack.Pop();
                    continue;
                }

                buffer[i] = c == '\n' ? '\n' : ' ';
                i++;
                continue;
            }

            // 代码帧
            if (c == '/' && i + 1 < n && source[i + 1] == '/')
            {
                while (i < n && source[i] != '\n')
                {
                    buffer[i] = ' ';
                    i++;
                }
                continue;
            }

            if (c == '/' && i + 1 < n && source[i + 1] == '*')
            {
                Blank(buffer, i, 2);
                i += 2;
                while (i < n && !(source[i] == '*' && i + 1 < n && source[i + 1] == '/'))
                {
                    buffer[i] = source[i] == '\n' ? '\n' : ' ';
                    i++;
                }
                if (i < n)
                {
                    Blank(buffer, i, 2);
                    i += 2;
                }
                continue;
            }

            if (c == '\'')
            {
                buffer[i] = ' ';
                i++;
                while (i < n && source[i] != '\'')
                {
                    if (source[i] == '\\' && i + 1 < n)
                    {
                        Blank(buffer, i, 2);
                        i += 2;
                        continue;
                    }

                    buffer[i] = source[i] == '\n' ? '\n' : ' ';
                    i++;
                }
                if (i < n)
                {
                    buffer[i] = ' ';
                    i++;
                }
                continue;
            }

            if (c == '"')
            {
                var quotes = CountQuotes(source, i);
                var interpolated = false;
                var verbatim = false;
                for (var j = i - 1; j >= 0 && (source[j] == '$' || source[j] == '@'); j--)
                {
                    if (source[j] == '$')
                        interpolated = true;
                    else
                        verbatim = true;
                }

                if (quotes >= 3)
                {
                    // 原始字符串：整段（含插值洞）按字面量处理
                    Blank(buffer, i, quotes);
                    i += quotes;
                    stack.Push(new Frame
                    {
                        IsString = true,
                        Interpolated = interpolated,
                        Verbatim = verbatim,
                        RawQuotes = quotes,
                    });
                    continue;
                }

                // 普通 / 逐字字符串：一次只吃掉一个引号，否则空字符串 "" 会被当成两个引号的串而错位
                buffer[i] = ' ';
                i++;
                stack.Push(new Frame
                {
                    IsString = true,
                    Interpolated = interpolated,
                    Verbatim = verbatim,
                    RawQuotes = 0,
                });
                continue;
            }

            if (top.IsHole)
            {
                if (c == '{')
                {
                    top.BraceDepth++;
                    buffer[i] = c;
                    i++;
                    continue;
                }

                if (c == '}')
                {
                    if (top.BraceDepth > 0)
                    {
                        top.BraceDepth--;
                        buffer[i] = c;
                        i++;
                        continue;
                    }

                    buffer[i] = ' ';
                    i++;
                    stack.Pop();
                    continue;
                }
            }

            buffer[i] = c;
            i++;
        }

        return new string(buffer);
    }

    static int CountQuotes(string source, int index)
    {
        var count = 0;
        while (index + count < source.Length && source[index + count] == '"')
            count++;
        return count;
    }

    static void Blank(char[] buffer, int index, int length)
    {
        for (var i = index; i < index + length && i < buffer.Length; i++)
            buffer[i] = buffer[i] == '\n' ? '\n' : ' ';
    }

    #endregion

    #region 夹具

    static string GetResource(string name) => name switch
    {
        nameof(Strings.L10nCore_CertificateCheckError) => Strings.L10nCore_CertificateCheckError,
        nameof(Strings.L10nCore_CertificateInstallError) => Strings.L10nCore_CertificateInstallError,
        nameof(Strings.L10nCore_CertificateRemoveError) => Strings.L10nCore_CertificateRemoveError,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "未知资源"),
    };

    static Exception CreateFixture(string fixture) => fixture switch
    {
        "sync" => CreateThrown("证书检测命令无法启动"),
        "nested" => new InvalidOperationException("外层失败", CreateThrown("内层失败")),
        "asyncRethrow" => CreateAsyncRethrown(),
        _ => throw new ArgumentOutOfRangeException(nameof(fixture), fixture, "未知夹具"),
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowCore(string message) => throw new InvalidOperationException(message);

    static Exception CreateThrown(string message)
    {
        try
        {
            ThrowCore(message);
        }
        catch (Exception e)
        {
            return e;
        }
        throw new InvalidOperationException("夹具未按预期抛出异常");
    }

    static Exception CreateAsyncRethrown()
    {
        var task = Task.Run(static async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("异步证书操作失败");
        });
        try
        {
            task.GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            return e;
        }
        throw new InvalidOperationException("夹具未按预期抛出异常");
    }

    static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, CertificateFilePath.Replace('/', Path.DirectorySeparatorChar))))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {CertificateFilePath}。");
    }

    #endregion
}
