// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 使用 <see cref="IToastService"/> 实现的 <see cref="IToast"/>
/// </summary>
internal sealed class ToastImpl : ToastBaseImpl
{
    public ToastImpl(IToastIntercept intercept, IMainThreadPlatformService mainThread) : base(intercept, mainThread)
    {
    }

    protected override bool IsMainThread => MainThread2.IsMainThread();

    protected override void BeginInvokeOnMainThread(Action action) => MainThread2.BeginInvokeOnMainThread(action);

    protected override void PlatformShow(ToastIcon icon, string text, int duration)
    {
        //ToastService.Current.Notify(text);
        IToastService.Instance.Show(icon, text, duration);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static IServiceCollection TryAddToast(IServiceCollection services)
        => TryAddToast<ToastImpl>(services);
}

/// <summary>
/// 提示（Toast）与对话框（MessageBox）显示层的公共处理
/// </summary>
/// <remarks>
/// <para>
/// 异常文本外泄的根因在 <c>ref/Common</c>（<c>ExceptionExtensions.GetAllMessageCore</c> 与
/// <c>Log.LogAndShowCore</c>，子模块只读），因此改在显示层消毒：剥离堆栈行与 <c>at</c> 帧、
/// <c>"{memberName} Error"</c> 方法名前缀、异常类型名前缀与内部路径，并对长度封顶。
/// 完整详情仍由调用方写入日志，用户可行动的首行文本与错误码保留。
/// </para>
/// <para>
/// <b>定位：best-effort 纵深防御，不是保证。</b>
/// 权威防线是"不要把 <c>ex.ToString()</c> / <c>StackTrace</c> 传给 <c>Toast.Show</c> / <c>MessageBox.Show*</c>"；
/// 这里的正则只能覆盖已知的运行时帧形态，遇到新的帧形态仍可能漏判（漏判时只会残留方法名与路径，不会让提示消失）。
/// </para>
/// <para>
/// <b>已知的整条堆栈调用点都已修掉</b>——<c>src/</c> 内把异常对象直接交给 <c>string.Format</c> / 字符串插值
/// 再送进 <c>Toast.Show</c> / <c>MessageBox.Show*</c> 的写法：
/// <c>AcceleratorPageViewModel.cs</c>（LINUX 环境检查，UX29）与
/// <c>LinuxPlatformServiceImpl.Certificate.cs</c>（证书检测 / 安装 / 删除，UX37）现在都先
/// <c>Log.Error</c> 写完整异常，再只把 <see cref="Exception.Message"/> 交给显示层；
/// <c>ProxyService.Operate.cs</c> 的 <c>OperateProxyServiceResult</c> 也不再把 <c>Exception?.ToString()</c>
/// 放进 <c>Error</c>（改为 <c>exception.Message</c>，异常对象走 <c>LogAndShowT</c>）。
/// </para>
/// <para>
/// 消毒仍然会被用到：<c>LogAndShow</c> / <c>LogAndShowT</c>（<c>ref/Common</c>，只读）在调用方没传 msg 时
/// 会把 <c>"{memberName} Error"</c> 写成首行，并逐级拼各级 <see cref="Exception.Message"/>（不含堆栈），
/// 消息里还可能带路径，因此首行前缀剥离、路径脱敏与长度封顶仍在此处生效。
/// 源码守卫（UX37）只能扫到调用点里的直接写法，看不到"先把文本存进变量再传给显示层"的间接形态，
/// 所以上面那条权威防线仍然要靠调用点自觉。
/// </para>
/// </remarks>
public static class DisplayLayerHelper
{
    /// <summary>
    /// 显示层文本长度上限，超出部分截断并以省略号结尾
    /// </summary>
    public const int MaxTextLength = 300;

    /// <summary>
    /// Toast 最小停留时间（毫秒），与透传前固定的 5 秒一致
    /// </summary>
    /// <remarks>
    /// <see cref="BD.Common.Enums.ToastLength"/> 的 Short(2000) / Long(3500) 都比透传前的固定 5 秒短，
    /// 因此显示层把停留时间抬到不低于该下限；显式传入的更长时长仍然生效。
    /// 代价是 Short 与 Long 在显示层不再有区别。
    /// </remarks>
    public const int MinDurationMilliseconds = 5000;

    const string ellipsis = "…";
    const string redactedDirectory = "…";

    static readonly char[] pathSeparators = { '/', '\\' };

    /// <summary>
    /// 堆栈帧行：<c>at [修饰符/返回类型...] 命名空间.类型.方法(参数) [in 路径:line N]</c>
    /// </summary>
    /// <remarks>
    /// 标识符允许 <c>&lt;Module&gt;</c>、<c>&lt;&lt;Main&gt;$&gt;g__Local|0_1</c> 这类编译器生成的名字，
    /// 允许多个泛型实参（<c>ForWorker[TLocal,TInt]</c>、<c>ThreeArgs[T1,T2,T3]</c>），
    /// 并允许 <c>at async Task Foo.Bar()</c> 这种带修饰符与返回类型的形态；
    /// 最后一个标识符必须紧跟 <c>(</c>（真实帧从不带空格），
    /// 避免把 <c>at Home (please check the cable)</c>、<c>at Home, (please check the cable)</c>
    /// 这类非堆栈英文提示整条删掉。
    /// </remarks>
    static readonly Regex stackFrameRegex = new(@"^(?:--->\s*)?at\s+(?:[A-Za-z_<][A-Za-z0-9_.<>\[\]`+\-$|,]*\s+)*[A-Za-z_<][A-Za-z0-9_.<>\[\]`+\-$|,]*\(", RegexOptions.Compiled);
    /// <summary>
    /// 堆栈分隔行：<c>--- End of stack trace ---</c>、<c>--- End of inner exception stack trace ---</c>
    /// 与异常跨越 <c>ExceptionDispatchInfo</c> 重抛 / <c>Task.Run</c> 续体时的
    /// <c>--- End of stack trace from previous location ---</c>
    /// </summary>
    static readonly Regex stackTraceEndRegex = new(@"^---\s*End of (?:inner exception )?stack trace(?: from previous location)?\s*---$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex frameSourceRegex = new(@"^in\s+\S+:line\s+\d+$", RegexOptions.Compiled);
    static readonly Regex memberNameErrorRegex = new(@"^[A-Za-z_][A-Za-z0-9_.<>\[\]`+\-]*\s+Error$", RegexOptions.Compiled);
    static readonly Regex innerExceptionMarkerRegex = new(@"^--->\s*", RegexOptions.Compiled);
    static readonly Regex exceptionTypePrefixRegex = new(@"^[A-Za-z_][A-Za-z0-9_.]*Exception\s*:\s*", RegexOptions.Compiled);
    static readonly Regex windowsPathRegex = new(@"(?:(?<=['""])(?:[A-Za-z]:[\\/]|\\\\)[^'""\r\n]*|(?<![A-Za-z0-9_])(?:[A-Za-z]:[\\/]|\\\\)[^\s'""<>|]*)", RegexOptions.Compiled);
    static readonly Regex posixPathRegex = new(@"(?:(?<=['""])/(?:[^'""/\r\n]+/)+[^'""\r\n]*|(?<![\w:/\\])/(?:[^\s'""<>/\\]+/)+[^\s'""<>/\\]*)", RegexOptions.Compiled);

    /// <summary>
    /// 在展示前消毒文本，完整详情仍应写入日志
    /// </summary>
    /// <param name="text">原始文本</param>
    /// <param name="maxLength">长度上限</param>
    /// <returns>
    /// 消毒后的文本；输入为 <see langword="null"/> 或空字符串时返回空字符串，
    /// 非空输入必定返回非空文本（消毒不会让提示消失）
    /// </returns>
    public static string SanitizeText(string? text, int maxLength = MaxTextLength)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        return Truncate(SanitizeCore(text), maxLength);
    }

    /// <summary>
    /// 把毫秒时长换算为通知的过期时间
    /// </summary>
    /// <param name="duration">毫秒时长，<see langword="null"/> 表示沿用默认时长</param>
    /// <returns>
    /// <see langword="null"/> 表示沿用 <c>Notification</c> 的默认时长（5 秒）；
    /// <see cref="TimeSpan.Zero"/> 表示不自动关闭（非正数时长同样按此处理，避免 <c>Task.Delay</c> 抛异常）；
    /// 其余时长不低于 <see cref="MinDurationMilliseconds"/>，显式传入的更长时长仍然生效
    /// </returns>
    public static TimeSpan? ToExpiration(int? duration) => duration switch
    {
        null => null,
        <= 0 => TimeSpan.Zero,
        _ => TimeSpan.FromMilliseconds(Math.Max(duration.Value, MinDurationMilliseconds)),
    };

    static string SanitizeCore(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var kept = new List<string>(lines.Length);
        var changed = false;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (IsStackTraceLine(trimmed))
            {
                changed = true;
                continue;
            }

            var stripped = StripExceptionTypePrefix(trimmed);
            if (stripped.Length == 0)
            {
                // 空白行与只剩异常类型名的行没有可展示内容
                changed |= trimmed.Length != 0;
                continue;
            }

            changed |= !string.Equals(stripped, trimmed, StringComparison.Ordinal);
            kept.Add(stripped);
        }

        // Log.LogAndShowCore 在调用方没有传 msg 时会把 "{memberName} Error" 写成首行
        if (kept.Count > 1 && memberNameErrorRegex.IsMatch(kept[0]))
        {
            kept.RemoveAt(0);
            changed = true;
        }

        var result = changed ? string.Join("\n", kept) : text;

        // 消毒不得把非空输入变成空文本，否则 Toast 会静默消失、确认类对话框会被当成取消
        if (result.Length == 0)
            result = GetFallbackText(text, lines);

        return RedactPaths(result);
    }

    /// <summary>
    /// 消毒结果为空时的兜底：优先保留第一条不是堆栈帧的行（异常类型 + 消息那一行），
    /// 全部行都是帧时保留第一行（路径仍会脱敏），完整原文仍由调用方写入日志
    /// </summary>
    static string GetFallbackText(string text, string[] lines)
    {
        string? firstNonEmpty = null;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
                continue;

            firstNonEmpty ??= trimmed;
            if (!IsStackTraceLine(trimmed))
                return trimmed;
        }

        return firstNonEmpty ?? text;
    }

    static bool IsStackTraceLine(string trimmed)
        => stackFrameRegex.IsMatch(trimmed)
        || stackTraceEndRegex.IsMatch(trimmed)
        || frameSourceRegex.IsMatch(trimmed);

    static string StripExceptionTypePrefix(string trimmed)
        => exceptionTypePrefixRegex.Replace(innerExceptionMarkerRegex.Replace(trimmed, string.Empty), string.Empty);

    static string RedactPaths(string text)
        => posixPathRegex.Replace(windowsPathRegex.Replace(text, RedactPath), RedactPath);

    /// <summary>
    /// 只保留文件名，目录部分替换为省略号，保留用户可行动的信息同时不外泄内部路径
    /// </summary>
    static string RedactPath(Match match)
    {
        var value = match.Value;
        var index = value.LastIndexOfAny(pathSeparators);
        if (index < 0 || index == value.Length - 1)
            return redactedDirectory;

        return $"{redactedDirectory}{value[index]}{value[(index + 1)..]}";
    }

    static string Truncate(string text, int maxLength)
    {
        if (maxLength <= 0 || text.Length <= maxLength)
            return text;

        // 不截断代理对
        var length = char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength;
        return $"{text[..length].TrimEnd()}{ellipsis}";
    }
}