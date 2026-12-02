using BD.WTTS;

namespace BD.WTTS.Client.Tools.Publish.Helpers;

/// <summary>
/// 计算发布产物的文件哈希值
/// </summary>
static class PublishFileHashHelper
{
    /// <summary>
    /// 计算指定文件的 SHA256 与 SHA384 值
    /// </summary>
    /// <remarks>
    /// <see cref="Hashs.String.SHA256(Stream)"/> 从流的当前位置读到结尾，不会把位置重置回开头，
    /// 所以同一个流连续计算多个哈希值时，第二个哈希值是空数据的哈希值而不是文件的哈希值。
    /// </remarks>
    internal static (string SHA256, string SHA384) ComputeFileHashes(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var sha384 = Hashs.String.SHA384(stream);
        stream.Position = 0;
        var sha256 = Hashs.String.SHA256(stream);
        return (sha256, sha384);
    }
}
