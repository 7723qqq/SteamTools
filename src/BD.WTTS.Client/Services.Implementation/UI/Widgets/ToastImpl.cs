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
/// </remarks>
public static class DisplayLayerHelper
{
    /// <summary>
    /// 显示层文本长度上限，超出部分截断并以省略号结尾
    /// </summary>
    public const int MaxTextLength = 300;

    const string ellipsis = "…";
    const string redactedDirectory = "…";

    static readonly char[] pathSeparators = { '/', '\\' };

    static readonly Regex stackFrameRegex = new(@"^(?:--->\s*)?at\s+[A-Za-z_][A-Za-z0-9_.<>\[\]`+\-]*\s*\(", RegexOptions.Compiled);
    static readonly Regex stackTraceEndRegex = new(@"^---\s*End of (?:inner exception )?stack trace\s*---$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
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
    /// <returns>消毒后的文本，原始文本为空或消毒后没有可展示内容时返回空字符串</returns>
    public static string SanitizeText(string? text, int maxLength = MaxTextLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        return Truncate(SanitizeCore(text), maxLength);
    }

    /// <summary>
    /// 把毫秒时长换算为通知的过期时间
    /// </summary>
    /// <param name="duration">毫秒时长，<see langword="null"/> 表示沿用默认时长</param>
    /// <returns>
    /// <see langword="null"/> 表示沿用 <c>Notification</c> 的默认时长；
    /// <see cref="TimeSpan.Zero"/> 表示不自动关闭（非正数时长同样按此处理，避免 <c>Task.Delay</c> 抛异常）
    /// </returns>
    public static TimeSpan? ToExpiration(int? duration) => duration switch
    {
        null => null,
        <= 0 => TimeSpan.Zero,
        _ => TimeSpan.FromMilliseconds(duration.Value),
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
        return RedactPaths(result);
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