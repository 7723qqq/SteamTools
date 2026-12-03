using Avalonia.Controls.Primitives;

namespace BD.WTTS.UI.Views.Pages;

public partial class MainFramePage : MainFramePageBase
{
    public MainFramePage()
    {
        InitializeComponent();
        // 行为变更（QUAL27，已批准）：补上与其它插件一致的 NavigationFailed 处理。
        // 只回退这一项时，把下面这行换成 SubscribeTabSelection(); 其余行为与原来一致。
        InitializeMainFrame(nameof(MainFramePage), Strings.Error_PageFault);
    }

    protected override TabStrip TabStripControl => Tabs;

    protected override Frame NavigationFrame => InnerNavFrame;

    protected override void EnsureInitialSelection()
    {
        if (TabStripControl.SelectedItem is null)
            TabStripControl.SelectedItem = BorderlessTab;
        else
            ShowSelectedPage();
    }

    protected override Type? ResolvePageType(object? selectedItem) =>
        ReferenceEquals(selectedItem, BorderlessTab) ? typeof(BorderlessGamePage) : null;
}
