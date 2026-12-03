using Avalonia.Controls.Primitives;
using BD.WTTS.Helpers;
using BD.WTTS.Logging;
using BD.WTTS.UI.Views.Pages;
using FluentAvalonia.UI.Controls;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL27 重复实现收敛的回归测试
/// </summary>
/// <remarks>
/// 收敛本身不改变行为，这里锁定的是「共享实现与被替换的两份实现等价」以及
/// 「插件侧不再各自保留副本」这两件事。发布工具的证书查找需要真实签名证书，
/// 且会走到签名流程，因此只做编译验证，不在这里执行。
/// </remarks>
public sealed class QUAL27DuplicateConvergenceTest
{
    const string MessagePadding = "      ";

    #region Q11 默认日志消息

    sealed class CapturingLogger : ClientLogger
    {
        public CapturingLogger() : base("Test.Category") { }

        public string? LastMessage { get; private set; }

        public override void WriteMessage(LogLevel logLevel, string message) => LastMessage = message;
    }

    [Test]
    public void DefaultLogMessageKeepsCategoryEventIdAndPadding()
    {
        var builder = new StringBuilder();
        DefaultLogMessageFormatter.CreateDefaultLogMessage(builder, "Test.Category", 10, "Request received", null);

        Assert.That(builder.ToString(), Is.EqualTo(
            $"Test.Category[10]{Environment.NewLine}{MessagePadding}Request received{Environment.NewLine}"));
    }

    [Test]
    public void DefaultLogMessagePadsInnerLinesAndAppendsTheException()
    {
        var builder = new StringBuilder();
        DefaultLogMessageFormatter.CreateDefaultLogMessage(builder, "Test.Category", 1,
            $"first{Environment.NewLine}second", new InvalidOperationException("boom"));

        var text = builder.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain(
                $"{MessagePadding}first{Environment.NewLine}{MessagePadding}second{Environment.NewLine}"));
            Assert.That(text, Does.EndWith($"System.InvalidOperationException: boom{Environment.NewLine}"));
        });
    }

    [Test]
    public void EmptyMessagesOnlyKeepCategoryAndEventId()
    {
        var builder = new StringBuilder();
        DefaultLogMessageFormatter.CreateDefaultLogMessage(builder, "Test.Category", 7, null, null);

        Assert.That(builder.ToString(), Is.EqualTo($"Test.Category[7]{Environment.NewLine}"));
    }

    /// <summary>
    /// <see cref="ClientLogger"/> 必须走共享的拼接实现，输出的文本与收敛前逐字符一致。
    /// </summary>
    [Test]
    public void ClientLoggerWritesTheSharedDefaultLogMessage()
    {
        var logger = new CapturingLogger();
        logger.WriteMessage(LogLevel.Information, "Test.Category", 10, "Request received", null);

        Assert.That(logger.LastMessage, Is.EqualTo(
            $"Test.Category[10]{Environment.NewLine}{MessagePadding}Request received{Environment.NewLine}"));
    }

    #endregion

    #region Q11 COM 初始化

    /// <summary>
    /// 两个 COM 入口共用的初始化必须与原实现一样：S_OK 与 RPC_E_CHANGED_MODE 都算成功，
    /// 只有成功初始化过的线程才配对调用 CoUninitialize。
    /// </summary>
    [Test]
    public void ComInitializationIsBalancedOnTheCallingThread()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("ComUtility 只在 Windows 上编译");

        var initialized = ComUtility.CoInitializeApartmentThreaded();
        try
        {
            Assert.That(
                initialized == 0 || initialized == unchecked((int)0x80010106),
                Is.True,
                $"CoInitializeEx 返回了意料之外的 HRESULT：0x{initialized:X8}");
        }
        finally
        {
            ComUtility.CoUninitializeIfInitialized(initialized);
        }
    }

    #endregion

    #region Q11 文件选择器

    [Test]
    public void PlatformFileTypesKeepPatternMimeAndUtiOrder()
    {
        var items = AvaloniaFilePickerFileTypeFilter.EnumeratePlatformFileType(
            ["*.png"], ["image/png"], ["public.png"]).ToArray();

        Assert.That(items, Is.EqualTo(new[] { "*.png", "image/png", "public.png" }));
    }

    [Test]
    public void MissingPlatformFileTypeCollectionsAreSkipped()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AvaloniaFilePickerFileTypeFilter.EnumeratePlatformFileType(
                null, ["image/png"], null).ToArray(), Is.EqualTo(new[] { "image/png" }));
            Assert.That(AvaloniaFilePickerFileTypeFilter.EnumeratePlatformFileType(
                null, null, null).ToArray(), Is.Empty);
        });
    }

    [Test]
    public void FilterFlattensEveryValueInOrder()
    {
        var filter = new AvaloniaFilePickerFileTypeFilter(
            new AvaloniaFilePickerFileTypeFilter.Item("a")
            {
                Patterns = ["*.a"],
                MimeTypes = ["a/a"],
            },
            new AvaloniaFilePickerFileTypeFilter.Item("b")
            {
                AppleUniformTypeIdentifiers = ["public.b"],
            });

        var values = ((IFilePickerFileType)filter).GetPlatformFileType(Platform.Windows)!.ToArray();

        Assert.That(values, Is.EqualTo(new[] { "*.a", "a/a", "public.b" }));
    }

    #endregion

    #region Q6 主框架页

    sealed class TestMainFramePage : MainFramePageBase
    {
        public TestMainFramePage(TabStrip tabs) => Tabs = tabs;

        TabStrip Tabs { get; }

        protected override TabStrip TabStripControl => Tabs;

        public TabStrip TabStripControlForTest => TabStripControl;

        // 没有对应页面时基类不会触碰导航框架，所以这里不需要真实实例
        protected override FAFrame NavigationFrame => throw new NotSupportedException();

        public object? LastResolvedItem { get; private set; }

        public int ResolvePageTypeCalls { get; private set; }

        public void EnsureInitialSelectionForTest() => EnsureInitialSelection();

        public void SubscribeTabSelectionForTest() => SubscribeTabSelection();

        protected override Type? ResolvePageType(object? selectedItem)
        {
            ResolvePageTypeCalls++;
            LastResolvedItem = selectedItem;
            return null;
        }
    }

    static TestMainFramePage CreatePage(int itemCount, int selectedIndex = -1)
    {
        var tabs = new TabStrip();
        for (var i = 0; i < itemCount; i++)
            tabs.Items.Add(new TabStripItem());
        // TabStrip 加入页签后会自动选中第一项，这里显式按用例设置
        tabs.SelectedIndex = selectedIndex;
        return new TestMainFramePage(tabs);
    }

    /// <remarks>
    /// TabStrip 加入页签后会自动选中第一项，并且不允许把选中项清空（<c>SelectedIndex = -1</c> 是空操作），
    /// 所以「有页签但没有选中项」这条分支通过控件走不到，这里只覆盖走得到的两条。
    /// </remarks>
    [Test]
    public void InitialSelectionNavigatesWhenATabIsAlreadySelected()
    {
        var page = CreatePage(itemCount: 2, selectedIndex: 1);

        page.EnsureInitialSelectionForTest();

        Assert.Multiple(() =>
        {
            Assert.That(page.ResolvePageTypeCalls, Is.EqualTo(1));
            Assert.That(page.LastResolvedItem, Is.SameAs(page.TabStripControlForTest.SelectedItem));
        });
    }

    [Test]
    public void InitialSelectionStillNavigatesWhenThereIsNoTabAtAll()
    {
        var page = CreatePage(itemCount: 0);

        page.EnsureInitialSelectionForTest();

        Assert.Multiple(() =>
        {
            Assert.That(page.ResolvePageTypeCalls, Is.EqualTo(1));
            Assert.That(page.LastResolvedItem, Is.Null);
        });
    }

    /// <summary>
    /// 页签选中变更必须等页面加载完成才导航，否则预加载阶段会重复导航。
    /// </summary>
    [Test]
    public void SelectionChangedIsIgnoredWhileThePageIsNotLoaded()
    {
        var page = CreatePage(itemCount: 2, selectedIndex: -1);
        page.SubscribeTabSelectionForTest();

        page.TabStripControlForTest.SelectedIndex = 1;

        Assert.That(page.ResolvePageTypeCalls, Is.Zero, "未加载时不应导航");
    }

    static DirectoryInfo FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "WattToolkit.slnx")))
                return directory;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("从测试输出目录向上找不到仓库根目录。");
    }

    static string ReadRepoFile(params string[] relative)
        => File.ReadAllText(Path.Combine([FindRepoRoot().FullName, .. relative]));

    static readonly string[] SharedMainFramePages =
    [
        "src/BD.WTTS.Client.Plugins.ArchiSteamFarmPlus/UI/Views/Pages/MainFramePage.axaml.cs",
        "src/BD.WTTS.Client.Plugins.Authenticator/UI/Views/Pages/MainFramePage.axaml.cs",
        "src/BD.WTTS.Client.Plugins.GameList/UI/Views/Pages/MainFramePage.axaml.cs",
        "src/BD.WTTS.Client.Plugins.Accelerator/UI/Views/Pages/MainFramePage.axaml.cs",
        "src/BD.WTTS.Client.Plugins.GameTools/UI/Views/MainFramePage.axaml.cs",
    ];

    [Test]
    public void EveryPluginMainFramePageUsesTheSharedImplementation()
    {
        foreach (var file in SharedMainFramePages)
        {
            var text = ReadRepoFile(file.Split('/'));
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain(": MainFramePageBase"), $"{file} 没有继承共享基类");
                Assert.That(text, Does.Contain("InitializeMainFrame("), $"{file} 没有走共享的订阅逻辑");
                Assert.That(text, Does.Not.Contain("NavigationFailed +="), $"{file} 又出现了重复的导航失败处理");
                Assert.That(text, Does.Not.Contain("Tabs.SelectionChanged +="), $"{file} 又出现了重复的页签订阅");
            });
        }
    }

    [Test]
    public void TheSharedBaseSubscribesNavigationFailedBeforeSelectionChanged()
    {
        var text = ReadRepoFile("src", "BD.WTTS.Client.Avalonia", "UI", "Views", "Abstractions", "Pages", "MainFramePageBase.cs");
        var navigationFailed = text.IndexOf("NavigationFailed +=", StringComparison.Ordinal);
        var selectionChanged = text.IndexOf("SelectionChanged +=", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(navigationFailed, Is.GreaterThanOrEqualTo(0), "共享基类必须订阅导航失败");
            Assert.That(selectionChanged, Is.GreaterThan(navigationFailed), "订阅顺序必须与各插件原有实现一致");
        });
    }

    /// <summary>
    /// SteamIdleCard 的 <c>OnLoaded</c> 覆写原本只有 <c>base.OnLoaded(e)</c>，删掉不改变行为。
    /// </summary>
    [Test]
    public void SteamIdleCardNoLongerCarriesAnEmptyOnLoadedOverride()
    {
        var text = ReadRepoFile("src", "BD.WTTS.Client.Plugins.SteamIdleCard", "UI", "Views", "Pages", "MainFramePage.axaml.cs");

        Assert.That(text, Does.Not.Contain("OnLoaded"));
    }

    /// <summary>
    /// GameTools 那份没有生产调用点的 <c>HandleWindowExtensions</c> 副本不应再回来，
    /// 被测的扩展方法必须来自 BD.WTTS.Client（见 <c>GM12HandleWindowExtensionsTest</c>）。
    /// </summary>
    [Test]
    public void TheGameToolsHandleWindowExtensionsCopyIsGone()
    {
        var path = Path.Combine(FindRepoRoot().FullName,
            "src", "BD.WTTS.Client.Plugins.GameTools", "Extensions", "HandleWindowExtensions.cs");

        Assert.That(File.Exists(path), Is.False);
    }

    #endregion
}
