using BD.WTTS.Client.Resources;

namespace BD.WTTS.UI.Views.Pages;

public partial class ScriptPage : PageBase<ScriptPageViewModel>
{
    public ScriptPage()
    {
        InitializeComponent();
        // 页面每次导航都会重建，视图模型使用缓存实例，避免每次导航都新增一条对单例脚本列表的订阅
        this.SetViewModel<ScriptPageViewModel>(true);

        //StoreButton.Click += StoreButton_Click;
    }

    //private async void StoreButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    //{
    //    var model = new ScriptStorePageViewModel();
    //    await IWindowManager.Instance.ShowTaskDialogAsync(model,
    //                   Strings.ScriptStore,
    //                   pageContent: new ScriptStorePage(),
    //                   isCancelButton: true);
    //}
}
