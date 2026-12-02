namespace BD.WTTS.UnitTest;

/// <summary>
/// CL05 回归测试：根证书迁移不得丢失文件
/// </summary>
/// <remarks>
/// 证书文件丢失后 <c>ICertificateManager</c> 会生成并安装新的根证书，
/// 旧根证书会残留在系统信任库中且 <c>DeleteRootCertificate()</c> 再也无法卸载它。
/// </remarks>
public sealed class CL05MigrationsCertificateTest
{
    static readonly string[] certFileNames =
    [
        "SteamTools.Certificate.cer",
        "SteamTools.Certificate.pfx",
    ];

    [Test]
    public void MovesCertificatesAndRemovesSources()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var (certFiles, certNewFiles) = CreateLayout(root);

            Migrations.MoveCertificateFiles(certFiles, certNewFiles);

            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(certNewFiles[0]), Is.True);
                Assert.That(File.Exists(certNewFiles[1]), Is.True);
                Assert.That(File.Exists(certFiles[0]), Is.False);
                Assert.That(File.Exists(certFiles[1]), Is.False);
            });
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Test]
    public void RemovesSourceOnlyWhenTheDestinationExists()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var (certFiles, certNewFiles) = CreateLayout(root);
            // 目标文件已存在时 File.Move 失败，此时目标已有有效副本，源文件属于残留可以删除
            Directory.CreateDirectory(Path.GetDirectoryName(certNewFiles[0])!);
            File.WriteAllText(certNewFiles[0], "new");

            Migrations.MoveCertificateFiles(certFiles, certNewFiles);

            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(certFiles[0]), Is.False);
                Assert.That(File.ReadAllText(certNewFiles[0]), Is.EqualTo("new"));
                Assert.That(File.Exists(certFiles[1]), Is.False);
                Assert.That(File.ReadAllText(certNewFiles[1]), Is.EqualTo("old"));
            });
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Test]
    public void KeepsSourcesWhenOneSourceIsMissing()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var (certFiles, certNewFiles) = CreateLayout(root);
            File.Delete(certFiles[1]);

            Migrations.MoveCertificateFiles(certFiles, certNewFiles);

            Assert.Multiple(() =>
            {
                // 源文件不完整时不迁移也不删除，否则会丢失仅存的证书
                Assert.That(File.Exists(certFiles[0]), Is.True);
                Assert.That(File.Exists(certNewFiles[0]), Is.False);
                Assert.That(File.Exists(certNewFiles[1]), Is.False);
            });
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Test]
    public void KeepsSourceWhenTheMoveFailed()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var (certFiles, certNewFiles) = CreateLayout(root);
            // 目标位置被目录占用，File.Move 失败且目标文件不存在，源文件必须保留
            Directory.CreateDirectory(certNewFiles[0]);

            Migrations.MoveCertificateFiles(certFiles, certNewFiles);

            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(certFiles[0]), Is.True);
                Assert.That(File.Exists(certFiles[1]), Is.False);
                Assert.That(File.Exists(certNewFiles[1]), Is.True);
            });
        }
        finally
        {
            root.Delete(true);
        }
    }

    static (string[] CertFiles, string[] CertNewFiles) CreateLayout(DirectoryInfo root)
    {
        var certFiles = certFileNames.Select(x => Path.Combine(root.FullName, x)).ToArray();
        var certNewFiles = certFileNames
            .Select(x => Path.Combine(root.FullName, "Plugins", "Accelerator", x))
            .ToArray();
        foreach (var certFile in certFiles)
            File.WriteAllText(certFile, "old");
        return (certFiles, certNewFiles);
    }
}
