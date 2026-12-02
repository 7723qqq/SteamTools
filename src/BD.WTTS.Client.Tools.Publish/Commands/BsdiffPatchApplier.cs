using BsDiff;
using MemoryPack;
using System.IO.Compression;
using BD.WTTS.Client.Tools.Publish.Models;

namespace BD.WTTS.Client.Tools.Publish.Commands;

/// <summary>
/// 应用 bsdiff 补丁包
/// </summary>
static class BsdiffPatchApplier
{
    /// <summary>
    /// 应用补丁
    /// </summary>
    /// <param name="applyPath">旧版本目录</param>
    /// <param name="saveFilePath">补丁后的输出目录</param>
    /// <param name="patchPath">补丁包路径</param>
    internal static async System.Threading.Tasks.Task Apply(string applyPath, string saveFilePath, string patchPath)
    {
        if (!File.Exists(patchPath))
        {
            Console.WriteLine("PatchPath not exists");
            return;
        }

        if (!Directory.Exists(applyPath))
        {
            Console.WriteLine("ApplyPath not exists");
            return;
        }
        Dictionary<string, PatchBundleInfo?>? dic;
        await using (var fileStream = File.OpenRead(patchPath))
        await using (var jsonData = new BrotliStream(fileStream, CompressionMode.Decompress))
        {
            dic = await MemoryPackSerializer.DeserializeAsync<Dictionary<string, PatchBundleInfo?>>(jsonData);
        }
        if (dic is null)
        {
            Console.WriteLine("Patch Error");
            return;
        }
        if (Directory.Exists(saveFilePath))
        {
            Directory.Delete(saveFilePath, recursive: true);
        }
        Directory.CreateDirectory(saveFilePath);
        CopyDirectory(applyPath, saveFilePath);
        foreach (var item in dic)
        {
            if (item.Value is null)
            {
                // 值为 null 表示该文件在新版本中已删除，必须从补丁结果中移除
                var removedFilePath = Path.Combine(saveFilePath, item.Key);
                if (File.Exists(removedFilePath))
                    File.Delete(removedFilePath);
                continue;
            }

            PatchBundleInfo info = item.Value;
            if (info.PatchData is null)
                continue;

            var fileInfo = new FileInfo(Path.Combine(saveFilePath, item.Key));
            if (!(fileInfo.Directory?.Exists ?? false))
                fileInfo.Directory?.Create();
            if (info.IsFullOrPatch)
            {
                File.WriteAllBytes(fileInfo.FullName, info.PatchData);
            }
            else
            {
                using var oldFile = File.OpenRead(Path.Combine(applyPath, item.Key));
                // 旧文件已被复制到输出目录，必须截断后再写入补丁结果
                using var saveFile = File.Create(fileInfo.FullName);
                BinaryPatch.Apply(oldFile, () => new MemoryStream(info.PatchData), saveFile);
            }
        }
        Console.WriteLine("ApplyPatch OK");
    }

    /// <summary>
    /// 复制目录下的文件
    /// </summary>
    /// <param name="sourceDir"></param>
    /// <param name="targetDir"></param>
    /// <exception cref="DirectoryNotFoundException"></exception>
    internal static void CopyDirectory(string sourceDir, string targetDir)
    {
        DirectoryInfo dir = new DirectoryInfo(sourceDir);
        DirectoryInfo[] dirs = dir.GetDirectories();

        // If the source directory does not exist, throw an exception.
        if (!dir.Exists)
        {
            throw new DirectoryNotFoundException($"Source directory does not exist or could not be found: {sourceDir}");
        }

        // If the destination directory does not exist, create it.
        if (!Directory.Exists(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        // Get the files in the directory and copy them to the new location.
        FileInfo[] files = dir.GetFiles();
        foreach (FileInfo file in files)
        {
            string tempPath = Path.Combine(targetDir, file.Name);
            file.CopyTo(tempPath, false);
        }

        // If copying subdirectories, copy them and their contents to the new location.
        foreach (DirectoryInfo subdir in dirs)
        {
            string tempPath = Path.Combine(targetDir, subdir.Name);
            CopyDirectory(subdir.FullName, tempPath);
        }
    }
}
