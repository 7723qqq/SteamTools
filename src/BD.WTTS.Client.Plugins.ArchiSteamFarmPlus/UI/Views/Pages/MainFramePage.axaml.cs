using Avalonia.Controls.Primitives;

namespace BD.WTTS.UI.Views.Pages;

public partial class MainFramePage : MainFramePageBase
{
    public MainFramePage()
    {
        InitializeComponent();
        InitializeMainFrame(nameof(MainFramePage), BDStrings.Error_PageFault);
    }

    protected override TabStrip TabStripControl => Tabs;

    protected override Frame NavigationFrame => InnerNavFrame;

    protected override Type? ResolvePageType(object? selectedItem) => selectedItem switch
    {
        var item when ReferenceEquals(item, ArchiSteamFarmTab) => typeof(ArchiSteamFarmPage),
        var item when ReferenceEquals(item, BotTab) => typeof(BotPage),
        var item when ReferenceEquals(item, SettingsTab) => typeof(ASFSettingsPage),
        _ => null,
    };
}
