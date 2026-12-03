using BD.WTTS.Models;
using BD.WTTS.Models.Abstractions;
using BD.WTTS.Services;
using BD.WTTS.Services.Implementation;
using Microsoft.Extensions.Options;
using Moq;
using System.Runtime.Devices;
using System.Runtime.InteropServices;
using FailCode = BD.WTTS.Enums.AppUpdateFailCode;
using AppResources = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.UnitTest;

/// <summary>
/// <see cref="AppUpdateServiceBaseImpl.DownloadUpdate"/> 的行为测试（QUAL32）
/// </summary>
/// <remarks>
/// <para>
/// <c>DownloadUpdate</c> 是 234 行的 <c>async void</c>，拆分时最容易丢的是 M23 的几条修复：
/// 取消令牌贯穿下载、取消不算失败、失败不再自动打开浏览器、下载中重复触发不会卡死界面。
/// 这里用可确定完成的假客户端把每条分支跑一遍。
/// </para>
/// <para>
/// <c>async void</c> 在所有 <c>await</c> 都已完成的假任务上会同步跑完，
/// 因此每个用例结束时方法体已经执行完毕，无需轮询。
/// </para>
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class QUAL32AppUpdateDownloadTest
{
    sealed class RecordingToast : IToast
    {
        public List<(ToastIcon icon, string text)> Calls { get; } = new();

        public void Show(ToastIcon icon, string text, int? duration = null) => Calls.Add((icon, text));

        public void Show(ToastIcon icon, string text, ToastLength duration) => Calls.Add((icon, text));

        public IEnumerable<string> Texts => Calls.Select(x => x.text);
    }

    sealed class TestApiRsp : ApiRspBase
    {
        public TestApiRsp(bool success) => Code = success ? ApiRspCode.OK : ApiRspCode.BadRequest;
    }

    sealed class TestAppUpdateService : AppUpdateServiceBaseImpl
    {
        public TestAppUpdateService(
            IApplication application,
            INotificationService notification,
            IToast toast,
            IMicroServiceClient client,
            IOptions<AppSettings> options)
            : base(application, notification, toast, client, options)
        {
        }

        public bool SupportedDistribution { get; set; } = true;

        public override bool IsSupportedServerDistribution => SupportedDistribution;

        protected override bool HasActiveWindow() => true;

        public int OpenInAppStoreCount { get; private set; }

        protected override void OpenInAppStore() => OpenInAppStoreCount++;

        public List<(string value, bool isIncrement, CloudFileType downloadType)> OverwriteCalls { get; } = new();

        protected override void OverwriteUpgrade(string value, bool isIncrement, CloudFileType downloadType = default)
            => OverwriteCalls.Add((value, isIncrement, downloadType));

        public void StartDownload() => DownloadUpdate();

        public void Cancel() => CancelUpdate();

        public void SetNewVersionInfo(AppVersionDTO? value) => NewVersionInfo = value;

        /// <summary>
        /// 模拟 <c>StartUpdate</c> 已经把界面置为「更新中」，用来验证 finally 是否复位
        /// </summary>
        public void SetUpdating() => IsNotStartUpdateing = false;
    }

    const string DownloadUrl = "https://example.invalid/pack.7z";

    static readonly byte[] PackContent = "qual32-fake-update-pack"u8.ToArray();

    string packCacheDirectory = string.Empty;
    string packFilePath = string.Empty;
    string cacheFilePath = string.Empty;
    readonly List<string> createdFiles = new();

    static readonly string fileSystemRoot =
        Path.Combine(Path.GetTempPath(), "qual32-update-fs-" + Guid.NewGuid().ToString("N"));

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        CL07TestServices.EnsureConfigured();
        // 更新包缓存目录来自 IOPath.CacheDirectory；测试进程里它尚未初始化，
        // 这里指向临时目录，避免在用户真实缓存目录里创建 UpgradePackages
        Directory.CreateDirectory(fileSystemRoot);
        IOPath.InitFileSystem(
            () => Path.Combine(fileSystemRoot, "AppData"),
            () => Path.Combine(fileSystemRoot, "Cache"));
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        try
        {
            if (Directory.Exists(fileSystemRoot))
                Directory.Delete(fileSystemRoot, true);
        }
        catch (IOException)
        {
        }
    }

    [SetUp]
    public void SetUp()
    {
        packCacheDirectory = Path.Combine(IOPath.CacheDirectory, IAppUpdateService.PackDirName);
        Directory.CreateDirectory(packCacheDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var file in createdFiles)
        {
            try
            {
                if (File.Exists(file))
                    File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
        createdFiles.Clear();
    }

    /// <summary>
    /// 与 <c>IAppUpdateService.GetPackName</c> / <c>GetPackCacheDirPath</c> 相同的路径推导
    /// </summary>
    void UsePackName(AppVersionDTO newVersionInfo)
    {
        packFilePath = Path.Combine(packCacheDirectory,
            $"{newVersionInfo.Version}@{Hashs.String.Crc32(newVersionInfo.Id.ToByteArray())}");
        cacheFilePath = packFilePath + FileEx.DownloadCache;
        createdFiles.Add(packFilePath);
        createdFiles.Add(cacheFilePath);
    }

    static AppVersionDTO CreateNewVersionInfo(string? sha256 = null, Action<AppVersionDTO>? configure = null)
    {
        var download = new AppVersionDTODownload
        {
            DownloadType = CloudFileType.SevenZip,
            SHA256 = sha256 ?? Hashs.String.SHA256(PackContent),
            Length = PackContent.Length,
            DownloadUrl = DownloadUrl,
            DownloadChannelType = UpdateChannelType.GitHub,
        };
        var info = new AppVersionDTO
        {
            Id = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            Version = "9.9.9.9",
            ReleaseNote = "note",
            Platform = Platform.Windows,
            SupportedAbis = ArchitectureFlags.X64,
            Downloads = new List<AppVersionDTODownload> { download },
        };
        configure?.Invoke(info);
        return info;
    }

    Mock<IMicroServiceClient> lastClient = null!;

    TestAppUpdateService CreateService(
        RecordingToast toast,
        Func<string, string, CancellationToken, Task<IApiRsp>>? onDownload = null)
    {
        var client = lastClient = new Mock<IMicroServiceClient>();
        client.Setup(x => x.Download(
                It.IsAny<bool>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<IProgress<float>?>(),
                It.IsAny<CancellationToken>()))
            .Returns<bool, string, string, IProgress<float>?, CancellationToken>(
                (_, requestUri, cachePath, _, token) =>
                    onDownload?.Invoke(requestUri, cachePath, token)
                        ?? Task.FromResult<IApiRsp>(new TestApiRsp(false)));

        return new TestAppUpdateService(
            Mock.Of<IApplication>(),
            Mock.Of<INotificationService>(),
            toast,
            client.Object,
            Options.Create(new AppSettings()));
    }

    [Test]
    public void DisableAutomateUpdateOpensTheAppStoreWithoutDownloading()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast);
        var info = CreateNewVersionInfo(configure: x => x.DisableAutomateUpdate = true);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(1));
            Assert.That(toast.Calls, Is.Empty);
            Assert.That(service.IsNotStartUpdateing, Is.True);
        });
        lastClient.Verify(x => x.Download(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IProgress<float>?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public void NoDownloadEntryOpensTheAppStore()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast);
        // 下载项存在但类型既不是 7z 也不是 tar.gz：桌面分支取不到下载项，只能跳应用商店
        service.SetNewVersionInfo(CreateNewVersionInfo(configure: x =>
        {
            x.Downloads![0].DownloadType = CloudFileType.DMG;
        }));

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(1));
            Assert.That(toast.Calls, Is.Empty);
            Assert.That(service.IsNotStartUpdateing, Is.True);
        });
    }

    [Test]
    public void VersionInfoWithoutAnyDownloadEntryDoesNothing()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast);
        // Downloads 为 null 时 newVersionInfo.HasValue() 为 false，整个下载流程被跳过
        service.SetNewVersionInfo(CreateNewVersionInfo(configure: x => x.Downloads = null));

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(0));
            Assert.That(toast.Calls, Is.Empty);
            Assert.That(service.OverwriteCalls, Is.Empty);
            Assert.That(service.IsNotStartUpdateing, Is.True);
        });
    }

    [Test]
    public void UnsupportedDistributionFailsWithoutOpeningTheAppStore()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast);
        service.SupportedDistribution = false;
        service.SetNewVersionInfo(CreateNewVersionInfo());

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            // M23：失败时不再自动打开浏览器
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(0));
            Assert.That(toast.Texts, Is.EqualTo(new[] { FailCode.DownloadUpdateFail.ToString2() }));
            Assert.That(toast.Calls.All(x => x.icon == ToastIcon.Error), Is.True);
            Assert.That(service.IsNotStartUpdateing, Is.True);
            Assert.That(service.ProgressValue, Is.EqualTo(100f));
        });
    }

    [Test]
    public void DownloadFailureShowsTheFailCodeAndDoesNotOpenTheAppStore()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast, (_, _, _) => Task.FromResult<IApiRsp>(new TestApiRsp(false)));
        var info = CreateNewVersionInfo();
        UsePackName(info);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(0));
            Assert.That(toast.Texts, Is.EqualTo(new[] { FailCode.DownloadUpdateFail.ToString2() }));
            Assert.That(service.OverwriteCalls, Is.Empty);
            Assert.That(service.IsNotStartUpdateing, Is.True);
        });
    }

    [Test]
    public void DownloadSuccessWithMatchingHashStartsTheOverwriteUpgrade()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast, (_, cachePath, _) =>
        {
            File.WriteAllBytes(cachePath, PackContent);
            return Task.FromResult<IApiRsp>(new TestApiRsp(true));
        });
        var info = CreateNewVersionInfo();
        UsePackName(info);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(toast.Calls, Is.Empty);
            Assert.That(service.OverwriteCalls, Is.EqualTo(new[]
            {
                (packFilePath, false, CloudFileType.SevenZip),
            }));
            Assert.That(File.Exists(packFilePath), Is.True);
            // 升级已开始，finally 不得把界面复位成「未开始」
            Assert.That(service.IsNotStartUpdateing, Is.False);
        });
    }

    [Test]
    public void DownloadSuccessWithMismatchedHashFailsWithoutUpgrading()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast, (_, cachePath, _) =>
        {
            File.WriteAllBytes(cachePath, "other-content"u8.ToArray());
            return Task.FromResult<IApiRsp>(new TestApiRsp(true));
        });
        var info = CreateNewVersionInfo();
        UsePackName(info);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(toast.Texts, Is.EqualTo(new[] { FailCode.UpdatePackVerificationFail.ToString2() }));
            Assert.That(service.OverwriteCalls, Is.Empty);
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(0));
            Assert.That(service.IsNotStartUpdateing, Is.True);
        });
    }

    [Test]
    public void CachedPackWithValidHashSkipsTheDownloadEntirely()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast);
        var info = CreateNewVersionInfo();
        UsePackName(info);
        File.WriteAllBytes(packFilePath, PackContent);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(toast.Calls, Is.Empty);
            Assert.That(service.OverwriteCalls, Is.EqualTo(new[]
            {
                (packFilePath, false, CloudFileType.SevenZip),
            }));
        });
        lastClient.Verify(x => x.Download(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IProgress<float>?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public void CachedPackWithInvalidHashIsDeletedAndTheDownloadIsRetried()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast, (_, _, _) => Task.FromResult<IApiRsp>(new TestApiRsp(false)));
        var info = CreateNewVersionInfo();
        UsePackName(info);
        File.WriteAllBytes(packFilePath, "stale-content"u8.ToArray());
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(toast.Texts, Is.EqualTo(new[]
            {
                AppResources.UpdatePackCacheHashInvalidDeleteFileTrue,
                FailCode.DownloadUpdateFail.ToString2(),
            }));
            Assert.That(File.Exists(packFilePath), Is.False, "校验失败的缓存包必须删除");
            Assert.That(service.OverwriteCalls, Is.Empty);
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(0));
        });
    }

    [Test]
    public void UserCancelDeletesTheIncompleteCacheFileAndShowsNoError()
    {
        var toast = new RecordingToast();
        TestAppUpdateService? service = null;
        service = CreateService(toast, (_, cachePath, _) =>
        {
            File.WriteAllBytes(cachePath, PackContent);
            // 用户在下载过程中点了取消
            service!.Cancel();
            return Task.FromResult<IApiRsp>(new TestApiRsp(true));
        });
        var info = CreateNewVersionInfo();
        UsePackName(info);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(toast.Calls, Is.Empty, "取消不是失败，不能提示错误");
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(0));
            Assert.That(service.OverwriteCalls, Is.Empty);
            Assert.That(File.Exists(cacheFilePath), Is.False, "未完成的缓存文件必须清理");
            Assert.That(File.Exists(packFilePath), Is.False);
            Assert.That(service.IsNotStartUpdateing, Is.True);
        });
    }

    [Test]
    public void OperationCanceledExceptionIsNotTreatedAsAFailure()
    {
        var toast = new RecordingToast();
        TestAppUpdateService? service = null;
        service = CreateService(toast, (_, _, token) =>
        {
            service!.Cancel();
            throw new OperationCanceledException(token);
        });
        var info = CreateNewVersionInfo();
        UsePackName(info);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(toast.Calls, Is.Empty, "取消不是失败，不能提示错误");
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(0));
            Assert.That(service.OverwriteCalls, Is.Empty);
            Assert.That(service.ProgressValue, Is.EqualTo(100f));
            Assert.That(service.IsNotStartUpdateing, Is.True);
        });
    }

    [Test]
    public void UnknownPlatformFailsWithTheEnumOutOfRangeCode()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast);
        var info = CreateNewVersionInfo(configure: x => x.Platform = (Platform)99);
        UsePackName(info);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(toast.Texts, Is.EqualTo(new[] { FailCode.UpdateEnumOutOfRange.ToString2() }));
            Assert.That(service.OverwriteCalls, Is.Empty);
            Assert.That(service.OpenInAppStoreCount, Is.EqualTo(0));
        });
        lastClient.Verify(x => x.Download(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IProgress<float>?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public void MissingSupportedAbisFailsWithTheEnumOutOfRangeCode()
    {
        var toast = new RecordingToast();
        var service = CreateService(toast);
        var info = CreateNewVersionInfo(configure: x => x.SupportedAbis = 0);
        UsePackName(info);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(toast.Texts, Is.EqualTo(new[] { FailCode.UpdateEnumOutOfRange.ToString2() }));
            Assert.That(service.OverwriteCalls, Is.Empty);
        });
        lastClient.Verify(x => x.Download(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IProgress<float>?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public void DownloadRequestUsesTheUrlFromTheVersionInfo()
    {
        var toast = new RecordingToast();
        string? requestedUri = null;
        string? requestedCachePath = null;
        var service = CreateService(toast, (requestUri, cachePath, _) =>
        {
            requestedUri = requestUri;
            requestedCachePath = cachePath;
            return Task.FromResult<IApiRsp>(new TestApiRsp(false));
        });
        var info = CreateNewVersionInfo();
        UsePackName(info);
        service.SetNewVersionInfo(info);

        service.SetUpdating();
        service.StartDownload();

        Assert.Multiple(() =>
        {
            Assert.That(requestedUri, Is.EqualTo(DownloadUrl));
            Assert.That(requestedCachePath, Is.EqualTo(cacheFilePath));
        });
    }
}
