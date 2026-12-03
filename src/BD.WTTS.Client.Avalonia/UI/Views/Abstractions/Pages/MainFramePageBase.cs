namespace BD.WTTS.UI.Views.Pages;

/// <summary>
/// 插件主框架页的共享实现：顶部页签 + 内嵌导航框架
/// <para>
/// 各插件的 <c>MainFramePage</c> 里 <c>Tabs</c> 与 <c>InnerNavFrame</c> 是 XAML 生成的私有字段，
/// 这里用抽象属性把两者交给基类，导航失败处理、页签选中订阅与导航判定只保留一份。
/// </para>
/// </summary>
public abstract class MainFramePageBase : UserControl
{
    /// <summary>
    /// 页签控件，对应 XAML 中的 <c>Tabs</c>
    /// </summary>
    protected abstract TabStrip TabStripControl { get; }

    /// <summary>
    /// 内嵌导航框架，对应 XAML 中的 <c>InnerNavFrame</c>
    /// </summary>
    protected abstract Frame NavigationFrame { get; }

    /// <summary>
    /// 在 <c>InitializeComponent()</c> 之后调用，订阅顺序与各插件原有实现一致：
    /// 先 <c>NavigationFailed</c> 再 <c>SelectionChanged</c>
    /// </summary>
    /// <param name="logTag">日志分类名</param>
    /// <param name="pageFaultMessage">导航失败时提示的文案</param>
    protected void InitializeMainFrame(string logTag, string pageFaultMessage)
    {
        NavigationFrame.NavigationFailed += (_, args) =>
        {
            Log.Error(logTag, args.Exception,
                "Could not navigate to nested page {page}.", args.SourcePageType?.FullName);
            Toast.Show(ToastIcon.Error, pageFaultMessage);
        };

        SubscribeTabSelection();
    }

    /// <summary>
    /// 只订阅页签选中变更，用于单独回退 <see cref="InitializeMainFrame"/> 里的导航失败处理
    /// </summary>
    protected void SubscribeTabSelection() => TabStripControl.SelectionChanged += Tabs_SelectionChanged;

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        EnsureInitialSelection();
    }

    /// <summary>
    /// 首次加载时确保有选中项，已经有选中项时直接导航
    /// </summary>
    protected virtual void EnsureInitialSelection()
    {
        var tabs = TabStripControl;
        if (tabs.SelectedIndex < 0 && tabs.ItemCount > 0)
            tabs.SelectedIndex = 0;
        else
            ShowSelectedPage();
    }

    void Tabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ShouldShowPageOnSelectionChanged(e))
            ShowSelectedPage();
    }

    /// <summary>
    /// 页签选中变更时是否需要导航
    /// </summary>
    protected virtual bool ShouldShowPageOnSelectionChanged(SelectionChangedEventArgs e)
        => IsLoaded && ReferenceEquals(e.Source, TabStripControl);

    /// <summary>
    /// 导航到当前选中项对应的页面
    /// </summary>
    protected virtual void ShowSelectedPage()
    {
        var pageType = ResolvePageType(TabStripControl.SelectedItem);

        if (pageType is not null && NavigationFrame.CurrentSourcePageType != pageType)
            NavigationFrame.Navigate(pageType, null, FrameEffect.NoTransition);
    }

    /// <summary>
    /// 选中项对应的页面类型，没有对应页面时返回 <see langword="null"/>
    /// </summary>
    protected abstract Type? ResolvePageType(object? selectedItem);
}
