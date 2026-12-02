namespace BD.WTTS;

/// <summary>
/// 账号名称（用户输入）会被用作登录缓存目录名，此处提供路径安全校验，
/// 避免账号名把缓存目录或删除操作指向应用数据目录之外。
/// </summary>
public static class AccountNameHelper
{
    /// <summary>
    /// 登录缓存目录下保留的文件名，不能用作账号名
    /// </summary>
    const string ReservedIdsFileName = "ids.json";

    /// <summary>
    /// 账号名必须是单个安全的目录名片段：
    /// 不允许为空、路径分隔符、根路径、"." / ".."、非法字符以及会被 Win32 截断的结尾空格或句点。
    /// </summary>
    public static bool IsSafeAccountName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        // 目录名不能与缓存目录下的 ids.json 同名，否则写入 reg.json 等文件时会把文件当目录使用
        if (string.Equals(name, ReservedIdsFileName, StringComparison.OrdinalIgnoreCase))
            return false;

        // 分隔符与盘符/备用数据流冒号一律拒绝，避免 Path.Combine 结果逃逸出缓存目录
        if (name.AsSpan().IndexOfAny('/', '\\', ':') >= 0)
            return false;

        if (name is "." or "..")
            return false;

        if (Path.IsPathRooted(name))
            return false;

        // 仅允许单个路径片段
        if (!string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
            return false;

        if (name.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;

        // Win32 会忽略结尾的空格与句点，这会让两个不同的账号名指向同一个目录
        if (name.EndsWith(' ') || name.EndsWith('.'))
            return false;

        return true;
    }

    /// <summary>
    /// 获取账号登录缓存目录，账号名不安全时返回 false
    /// </summary>
    public static bool TryGetAccountCachePath(string? cacheRoot, string? name, out string cachePath)
    {
        cachePath = string.Empty;
        if (string.IsNullOrEmpty(cacheRoot) || !IsSafeAccountName(name))
            return false;

        var path = Path.Combine(cacheRoot, name!);

        // 二次校验：结果必须仍位于缓存根目录之下
        var root = Path.GetFullPath(cacheRoot);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
            root += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return false;

        cachePath = path;
        return true;
    }
}
