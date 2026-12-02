// 链接进来的 ICertificateManager.cs 需要 MemoryPack 命名空间
global using MemoryPack;

using BD.WTTS.Services;
using Moq;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 根证书管理回归测试
/// </summary>
public sealed class RP01CertificateManagerTest
{
    [Test]
    public void IsRootCertificateInstalledRereadsTheCertificateWhenPackableIsDefault()
    {
        var certificateManager = new Mock<ICertificateManager>();
        certificateManager.Setup(x => x.GetCerFilePathGeneratedWhenNoFileExists()).Returns("ca.cer");
        var platformService = new Mock<IPCPlatformService>();

        var result = ICertificateManager.Constants.IsRootCertificateInstalled(
            certificateManager.Object, platformService.Object, default);

        // 证书数据为默认值时必须重新读取，否则证书已安装并受信任也会误报未安装
        certificateManager.Verify(x => x.RootCertificatePackable, Times.Once);
        Assert.That(result, Is.False, "重新读取后仍无证书数据时应返回未安装");
    }

    [Test]
    public void IsRootCertificateInstalledReturnsFalseWhenTheCertificateFileCannotBeGenerated()
    {
        var certificateManager = new Mock<ICertificateManager>();
        certificateManager.Setup(x => x.GetCerFilePathGeneratedWhenNoFileExists()).Returns((string?)null);
        var platformService = new Mock<IPCPlatformService>();

        var result = ICertificateManager.Constants.IsRootCertificateInstalled(
            certificateManager.Object, platformService.Object, default);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.False);
            certificateManager.Verify(x => x.RootCertificatePackable, Times.Never);
        });
    }

    [Test]
    public void GetRootCertificatePackableDoesNotThrowForInvalidData()
    {
        var certificateManager = new Mock<ICertificateManager>();
        certificateManager.Setup(x => x.RootCertificatePackable).Returns(new byte[] { 1, 2, 3 });

        // 反序列化失败必须被吞掉，否则证书状态查询会因为损坏的缓存数据而抛异常
        Assert.DoesNotThrow(() => ICertificateManager.Constants.GetRootCertificatePackable(certificateManager.Object));
    }

    [Test]
    public void GetRootCertificatePackableReturnsDefaultWhenThereIsNoData()
    {
        var certificateManager = new Mock<ICertificateManager>();
        certificateManager.Setup(x => x.RootCertificatePackable).Returns((byte[]?)null);

        var packable = ICertificateManager.Constants.GetRootCertificatePackable(certificateManager.Object);

        Assert.That(EqualityComparer<X509CertificatePackable>.Default.Equals(packable, default), Is.True);
    }
}
