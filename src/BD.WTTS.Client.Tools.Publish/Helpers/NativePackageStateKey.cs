using System.Security.Cryptography;
using System.Text;

namespace BD.WTTS.Client.Tools.Publish.Helpers;

/// <summary>
/// Native AOT 载荷清单(package-state)的状态键
/// </summary>
static class NativePackageStateKey
{
    /// <summary>
    /// 计算与 build/publish-native.ps1 的 Get-PackageStatePath 一致的状态键
    /// </summary>
    /// <remarks>
    /// Windows 的路径不区分大小写，只有大小写不同的写法必须得到同一个键，所以需要大写化；
    /// Linux 与 macOS 的路径区分大小写，大写化会把不同的目录合并成同一个键，
    /// 因此只有 win- 开头的 RID 才大写化。
    /// </remarks>
    internal static string Compute(string directory, string runtimeIdentifier)
    {
        var canonical = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (runtimeIdentifier.StartsWith("win-", StringComparison.OrdinalIgnoreCase))
            canonical = canonical.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
