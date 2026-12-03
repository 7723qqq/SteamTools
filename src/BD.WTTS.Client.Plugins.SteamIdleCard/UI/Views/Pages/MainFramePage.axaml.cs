using ReactiveUI.Avalonia.Reactive;
using BD.SteamClient.Models;

namespace BD.WTTS.UI.Views.Pages;

public partial class MainFramePage : ReactiveUserControl<IdleCardPageViewModel>
{
    public MainFramePage()
    {
        InitializeComponent();
        DataContext ??= new IdleCardPageViewModel();
    }
}
