#if WINDOWS
// ReSharper disable once CheckNamespace
namespace BD.WTTS.UnitTest;

/// <summary>
/// CL06 客户端平台服务缺陷修复的回归测试
/// </summary>
public sealed class CL06PlatformServiceTest
{
    [Test]
    public void GetWallerpaperImagePathReadsTheCurrentWallpaper()
    {
        var platformService = new WindowsPlatformServiceImpl();

        // 修复前 SPI_GETDESKWALLPAPER 的缓冲区传入 IntPtr.Zero，调用必定失败并始终返回 null
        var path = platformService.GetWallerpaperImagePath();

        Assert.That(path, Is.Not.Null);
        if (!string.IsNullOrEmpty(path))
        {
            // 缓冲区按 UTF-16 解码，路径必须真实存在
            Assert.That(File.Exists(path), Is.True, $"wallpaper path not exists: {path}");
        }
    }

    [Test]
    public void ResetWallerpaperKeepsTheCurrentWallpaper()
    {
        var platformService = new WindowsPlatformServiceImpl();

        var before = platformService.GetWallerpaperImagePath();
        if (string.IsNullOrEmpty(before))
            Assert.Ignore("当前桌面未设置图片壁纸，无法验证重新应用壁纸的行为");

        // 修复前会以空指针调用 SPI_SETDESKWALLPAPER，导致桌面壁纸被清除
        platformService.ResetWallerpaper();

        var after = platformService.GetWallerpaperImagePath();
        Assert.That(after, Is.EqualTo(before));
    }

    [Test]
    public void GetFontsReturnsInstalledFontFamilyNames()
    {
        var platformService = new WindowsPlatformServiceImpl();

        // InstalledFontCollection 在读取字体名称后立即释放，名称读取必须在此之前完成
        var fonts = platformService.GetFonts();

        Assert.That(fonts, Is.Not.Empty);
        Assert.That(fonts.All(x => !string.IsNullOrEmpty(x.Key)), Is.True);
    }

    [Test]
    public void QueryFullProcessImageNameReturnsTheCurrentProcessPath()
    {
        using var process = Process.GetCurrentProcess();

        // 修复前 OpenProcess 的句柄未释放，且未检查调用结果
        var path = Interop.Kernel32.QueryFullProcessImageName(process);

        Assert.That(path, Is.Not.Null);
        Assert.That(File.Exists(path), Is.True, $"process image path not exists: {path}");
    }
}
#endif
