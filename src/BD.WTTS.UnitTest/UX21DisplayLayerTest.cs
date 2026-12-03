using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using BD.WTTS.Services.Implementation;
using BD.WTTS.UI;
using BD.WTTS.UI.ViewModels;
using BD.WTTS.UI.ViewModels.Abstractions;
using System.Runtime.ExceptionServices;
using AvaNotificationType = Avalonia.Controls.Notifications.NotificationType;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 提示与对话框显示层回归测试（任务 UX21）
/// </summary>
/// <remarks>
/// <para>
/// 异常文本外泄的根因在只读子模块 <c>ref/Common</c>（<c>GetAllMessageCore</c> / <c>LogAndShowCore</c>），
/// 本任务在显示层消毒，这里锁定消毒规则、Toast 时长换算与 MessageBox 图标透传，防止回归。
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class UX21DisplayLayerTest
{
    UX21FakeWindowManager windowManager = new();

    [SetUp]
    public void SetupIocFallback()
    {
        // NUnit 默认每个夹具共用一个实例，计数类断言必须每个用例重置
        windowManager = new UX21FakeWindowManager();

        // WindowViewModel 的字段初始化会解析 IWindowManager，Ioc 未配置或未注册时走 Fallback
        Ioc.Fallback = (type, _) => type switch
        {
            _ when type == typeof(IWindowManager) => windowManager,
            _ when type == typeof(Microsoft.Extensions.Logging.ILoggerFactory) => Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            _ => null,
        };
    }

    [TearDown]
    public void ResetIocFallback() => Ioc.Fallback = null;

    #region 异常文本消毒

    [Test]
    public void StackFramesAndExceptionTypePrefixAreStripped()
    {
        const string text = """
            启动代理失败
            System.Net.Http.HttpRequestException: 连接被拒绝
               at BD.WTTS.Services.ProxyService.StartAsync() in C:\src\Proxy.cs:line 42
               at System.Runtime.CompilerServices.TaskAwaiter.ThrowForNonSuccess(Task task)
            """;

        Assert.That(DisplayLayerHelper.SanitizeText(text), Is.EqualTo("启动代理失败\n连接被拒绝"));
    }

    [Test]
    public void InnerExceptionMarkersAndStackTraceEndAreStripped()
    {
        const string text = """
            System.Exception: 外层失败
             ---> System.IO.IOException: 内层失败
               --- End of inner exception stack trace ---
               at BD.WTTS.Foo.Bar()
            """;

        Assert.That(DisplayLayerHelper.SanitizeText(text), Is.EqualTo("外层失败\n内层失败"));
    }

    /// <summary>
    /// <c>Log.LogAndShowCore</c> 在调用方没有传 msg 时会把 <c>"{memberName} Error"</c> 写成首行，
    /// 只有后面还有内容时才剥离，避免把单独一行的 "Network Error" 误删。
    /// </summary>
    [Test]
    public void MemberNameErrorPrefixIsStrippedOnlyWhenMoreLinesFollow()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DisplayLayerHelper.SanitizeText("RunOrStopAllButton_Click Error\n无法连接到 Steam"),
                Is.EqualTo("无法连接到 Steam"));
            Assert.That(DisplayLayerHelper.SanitizeText("Network Error"), Is.EqualTo("Network Error"));
        });
    }

    [Test]
    public void FrameSourceLinesAreStripped()
        => Assert.That(DisplayLayerHelper.SanitizeText("读取失败\n   in C:\\src\\Foo.cs:line 42"), Is.EqualTo("读取失败"));

    /// <summary>
    /// 用真实运行时的 <c>ex.ToString()</c> 锁定帧形态：本地函数（<c>&lt;Method&gt;g__Local|0_1</c>）、
    /// 异步方法、内部异常与空消息。帧行必须整条剥离，方法名、文件名、行号都不得外泄。
    /// </summary>
    [Test]
    public async Task RealExceptionToStringFramesAreStripped()
    {
        var localFunction = DisplayLayerHelper.SanitizeText(CaptureToString(ThrowFromLocalFunction));
        var asyncMethod = DisplayLayerHelper.SanitizeText(await CaptureToStringAsync(ThrowFromAsyncMethodAsync));
        var inner = DisplayLayerHelper.SanitizeText(CaptureToString(() => throw new InvalidOperationException("外层", new ArgumentException(string.Empty))));

        Assert.Multiple(() =>
        {
            AssertNoFrameLinesRemain(localFunction);
            AssertNoFrameLinesRemain(asyncMethod);
            AssertNoFrameLinesRemain(inner);

            Assert.That(localFunction, Is.EqualTo("本地函数失败"));
            Assert.That(asyncMethod, Is.EqualTo("异步失败"));
            // 内层异常没有消息，保留异常类型那一行
            Assert.That(inner, Is.EqualTo("外层\nSystem.ArgumentException"));
        });
    }

    /// <summary>
    /// 编译器生成的帧名与带修饰符 / 返回类型的帧形态在真实运行时里不一定会出现在本测试中，用样例锁定。
    /// </summary>
    [TestCase("   at Program.<<Main>$>g__ThrowAsync|0_1() in C:\\src\\Program.cs:line 8")]
    [TestCase("   at <Module>.BD.WTTS.Foo.Bar()")]
    [TestCase("   at async Task BD.WTTS.Foo.Bar()")]
    [TestCase("   at async System.Threading.Tasks.Task<System.Int32> BD.WTTS.Foo.Bar()")]
    public void CompilerGeneratedAndAsyncFramesAreStripped(string frame)
        => Assert.That(DisplayLayerHelper.SanitizeText($"启动失败\n{frame}"), Is.EqualTo("启动失败"), frame);

    /// <summary>
    /// 真实帧形态清单：以后新增形态只需往清单里加一行。
    /// 覆盖多泛型实参、Parallel worker、本地函数 / 顶层语句、<c>&lt;Module&gt;</c>、async 前缀与返回类型、
    /// lambda、泛型方法与泛型类型、嵌套异常、线程池拼接帧、反射、构造 / 静态构造、迭代器、取消。
    /// </summary>
    static IEnumerable<string> RealFrameLines()
    {
        // 多泛型实参（第 4 轮审查点名：标识符字符集此前不含逗号，整帧漏判）
        yield return "   at Probe3Generic.TwoArgs[T1,T2]()";
        yield return "   at Probe3Generic.ThreeArgs[T1,T2,T3]()";
        yield return "   at System.Threading.Tasks.Parallel.ForWorker[TLocal,TInt](System.Int32, System.Int32, System.Func`2)";
        yield return "   at System.Threading.Tasks.Parallel.ForEachWorker[TSource,TLocal](TSource, System.Func`2, System.Action`2)";
        // 本地函数 / 顶层语句
        yield return "   at Program.<<Main>$>g__ThrowAsync|0_1() in C:\\src\\Program.cs:line 8";
        yield return "   at BD.WTTS.UnitTest.UX21DisplayLayerTest.<ThrowFromLocalFunction>g__Throw|33_0() in D:\\src\\Foo.cs:line 411";
        // 编译器生成类型
        yield return "   at <Module>.BD.WTTS.Foo.Bar()";
        yield return "   at <PrivateImplementationDetails>.BD.WTTS.Foo.Bar()";
        // async 前缀与返回类型
        yield return "   at async Task BD.WTTS.Foo.Bar()";
        yield return "   at async System.Threading.Tasks.Task<System.Int32> BD.WTTS.Foo.Bar()";
        // lambda
        yield return "   at BD.WTTS.Foo.<>c__DisplayClass0_0.<Bar>b__0()";
        yield return "   at BD.WTTS.Foo.<>c.<Bar>b__0_0()";
        // 泛型方法 / 泛型类型
        yield return "   at BD.WTTS.Foo.Bar[T](T arg)";
        yield return "   at System.Threading.Tasks.Task`1.InnerInvoke()";
        // 嵌套 / 内部异常
        yield return "   at BD.WTTS.Foo.Inner() in C:\\src\\Foo.cs:line 12";
        yield return "   at BD.WTTS.Foo.Outer() in C:\\src\\Foo.cs:line 20";
        // 线程池拼接帧
        yield return "   at System.Threading.ExecutionContext.RunFromThreadPoolDispatchLoop(Thread threadPoolThread, ExecutionContext executionContext, ContextCallback callback, Object state)";
        yield return "   at System.Threading.Tasks.Task.ExecuteWithThreadLocal(Task& currentTaskSlot, Thread threadPoolThread)";
        // 反射
        yield return "   at System.RuntimeMethodHandle.InvokeMethod(Object target, Void** arguments, Signature sig, Boolean isConstructor)";
        yield return "   at System.Reflection.MethodBase.Invoke(Object obj, Object[] parameters)";
        // 构造 / 静态构造 / 迭代器 / 取消
        yield return "   at BD.WTTS.Foo..ctor(System.String name)";
        yield return "   at BD.WTTS.Foo..cctor()";
        yield return "   at BD.WTTS.Foo.<GetEnumerator>d__0.MoveNext()";
        yield return "   at System.Threading.CancellationToken.ThrowOperationCanceledException()";
        yield return "   at System.Threading.Tasks.Task.ThrowIfExceptional(Boolean includeTaskCanceledExceptions)";
        // 异常分发与 await
        yield return "   at System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw()";
        yield return "   at System.Runtime.CompilerServices.TaskAwaiter.ThrowForNonSuccess(System.Threading.Tasks.Task task)";
    }

    /// <summary>
    /// .NET 11 的三种堆栈分隔行
    /// </summary>
    static IEnumerable<string> RealStackSeparatorLines()
    {
        yield return "--- End of stack trace ---";
        yield return "--- End of inner exception stack trace ---";
        yield return "--- End of stack trace from previous location ---";
    }

    [TestCaseSource(nameof(RealFrameLines))]
    public void RealFrameLinesAreStripped(string frame)
        => Assert.That(DisplayLayerHelper.SanitizeText($"启动失败\n{frame}"), Is.EqualTo("启动失败"), frame);

    [TestCaseSource(nameof(RealStackSeparatorLines))]
    public void RealStackSeparatorLinesAreStripped(string separator)
        => Assert.That(DisplayLayerHelper.SanitizeText($"启动失败\n{separator}"), Is.EqualTo("启动失败"), separator);

    /// <summary>
    /// 非堆栈句子清单（含含逗号变体）：标识符与 <c>(</c> 之间有空白、或行首不是标识符时必须原样保留。
    /// </summary>
    static IEnumerable<string> NonStackSentences()
    {
        yield return "at Home (please check the cable)";
        yield return "at Home, (please check the cable)";
        yield return "at least, one (a, b) is required";
        yield return "at 1,2 (units)";
        yield return "at Home,Bar (x)";
        yield return "at 3pm (please come)";
        yield return "at most (3) items";
        yield return "at 10:00 (UTC) start";
        yield return "at work (not home) is fine";
        yield return "at Home （请检查电缆）";
        yield return "在 Home (请检查电缆)";
        yield return "请在 Home (主目录) 下操作";
    }

    [TestCaseSource(nameof(NonStackSentences))]
    public void NonStackSentencesAreKept(string sentence)
        => Assert.That(DisplayLayerHelper.SanitizeText(sentence), Is.EqualTo(sentence), sentence);

    /// <summary>
    /// 非空输入不变式清单：消毒不得让提示消失（否则 Toast 静默消失、确认类对话框被当成取消）
    /// </summary>
    static IEnumerable<string> NonEmptyInputs()
    {
        yield return "   at Foo.Bar()\n   at Baz.Qux()";
        yield return "   at Probe3Generic.TwoArgs[T1,T2]()\n   at Probe3Generic.ThreeArgs[T1,T2,T3]()";
        yield return "--- End of stack trace from previous location ---";
        yield return "System.Exception: \n   at Foo.Bar()";
        yield return "System.ArgumentException";
        yield return "   ";
        yield return "\n\n";
        yield return "启动失败";
    }

    [TestCaseSource(nameof(NonEmptyInputs))]
    public void NonEmptyInputsNeverBecomeEmpty(string text)
        => Assert.That(DisplayLayerHelper.SanitizeText(text), Is.Not.Empty, text);

    /// <summary>
    /// 异常跨越 <c>ExceptionDispatchInfo</c> 重抛 / <c>Task.Run</c> 续体时，.NET 还会输出第三种分隔行
    /// <c>--- End of stack trace from previous location ---</c>，必须与另外两种分隔行一起剥离。
    /// 先断言原始文本确实含有该分隔行，避免用例给出假信心。
    /// </summary>
    [Test]
    public async Task PreviousLocationSeparatorLinesAreStripped()
    {
        const string separator = "--- End of stack trace from previous location ---";

        var taskRunRaw = await CaptureToStringAsync(() => Task.Run(() => throw new InvalidOperationException("Task.Run 失败")));
        var rethrowRaw = await CaptureToStringAsync(RethrowViaTaskRunAsync);

        var taskRun = DisplayLayerHelper.SanitizeText(taskRunRaw);
        var rethrow = DisplayLayerHelper.SanitizeText(rethrowRaw);

        Assert.Multiple(() =>
        {
            // 原始文本必须真的含有该分隔行，否则这条用例会给出假信心
            Assert.That(taskRunRaw, Does.Contain(separator));
            Assert.That(rethrowRaw, Does.Contain(separator));

            AssertNoFrameLinesRemain(taskRun);
            AssertNoFrameLinesRemain(rethrow);

            Assert.That(taskRun, Does.Not.Contain("---"));
            Assert.That(rethrow, Does.Not.Contain("---"));
            Assert.That(taskRun, Is.EqualTo("Task.Run 失败"));
            Assert.That(rethrow, Is.EqualTo("重抛失败"));
        });
    }

    /// <summary>
    /// 非堆栈英文提示不能被整条删掉：标识符与 <c>(</c> 之间有空白，真实帧从不这样。
    /// </summary>
    [Test]
    public void NonStackTraceEnglishSentenceIsKept()
    {
        const string sentence = "at Home (please check the cable)";

        Assert.Multiple(() =>
        {
            Assert.That(DisplayLayerHelper.SanitizeText(sentence), Is.EqualTo(sentence));
            Assert.That(DisplayLayerHelper.SanitizeText($"{sentence}\n   at BD.WTTS.Foo.Bar() in C:\\src\\Foo.cs:line 42"),
                Is.EqualTo(sentence));
        });
    }

    /// <summary>
    /// 消毒不得让非空输入变成空文本：否则 Toast 会静默消失、确认类对话框会被当成取消。
    /// </summary>
    [TestCase("   at Foo.Bar()\n   at Baz.Qux()")]
    [TestCase("System.Exception: \n   at Foo.Bar()")]
    [TestCase("System.ArgumentException")]
    [TestCase("   ")]
    [TestCase("\n\n")]
    public void NonEmptyInputNeverBecomesEmpty(string text)
        => Assert.That(DisplayLayerHelper.SanitizeText(text), Is.Not.Empty, text);

    /// <summary>
    /// 全部行都是堆栈帧时保留第一行（路径仍脱敏），完整原文仍进日志。
    /// </summary>
    [Test]
    public void TextWithOnlyStackFramesKeepsTheFirstFrame()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DisplayLayerHelper.SanitizeText("   at Foo.Bar()\n   at Baz.Qux()"), Is.EqualTo("at Foo.Bar()"));
            Assert.That(DisplayLayerHelper.SanitizeText("   at Foo.Bar() in C:\\src\\Foo.cs:line 42"),
                Is.EqualTo("at Foo.Bar() in …\\Foo.cs:line 42"));
        });
    }

    /// <summary>
    /// 只有异常类型名（冒号后没有消息）的行在消毒后为空时，保留"异常类型 + 消息"那一行。
    /// </summary>
    [Test]
    public void TypeOnlyLineIsKeptWhenNothingElseRemains()
        => Assert.That(DisplayLayerHelper.SanitizeText("System.Exception: \n   at Foo.Bar()"), Is.EqualTo("System.Exception:"));

    [Test]
    public void WindowsPathsKeepOnlyTheFileName()
        => Assert.That(DisplayLayerHelper.SanitizeText("无法写入 C:\\Users\\Administrator\\AppData\\Roaming\\Steam++\\Steam++.db"),
            Is.EqualTo("无法写入 …\\Steam++.db"));

    [Test]
    public void QuotedPathsWithSpacesKeepOnlyTheFileName()
        => Assert.That(DisplayLayerHelper.SanitizeText("Could not find file 'C:\\Program Files\\Steam\\config.vdf'."),
            Is.EqualTo("Could not find file '…\\config.vdf'."));

    [Test]
    public void PosixPathsKeepOnlyTheFileName()
        => Assert.That(DisplayLayerHelper.SanitizeText("读取 /home/user/.config/Steam++/x.json 失败"),
            Is.EqualTo("读取 …/x.json 失败"));

    [Test]
    public void ExceptionDumpKeepsTheFirstReadableLineAndRedactsPaths()
    {
        const string text = """
            读取配置失败
            System.IO.FileNotFoundException: Could not find file 'C:\Program Files\Steam++\config.json'.
               at System.IO.__Error.WinIOError(Int32 errorCode, String maybeFullPath)
            """;

        Assert.That(DisplayLayerHelper.SanitizeText(text),
            Is.EqualTo("读取配置失败\nCould not find file '…\\config.json'."));
    }

    [Test]
    public void UrlsAreNotRedacted()
        => Assert.That(DisplayLayerHelper.SanitizeText("请求 https://example.com/a/b 失败"),
            Is.EqualTo("请求 https://example.com/a/b 失败"));

    [Test]
    public void ActionableTextIsPreserved()
    {
        const string text = "端口 8080 被占用，请手动授权或更换端口。错误码: 0x80070005";
        Assert.That(DisplayLayerHelper.SanitizeText(text), Is.EqualTo(text));
    }

    [Test]
    public void LongTextIsCapped()
    {
        var result = DisplayLayerHelper.SanitizeText(new string('啊', 500));

        Assert.Multiple(() =>
        {
            Assert.That(result, Has.Length.LessThanOrEqualTo(DisplayLayerHelper.MaxTextLength + 1));
            Assert.That(result, Does.EndWith("…"));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    public void EmptyTextReturnsEmpty(string? text)
        => Assert.That(DisplayLayerHelper.SanitizeText(text), Is.Empty);

    [TestCase("   ")]
    [TestCase("\n\n")]
    public void WhitespaceOnlyTextIsPreserved(string text)
        => Assert.That(DisplayLayerHelper.SanitizeText(text), Is.EqualTo(text));

    #endregion

    #region Toast 时长透传

    [Test]
    public void NullDurationKeepsTheDefaultExpiration()
        => Assert.That(DisplayLayerHelper.ToExpiration(null), Is.Null);

    /// <summary>
    /// 显示层最小停留下限 5000ms（与透传前的固定时长一致），显式传入的更长时长仍然生效。
    /// </summary>
    [TestCase(2000, 5000)]
    [TestCase(3500, 5000)]
    [TestCase(5000, 5000)]
    [TestCase(8000, 8000)]
    public void DurationIsRaisedToTheMinimum(int duration, int expected)
        => Assert.That(DisplayLayerHelper.ToExpiration(duration), Is.EqualTo(TimeSpan.FromMilliseconds(expected)));

    /// <summary>
    /// 非正数时长按 <see cref="TimeSpan.Zero"/>（不自动关闭）处理，
    /// 否则 <c>Task.Delay</c> 会在 <c>async void</c> 里抛异常终止进程。
    /// </summary>
    [TestCase(0)]
    [TestCase(-1)]
    public void NonPositiveDurationStaysOpen(int duration)
        => Assert.That(DisplayLayerHelper.ToExpiration(duration), Is.EqualTo(TimeSpan.Zero));

    /// <summary>
    /// <c>SnackbarManager</c> 用换算结果构造 <see cref="Notification"/>，
    /// <see langword="null"/> 时沿用 Avalonia 的 5 秒默认值；
    /// Short(2000) 与 Long(3500) 在显示层都被抬到下限，区分在显示层失效。
    /// </summary>
    [Test]
    public void ToastLengthValuesReachTheNotificationExpiration()
    {
        var minExpiration = TimeSpan.FromMilliseconds(DisplayLayerHelper.MinDurationMilliseconds);
        var longNotification = new Notification(null, "x", AvaNotificationType.Information, DisplayLayerHelper.ToExpiration((int)ToastLength.Long));
        var shortNotification = new Notification(null, "x", AvaNotificationType.Information, DisplayLayerHelper.ToExpiration((int)ToastLength.Short));
        var defaultNotification = new Notification(null, "x", AvaNotificationType.Information, DisplayLayerHelper.ToExpiration(null));
        var explicitLonger = new Notification(null, "x", AvaNotificationType.Information, DisplayLayerHelper.ToExpiration(8000));

        Assert.Multiple(() =>
        {
            Assert.That(minExpiration, Is.EqualTo(TimeSpan.FromSeconds(5)));
            Assert.That(longNotification.Expiration, Is.EqualTo(minExpiration));
            Assert.That(shortNotification.Expiration, Is.EqualTo(minExpiration));
            Assert.That(defaultNotification.Expiration, Is.EqualTo(TimeSpan.FromSeconds(5)));
            Assert.That(explicitLonger.Expiration, Is.EqualTo(TimeSpan.FromMilliseconds(8000)));
        });
    }

    #endregion

    #region MessageBox 图标

    [TestCase(MessageBox.Image.Error, true, false)]
    [TestCase(MessageBox.Image.Hand, true, false)]
    [TestCase(MessageBox.Image.Stop, true, false)]
    [TestCase(MessageBox.Image.Warning, false, true)]
    [TestCase(MessageBox.Image.Exclamation, false, true)]
    [TestCase(MessageBox.Image.None, false, false)]
    [TestCase(MessageBox.Image.Information, false, false)]
    public void SetIconMapsToWarningOrErrorAppearance(MessageBox.Image icon, bool isError, bool isWarning)
    {
        var viewModel = new MessageBoxWindowViewModel();
        viewModel.SetIcon(icon);

        Assert.Multiple(() =>
        {
            Assert.That(viewModel.Icon, Is.EqualTo(icon));
            Assert.That(viewModel.IsErrorIcon, Is.EqualTo(isError));
            Assert.That(viewModel.IsWarningIcon, Is.EqualTo(isWarning));
        });
    }

    #endregion

    #region MessageBox 显示层接线

    [Test]
    public async Task ShowAsyncSanitizesTextAndPassesIcon()
    {
        const string text = """
            启动代理失败
            System.Exception: 端口 8080 被占用
               at BD.WTTS.ProxyService.Start() in C:\src\Proxy.cs:line 42
            """;

        var result = await MessageBox.ShowAsync(text, "标题", MessageBox.Button.OKCancel, MessageBox.Image.Warning);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(MessageBox.Result.OK));
            Assert.That(windowManager.ShowTaskDialogCount, Is.EqualTo(1));
            Assert.That(windowManager.LastViewModel?.Content, Is.EqualTo("启动代理失败\n端口 8080 被占用"));
            Assert.That(windowManager.LastViewModel?.IsWarningIcon, Is.True);
            Assert.That(windowManager.LastViewModel?.IsErrorIcon, Is.False);
            Assert.That(windowManager.LastViewModel?.IsCancelcBtn, Is.True);
        });
    }

    /// <summary>
    /// 全部行都是堆栈帧时仍要弹窗（保留首行），不能让确认类对话框被当成取消。
    /// </summary>
    [Test]
    public async Task ShowAsyncKeepsTextWhenEverythingLooksLikeFrames()
    {
        var result = await MessageBox.ShowAsync("   at Foo.Bar()\n   at Baz.Qux()", "标题", MessageBox.Button.OKCancel);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(MessageBox.Result.OK));
            Assert.That(windowManager.ShowTaskDialogCount, Is.EqualTo(1));
            Assert.That(windowManager.LastViewModel?.Content, Is.EqualTo("at Foo.Bar()"));
        });
    }

    /// <summary>
    /// 只有原始文本本身为空才不弹对话框，按取消返回以免确认破坏性操作。
    /// </summary>
    [Test]
    public async Task ShowAsyncDoesNotShowADialogForEmptyText()
    {
        var result = await MessageBox.ShowAsync(string.Empty, "标题");

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(MessageBox.Result.Cancel));
            Assert.That(windowManager.ShowTaskDialogCount, Is.Zero);
        });
    }

    #endregion

    static void AssertNoFrameLinesRemain(string sanitized)
    {
        var lines = sanitized.Replace("\r\n", "\n").Split('\n');

        Assert.Multiple(() =>
        {
            Assert.That(lines.Any(x => x.TrimStart().StartsWith("at ", StringComparison.Ordinal)), Is.False, sanitized);
            Assert.That(sanitized, Does.Not.Contain("g__"), sanitized);
            Assert.That(sanitized, Does.Not.Contain(":line "), sanitized);
        });
    }

    static string CaptureToString(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            return ex.ToString();
        }

        Assert.Fail("未抛出异常");
        return string.Empty;
    }

    static async Task<string> CaptureToStringAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            return ex.ToString();
        }

        Assert.Fail("未抛出异常");
        return string.Empty;
    }

    static void ThrowFromLocalFunction()
    {
        Throw();

        static void Throw() => throw new InvalidOperationException("本地函数失败");
    }

    static async Task ThrowFromAsyncMethodAsync()
    {
        await Task.Yield();
        throw new InvalidOperationException("异步失败");
    }

    /// <summary>
    /// 捕获后在线程池续体里用 <see cref="ExceptionDispatchInfo"/> 重抛，真实运行时会产生
    /// <c>--- End of stack trace from previous location ---</c> 分隔行
    /// </summary>
    static async Task RethrowViaTaskRunAsync()
    {
        try
        {
            throw new InvalidOperationException("重抛失败");
        }
        catch (Exception ex)
        {
            var edi = ExceptionDispatchInfo.Capture(ex);
            await Task.Run(() => edi.Throw());
        }
    }

    sealed class UX21FakeWindowManager : IWindowManager
    {
        public int ShowTaskDialogCount { get; private set; }

        public MessageBoxWindowViewModel? LastViewModel { get; private set; }

        public bool DialogResult { get; set; } = true;

        public Task<bool> ShowTaskDialogAsync<TPageViewModel>(
            TPageViewModel viewModel,
            string title = "",
            string? header = null,
            string? subHeader = null,
            bool isDialog = false,
            bool showProgressBar = false,
            bool isRememberChooseFooter = false,
            bool isOkButton = true,
            bool isCancelButton = false,
            bool isRetryButton = false,
            object? pageContent = null,
            string? okButtonText = null,
            string? retryButtonText = null,
            string? moreInfoText = null,
            Func<bool>? cancelCloseAction = null,
            bool disableScroll = false,
            bool wide = false)
            where TPageViewModel : ViewModelBase
        {
            ShowTaskDialogCount++;
            LastViewModel = viewModel as MessageBoxWindowViewModel;
            return Task.FromResult(DialogResult);
        }

        public Task ShowAsync<TWindowViewModel>(AppEndPoint appEndPoint, TWindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = false, bool isParent = true)
            where TWindowViewModel : WindowViewModel, new() => throw new NotSupportedException();

        public Task ShowAsync(Type typeWindowViewModel, AppEndPoint appEndPoint, WindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = false, bool isParent = true)
            => throw new NotSupportedException();

        public Task ShowAsync(AppEndPoint appEndPoint, WindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = false, bool isParent = true)
            => throw new NotSupportedException();

        public Task<bool> ShowDialogAsync<TWindowViewModel>(AppEndPoint appEndPoint, TWindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = true, bool isParent = true)
            where TWindowViewModel : WindowViewModel, new() => throw new NotSupportedException();

        public Task ShowDialogAsync(Type typeWindowViewModel, AppEndPoint appEndPoint, WindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = true)
            => throw new NotSupportedException();

        public Task ShowDialogAsync(AppEndPoint appEndPoint, WindowViewModel? viewModel = null, string title = "", ResizeMode resizeMode = ResizeMode.NoResize, bool isDialog = true)
            => throw new NotSupportedException();
    }
}
