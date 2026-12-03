using System.Text;
using System.Text.RegularExpressions;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL30 AppHost 启动顺序快照（拆分 <c>Program.MainCore</c> 之前先建立）。
/// <para>
/// <c>BD.WTTS.Client.AppHost</c> 没有被测试工程引用，<c>MainCore</c> 又必须真的把 hostfxr 装起来才能跑，
/// 没法在单元测试里调用它。因此这里读 <c>Program.cs</c> 源码：先解析出本文件里所有方法体，
/// 再从 <c>MainCore</c> 出发按调用顺序把同文件方法就地展开，得到一串"关键步骤标记"。
/// </para>
/// <para>
/// 这个序列对"把一段代码抽成本文件的静态方法"是免疫的（调用点被就地展开），
/// 而任何一次步骤顺序调整、遗漏或新增步骤都会让它与基线不同。
/// </para>
/// <para>
/// 注意 <c>MainCore</c> 只在 DEBUG 下存在：Release 下同一段方法体直接属于 <c>Main</c>，
/// 所以抽取出来的方法必须两种配置都能编译，这里按源码文本比对也因此不受 <c>#if</c> 影响。
/// </para>
/// <para>
/// 设置环境变量 <c>QUAL30_DUMP=1</c> 时把当前实际序列写到测试输出目录的 <c>qual30-main-core.txt</c>。
/// </para>
/// </summary>
[NonParallelizable]
public sealed class QUAL30AppHostMainCoreOrderTest
{
    static bool DumpMode => Environment.GetEnvironmentVariable("QUAL30_DUMP") == "1";

    /// <summary>
    /// 关键步骤标记。刻意不包含本文件里的方法名（方法名会被就地展开），
    /// 由 <see cref="MarkersDoNotShadowSameFileMethods"/> 守住这一点。
    /// </summary>
    static readonly string[] Markers =
    [
        "DOTNET_GCConserveMemory",
        "ConfigurationManager.AppSettings",
        "dotnet_version == default",
        "CompatibilityCheck",
        "RuntimeInformation.ProcessArchitecture",
        "Environment.GetFolderPath",
        "DOTNET_ROOT",
        "Directory.Exists",
        "Directory.GetDirectories",
        "Directory.EnumerateFileSystemEntries",
        "ShowErrMessageBox",
        "File.Exists",
        "runtimeconfig.json",
        "FileVersionInfo.GetVersionInfo",
        "fvi.Comments",
        "fvi.CompanyName",
        "fvi.LegalCopyright",
        "fvi.LegalTrademarks",
        "NativeLibrary.Load",
        "hostfxr_initialize_for_runtime_config",
        "hostfxr_get_runtime_delegate",
        "hostfxr_close",
        "init_fptr(",
        "get_delegate_fptr(",
        "close_fptr(",
        "Marshal.StringToHGlobalUni",
        "Marshal.FreeHGlobal",
        "load_assembly_and_get_function_pointer",
        "main(default, default)",
        "Debug.WriteLine",
    ];

    [Test]
    public void MainCoreKeepsTheBootOrder()
    {
        var source = ReadSource();
        var bodies = ParseMethodBodies(source);
        Assert.That(bodies.ContainsKey("MainCore"), Is.True, "Program.cs 里找不到 MainCore 的方法体。");

        var output = new List<string>();
        Flatten(bodies["MainCore"], bodies, output, new HashSet<string>(), 0);
        var actual = string.Join("\n", output);

        if (DumpMode)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "qual30-main-core.txt");
            File.WriteAllText(path, actual);
            Assert.Pass($"序列已写入 {path}");
        }

        Assert.That(Normalize(actual), Is.EqualTo(Normalize(ExpectedMainCore)));
    }

    /// <summary>
    /// 基线写在源码的原始字符串字面量里，行尾取决于文件本身的换行符；统一成 \n 再比对。
    /// </summary>
    static string Normalize(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>
    /// 解析器自检：本文件里的方法声明必须都能被发现，否则"调用点展开"会悄悄失效。
    /// </summary>
    [Test]
    public void EveryMethodDeclarationInProgramCsIsDiscovered()
    {
        var bodies = ParseMethodBodies(ReadSource());

        Assert.That(bodies.Keys, Is.SupersetOf(new[]
        {
            "Main",
            "MainCore",
            "GetProcessArchitecture",
            "ToString",
            "OpenCoreByProcess",
            "DownloadDotNetRuntime",
            "PathIsDirectoryEmpty",
        }));
    }

    /// <summary>
    /// 标记不能与本文件的方法名重合：重合时正则会优先按"调用"处理并就地展开，
    /// 标记就永远不会出现在序列里，快照会静默变弱。
    /// </summary>
    [Test]
    public void MarkersDoNotShadowSameFileMethods()
    {
        var bodies = ParseMethodBodies(ReadSource());

        foreach (var marker in Markers)
        {
            var identifier = marker.TrimEnd('(');
            Assert.That(bodies.ContainsKey(identifier), Is.False,
                $"标记 {marker} 与本文件方法 {identifier} 重合，会被当作调用展开。");
        }
    }

    /// <summary>
    /// 快照不能是空的：<c>MainCore</c> 必须展开出足够多的关键步骤。
    /// </summary>
    [Test]
    public void FlattenedSequenceIsNotVacuous()
    {
        var bodies = ParseMethodBodies(ReadSource());
        var output = new List<string>();
        Flatten(bodies["MainCore"], bodies, output, new HashSet<string>(), 0);

        Assert.Multiple(() =>
        {
            Assert.That(output, Has.Count.GreaterThan(25), "MainCore 的展开结果过短，快照可能已经失效。");
            Assert.That(output, Does.Contain("NativeLibrary.Load"));
            Assert.That(output, Does.Contain("main(default, default)"));
        });
    }

    const string ExpectedMainCore =
"""
DOTNET_GCConserveMemory
ConfigurationManager.AppSettings
dotnet_version == default
CompatibilityCheck
Environment.GetFolderPath
DOTNET_ROOT
RuntimeInformation.ProcessArchitecture
ShowErrMessageBox
ShowErrMessageBox
Directory.Exists
Directory.EnumerateFileSystemEntries
Directory.GetDirectories
File.Exists
Directory.Exists
Directory.EnumerateFileSystemEntries
Directory.Exists
Directory.EnumerateFileSystemEntries
runtimeconfig.json
File.Exists
File.Exists
runtimeconfig.json
ShowErrMessageBox
FileVersionInfo.GetVersionInfo
fvi.Comments
fvi.CompanyName
fvi.LegalCopyright
fvi.LegalTrademarks
NativeLibrary.Load
hostfxr_initialize_for_runtime_config
hostfxr_get_runtime_delegate
hostfxr_close
Debug.WriteLine
load_assembly_and_get_function_pointer
Marshal.StringToHGlobalUni
init_fptr(
Marshal.FreeHGlobal
Debug.WriteLine
close_fptr(
get_delegate_fptr(
load_assembly_and_get_function_pointer
load_assembly_and_get_function_pointer
load_assembly_and_get_function_pointer
Debug.WriteLine
close_fptr(
load_assembly_and_get_function_pointer
Debug.WriteLine
Marshal.StringToHGlobalUni
Marshal.StringToHGlobalUni
Marshal.StringToHGlobalUni
load_assembly_and_get_function_pointer
Marshal.FreeHGlobal
Marshal.FreeHGlobal
Marshal.FreeHGlobal
Debug.WriteLine
load_assembly_and_get_function_pointer
load_assembly_and_get_function_pointer
main(default, default)
""";

    static void Flatten(string body, IReadOnlyDictionary<string, string> bodies, List<string> output, HashSet<string> stack, int depth)
    {
        if (depth > 8 || string.IsNullOrEmpty(body))
            return;

        foreach (Match match in FlattenRegex(bodies.Keys).Matches(body))
        {
            if (match.Groups["call"].Success)
            {
                var name = match.Groups["call"].Value;
                if (!bodies.TryGetValue(name, out var callee) || !stack.Add(name))
                    continue;
                try
                {
                    Flatten(callee, bodies, output, stack, depth + 1);
                }
                finally
                {
                    stack.Remove(name);
                }
            }
            else
            {
                output.Add(match.Groups["marker"].Value);
            }
        }
    }

    static Regex? flattenRegex;

    static Regex FlattenRegex(IEnumerable<string> methodNames)
    {
        if (flattenRegex != null)
            return flattenRegex;

        // 长名字优先，避免短名字抢先匹配
        var calls = methodNames.OrderByDescending(static x => x.Length)
            .Select(static x => $@"(?<call>{Regex.Escape(x)})\s*\(");
        var markers = Markers.OrderByDescending(static x => x.Length)
            .Select(static x => $@"(?<marker>{Regex.Escape(x)})");
        flattenRegex = new Regex(string.Join("|", calls.Concat(markers)), RegexOptions.CultureInvariant);
        return flattenRegex;
    }

    /// <summary>
    /// 解析本文件里所有带方法体的方法：方法声明 → 参数列表右括号 → 方法体（<c>{ … }</c> 或 <c>=&gt; …;</c>）。
    /// </summary>
    static Dictionary<string, string> ParseMethodBodies(string source)
    {
        var bodies = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (Match match in MethodDeclarationRegex.Matches(source))
        {
            var name = match.Groups["name"].Value;
            var openParenthesis = match.Value.LastIndexOf('(');
            if (openParenthesis < 0)
                continue;
            var parenthesisStart = match.Index + openParenthesis;
            if (!TryMatchPair(source, parenthesisStart, '(', ')', out var afterParameters))
                continue;

            var index = afterParameters;
            // 方法体前面可能夹着预处理指令（例如 Main / MainCore 之间的 #if DEBUG / #endif），跳过它们
            while (index < source.Length)
            {
                if (char.IsWhiteSpace(source[index]))
                {
                    index++;
                    continue;
                }
                if (source[index] == '#')
                {
                    var lineEnd = source.IndexOf('\n', index);
                    index = lineEnd < 0 ? source.Length : lineEnd + 1;
                    continue;
                }
                break;
            }
            if (index >= source.Length)
                continue;

            if (source[index] == '{')
            {
                if (TryMatchPair(source, index, '{', '}', out var afterBody))
                    bodies[name] = source[(index + 1)..(afterBody - 1)];
            }
            else if (source[index] == '=' && index + 1 < source.Length && source[index + 1] == '>')
            {
                // 表达式体成员：取到深度为 0 的分号为止
                var depth = 0;
                for (var i = index + 2; i < source.Length; i++)
                {
                    var c = source[i];
                    if (c is '{' or '(' or '[')
                        depth++;
                    else if (c is '}' or ')' or ']')
                        depth--;
                    else if (c == ';' && depth == 0)
                    {
                        bodies[name] = source[(index + 2)..i];
                        break;
                    }
                }
            }
        }

        return bodies;
    }

    static readonly Regex MethodDeclarationRegex = new(
        @"^[ \t]{4}(?:(?:public|private|protected|internal|static|partial|unsafe|new|extern|sealed|readonly)[ \t]+)+[\w\.\<\>\[\],\?\*]+?[ \t]+(?<name>\w+)[ \t]*\(",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    static bool TryMatchPair(string source, int openIndex, char open, char close, out int afterClose)
    {
        var depth = 0;
        for (var i = openIndex; i < source.Length; i++)
        {
            var c = source[i];
            if (c == open)
                depth++;
            else if (c == close)
            {
                depth--;
                if (depth == 0)
                {
                    afterClose = i + 1;
                    return true;
                }
            }
        }
        afterClose = -1;
        return false;
    }

    static string ReadSource()
    {
        var relativePath = Path.Combine("src", "BD.WTTS.Client.AppHost", "Program.cs");
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {relativePath}。");
    }
}
