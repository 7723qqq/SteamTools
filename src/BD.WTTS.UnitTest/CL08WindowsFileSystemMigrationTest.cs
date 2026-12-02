#if WINDOWS
namespace BD.WTTS.UnitTest;

/// <summary>
/// 安装版数据库文件迁移回归测试
/// </summary>
/// <remarks>
/// <c>WindowsFileSystem.InitFileSystemByInstallVersion</c> 会把旧目录上的数据库文件复制到新目录。
/// 原来的实现用 <c>File.Copy</c> 复制 <c>-shm</c> / <c>-wal</c>，这两个文件只在数据库连接打开时存在，
/// 缺失时 <c>File.Copy</c> 抛 <see cref="FileNotFoundException"/>，而启动流程只捕获
/// <see cref="UnauthorizedAccessException"/>，于是整个启动失败。
/// </remarks>
public sealed class CL08WindowsFileSystemMigrationTest
{
    static readonly string[] dbFiles = new[]
    {
        "application.dbf",
        "application.dbf-shm",
        "application.dbf-wal",
    };

    static string CreateTempDir(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), "wtts-cl08-" + name + "-" + Guid.NewGuid().ToStringN());
        Directory.CreateDirectory(path);
        return path;
    }

    [Test]
    public void MissingWalAndShmFilesDoNotAbortMigration()
    {
        var oldDir = CreateTempDir("old");
        var newDir = CreateTempDir("new");
        try
        {
            File.WriteAllBytes(Path.Combine(oldDir, dbFiles[0]), new byte[] { 1, 2, 3, 4 });

            WindowsFileSystem.MigrateDbFiles(oldDir, newDir, dbFiles, isPrivilegedProcess: false);

            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(newDir, dbFiles[0])), Is.True, "主数据库文件应被复制");
                Assert.That(File.ReadAllBytes(Path.Combine(newDir, dbFiles[0])), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
                Assert.That(File.Exists(Path.Combine(newDir, dbFiles[0]) + "_hash.tmp"), Is.True, "应记录 Hash");
            });
        }
        finally
        {
            DeleteDir(oldDir);
            DeleteDir(newDir);
        }
    }

    [Test]
    public void AuxiliaryFilesAreCopiedWhenPresent()
    {
        var oldDir = CreateTempDir("old");
        var newDir = CreateTempDir("new");
        try
        {
            foreach (var item in dbFiles)
                File.WriteAllBytes(Path.Combine(oldDir, item), new byte[] { 9 });

            WindowsFileSystem.MigrateDbFiles(oldDir, newDir, dbFiles, isPrivilegedProcess: false);

            Assert.Multiple(() =>
            {
                foreach (var item in dbFiles)
                    Assert.That(File.Exists(Path.Combine(newDir, item)), Is.True, item);
            });
        }
        finally
        {
            DeleteDir(oldDir);
            DeleteDir(newDir);
        }
    }

    [Test]
    public void PrivilegedProcessRemovesOldFilesAfterVerifiedCopy()
    {
        var oldDir = CreateTempDir("old");
        var newDir = CreateTempDir("new");
        try
        {
            File.WriteAllBytes(Path.Combine(oldDir, dbFiles[0]), new byte[] { 1, 2, 3, 4 });
            WindowsFileSystem.MigrateDbFiles(oldDir, newDir, dbFiles, isPrivilegedProcess: false);

            WindowsFileSystem.MigrateDbFiles(oldDir, newDir, dbFiles, isPrivilegedProcess: true);

            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(oldDir, dbFiles[0])), Is.False, "校验通过后应删除旧文件");
                Assert.That(File.Exists(Path.Combine(newDir, dbFiles[0])), Is.True);
                Assert.That(File.Exists(Path.Combine(newDir, dbFiles[0]) + "_hash.tmp"), Is.False);
            });
        }
        finally
        {
            DeleteDir(oldDir);
            DeleteDir(newDir);
        }
    }

    /// <summary>
    /// Hash 文件存在但目标库缺失（上次复制被中断）：删掉陈旧标记后重做复制，迁移完成而不是永久卡住
    /// </summary>
    [Test]
    public void StaleHashFileWithMissingDestinationRedoesCopy()
    {
        var oldDir = CreateTempDir("old");
        var newDir = CreateTempDir("new");
        try
        {
            File.WriteAllBytes(Path.Combine(oldDir, dbFiles[0]), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(oldDir, dbFiles[2]), new byte[] { 7 });
            // 上次复制在写完 Hash 之后中断，目标库没有落地
            File.WriteAllBytes(Path.Combine(newDir, dbFiles[0]) + "_hash.tmp", new byte[] { 0 });

            WindowsFileSystem.MigrateDbFiles(oldDir, newDir, dbFiles, isPrivilegedProcess: true);

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllBytes(Path.Combine(newDir, dbFiles[0])), Is.EqualTo(new byte[] { 1, 2, 3, 4 }), "应重做复制");
                Assert.That(File.Exists(Path.Combine(newDir, dbFiles[2])), Is.True, "附属文件也应补齐");
                Assert.That(File.Exists(Path.Combine(oldDir, dbFiles[0])), Is.False, "校验通过后旧文件应删除");
                Assert.That(File.Exists(Path.Combine(newDir, dbFiles[0]) + "_hash.tmp"), Is.False);
            });
        }
        finally
        {
            DeleteDir(oldDir);
            DeleteDir(newDir);
        }
    }

    /// <summary>
    /// 目标库存在但与记录的 Hash 不一致（例如应用已在新目录建了库）：不能删除旧文件，也不能覆盖新目录上的库
    /// </summary>
    [Test]
    public void MismatchedDestinationKeepsOldFiles()
    {
        var oldDir = CreateTempDir("old");
        var newDir = CreateTempDir("new");
        try
        {
            File.WriteAllBytes(Path.Combine(oldDir, dbFiles[0]), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(newDir, dbFiles[0]), new byte[] { 9, 9 });
            File.WriteAllBytes(Path.Combine(newDir, dbFiles[0]) + "_hash.tmp", new byte[] { 0 });

            WindowsFileSystem.MigrateDbFiles(oldDir, newDir, dbFiles, isPrivilegedProcess: true);

            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(oldDir, dbFiles[0])), Is.True, "旧文件必须保留");
                Assert.That(File.ReadAllBytes(Path.Combine(newDir, dbFiles[0])), Is.EqualTo(new byte[] { 9, 9 }), "不能覆盖新目录上的库");
            });
        }
        finally
        {
            DeleteDir(oldDir);
            DeleteDir(newDir);
        }
    }

    [Test]
    public void ExistingDestinationIsNotOverwritten()
    {
        var oldDir = CreateTempDir("old");
        var newDir = CreateTempDir("new");
        try
        {
            File.WriteAllBytes(Path.Combine(oldDir, dbFiles[0]), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(newDir, dbFiles[0]), new byte[] { 2, 2 });
            File.WriteAllBytes(Path.Combine(oldDir, dbFiles[2]), new byte[] { 3 });

            WindowsFileSystem.MigrateDbFiles(oldDir, newDir, dbFiles, isPrivilegedProcess: false);

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllBytes(Path.Combine(newDir, dbFiles[0])), Is.EqualTo(new byte[] { 2, 2 }));
                Assert.That(File.Exists(Path.Combine(newDir, dbFiles[2])), Is.False, "已迁移过时不应再复制附属文件");
            });
        }
        finally
        {
            DeleteDir(oldDir);
            DeleteDir(newDir);
        }
    }

    static void DeleteDir(string path)
    {
        try
        {
            Directory.Delete(path, true);
        }
        catch
        {
        }
    }
}
#endif
