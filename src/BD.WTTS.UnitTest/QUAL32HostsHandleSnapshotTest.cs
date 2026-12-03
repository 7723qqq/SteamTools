using BD.WTTS.Services;
using BD.WTTS.Services.Implementation;
using Microsoft.Extensions.DependencyInjection;

namespace BD.WTTS.UnitTest;

/// <summary>
/// <see cref="HostsFileServiceImpl"/> 写入路径的快照测试（QUAL32）
/// </summary>
/// <remarks>
/// <para>
/// 本任务要把 236 行的 <c>HandleHosts</c> 拆成若干小方法。拆分必须逐字节保持输出，
/// 因此这里把每个场景的完整文件内容冻结成黄金值：标记区、备份区、行号前缀、
/// 恢复顺序、重复项与 V1 兼容行的处理都被固定下来。
/// </para>
/// <para>
/// 黄金值里包含几处「看起来不直观但确实是现有行为」的细节，抽取时不得顺手修正：
/// <list type="bullet">
/// <item>被 <c>skip</c> 的行会让 <c>line_num</c> 回退，因此备份区里连续被接管的行都写成 <c>#1</c>；</item>
/// <item>恢复时 <c>GetLineIndex</c> 命中第 0 行，备份行被插到文件最前面；</item>
/// <item>重复域名行按原样写出，V1 格式行（<c>#Steam++</c>）整行丢弃。</item>
/// </list>
/// </para>
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class QUAL32HostsHandleSnapshotTest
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
    /// <see cref="HostsFileServiceImpl"/> 需要读取 <c>Startup.Instance.IsMainProcess</c>，
    /// 未调用 <c>GetCommandLineArgs</c> 时保持 false，即走本地文件路径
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
        tempDirectory = Path.Combine(Path.GetTempPath(), "qual32-hosts-" + Guid.NewGuid().ToString("N"));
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
    /// 生产代码用 <see cref="StringBuilder.AppendLine()"/> 写出内容，因此黄金值也按 <see cref="Environment.NewLine"/> 拼接
    /// </summary>
    static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines) + Environment.NewLine;

    static void AssertContent(string hostsFilePath, string expected)
    {
        var actual = File.ReadAllText(hostsFilePath);
        Assert.That(actual, Is.EqualTo(expected), $"实际内容:\n{actual.Replace("\r", "\\r").Replace("\n", "\\n\n")}");
    }

    [Test]
    public async Task UpdateOnPlainFileMovesOriginalLinesIntoTheBackupRegion()
    {
        File.WriteAllText(hostsFilePath, Lines("1.1.1.1 a.com", "2.2.2.2 b.com"));

        using (var service = CreateService())
        {
            var result = await service.UpdateHosts(new Dictionary<string, string>
            {
                ["a.com"] = "9.9.9.9",
                ["b.com"] = "8.8.8.8",
            });
            Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
        }

        AssertContent(hostsFilePath, Lines(
            "",
            "# Steam++ Start",
            "9.9.9.9 a.com",
            "8.8.8.8 b.com",
            "# Steam++ End",
            "",
            "# Steam++ Backup Start",
            // 两行都被 skip，line_num 回退到 1，因此两条备份记录的行号都是 1
            "#1 1.1.1.1 a.com",
            "#1 2.2.2.2 b.com",
            "# Steam++ Backup End"));
    }

    [Test]
    public async Task RemoveRestoresTheOriginalLineAndKeepsTheOtherDomainInTheMarkRegion()
    {
        File.WriteAllText(hostsFilePath, Lines("1.1.1.1 a.com", "2.2.2.2 b.com"));

        using (var service = CreateService())
        {
            Assert.That((await service.UpdateHosts(new Dictionary<string, string>
            {
                ["a.com"] = "9.9.9.9",
                ["b.com"] = "8.8.8.8",
            })).ResultType, Is.EqualTo(OperationResultType.Success));
        }

        using (var service = CreateService())
        {
            var result = await service.RemoveHosts("a.com");
            Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
        }

        AssertContent(hostsFilePath, Lines(
            "1.1.1.1 a.com",
            "",
            "# Steam++ Start",
            "8.8.8.8 b.com",
            "# Steam++ End",
            "",
            "# Steam++ Backup Start",
            "#1 2.2.2.2 b.com",
            "# Steam++ Backup End"));
    }

    [Test]
    public async Task RemoveHostsByTagRestoresTheBackupLineInFrontOfTheKeptLines()
    {
        File.WriteAllText(hostsFilePath, Lines(
            "1.1.1.1 a.com",
            "",
            "# Steam++ Start",
            "8.8.8.8 b.com",
            "# Steam++ End",
            "",
            "# Steam++ Backup Start",
            "#1 2.2.2.2 b.com",
            "# Steam++ Backup End"));

        using (var service = CreateService())
        {
            var result = await service.RemoveHostsByTag();
            Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
        }

        // 备份行的 line_num 为 1，GetLineIndex(0) 命中文件开头，因此被插到最前面
        AssertContent(hostsFilePath, Lines("2.2.2.2 b.com", "1.1.1.1 a.com"));
    }

    [Test]
    public async Task CommentsBlankLinesDuplicatesAndV1LinesKeepTheirCurrentHandling()
    {
        File.WriteAllText(hostsFilePath, Lines(
            "# comment line",
            "1.1.1.1 a.com",
            "",
            "2.2.2.2 b.com # trailing comment",
            "3.3.3.3 a.com",
            "1.2.3.4 c.com #Steam++"));

        using (var service = CreateService())
        {
            var result = await service.UpdateHosts(new Dictionary<string, string>
            {
                ["c.com"] = "5.5.5.5",
            });
            Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
        }

        // 注释行与带尾注释的行原样保留；重复域名行原样写出；
        // V1 格式行整行丢弃，因此 c.com 没有备份记录，备份区也不会生成
        AssertContent(hostsFilePath, Lines(
            "# comment line",
            "1.1.1.1 a.com",
            "",
            "2.2.2.2 b.com # trailing comment",
            "3.3.3.3 a.com",
            "",
            "# Steam++ Start",
            "5.5.5.5 c.com",
            "# Steam++ End"));
    }

    [Test]
    public async Task DuplicateMarkBacksUpTheFileAndRetriesOnTheDefaultContent()
    {
        const string original = "# Steam++ Start\n1.1.1.1 a.com\n# Steam++ End\n# Steam++ Start\n2.2.2.2 b.com\n# Steam++ End\n";
        File.WriteAllText(hostsFilePath, original);

        using (var service = CreateService())
        {
            var result = await service.UpdateHosts(new Dictionary<string, string>
            {
                ["a.com"] = "9.9.9.9",
            });
            Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
        }

        Assert.That(File.Exists(hostsFilePath + ".spp.bak"), Is.True, "标记重复时必须先备份原文件");
        Assert.That(File.ReadAllText(hostsFilePath + ".spp.bak"), Is.EqualTo(original));

        // 重试发生在被清空的文件上
        AssertContent(hostsFilePath, Lines(
            "",
            "# Steam++ Start",
            "9.9.9.9 a.com",
            "# Steam++ End"));
    }

    [Test]
    public async Task UpdatingInsideAnExistingMarkRegionKeepsTheLeadingBlankLine()
    {
        File.WriteAllText(hostsFilePath, Lines(
            "",
            "# Steam++ Start",
            "9.9.9.9 a.com",
            "8.8.8.8 b.com",
            "# Steam++ End"));

        using (var service = CreateService())
        {
            var result = await service.UpdateHosts(new Dictionary<string, string>
            {
                ["a.com"] = "7.7.7.7",
            });
            Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
        }

        AssertContent(hostsFilePath, Lines(
            "",
            "# Steam++ Start",
            "7.7.7.7 a.com",
            "8.8.8.8 b.com",
            "# Steam++ End"));
    }

    [Test]
    public async Task RemovingAnUnknownDomainLeavesTheFileUnchanged()
    {
        var expected = Lines(
            "",
            "# Steam++ Start",
            "7.7.7.7 a.com",
            "8.8.8.8 b.com",
            "# Steam++ End");
        File.WriteAllText(hostsFilePath, expected);

        using (var service = CreateService())
        {
            var result = await service.RemoveHosts("zzz.com");
            Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
        }

        AssertContent(hostsFilePath, expected);
    }

    [Test]
    public async Task MissingHostsFileIsCreatedBeforeTheUpdateIsApplied()
    {
        using (var service = CreateService())
        {
            var result = await service.UpdateHosts(new Dictionary<string, string>
            {
                ["a.com"] = "9.9.9.9",
            });
            Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
        }

        AssertContent(hostsFilePath, Lines(
            "",
            "# Steam++ Start",
            "9.9.9.9 a.com",
            "# Steam++ End"));
    }

    [Test]
    public async Task ReadOnlyFileIsWrittenAndTheReadOnlyAttributeIsRestored()
    {
        File.WriteAllText(hostsFilePath, Lines("1.1.1.1 a.com"));
        File.SetAttributes(hostsFilePath, FileAttributes.ReadOnly);

        try
        {
            using (var service = CreateService())
            {
                var result = await service.UpdateHosts(new Dictionary<string, string>
                {
                    ["a.com"] = "9.9.9.9",
                });
                Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
            }

            AssertContent(hostsFilePath, Lines(
                "",
                "# Steam++ Start",
                "9.9.9.9 a.com",
                "# Steam++ End",
                "",
                "# Steam++ Backup Start",
                "#1 1.1.1.1 a.com",
                "# Steam++ Backup End"));
            Assert.That(File.GetAttributes(hostsFilePath).HasFlag(FileAttributes.ReadOnly), Is.True,
                "写入前被去掉的只读属性必须恢复");
        }
        finally
        {
            File.SetAttributes(hostsFilePath, FileAttributes.Normal);
        }
    }

    [Test]
    public void ReadHostsAllLinesKeepsTheLastValueOfADuplicatedDomainAndDropsV1Lines()
    {
        File.WriteAllText(hostsFilePath, Lines(
            "# comment",
            "1.1.1.1 a.com",
            "2.2.2.2 b.com # note",
            "3.3.3.3 a.com",
            "1.2.3.4 c.com #Steam++"));

        using var service = CreateService();
        var result = service.ReadHostsAllLines();

        Assert.That(result.ResultType, Is.EqualTo(OperationResultType.Success), result.Message);
        Assert.That(result.AppendData, Is.Not.Null);
        Assert.That(
            result.AppendData!.Select(x => $"{x.ip}={x.domain}"),
            Is.EqualTo(new[] { "3.3.3.3=a.com", "2.2.2.2=b.com" }));
    }
}
