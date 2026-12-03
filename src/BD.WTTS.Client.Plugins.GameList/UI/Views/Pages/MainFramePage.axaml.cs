using Avalonia.Controls.Primitives;

namespace BD.WTTS.UI.Views.Pages;

public partial class MainFramePage : MainFramePageBase
{
    public MainFramePage()
    {
        InitializeComponent();
        InitializeMainFrame(nameof(MainFramePage), Strings.Error_PageFault);
    }

    protected override TabStrip TabStripControl => Tabs;

    protected override Frame NavigationFrame => InnerNavFrame;

    protected override Type? ResolvePageType(object? selectedItem) => selectedItem switch
    {
        var item when ReferenceEquals(item, LibraryTab) => typeof(GameListPage),
        var item when ReferenceEquals(item, DownloadsTab) => typeof(DownloadPage),
        var item when ReferenceEquals(item, IdleAppsTab) => typeof(IdleAppsPage),
        var item when ReferenceEquals(item, EditAppsTab) => typeof(EditAppsPage),
        _ => null,
    };
}
