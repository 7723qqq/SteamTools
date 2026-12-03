using BD.WTTS.Services;
using BD.WTTS.Services.Implementation;
using Microsoft.Extensions.DependencyInjection;

namespace BD.WTTS.UnitTest;

/// <summary>
/// <see cref="HostsFileServiceImpl.ResetFile"/> 返回值的回归测试（UX23 #22）
/// </summary>
/// <remarks>
/// <para>
/// 旧实现在所有分支的最后都 <c>return true</c>：用户取消、提权进程写入失败、写入抛异常时
/// 调用方都会得到「成功」，界面因此把失败报告成成功。
/// </para>
/// <para>
/// 这里只覆盖提权进程分支（非主进程）：该分支不弹对话框，可以确定性地构造写入失败。
/// </para>
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class UX23HostsResetFileTest
{
    /// <summary>
    /// 仅重写 <see cref="IPlatformService.HostsFilePath"/> 的最小平台服务实现，避免触碰真实 hosts 文件
    /// </summary>
    sealed class TempHostsPlatformService(string hostsFilePath) : IPlatformService
    {
        public string HostsFilePath => hostsFilePath;

        public bool? IsLightOrDarkTheme => null;

        public void SetLightOrDarkThemeFollowingSystem(bool enable) { }

#if WINDOWS
        public void GetMoveMouseDownWindow(Action<NativeWindowModel> action) { }

        public void BeautifyTheWindow(nint hWnd) { }

        public void BorderlessWindow(NativeWindowModel window) { }

        public void MaximizeWindow(NativeWindowModel window) { }

        public void NormalWindow(NativeWindowModel window) { }

        public void ShowWindow(NativeWindowModel window) { }

        public void HideWindow(NativeWindowModel window) { }

        public void ToWallerpaperWindow(NativeWindowModel window) { }

        public string? GetWallerpaperImagePath() => null;

        public void ResetWallerpaper() { }

        public void SetParentWindow(IntPtr source, IntPtr dest) { }

        public void SetActiveWindow(NativeWindowModel window) { }

        public void SetWindowPenetrate(IntPtr dest) { }

        public IntPtr SetDesktopBackgroundToWindow(IntPtr dest, int width, int height) => IntPtr.Zero;

        public void BackgroundUpdate(IntPtr dest, int width, int height) { }

        public void ReleaseBackground(IntPtr dest) { }
#endif
    }

    /// <summary>
    /// <see cref="Startup"/> 的构造函数会把自己写入静态 instance 字段，
    /// 而 <see cref="HostsFileServiceImpl"/> 需要读取 <c>Startup.Instance.IsMainProcess</c>。
    /// 未调用 <c>GetCommandLineArgs</c> 时 <c>IsMainProcess</c> 保持默认的 false，即提权进程分支。
    /// </summary>
    sealed class NonMainProcessStartup : Startup
    {
        public NonMainProcessStartup() : base([])
        {
        }

        protected override void ConfigureDemandServices(IServiceCollection services) { }

        protected override void ConfigureRequiredServices(IServiceCollection services) { }

        protected override void StartUIApplication() { }

        protected override ActiveUserRecordDTO GetActiveUserRecord() => default!;
    }

    string tempDirectory = string.Empty;

    [OneTimeSetUp]
    public void OneTimeSetUp() => CL07TestServices.EnsureConfigured();

    [SetUp]
    public void SetUp()
    {
        _ = new NonMainProcessStartup();
        tempDirectory = Path.Combine(Path.GetTempPath(), "ux23-hosts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, true);
        }
        catch (IOException)
        {
        }
    }

    [Test]
    public async Task ResetFileReturnsTrueWhenTheDefaultContentIsWritten()
    {
        var hostsFilePath = Path.Combine(tempDirectory, "hosts");
        using var service = new HostsFileServiceImpl(new TempHostsPlatformService(hostsFilePath));

        Assert.That(await service.ResetFile(), Is.True);
        Assert.That(File.Exists(hostsFilePath), Is.True);
    }

    [Test]
    public async Task ResetFileReturnsFalseWhenTheHostsFileCannotBeWritten()
    {
        // HostsFilePath 指向一个已存在的目录，写入默认内容必然失败
        using var service = new HostsFileServiceImpl(new TempHostsPlatformService(tempDirectory));

        Assert.That(await service.ResetFile(), Is.False,
            "写入失败时不能再返回 true，否则调用方会把失败报告成成功");
    }
}
