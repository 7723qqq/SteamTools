using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BD.WTTS.Client.Resources;
using BD.WTTS.UI.ViewModels;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 加速页环境检查失败提示不得把异常堆栈弹给用户的回归测试（UX29）
/// </summary>
/// <remarks>
/// <para>
/// 旧实现是 <c>MessageBox.Show(string.Format(Strings.L10nAccel_125, e))</c>（<c>#if LINUX</c> 的两处 catch）。
/// <c>string.Format</c> 对异常实参调用 <see cref="object.ToString"/>，整条堆栈（方法名、参数签名、
/// 源文件路径与行号）会进应用内对话框。显示层消毒是纵深防御，调用点本身只应传
/// <see cref="Exception.Message"/>，完整异常写日志。
/// </para>
/// <para>
/// 这两处调用点在 <c>#if LINUX</c> 里，测试工程引用的 Windows TFM 不编译它们，
/// 因此除对消息构造方法做行为断言外，另加一条源码守卫锁定两处调用点。
/// </para>
/// </remarks>
[TestFixture]
public sealed class UX29AcceleratorStackLeakTest
{
    /// <summary>
    /// 消息构造只取 <see cref="Exception.Message"/>，并且保留资源文案
    /// </summary>
    [Test]
    public void ErrorMessageKeepsTheResourceTextAndTheExceptionMessage()
    {
        var e = CreateThrown("环境检查脚本无法启动");

        var message = AcceleratorPageViewModel.GetEnvironmentCheckErrorMessage(e);

        Assert.Multiple(() =>
        {
            Assert.That(message, Is.EqualTo(string.Format(Strings.L10nAccel_125, e.Message)));
            Assert.That(message, Does.Contain(e.Message));
            Assert.That(Strings.L10nAccel_125, Is.Not.Null.And.Not.Empty);
        });
    }

    /// <summary>
    /// 真实运行时异常（带堆栈、嵌套异常、async 重抛）经消息构造后不含任何堆栈成分
    /// </summary>
    [TestCase("sync")]
    [TestCase("nested")]
    [TestCase("asyncRethrow")]
    public void ErrorMessageNeverCarriesTheStackTrace(string fixture)
    {
        var e = CreateFixture(fixture);

        // 先确认夹具确实带堆栈：否则下面的断言是假信心
        var leaked = string.Format(Strings.L10nAccel_125, e);
        Assert.That(leaked, Does.Match(@"(?m)^\s*at\s+\S"), $"{fixture} 夹具没有堆栈帧，用例无法证明问题");

        var message = AcceleratorPageViewModel.GetEnvironmentCheckErrorMessage(e);

        Assert.Multiple(() =>
        {
            Assert.That(message, Does.Contain(e.Message), $"{fixture} 必须保留用户可读的异常消息");
            // 堆栈帧行形如 "   at Namespace.Type.Method(...)"
            Assert.That(message, Does.Not.Match(@"(?m)^\s*at\s+\S"), $"{fixture} 不应把堆栈帧弹给用户");
            Assert.That(message, Does.Not.Contain("--- End of"), $"{fixture} 不应带堆栈分隔行");
            Assert.That(message, Does.Not.Contain(nameof(UX29AcceleratorStackLeakTest)),
                $"{fixture} 不应带源文件路径或方法名");
            Assert.That(message, Does.Not.Contain(nameof(InvalidOperationException)),
                $"{fixture} 不应带异常类型名");
            Assert.That(message, Does.Not.Contain("\n"), $"{fixture} 只应是单行文本");
        });
    }

    /// <summary>
    /// 该文件内所有 catch 块都不得把异常对象直接拼进用户可见文本
    /// </summary>
    [Test]
    public void NoCatchBlockFormatsTheExceptionObjectIntoUserVisibleText()
    {
        var source = File.ReadAllText(FindRepoFile(
            "src", "BD.WTTS.Client.Plugins.Accelerator", "UI", "ViewModels", "AcceleratorPageViewModel.cs"));

        var blocks = Regex.Matches(source,
            @"catch\s*\(\s*Exception\s+(?<name>\w+)\s*\)\s*\{(?<body>[^{}]*)\}");

        Assert.That(blocks, Is.Not.Empty, "源文件里找不到 catch (Exception ...) 块");

        foreach (Match block in blocks)
        {
            var name = block.Groups["name"].Value;
            var body = block.Groups["body"].Value;

            Assert.Multiple(() =>
            {
                // string.Format(..., e) / ....Format(..., e) 会对异常实参调用 ToString()
                Assert.That(body, Does.Not.Match($@"(string\.)?Format\([^;]*,\s*{Regex.Escape(name)}\s*\)"),
                    $"catch ({name}) 不应把异常对象作为格式化实参");
                // 字符串插值同理
                Assert.That(body, Does.Not.Contain($"{{{name}}}"),
                    $"catch ({name}) 不应把异常对象插值进用户可见文本");
                // 也不得把异常对象直接作为弹窗/提示的参数
                Assert.That(body, Does.Not.Match($@"(MessageBox|Toast)\.Show\(\s*{Regex.Escape(name)}\s*[,)]"),
                    $"catch ({name}) 不应把异常对象直接传给显示层");
            });
        }
    }

    /// <summary>
    /// 两处环境检查失败提示：完整异常写日志，弹出的文本走只含消息的构造方法
    /// </summary>
    [Test]
    public void EnvironmentCheckCallSitesLogTheFullExceptionAndShowTheMessageOnly()
    {
        var source = File.ReadAllText(FindRepoFile(
            "src", "BD.WTTS.Client.Plugins.Accelerator", "UI", "ViewModels", "AcceleratorPageViewModel.cs"));

        // 旧实现：整条堆栈进对话框
        Assert.That(source, Does.Not.Match(@"string\.Format\(\s*Strings\.L10nAccel_125\s*,\s*(e|ex)\s*\)"),
            "环境检查失败提示仍把异常对象交给 string.Format");

        var blocks = Regex.Matches(source,
            @"catch\s*\(\s*Exception\s+(?<name>\w+)\s*\)\s*\{(?<body>[^{}]*)\}")
            .Cast<Match>()
            .Where(x => x.Groups["body"].Value.Contains("MessageBox.Show(", StringComparison.Ordinal))
            .ToArray();

        Assert.That(blocks, Has.Length.EqualTo(2),
            "EnvironmentCheck 与 EnvironmentCheckAsync 各应有一处失败提示");

        foreach (Match block in blocks)
        {
            var name = block.Groups["name"].Value;
            var body = block.Groups["body"].Value;

            Assert.Multiple(() =>
            {
                Assert.That(body, Does.Contain($"MessageBox.Show(GetEnvironmentCheckErrorMessage({name}))"),
                    $"catch ({name}) 应弹出只含异常消息的文本");
                // 完整异常（带堆栈）必须进日志，且写在弹窗之前
                Assert.That(Regex.IsMatch(body, $@"Log\.Error\([^;]*,\s*{Regex.Escape(name)}\s*,"),
                    $"catch ({name}) 应把完整异常写入日志");
                Assert.That(
                    body.IndexOf("Log.Error(", StringComparison.Ordinal),
                    Is.LessThan(body.IndexOf("MessageBox.Show(", StringComparison.Ordinal)),
                    $"catch ({name}) 应先写日志再弹窗");
            });
        }
    }

    static Exception CreateFixture(string fixture) => fixture switch
    {
        "sync" => CreateThrown("环境检查脚本无法启动"),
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
            throw new InvalidOperationException("异步环境检查失败");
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

    static string FindRepoFile(params string[] relativeParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(relativeParts));
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {Path.Combine(relativeParts)}。");
    }
}
