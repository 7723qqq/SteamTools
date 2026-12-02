using BD.WTTS.Client.Tools.Publish.Commands;
using BD.WTTS.Client.Tools.Publish.Models;
using BsDiff;
using MemoryPack;
using System.IO.Compression;
using System.Text;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 应用 bsdiff 补丁包的回归测试
/// </summary>
public sealed class PB14BsdiffPatchApplierTest
{
    static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pb14-bs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    static async Task WritePatchBundle(string patchPath, Dictionary<string, PatchBundleInfo?> changeList)
    {
        using var fileStream = File.Create(patchPath);
        using var brotliStream = new BrotliStream(fileStream, CompressionLevel.SmallestSize);
        await MemoryPackSerializer.SerializeAsync(typeof(Dictionary<string, PatchBundleInfo?>), brotliStream, changeList);
    }

    /// <summary>
    /// 补丁包中值为 null 的条目表示该文件在新版本中已删除，必须从补丁结果中移除
    /// </summary>
    [Test]
    public async Task RemovedFilesAreDeletedFromThePatchedOutput()
    {
        var root = CreateTempDirectory();
        try
        {
            var applyPath = Path.Combine(root, "old");
            var saveFilePath = Path.Combine(root, "new");
            Directory.CreateDirectory(applyPath);
            File.WriteAllText(Path.Combine(applyPath, "keep.txt"), "old keep");
            File.WriteAllText(Path.Combine(applyPath, "removed.txt"), "should be deleted");
            Directory.CreateDirectory(Path.Combine(applyPath, "modules"));
            File.WriteAllText(Path.Combine(applyPath, "modules", "removed.dll"), "should be deleted too");

            var patchPath = Path.Combine(root, "patch.dat");
            await WritePatchBundle(patchPath, new Dictionary<string, PatchBundleInfo?>
            {
                ["keep.txt"] = new()
                {
                    SHA384 = "keep",
                    IsFullOrPatch = true,
                    PatchData = Encoding.UTF8.GetBytes("new keep"),
                },
                ["removed.txt"] = null,
                ["modules/removed.dll"] = null,
            });

            await BsdiffPatchApplier.Apply(applyPath, saveFilePath, patchPath);

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(saveFilePath, "keep.txt")), Is.EqualTo("new keep"));
                Assert.That(File.Exists(Path.Combine(saveFilePath, "removed.txt")), Is.False);
                Assert.That(File.Exists(Path.Combine(saveFilePath, "modules", "removed.dll")), Is.False);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// 增量补丁写入输出目录时必须截断旧文件，否则新内容比旧内容短时会残留旧数据
    /// </summary>
    [Test]
    public async Task PatchedFileIsTruncatedToTheNewContent()
    {
        var root = CreateTempDirectory();
        try
        {
            var applyPath = Path.Combine(root, "old");
            var saveFilePath = Path.Combine(root, "new");
            Directory.CreateDirectory(applyPath);
            var oldBytes = Encoding.UTF8.GetBytes(new string('A', 4096));
            var newBytes = Encoding.UTF8.GetBytes("short new content");
            File.WriteAllBytes(Path.Combine(applyPath, "big.bin"), oldBytes);

            using var patchStream = new MemoryStream();
            BinaryPatch.Create(oldBytes, newBytes, patchStream);

            var patchPath = Path.Combine(root, "patch.dat");
            await WritePatchBundle(patchPath, new Dictionary<string, PatchBundleInfo?>
            {
                ["big.bin"] = new()
                {
                    SHA384 = "big",
                    IsFullOrPatch = false,
                    PatchData = patchStream.ToArray(),
                },
            });

            await BsdiffPatchApplier.Apply(applyPath, saveFilePath, patchPath);

            Assert.That(File.ReadAllBytes(Path.Combine(saveFilePath, "big.bin")), Is.EqualTo(newBytes));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// 补丁包中新增的文件按全量数据写入，并创建缺失的子目录
    /// </summary>
    [Test]
    public async Task NewFileFromTheBundleIsWrittenWithItsDirectory()
    {
        var root = CreateTempDirectory();
        try
        {
            var applyPath = Path.Combine(root, "old");
            var saveFilePath = Path.Combine(root, "new");
            Directory.CreateDirectory(applyPath);
            File.WriteAllText(Path.Combine(applyPath, "keep.txt"), "keep");

            var patchPath = Path.Combine(root, "patch.dat");
            await WritePatchBundle(patchPath, new Dictionary<string, PatchBundleInfo?>
            {
                ["modules/Accelerator/new.dll"] = new()
                {
                    SHA384 = "new",
                    IsFullOrPatch = true,
                    PatchData = Encoding.UTF8.GetBytes("new assembly"),
                },
            });

            await BsdiffPatchApplier.Apply(applyPath, saveFilePath, patchPath);

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(saveFilePath, "keep.txt")), Is.EqualTo("keep"));
                Assert.That(File.ReadAllText(Path.Combine(saveFilePath, "modules", "Accelerator", "new.dll")), Is.EqualTo("new assembly"));
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// 补丁包或旧版本目录不存在时不能抛异常，也不能删除已有的输出目录
    /// </summary>
    [Test]
    public async Task MissingPatchOrSourceDirectoryIsReportedWithoutTouchingTheOutput()
    {
        var root = CreateTempDirectory();
        try
        {
            var applyPath = Path.Combine(root, "old");
            var saveFilePath = Path.Combine(root, "new");
            Directory.CreateDirectory(applyPath);
            Directory.CreateDirectory(saveFilePath);
            File.WriteAllText(Path.Combine(saveFilePath, "existing.txt"), "existing");

            await BsdiffPatchApplier.Apply(applyPath, saveFilePath, Path.Combine(root, "missing.dat"));
            await BsdiffPatchApplier.Apply(Path.Combine(root, "missing"), saveFilePath, Path.Combine(root, "missing.dat"));

            Assert.That(File.ReadAllText(Path.Combine(saveFilePath, "existing.txt")), Is.EqualTo("existing"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
