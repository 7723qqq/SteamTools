using BD.WTTS;
using System.Runtime;

namespace BD.WTTS.Client.Tools.Publish.Helpers;

/// <summary>
/// 发布包(压缩包/安装包)的输出路径
/// </summary>
static class PublishPackagePath
{
    /// <summary>
    /// 获取发布包的文件名
    /// </summary>
    /// <remarks>
    /// <paramref name="directoryPath"/> 是发布目录的绝对路径，文件名里只能出现目录名本身：
    /// 整条路径参与拼接时 <see cref="Path.Combine(string, string, string)"/> 会因为它是绝对路径而直接返回它，
    /// 父目录里的 '-' 被替换成 '_' 之后就成了一个不存在的目录。
    /// </remarks>
    internal static string GetFileName(string directoryPath, DeploymentMode deploymentMode, string fileEx)
    {
        var name = Path.GetFileName(directoryPath
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Replace("-", "_");
        if (name.Contains("osx_")) name = name.Replace("osx_", "macos_");
        var version = AssemblyInfo.Version;
        var fileName = deploymentMode switch
        {
            DeploymentMode.SCD =>
                $"{AssemblyInfo.Trademark.Replace(" ", "_")}_with_runtime_v{version}_{name}{fileEx}",
            DeploymentMode.FDE =>
                $"{AssemblyInfo.Trademark.Replace(" ", "_")}_v{version}_{name}{fileEx}",
            _ => throw new ArgumentOutOfRangeException(nameof(deploymentMode), deploymentMode, null),
        };
        return fileName;
    }

    /// <summary>
    /// 获取发布包的输出路径，压缩包与安装包都放在发布目录的上级目录
    /// </summary>
    internal static string GetPackPath(string directoryPath, DeploymentMode deploymentMode, string fileEx)
    {
        var fileName = GetFileName(directoryPath, deploymentMode, fileEx);
        var packPath = deploymentMode switch
        {
            DeploymentMode.SCD => Path.Combine(directoryPath, "..", fileName),
            DeploymentMode.FDE => Path.Combine(directoryPath, "..", "..", fileName),
            _ => throw new ArgumentOutOfRangeException(nameof(deploymentMode), deploymentMode, null),
        };
        return packPath;
    }
}
