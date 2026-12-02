namespace BD.WTTS.Client.Tools.Publish.Helpers;

/// <summary>
/// 从发布目录名中解析发布时间戳
/// </summary>
/// <remarks>
/// 发布目录名形如 <c>[Release] Steam++_v2.9.0_win_x64_231203_1234567890123</c>，
/// 最后两段分别是日期 <c>yyMMdd</c> 与时间 <c>HHmmssfffffff</c>。
/// </remarks>
static class PublishTimestampResolver
{
    /// <summary>
    /// 尝试解析目录名中的时间戳，解析失败时返回 <see langword="false"/>
    /// </summary>
    internal static bool TryParse(string? directoryName, out string timestamp)
    {
        timestamp = string.Empty;
        if (string.IsNullOrWhiteSpace(directoryName))
            return false;
        var segments = directoryName.Split('_');
        if (segments.Length <= 2)
            return false;
        var date = segments[^2];
        var time = segments[^1];
        if (string.IsNullOrWhiteSpace(date) || string.IsNullOrWhiteSpace(time))
            return false;
        if (!ulong.TryParse(date, out _) || !ulong.TryParse(time, out _))
            return false;
        // 保留原始文本，日期或时间以 0 开头时不能被解析后的数值替换掉
        timestamp = $"{date}_{time}";
        return true;
    }

    /// <summary>
    /// 取时间戳最新的目录名，没有可解析的目录名时返回 <see langword="null"/>
    /// </summary>
    /// <remarks>
    /// 先比较日期再比较时间：跨天时时间分量更大的旧日期不应当被当成最新。
    /// </remarks>
    internal static string? GetLatest(IEnumerable<string?> directoryNames)
    {
        string? latest = null;
        foreach (var directoryName in directoryNames)
        {
            if (!TryParse(directoryName, out var timestamp))
                continue;
            if (latest is null || Compare(timestamp, latest) > 0)
                latest = timestamp;
        }
        return latest;
    }

    static int Compare(string left, string right)
    {
        var leftSegments = left.Split('_');
        var rightSegments = right.Split('_');
        var date = ulong.Parse(leftSegments[0]).CompareTo(ulong.Parse(rightSegments[0]));
        return date != 0 ? date : ulong.Parse(leftSegments[1]).CompareTo(ulong.Parse(rightSegments[1]));
    }
}
