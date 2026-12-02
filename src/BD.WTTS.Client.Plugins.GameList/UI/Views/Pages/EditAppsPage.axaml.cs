using Avalonia.Controls;
using Avalonia.Interactivity;

namespace BD.WTTS.UI.Views.Pages;

public partial class EditAppsPage : PageBase<EditAppsPageViewModel>
{
    public EditAppsPage()
    {
        InitializeComponent();
        DataContext ??= new EditAppsPageViewModel();
    }

    /// <summary>
    /// 视图模型订阅了进程级的 SteamApps 缓存，而框架不会主动释放视图模型，
    /// 页面离开可视树时必须自行释放，否则每次导航到本页都会泄漏一个视图模型及其订阅。
    /// </summary>
    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);

        if (DataContext is EditAppsPageViewModel { Disposed: false } viewModel)
        {
            // 先断开绑定再释放，避免已释放的视图模型继续接收缓存推送
            DataContext = null;
            viewModel.Dispose();
        }
    }

    /// <summary>
    /// 页面实例可能被导航框架缓存复用，卸载时已释放的视图模型需要重新创建
    /// </summary>
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        if (DataContext is not EditAppsPageViewModel { Disposed: false })
            DataContext = new EditAppsPageViewModel();
    }
}
