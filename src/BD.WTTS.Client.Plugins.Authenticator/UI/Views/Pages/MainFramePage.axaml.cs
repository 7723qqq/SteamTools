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
        var item when ReferenceEquals(item, AuthenticatorTab) => typeof(AuthenticatorHomePage),
        var item when ReferenceEquals(item, SteamMarketTab) => typeof(SteamMarketManagePage),
        _ => null,
    };
}
