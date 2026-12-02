using BD.WTTS.Services;
using BD.WTTS.Services.Implementation;
using Microsoft.Extensions.DependencyInjection;

namespace BD.WTTS.UnitTest;

/// <summary>
/// hosts 文件服务的回归测试
/// </summary>
/// <remarks>
/// <para>
/// <see cref="HostsFileServiceImpl.HandleHosts(bool, IReadOnlyDictionary{string, string}?)"/> 会把
/// 被标记区接管的原始行写进 <c># Steam++ Backup Start</c> 区域，并记录行号（<c>#{行号} {原始行}</c>），
/// 以便之后从标记区移除该域名时按原位置恢复。
/// </para>
/// <para>
/// 备份区中「域名仍在标记区内」的条目此前被写成不带行号前缀的原始行，
/// 结果是：它变成一条未注释的生效记录，并且下一次解析时被当作备份区内的无效行丢弃，
/// 原始 hosts 记录就此丢失。
/// </para>
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class CL07HostsFileServiceTest
{
    /// <summary>
    /// 仅重写 <see cref="IPlatformService.HostsFilePath"/> 的最小平台服务实现，
    /// 避免测试触碰真实的系统 hosts 文件。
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
    /// <see cref="Startup"/> 的构造函数会把自己写入静态 <c>instance</c> 字段，
    /// 而 <see cref="HostsFileServiceImpl"/> 需要读取 <c>Startup.Instance.IsMainProcess</c>
    /// 才能决定是否走 IPC。这里构造一个非主进程实例让本地文件路径生效。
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
    string hostsFilePath = string.Empty;

    [OneTimeSetUp]
    public void OneTimeSetUp() => CL07TestServices.EnsureConfigured();

    [SetUp]
    public void SetUp()
    {
        _ = new NonMainProcessStartup();
        tempDirectory = Path.Combine(Path.GetTempPath(), "cl07-hosts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        hostsFilePath = Path.Combine(tempDirectory, "hosts");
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

    HostsFileServiceImpl CreateService() => new(new TempHostsPlatformService(hostsFilePath));

    /// <summary>
    /// 备份区已存在记录时，移除其中一个域名应成功，且被移除域名的原始行必须保留。
    /// </summary>
    [Test]
    public async Task RemoveHostsKeepsOriginalLineOfRemovedDomain()
    {
        File.WriteAllText(hostsFilePath, "1.1.1.1 a.com\n2.2.2.2 b.com\n");

        // 第一次更新：a.com 与 b.com 都被写入标记区，原行进入备份区。
        using (var service = CreateService())
        {
            var update = await service.UpdateHosts(new Dictionary<string, string>
            {
                ["a.com"] = "9.9.9.9",
                ["b.com"] = "8.8.8.8",
            });

            Assert.That(update.ResultType, Is.EqualTo(OperationResultType.Success), update.Message);
        }

        var afterUpdate = await File.ReadAllTextAsync(hostsFilePath);
        Assert.That(afterUpdate, Does.Contain(HostsFileServiceImpl.MarkStart));
        Assert.That(afterUpdate, Does.Contain(HostsFileServiceImpl.BackupMarkStart));

        // 移除 a.com：此时 b.com 仍在标记区，备份区仍有 a.com 与 b.com 两条记录。
        using (var service = CreateService())
        {
            var remove = await service.RemoveHosts("a.com");

            Assert.That(remove.ResultType, Is.EqualTo(OperationResultType.Success), remove.Message);
        }

        var afterRemove = await File.ReadAllTextAsync(hostsFilePath);
        Assert.That(afterRemove, Does.Contain("8.8.8.8 b.com"), "标记区应保留未移除的 b.com");
        Assert.That(afterRemove, Does.Not.Contain("9.9.9.9 a.com"), "已移除的 a.com 不应留在标记区");
        // 被移除的 a.com 原始行必须仍能从备份区恢复。
        Assert.That(afterRemove, Does.Contain("1.1.1.1 a.com"), "a.com 的原始行应保留在备份区");
    }

    /// <summary>
    /// 备份区中仍在标记区内的域名，原始行必须保留 <c>#{行号}</c> 前缀，
    /// 否则下一次解析会把它当作备份区内的无效行直接丢弃。
    /// </summary>
    [Test]
    public async Task BackupRegionKeepsLineNumberPrefixForEntriesStillInMarkRegion()
    {
        File.WriteAllText(hostsFilePath, "1.1.1.1 a.com\n2.2.2.2 b.com\n");

        using (var service = CreateService())
        {
            var update = await service.UpdateHosts(new Dictionary<string, string>
            {
                ["a.com"] = "9.9.9.9",
                ["b.com"] = "8.8.8.8",
            });
            Assert.That(update.ResultType, Is.EqualTo(OperationResultType.Success), update.Message);
        }

        using (var service = CreateService())
        {
            var remove = await service.RemoveHosts("a.com");
            Assert.That(remove.ResultType, Is.EqualTo(OperationResultType.Success), remove.Message);
        }

        var content = await File.ReadAllTextAsync(hostsFilePath);

        // b.com 仍在标记区，其备份行必须保持可解析的 #{行号} 形式。
        Assert.That(content, Does.Match(@"#[0-9]+ 2\.2\.2\.2 b\.com"),
            $"备份区应保留 b.com 的行号前缀，实际内容:\n{content}");

        // 再次解析时 b.com 的备份行必须仍然能被识别。
        using (var service = CreateService())
        {
            var remove = await service.RemoveHosts("b.com");
            Assert.That(remove.ResultType, Is.EqualTo(OperationResultType.Success), remove.Message);
        }

        var afterSecondRemove = await File.ReadAllTextAsync(hostsFilePath);
        Assert.That(afterSecondRemove, Does.Contain("2.2.2.2 b.com"),
            $"b.com 的原始行在移除后应被恢复，实际内容:\n{afterSecondRemove}");
    }
}
