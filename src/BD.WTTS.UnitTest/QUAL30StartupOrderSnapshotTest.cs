using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL30 启动顺序快照（拆分 <c>StartAsync</c> / <c>RunUIApplication</c> / <c>ConfigureCommands</c> 之前先建立）。
/// <para>
/// 这三个方法是启动关键路径，"把超长方法拆成几个方法"最大的风险不是编译不过，而是抽取时悄悄调换了
/// 两步的先后顺序或漏掉一步。这里直接读编译产物的 IL，按指令顺序展开调用：
/// 对 <see cref="Startup"/> 自身（含编译器生成的闭包 / 状态机 / 本地函数）声明的方法就地递归展开且
/// <b>不记录方法名</b>，对其它 <c>BD.*</c> 命名空间的调用按顺序记录 <c>命名空间.类型.成员</c>。
/// </para>
/// <para>
/// 因此"把一段代码抽成 <see cref="Startup"/> 的私有方法"不会改变这份序列（调用点被就地展开），
/// 而任何一次顺序调整、遗漏或新增调用都会让序列与基线不同。框架自身（<c>System.*</c>）的调用不记录，
/// 避免 async 状态机、<c>await</c> 机制等编译器插入的调用干扰比对。
/// </para>
/// <para>
/// 基线按编译配置各录一份：Debug 下 <c>ConfigureCommands</c> 会多注册 <c>#if DEBUG</c> 的 debug 命令、
/// <c>RunUIApplication</c> 会先设置调试控制台标题，<c>GlobalExceptionHandler</c> 在 Release 下改为附加控制台，
/// 所以同一份序列在两种配置下本来就不同。这里用 <c>#if DEBUG</c> 选基线，两种配置都逐字比对，
/// 不存在"只在 Debug 下有效"的断言。
/// </para>
/// <para>
/// 设置环境变量 <c>QUAL30_DUMP=1</c> 时把当前实际序列写到测试输出目录的 <c>qual30-*.txt</c>。
/// 有意改动注册结果或启动顺序时，必须在 Debug 与 Release 下各跑一次 dump 并分别更新两份基线。
/// </para>
/// </summary>
[NonParallelizable]
public sealed class QUAL30StartupOrderSnapshotTest
{
    static bool DumpMode => Environment.GetEnvironmentVariable("QUAL30_DUMP") == "1";

    [Test]
    public void StartAsyncKeepsTheStartupOrder() => AssertSequence("StartAsync", ExpectedStartAsync, "start-async");

    [Test]
    public void RunUIApplicationKeepsTheStartupOrder() => AssertSequence("RunUIApplication", ExpectedRunUIApplication, "run-ui-application");

    [Test]
    public void ConfigureCommandsKeepsTheRegistrationOrder() => AssertSequence("ConfigureCommands", ExpectedConfigureCommands, "configure-commands");

    /// <summary>
    /// 展开器一旦退化（例如 IL 读不出来、全部被判定为不可记录），快照就会变成空断言。
    /// 这里要求三个方法都展开出足够多的步骤，并且包含各自的锚点调用。
    /// </summary>
    [Test]
    public void FlattenedSequencesAreNotVacuous()
    {
        var startAsync = Flatten("StartAsync");
        var runUIApplication = Flatten("RunUIApplication");
        var configureCommands = Flatten("ConfigureCommands");

        var startAsyncText = string.Join("\n", startAsync);
        var runUIApplicationText = string.Join("\n", runUIApplication);
        var configureCommandsText = string.Join("\n", configureCommands);

        Assert.Multiple(() =>
        {
            Assert.That(startAsync, Has.Count.GreaterThan(20), "StartAsync 的展开结果过短，快照可能已经失效。");
            Assert.That(runUIApplication, Has.Count.GreaterThan(15), "RunUIApplication 的展开结果过短，快照可能已经失效。");
            Assert.That(configureCommands, Has.Count.GreaterThan(20), "ConfigureCommands 的展开结果过短，快照可能已经失效。");

            Assert.That(startAsyncText, Does.Contain("MemoryPackFormatterProvider.Register"));
            Assert.That(startAsyncText, Does.Contain("IPCSubProcessFileSystem.InitLog"));
            Assert.That(startAsyncText, Does.Contain("Startup.ConfigureCommands"));
            Assert.That(startAsyncText, Does.Contain("Ioc.DisposeAsync"));
            Assert.That(runUIApplicationText, Does.Contain("PluginsCore.InitPlugins"));
            Assert.That(runUIApplicationText, Does.Contain("Startup.LoadLogicApplication"));
            Assert.That(configureCommandsText, Does.Contain("Startup.RunUIApplication"));
        });
    }

    /// <summary>
    /// 任何一条调用指令解析失败都会让它从快照里消失，因此这里要求解析失败列表为空。
    /// </summary>
    [Test]
    public void EveryCallInstructionIsResolved()
    {
        _ = Flatten("StartAsync");
        _ = Flatten("RunUIApplication");
        _ = Flatten("ConfigureCommands");

        Assert.That(StartupOrderFlattener.Unresolved, Is.Empty, "有调用指令解析失败，快照覆盖不完整。");
    }

    /// <summary>
    /// M19（QUAL19）给 <c>Startup.cs</c> 的 5 处空 catch 补了说明注释，拆分时不得回退。
    /// 这里同时要求注释仍然紧跟在某个 <c>catch</c> 块里，而不是被挪到别处。
    /// </summary>
    [Test]
    public void M19EmptyCatchCommentsAreStillAttachedToTheirCatchBlocks()
    {
        var source = ReadSource("src", "BD.WTTS.Client", "Startup", "Startup.cs");

        foreach (var comment in M19EmptyCatchComments)
        {
            var index = source.IndexOf(comment, StringComparison.Ordinal);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), $"M19 补的空 catch 注释被回退：{comment}");

            var catchIndex = source.LastIndexOf("catch", index, StringComparison.Ordinal);
            Assert.That(catchIndex, Is.GreaterThanOrEqualTo(0), $"注释 {comment} 之前找不到 catch。");

            var between = source[(catchIndex + "catch".Length)..index];
            Assert.Multiple(() =>
            {
                Assert.That(between, Does.Contain("{"), $"注释 {comment} 必须位于 catch 块内。");
                Assert.That(between, Does.Not.Contain("}"), $"注释 {comment} 被挪到了 catch 块之外。");
                Assert.That(between, Does.Not.Contain(";"), $"注释 {comment} 与 catch 之间出现了语句。");
            });
        }
    }

    static readonly string[] M19EmptyCatchComments =
    [
        "无控制台的宿主（GUI 子系统、控制台已分离或已关闭）设置标题必然失败，",
        "标题只是提示信息，失败不影响启动，忽略即可",
        "单文件/裁剪等场景下取程序集位置可能失败或为空，退回 AppContext.BaseDirectory 即可",
        "候选文件损坏或加载失败时返回 null，交回 CLR 默认解析，DEBUG 下另有调试输出",
        "退出流程中日志系统可能尚未初始化或已关闭，失败不影响退出，忽略即可",
        "退出时的遥测上报失败（网络不可用、SDK 未初始化等）不影响退出，忽略即可",
    ];

    static List<string> Flatten(string methodName)
    {
        var method = typeof(Startup).GetMethod(methodName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null, $"Startup.{methodName} 不存在，方法被改名或删除。");
        return StartupOrderFlattener.Flatten(method!);
    }

    static void AssertSequence(string methodName, string expected, string dumpName)
    {
        var sequence = Flatten(methodName);
        var actual = string.Join("\n", sequence);

        if (DumpMode)
        {
            var path = Path.Combine(AppContext.BaseDirectory, $"qual30-{dumpName}.txt");
            File.WriteAllText(path, actual);
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, $"qual30-{dumpName}.skipped.txt"),
                StartupOrderFlattener.Skipped);
            Assert.Pass($"序列已写入 {path}");
        }

        Assert.That(Normalize(actual), Is.EqualTo(Normalize(expected)), $"{methodName} 的启动顺序与基线不一致。");
    }

    /// <summary>
    /// 基线写在源码的原始字符串字面量里，行尾取决于文件本身的换行符；统一成 \n 再比对。
    /// </summary>
    static string Normalize(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n');

    static string ReadSource(params string[] relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(relativePath));
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {string.Join('/', relativePath)}。");
    }

#if DEBUG
    const string ExpectedStartAsync =
"""
BD.WTTS.ThreadPoolHelper.ConfigureMinThreads
BD.WTTS.DesktopBridgeHelper.Init
System.Runtime.DesktopBridge.get_IsRunningAsUwp
System.Runtime.DesktopBridge.get_IsRunningAsUwp
BD.WTTS.Client.Resources.Strings.get_Error_IncompatibleOS
BD.WTTS.Client.Resources.Strings.get_Error
MS.Win32.MessageBox.Show
BD.WTTS.Client.Resources.Strings.get_Error
BD.WTTS.Client.Resources.Strings.get_Error_BaseDir_StartsWith_Temp
BD.WTTS.Client.Resources.Strings.get_Error
MS.Win32.MessageBox.Show
BD.WTTS.Client.Resources.Strings.get_Error
BD.WTTS.GlobalDllImportResolver.RegisterJitResolver
System.Runtime.Serialization.Formatters.MemoryPackFormatters.set_OnRegister
MemoryPack.MemoryPackFormatterProvider.Register
System.Runtime.Serialization.Formatters.MemoryPackFormatters.set_OnRegister
BD.WTTS.Startup.InitNJsonSerializer
BD.WTTS.WindowsRuntimeFileSystem.InitFileSystem
BD.WTTS.WindowsFileSystem.InitFileSystem
MS.Win32.MessageBox.Show
System.IOPath.get_AppDataDirectory
BD.Common.Repositories.Abstractions.Repository.set_DataBaseDirectory
BD.WTTS.Services.IPCSubProcessFileSystem.InitLog
BD.WTTS.IApplication.set_LogDirPath
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
Avalonia.Threading.Dispatcher.get_UIThread
Avalonia.Threading.DispatcherUnhandledExceptionEventArgs.get_Exception
Avalonia.Threading.DispatcherUnhandledExceptionEventArgs.get_Exception
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
Avalonia.Threading.DispatcherUnhandledExceptionEventArgs.set_Handled
Avalonia.Threading.DispatcherUnhandledExceptionEventHandler..ctor
Avalonia.Threading.Dispatcher.add_UnhandledException
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
BD.WTTS.Client.Resources.Strings.get_L10nCore_CommandLineTools
BD.WTTS.Startup.ConfigureCommands
BD.WTTS.Plugins.Abstractions.IPlugin.OnExit
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
System.Ioc.DisposeAsync
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
NLog.LogManager.Shutdown
.UtilsImpl.get_Instance
.UtilsImpl.OnExit
BD.WTTS.Services.IAppUpdateService.OverwriteUpgrade
""";
#else
    const string ExpectedStartAsync =
"""
BD.WTTS.ThreadPoolHelper.ConfigureMinThreads
BD.WTTS.DesktopBridgeHelper.Init
System.Runtime.DesktopBridge.get_IsRunningAsUwp
System.Runtime.DesktopBridge.get_IsRunningAsUwp
BD.WTTS.Client.Resources.Strings.get_Error_IncompatibleOS
BD.WTTS.Client.Resources.Strings.get_Error
MS.Win32.MessageBox.Show
BD.WTTS.Client.Resources.Strings.get_Error
BD.WTTS.Client.Resources.Strings.get_Error_BaseDir_StartsWith_Temp
BD.WTTS.Client.Resources.Strings.get_Error
MS.Win32.MessageBox.Show
BD.WTTS.Client.Resources.Strings.get_Error
BD.WTTS.GlobalDllImportResolver.RegisterJitResolver
System.Runtime.Serialization.Formatters.MemoryPackFormatters.set_OnRegister
MemoryPack.MemoryPackFormatterProvider.Register
System.Runtime.Serialization.Formatters.MemoryPackFormatters.set_OnRegister
BD.WTTS.Startup.InitNJsonSerializer
BD.WTTS.WindowsRuntimeFileSystem.InitFileSystem
BD.WTTS.WindowsFileSystem.InitFileSystem
MS.Win32.MessageBox.Show
System.IOPath.get_AppDataDirectory
BD.Common.Repositories.Abstractions.Repository.set_DataBaseDirectory
BD.WTTS.Services.IPCSubProcessFileSystem.InitLog
BD.WTTS.IApplication.set_LogDirPath
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
Avalonia.Threading.Dispatcher.get_UIThread
Avalonia.Threading.DispatcherUnhandledExceptionEventArgs.get_Exception
Avalonia.Threading.DispatcherUnhandledExceptionEventArgs.get_Exception
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
Avalonia.Threading.DispatcherUnhandledExceptionEventArgs.set_Handled
Avalonia.Threading.DispatcherUnhandledExceptionEventHandler..ctor
Avalonia.Threading.Dispatcher.add_UnhandledException
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
PInvoke.Kernel32.AttachConsole
PInvoke.Kernel32.AllocConsole
BD.WTTS.Client.Resources.Strings.get_L10nCore_CommandLineTools
BD.WTTS.Startup.ConfigureCommands
BD.WTTS.Plugins.Abstractions.IPlugin.OnExit
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
System.Ioc.DisposeAsync
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
NLog.LogManager.Shutdown
.UtilsImpl.get_Instance
.UtilsImpl.OnExit
BD.WTTS.Services.IAppUpdateService.OverwriteUpgrade
""";
#endif

#if DEBUG
    const string ExpectedRunUIApplication =
"""
BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.get_IsPrivilegedProcess
System.BooleanExtensions.ToLowerString
BD.WTTS.Settings.Abstractions.ISettings.DirectoryExists
BD.WTTS.Settings.Abstractions.ISettings<GeneralSettings_>.Load
BD.WTTS.Settings.GeneralSettings_.get_ShowStartupDiagnostics
BD.WTTS.Settings.Abstractions.ISettings<UISettings_>.Load
BD.WTTS.Settings.UISettings_.get_Language
BD.WTTS.Services.ResourceService.InitializeLanguage
BD.WTTS.Settings.GeneralSettings_.get_DisablePlugins
BD.WTTS.Plugins.PluginsCore.InitPlugins
BD.WTTS.Plugins.PluginResult<IPlugin>.get_IsDisable
BD.WTTS.Plugins.PluginResult<IPlugin>.get_Data
System.EnumerableExtensions.Any_Nullable
BD.WTTS.Plugins.Abstractions.IPlugin.get_Id
BD.WTTS.Plugins.Abstractions.IPlugin.get_Id
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
BD.WTTS.Plugins.PluginResult<IPlugin>.get_Data
BD.WTTS.Plugins.PluginResult<IPlugin>.get_IsDisable
BD.WTTS.Startup.InitSingleInstancePipeline
System.ObjectExtensions.ThrowIsNull
BD.WTTS.Startup.OnMessageReceived
BD.WTTS.Settings.GeneralSettings_.get_WebProxyMode
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeHost
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModePort
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeHost
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModePort
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeBypassOnLocal
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeAddress
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeAddress
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeBypassOnLocal
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeCredentialUserName
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeCredentialUserName
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeCredentialPassword
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeCredentialDomain
BD.WTTS.Settings.Abstractions.ISettings<SteamSettings_>.Load
BD.WTTS.Plugins.Abstractions.IPlugin.get_AppDataDirectory
BD.WTTS.Settings.Abstractions.ISettings.DirectoryExists
BD.WTTS.Plugins.Abstractions.IPlugin.GetConfiguration
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
BD.WTTS.Startup.LoadLogicApplication
BD.WTTS.Startup.StartUIApplication
""";
#else
    const string ExpectedRunUIApplication =
"""
BD.WTTS.Settings.Abstractions.ISettings.DirectoryExists
BD.WTTS.Settings.Abstractions.ISettings<GeneralSettings_>.Load
BD.WTTS.Settings.GeneralSettings_.get_ShowStartupDiagnostics
PInvoke.Kernel32.AttachConsole
PInvoke.Kernel32.AllocConsole
BD.WTTS.Settings.Abstractions.ISettings<UISettings_>.Load
BD.WTTS.Settings.UISettings_.get_Language
BD.WTTS.Services.ResourceService.InitializeLanguage
BD.WTTS.Settings.GeneralSettings_.get_DisablePlugins
BD.WTTS.Plugins.PluginsCore.InitPlugins
BD.WTTS.Plugins.PluginResult<IPlugin>.get_IsDisable
BD.WTTS.Plugins.PluginResult<IPlugin>.get_Data
System.EnumerableExtensions.Any_Nullable
BD.WTTS.Plugins.Abstractions.IPlugin.get_Id
BD.WTTS.Plugins.Abstractions.IPlugin.get_Id
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
BD.WTTS.Plugins.PluginResult<IPlugin>.get_Data
BD.WTTS.Plugins.PluginResult<IPlugin>.get_IsDisable
BD.WTTS.Startup.InitSingleInstancePipeline
System.ObjectExtensions.ThrowIsNull
BD.WTTS.Startup.OnMessageReceived
BD.WTTS.Settings.GeneralSettings_.get_WebProxyMode
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeHost
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModePort
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeHost
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModePort
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeBypassOnLocal
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeAddress
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeAddress
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeBypassOnLocal
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeCredentialUserName
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeCredentialUserName
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeCredentialPassword
BD.WTTS.Settings.GeneralSettings_.get_CustomWebProxyModeCredentialDomain
BD.WTTS.Settings.Abstractions.ISettings<SteamSettings_>.Load
BD.WTTS.Plugins.Abstractions.IPlugin.get_AppDataDirectory
BD.WTTS.Settings.Abstractions.ISettings.DirectoryExists
BD.WTTS.Plugins.Abstractions.IPlugin.GetConfiguration
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
PInvoke.Kernel32.AttachConsole
PInvoke.Kernel32.AllocConsole
BD.WTTS.Startup.LoadLogicApplication
BD.WTTS.Startup.StartUIApplication
""";
#endif

#if DEBUG
    const string ExpectedConfigureCommands =
"""
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdTestArgs
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdDebug
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdDisableGpu
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdNativeOpenGl
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdLocalServer
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSteamRun
BD.WTTS.Models.AppSettings.set_UseLocalhostApiBaseUrl
BD.WTTS.IApplication.set_EnableDevtools
BD.WTTS.IApplication.set_DisableGPU
BD.WTTS.IApplication.set_UseWgl
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSilent
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSteamRun
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSteamAccount
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSteam
BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.get_IsPrivilegedProcess
BD.WTTS.Startup.RunSelfAsAdministrator
BD.WTTS.Startup.RunUIApplication
BD.SteamClient.Services.ISteamService.get_Instance
BD.SteamClient.Services.ISteamService.GetRememberUserList
BD.SteamClient.Models.SteamUser.get_AccountName
BD.SteamClient.Services.ISteamService.TryKillSteamProcess
BD.SteamClient.Models.SteamUser.set_MostRecent
BD.SteamClient.Models.SteamUser.set_AutoLogin
BD.SteamClient.Services.ISteamService.UpdateLocalUserData
BD.SteamClient.Services.ISteamService.SetSteamCurrentUserAsync
BD.SteamClient.Services.ISteamService.StartSteamWithParameter
BD.WTTS.Startup.RunUIApplication
System.EnumerableExtensions.Any_Nullable
BD.WTTS.Plugins.Abstractions.IPlugin.OnCommandRun
BD.WTTS.Startup.StartUIApplication
BD.WTTS.Services.INotificationService.get_Instance
BD.WTTS.Client.Resources.Strings.get_GameList
BD.WTTS.Services.INotificationService.Notify
BD.WTTS.HeadlessSteamIdleWorker.Run
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdGameId
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdAchievements
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdCloudManager
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdIdle
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdRunGame
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdCertificateInfo
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdShowInfo
PInvoke.Kernel32.AttachConsole
PInvoke.Kernel32.AllocConsole
BD.WTTS.CertificateConstants.get_DefaultPfxFilePath
System.X509CertificateExtensions.GetCertHashStringCompat
System.X509CertificateExtensions.GetCertHashStringCompat
PInvoke.Kernel32.FreeConsole
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProxyOn
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProxyOff
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProxySilent
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdShutdown
BD.WTTS.Startup.InitSingleInstancePipeline
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdPipeName
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProcessId
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSudo
BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.get_IsPrivilegedProcess
System.Log.Info
BD.WTTS.Services.Implementation.IPCSubProcessServiceImpl.CheckBePid
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Plugins.Abstractions.IPlugin.ConfigureDemandServices
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
BD.WTTS.Plugins.Abstractions.IPlugin.ConfigureRequiredServices
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
BD.WTTS.Services.IPlatformService.get_Instance
BD.WTTS.Services.Constants.get_Instance
BD.WTTS.Services.IPCPlatformService.GetDebugString
dotnetCampus.Ipc.CompilerServices.GeneratedProxies.GeneratedIpcFactory.CreateIpcJoint
dotnetCampus.Ipc.CompilerServices.GeneratedProxies.GeneratedIpcFactory.CreateIpcJoint
BD.WTTS.Plugins.Abstractions.IPlugin.ConfigureServices
BD.WTTS.Services.IPCSubProcessService.MainAsync
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdModuleName
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdModuleArgs
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdPipeName
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProcessId
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdPluginIpc
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
BD.WTTS.Plugins.Abstractions.IPlugin.RunSubProcessMainAsync
""";
#else
    const string ExpectedConfigureCommands =
"""
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdDisableGpu
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdNativeOpenGl
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdLocalServer
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSteamRun
BD.WTTS.IApplication.set_EnableDevtools
BD.WTTS.IApplication.set_DisableGPU
BD.WTTS.IApplication.set_UseWgl
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSilent
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSteamRun
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSteamAccount
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSteam
BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.get_IsPrivilegedProcess
BD.WTTS.Startup.RunSelfAsAdministrator
BD.WTTS.Startup.RunUIApplication
BD.SteamClient.Services.ISteamService.get_Instance
BD.SteamClient.Services.ISteamService.GetRememberUserList
BD.SteamClient.Models.SteamUser.get_AccountName
BD.SteamClient.Services.ISteamService.TryKillSteamProcess
BD.SteamClient.Models.SteamUser.set_MostRecent
BD.SteamClient.Models.SteamUser.set_AutoLogin
BD.SteamClient.Services.ISteamService.UpdateLocalUserData
BD.SteamClient.Services.ISteamService.SetSteamCurrentUserAsync
BD.SteamClient.Services.ISteamService.StartSteamWithParameter
BD.WTTS.Startup.RunUIApplication
System.EnumerableExtensions.Any_Nullable
BD.WTTS.Plugins.Abstractions.IPlugin.OnCommandRun
BD.WTTS.Startup.StartUIApplication
BD.WTTS.Services.INotificationService.get_Instance
BD.WTTS.Client.Resources.Strings.get_GameList
BD.WTTS.Services.INotificationService.Notify
BD.WTTS.HeadlessSteamIdleWorker.Run
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdGameId
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdAchievements
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdCloudManager
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdIdle
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdRunGame
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdCertificateInfo
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdShowInfo
PInvoke.Kernel32.AttachConsole
PInvoke.Kernel32.AllocConsole
BD.WTTS.CertificateConstants.get_DefaultPfxFilePath
System.X509CertificateExtensions.GetCertHashStringCompat
System.X509CertificateExtensions.GetCertHashStringCompat
PInvoke.Kernel32.FreeConsole
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProxyOn
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProxyOff
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProxySilent
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdShutdown
BD.WTTS.Startup.InitSingleInstancePipeline
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdPipeName
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProcessId
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdSudo
BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.get_IsPrivilegedProcess
BD.WTTS.Services.Implementation.IPCSubProcessServiceImpl.CheckBePid
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Plugins.Abstractions.IPlugin.ConfigureDemandServices
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
BD.WTTS.Plugins.Abstractions.IPlugin.ConfigureRequiredServices
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
NLog.Logger.Error
.UtilsImpl.get_Instance
.UtilsImpl.get_InvokeUnhandledExceptionOccurred
BD.WTTS.Plugins.Abstractions.IPlugin.OnUnhandledException
NLog.Logger.Error
MS.Win32.MessageBox.Show
BD.WTTS.Services.IPlatformService.get_Instance
BD.WTTS.Services.Constants.get_Instance
dotnetCampus.Ipc.CompilerServices.GeneratedProxies.GeneratedIpcFactory.CreateIpcJoint
dotnetCampus.Ipc.CompilerServices.GeneratedProxies.GeneratedIpcFactory.CreateIpcJoint
BD.WTTS.Plugins.Abstractions.IPlugin.ConfigureServices
BD.WTTS.Services.IPCSubProcessService.MainAsync
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdModuleName
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdModuleArgs
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdPipeName
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdProcessId
BD.WTTS.Client.Resources.Strings.get_L10nCore_CmdPluginIpc
BD.WTTS.Startup.RunUIApplication
BD.WTTS.Plugins.Abstractions.IPlugin.get_UniqueEnglishName
BD.WTTS.Plugins.Abstractions.IPlugin.RunSubProcessMainAsync
""";
#endif

    /// <summary>
    /// 按 IL 指令顺序展开一个方法实际会发生的调用，产出与"抽取私有方法"无关的稳定序列。
    /// </summary>
    static class StartupOrderFlattener
    {
        static readonly OpCode[] OneByteOpCodes = new OpCode[0x100];
        static readonly OpCode[] TwoByteOpCodes = new OpCode[0x100];

        static StartupOrderFlattener()
        {
            foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.GetValue(null) is not OpCode opCode)
                    continue;
                var value = (ushort)opCode.Value;
                if (value < 0x100)
                    OneByteOpCodes[value] = opCode;
                else if ((value & 0xff00) == 0xfe00)
                    TwoByteOpCodes[value & 0xff] = opCode;
            }
        }

        public static List<string> Flatten(MethodBase method)
        {
            var output = new List<string>();
            Flatten(method, output, new HashSet<MethodBase>(), 0);
            return output;
        }

        /// <summary>
        /// 解析失败的调用指令。正常情况下必须为空：一旦有指令解析不出来，它就会从快照里消失，
        /// 覆盖范围静默变小，所以由 <see cref="QUAL30StartupOrderSnapshotTest.EveryCallInstructionIsResolved"/> 守住。
        /// </summary>
        public static List<string> Unresolved { get; } = [];

        /// <summary>
        /// 被判定为"框架自身、不进快照"的调用，仅用于 dump 模式下核对覆盖范围。
        /// </summary>
        public static List<string> Skipped { get; } = [];

        static void Flatten(MethodBase method, List<string> output, HashSet<MethodBase> stack, int depth)
        {
            if (depth > 16)
                return;
            method = ResolveStateMachine(method);
            if (method.GetMethodBody() == null)
                return;
            if (!stack.Add(method))
                return;
            try
            {
                foreach (var target in ReadCalledMethods(method))
                {
                    if (IsDeclaredInsideStartup(target.DeclaringType) && !IsBoundary(target))
                    {
                        // Startup 自身（含闭包 / 状态机 / 本地函数）的方法就地展开，不记录方法名，
                        // 这样"把一段代码抽成 Startup 的私有方法"不会改变序列
                        Flatten(target, output, stack, depth + 1);
                    }
                    else if (IsRecorded(target))
                    {
                        output.Add(Describe(target));
                    }
                    else
                    {
                        Skipped.Add(Describe(target));
                    }
                }
            }
            finally
            {
                stack.Remove(method);
            }
        }

        static IEnumerable<MethodBase> ReadCalledMethods(MethodBase method)
        {
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il == null)
                yield break;

            var module = method.Module;
            var typeGenericArguments = method.DeclaringType is { IsGenericType: true } declaringType
                ? declaringType.GetGenericArguments()
                : null;
            var methodGenericArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;

            var index = 0;
            while (index < il.Length)
            {
                var opCode = ReadOpCode(il, ref index);
                switch (opCode.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        index += 1;
                        break;
                    case OperandType.InlineVar:
                        index += 2;
                        break;
                    case OperandType.InlineI:
                    case OperandType.InlineBrTarget:
                    case OperandType.ShortInlineR:
                        index += 4;
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        index += 8;
                        break;
                    case OperandType.InlineSwitch:
                        var count = BitConverter.ToInt32(il, index);
                        index += 4 + (4 * count);
                        break;
                    case OperandType.InlineString:
                    case OperandType.InlineSig:
                    case OperandType.InlineTok:
                    case OperandType.InlineField:
                    case OperandType.InlineMethod:
                    case OperandType.InlineType:
                        var token = BitConverter.ToInt32(il, index);
                        index += 4;
                        if (IsCallOpCode(opCode))
                        {
                            MethodBase? target = null;
                            try
                            {
                                target = module.ResolveMethod(token, typeGenericArguments, methodGenericArguments);
                            }
                            catch (Exception ex)
                            {
                                // 解析不出来的令牌不记录：元数据令牌值会随重构变化，不能进入快照。
                                // 但必须让 EveryCallInstructionIsResolved 用例看见，否则覆盖会静默变少。
                                Unresolved.Add($"{method.DeclaringType?.Name}.{method.Name} token=0x{token:X8} {ex.GetType().Name}");
                                target = null;
                            }
                            if (target != null)
                                yield return target;
                        }
                        break;
                    default:
                        throw new NotSupportedException($"未处理的 IL 操作数类型：{opCode.OperandType}");
                }
            }
        }

        static OpCode ReadOpCode(byte[] il, ref int index)
        {
            var value = il[index++];
            return value == 0xFE ? TwoByteOpCodes[il[index++]] : OneByteOpCodes[value];
        }

        static bool IsCallOpCode(OpCode opCode) =>
            opCode == OpCodes.Call ||
            opCode == OpCodes.Callvirt ||
            opCode == OpCodes.Newobj ||
            opCode == OpCodes.Ldftn ||
            opCode == OpCodes.Ldvirtftn;

        static MethodBase ResolveStateMachine(MethodBase method)
        {
            if (method is not MethodInfo methodInfo)
                return method;
            try
            {
                var stateMachineType =
                    methodInfo.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType ??
                    methodInfo.GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType;
                var moveNext = stateMachineType?.GetMethod("MoveNext",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                return moveNext ?? method;
            }
            catch
            {
                return method;
            }
        }

        static bool IsDeclaredInsideStartup(Type? type)
        {
            for (var current = type; current != null; current = current.DeclaringType)
            {
                if (current == typeof(Startup))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 这些 <see cref="Startup"/> 成员本身就是被快照覆盖的入口（各自有独立的序列），
        /// 或者体量很大且与调用方的顺序无关；在调用方序列里只记录"调用了它"，不再展开。
        /// 拆分时新抽出来的方法不在这个列表里，因此仍然会被就地展开。
        /// </summary>
        static readonly HashSet<string> BoundaryMembers =
        [
            "ConfigureCommands",
            "RunUIApplication",
            "StartUIApplication",
            "LoadLogicApplication",
            "InitSingleInstancePipeline",
            "InitNJsonSerializer",
            "RunSelfAsAdministrator",
            "OnMessageReceived",
        ];

        static bool IsBoundary(MethodBase target)
        {
            var declaringType = target.DeclaringType;
            if (declaringType == null || IsCompilerGenerated(declaringType.Name) || IsCompilerGenerated(target.Name))
                return false;
            return declaringType == typeof(Startup) && BoundaryMembers.Contains(target.Name);
        }

        static bool IsRecorded(MethodBase target)
        {
            var declaringType = target.DeclaringType;
            if (declaringType == null)
                return false;
            if (IsCompilerGenerated(declaringType.Name) || IsCompilerGenerated(target.Name))
                return false;

            // 按程序集而不是按命名空间排除框架自身：项目里有类型就声明在 System 命名空间下
            // （例如 ref/Common 的 Ioc）以及全局命名空间下（例如 VisualStudioAppCenterSDK），
            // 按命名空间排除会把它们漏掉。async 状态机、await 机制、Console / Environment 等
            // 都来自 System.* 程序集，会随抽取方式变化，不适合进快照。
            var assemblyName = declaringType.Assembly.GetName().Name;
            if (assemblyName == null)
                return false;
            return !assemblyName.StartsWith("System", StringComparison.Ordinal) &&
                !assemblyName.StartsWith("Microsoft", StringComparison.Ordinal) &&
                !assemblyName.StartsWith("Windows", StringComparison.Ordinal) &&
                assemblyName != "netstandard" &&
                assemblyName != "mscorlib";
        }

        static bool IsCompilerGenerated(string name) => name.Contains('<') || name.Contains('>');

        static string Describe(MethodBase target)
        {
            var declaringType = target.DeclaringType!;
            return $"{declaringType.Namespace}.{TypeName(declaringType)}.{target.Name}";
        }

        static string TypeName(Type type)
        {
            if (!type.IsGenericType)
                return type.Name;
            var name = type.Name;
            var tick = name.IndexOf('`');
            if (tick >= 0)
                name = name[..tick];
            return $"{name}<{string.Join(",", type.GetGenericArguments().Select(TypeName))}>";
        }
    }
}
