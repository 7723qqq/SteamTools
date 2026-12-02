// 链接进来的 ICertificateManager.cs 需要 MemoryPack 命名空间
global using MemoryPack;

using BD.WTTS.Services;
using Moq;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 根证书管理回归测试
/// </summary>
/// <remarks>
/// <b>覆盖范围限制</b>：测试工程只定义了 <c>UNIT_TEST</c>，没有定义 <c>APP_REVERSE_PROXY</c>，
/// 因此链接进来的 <c>ICertificateManager.cs</c> 编译的是 <c>#else</c> 分支
/// （IPC <c>byte[]</c> + MemoryPack 反序列化）。生产环境（<c>APP_REVERSE_PROXY</c>）走的
/// <c>certificateManager is CertificateManagerImpl impl ? impl.RootCertificatePackable : default</c>
/// 安全转换分支<b>没有被本测试覆盖</b>，它只由 <c>dotnet build</c> 的编译验证保证。
/// </remarks>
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
        // 注意：这里覆盖的是 #else 分支(IPC byte[] + MemoryPack)，不是生产的 APP_REVERSE_PROXY 分支
        Assert.DoesNotThrow(() => ICertificateManager.Constants.GetRootCertificatePackable(certificateManager.Object));
    }

    [Test]
    public void GetRootCertificatePackableReturnsDefaultWhenThereIsNoData()
    {
        // 同上，只覆盖 #else 分支
        var certificateManager = new Mock<ICertificateManager>();
        certificateManager.Setup(x => x.RootCertificatePackable).Returns((byte[]?)null);

        var packable = ICertificateManager.Constants.GetRootCertificatePackable(certificateManager.Object);

        Assert.That(EqualityComparer<X509CertificatePackable>.Default.Equals(packable, default), Is.True);
    }
}
