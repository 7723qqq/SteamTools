using BD.WTTS.Models;
using BD.WTTS.Services;
using BD.WTTS.Services.Implementation;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AppResources = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.UnitTest;

/// <summary>
/// <see cref="BasicPlatformSwitcher.CurrnetUserAdd"/> 的行为测试（QUAL32）
/// </summary>
/// <remarks>
/// <para>
/// <c>CurrnetUserAdd</c> 是 188 行、嵌套 7 层的方法，拆分时最容易改变的是
/// 「哪些分支提前返回、哪些继续循环、哪些文件被写到哪里」。这里用临时目录把
/// 文件 / JSON / JSON_SELECT_FIRST / JSON_SELECT_LAST 四条写入路径以及
/// M22 的几条失败提示都跑一遍。
/// </para>
/// <para>
/// <see cref="PlatformAccount"/> 的构造函数依赖 <c>Ioc</c> 里的插件切换器集合，
/// 这里用 <see cref="RuntimeHelpers.GetUninitializedObject"/> 绕过构造函数，
/// 只设置 <c>CurrnetUserAdd</c> 真正读取的属性。
/// </para>
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class QUAL32BasicPlatformSwitcherTest
{
    sealed class RecordingToast : IToast
    {
        public List<(ToastIcon icon, string text)> Calls { get; } = new();

        public void Show(ToastIcon icon, string text, int? duration = null) => Calls.Add((icon, text));

        public void Show(ToastIcon icon, string text, ToastLength duration) => Calls.Add((icon, text));
    }

    sealed class FakePlatformService : IPlatformService
    {
        public string HostsFilePath => string.Empty;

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

    static readonly string fileSystemRoot =
        Path.Combine(Path.GetTempPath(), "qual32-account-fs-" + Guid.NewGuid().ToString("N"));

    readonly FakePlatformService platformService = new();
    RecordingToast toast = null!;
    string tempDirectory = string.Empty;
    string fullName = string.Empty;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        CL07TestServices.EnsureConfigured();
        // 登录缓存目录来自 Plugin.Instance.AppDataDirectory，测试进程里尚未初始化文件系统
        Directory.CreateDirectory(fileSystemRoot);
        IOPath.InitFileSystem(
            () => Path.Combine(fileSystemRoot, "AppData"),
            () => Path.Combine(fileSystemRoot, "Cache"));
        // PluginBase<TPlugin> 的构造函数会把实例写进静态 Instance。
        // 多个插件程序集里都有 BD.WTTS.Plugins.Plugin，这里按 GameAccount 程序集取类型
        var pluginType = typeof(BasicPlatformSwitcher).Assembly.GetType("BD.WTTS.Plugins.Plugin")!;
        _ = Activator.CreateInstance(pluginType);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        Ioc.Fallback = null;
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
        toast = new RecordingToast();
        Ioc.Fallback = (type, _) => type switch
        {
            _ when type == typeof(IToast) => toast,
            _ when type == typeof(IPlatformService) => platformService,
            _ => null,
        };
        tempDirectory = Path.Combine(Path.GetTempPath(), "qual32-account-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        fullName = "QUAL32-" + Guid.NewGuid().ToString("N");
    }

    [TearDown]
    public void TearDown()
    {
        Ioc.Fallback = null;
        try
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, true);
        }
        catch (IOException)
        {
        }
    }

    static void Set<T>(PlatformAccount account, string propertyName, T value)
        => typeof(PlatformAccount).GetProperty(propertyName)!.SetValue(account, value);

    /// <summary>
    /// 构造一个只带 <c>CurrnetUserAdd</c> 所需属性的平台账号，并按生产行为创建登录缓存根目录
    /// </summary>
    PlatformAccount CreatePlatformAccount(Action<PlatformAccount>? configure = null)
    {
        var account = (PlatformAccount)RuntimeHelpers.GetUninitializedObject(typeof(PlatformAccount));
        Set(account, nameof(PlatformAccount.FullName), fullName);
        Set(account, nameof(PlatformAccount.Platform), ThirdpartyPlatform.GOG);
        Set(account, nameof(PlatformAccount.DefaultExePath), Path.Combine(tempDirectory, "game.exe"));
        Set(account, nameof(PlatformAccount.UniqueIdPath), Path.Combine(tempDirectory, "uniqueid.txt"));
        Set(account, nameof(PlatformAccount.UniqueIdType), UniqueIdType.CREATE_ID_FILE);
        Set(account, nameof(PlatformAccount.IsExitBeforeInteract), false);
        Set(account, nameof(PlatformAccount.AllFilesRequired), false);
        configure?.Invoke(account);
        Directory.CreateDirectory(account.PlatformLoginCache);
        return account;
    }

    BasicPlatformSwitcher CreateSwitcher() => new(platformService);

    static Dictionary<string, string> ReadIds(PlatformAccount account)
        => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(account.IdsJsonPath))!;

    [Test]
    public async Task EmptyUniqueIdPathFailsWithTheAccountFileError()
    {
        var account = CreatePlatformAccount(x => Set(x, nameof(PlatformAccount.UniqueIdPath), string.Empty));

        var result = await CreateSwitcher().CurrnetUserAdd("acc", account);

        Assert.That(result, Is.False);
        Assert.That(toast.Calls, Is.EqualTo(new[]
        {
            (ToastIcon.Error, AppResources.Error_CannotFindAccountFile_.Format(account.FullName)),
        }));
    }

    [Test]
    public async Task UnsafeAccountNameIsRejectedBeforeAnythingIsWritten()
    {
        var account = CreatePlatformAccount(x =>
            Set(x, nameof(PlatformAccount.LoginFiles), new Dictionary<string, string> { ["a"] = "b" }));

        var result = await CreateSwitcher().CurrnetUserAdd("../evil", account);

        Assert.That(result, Is.False);
        Assert.That(toast.Calls, Is.EqualTo(new[]
        {
            (ToastIcon.Error, AppResources.Plugin_IllegalAuthor),
        }));
        Assert.That(File.Exists(account.IdsJsonPath), Is.False);
    }

    [Test]
    public async Task PlatformWithoutLoginFilesFailsWithAWarning()
    {
        var account = CreatePlatformAccount();

        var result = await CreateSwitcher().CurrnetUserAdd("acc", account);

        Assert.That(result, Is.False);
        Assert.That(toast.Calls, Is.EqualTo(new[]
        {
            (ToastIcon.Warning, AppResources.Error_CannotFindAccountFile_.Format(account.FullName)),
        }));
    }

    [Test]
    public async Task FileAndJsonEntriesAreCopiedIntoTheAccountCacheAndIdsAreRecorded()
    {
        var sourceFile = Path.Combine(tempDirectory, "login.dat");
        File.WriteAllText(sourceFile, "login-data");
        var jsonFile = Path.Combine(tempDirectory, "config.json");
        File.WriteAllText(jsonFile, """{"user":{"name":"abc-def"}}""");
        File.WriteAllText(Path.Combine(tempDirectory, "uniqueid.txt"), "fixed-id-123");

        var account = CreatePlatformAccount(x => Set(x, nameof(PlatformAccount.LoginFiles),
            new Dictionary<string, string>
            {
                [sourceFile] = "login.dat",
                [$"JSON::{jsonFile}::$.user.name"] = "user.json",
            }));

        var result = await CreateSwitcher().CurrnetUserAdd("acc", account);

        Assert.That(result, Is.True, string.Join(" | ", toast.Calls.Select(x => x.text)));
        Assert.Multiple(() =>
        {
            var cachePath = Path.Combine(account.PlatformLoginCache, "acc");
            Assert.That(File.ReadAllText(Path.Combine(cachePath, "login.dat")), Is.EqualTo("login-data"));
            // JToken 以 JSON 形式写出，字符串带引号
            Assert.That(File.ReadAllText(Path.Combine(cachePath, "user.json")), Is.EqualTo("\"abc-def\""));
            Assert.That(ReadIds(account), Is.EqualTo(new Dictionary<string, string> { ["fixed-id-123"] = "acc" }));
            // 唯一 Id 不是注册表项时 reg.json 为空，不会被写出
            Assert.That(File.Exists(account.RegJsonPath("acc")), Is.False);
            Assert.That(toast.Calls, Is.Empty);
        });
    }

    [Test]
    public async Task MissingFileIsReportedWhenAllFilesAreRequired()
    {
        var missing = Path.Combine(tempDirectory, "missing.dat");
        File.WriteAllText(Path.Combine(tempDirectory, "uniqueid.txt"), "fixed-id-123");

        var account = CreatePlatformAccount(x =>
        {
            Set(x, nameof(PlatformAccount.AllFilesRequired), true);
            Set(x, nameof(PlatformAccount.LoginFiles), new Dictionary<string, string> { [missing] = "missing.dat" });
        });

        var result = await CreateSwitcher().CurrnetUserAdd("acc", account);

        Assert.That(result, Is.False);
        Assert.That(toast.Calls, Is.EqualTo(new[]
        {
            (ToastIcon.Error, AppResources.Error_CannotFindAccountFile_.Format(missing)),
        }));
        Assert.That(File.Exists(account.IdsJsonPath), Is.False, "提前返回时不得写 ids.json");
    }

    [Test]
    public async Task MissingFileOnlyLogsWhenNotAllFilesAreRequired()
    {
        var missing = Path.Combine(tempDirectory, "missing.dat");
        File.WriteAllText(Path.Combine(tempDirectory, "uniqueid.txt"), "fixed-id-123");

        var account = CreatePlatformAccount(x =>
            Set(x, nameof(PlatformAccount.LoginFiles), new Dictionary<string, string> { [missing] = "missing.dat" }));

        var result = await CreateSwitcher().CurrnetUserAdd("acc", account);

        Assert.That(result, Is.True);
        Assert.That(toast.Calls, Is.Empty);
        Assert.That(ReadIds(account), Is.EqualTo(new Dictionary<string, string> { ["fixed-id-123"] = "acc" }));
    }

    [Test]
    public async Task JsonSelectFirstKeepsTheTextBeforeTheDelimiter()
    {
        var jsonFile = Path.Combine(tempDirectory, "config.json");
        File.WriteAllText(jsonFile, """{"user":{"name":"abc-def"}}""");
        File.WriteAllText(Path.Combine(tempDirectory, "uniqueid.txt"), "fixed-id-123");

        var account = CreatePlatformAccount(x => Set(x, nameof(PlatformAccount.LoginFiles),
            new Dictionary<string, string>
            {
                [$"JSON_SELECT_FIRST-::{jsonFile}::$.user.name"] = "first.json",
            }));

        var result = await CreateSwitcher().CurrnetUserAdd("acc", account);

        Assert.That(result, Is.True);
        var saved = Path.Combine(account.PlatformLoginCache, "acc", "first.json");
        Assert.That(File.ReadAllText(saved), Is.EqualTo("\"abc\""));
    }

    [Test]
    public async Task JsonSelectLastKeepsTheTextAfterTheDelimiter()
    {
        var jsonFile = Path.Combine(tempDirectory, "config.json");
        File.WriteAllText(jsonFile, """{"user":{"name":"abc-def"}}""");
        File.WriteAllText(Path.Combine(tempDirectory, "uniqueid.txt"), "fixed-id-123");

        var account = CreatePlatformAccount(x => Set(x, nameof(PlatformAccount.LoginFiles),
            new Dictionary<string, string>
            {
                [$"JSON_SELECT_LAST-::{jsonFile}::$.user.name"] = "last.json",
            }));

        var result = await CreateSwitcher().CurrnetUserAdd("acc", account);

        Assert.That(result, Is.True);
        var saved = Path.Combine(account.PlatformLoginCache, "acc", "last.json");
        Assert.That(File.ReadAllText(saved), Is.EqualTo("\"def\""));
    }

    [Test]
    public async Task JsonSelectBranchCreatesTheAccountCacheDirectory()
    {
        var jsonFile = Path.Combine(tempDirectory, "config.json");
        File.WriteAllText(jsonFile, """{"user":{"name":"abc-def"}}""");
        File.WriteAllText(Path.Combine(tempDirectory, "uniqueid.txt"), "fixed-id-123");

        var account = CreatePlatformAccount(x => Set(x, nameof(PlatformAccount.LoginFiles),
            new Dictionary<string, string>
            {
                [$"JSON_SELECT_FIRST-::{jsonFile}::$.user.name"] = "first.json",
            }));
        var cachePath = Path.Combine(account.PlatformLoginCache, "acc");
        Assert.That(Directory.Exists(cachePath), Is.False, "前置条件：账号缓存目录尚不存在");

        Assert.That(await CreateSwitcher().CurrnetUserAdd("acc", account), Is.True);

        Assert.That(Directory.Exists(cachePath), Is.True);
    }

    [Test]
    public async Task PlainJsonBranchDoesNotCreateTheAccountCacheDirectory()
    {
        var jsonFile = Path.Combine(tempDirectory, "config.json");
        File.WriteAllText(jsonFile, """{"user":{"name":"abc-def"}}""");
        File.WriteAllText(Path.Combine(tempDirectory, "uniqueid.txt"), "fixed-id-123");

        var account = CreatePlatformAccount(x => Set(x, nameof(PlatformAccount.LoginFiles),
            new Dictionary<string, string>
            {
                [$"JSON::{jsonFile}::$.user.name"] = "user.json",
            }));

        // 现有行为：非 JSON_SELECT_ 分支不会创建账号缓存目录，保存时抛 DirectoryNotFoundException。
        // 这是拆分前就存在的行为，抽取时不得顺手"修好"它。
        await Assert.ThrowsAsync<DirectoryNotFoundException>(async () =>
            await CreateSwitcher().CurrnetUserAdd("acc", account));
    }

    [Test]
    public async Task MissingUniqueIdFileIsCreatedWithARandomId()
    {
        var sourceFile = Path.Combine(tempDirectory, "login.dat");
        File.WriteAllText(sourceFile, "login-data");
        var uniqueIdFile = Path.Combine(tempDirectory, "uniqueid.txt");

        var account = CreatePlatformAccount(x => Set(x, nameof(PlatformAccount.LoginFiles),
            new Dictionary<string, string> { [sourceFile] = "login.dat" }));

        var result = await CreateSwitcher().CurrnetUserAdd("acc", account);

        Assert.That(result, Is.True);
        Assert.That(File.Exists(uniqueIdFile), Is.True);
        var uniqueId = File.ReadAllText(uniqueIdFile);
        Assert.That(uniqueId, Has.Length.EqualTo(16));
        Assert.That(ReadIds(account), Is.EqualTo(new Dictionary<string, string> { [uniqueId] = "acc" }));
    }
}
