using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using BD.WTTS.UI.Views.Controls;

namespace BD.WTTS.UI.Views.Pages;

public partial class MainFramePage : MainFramePageBase
{
    CancellationTokenSource? serviceWait;

    public MainFramePage()
    {
        InitializeComponent();
        InitializeMainFrame(nameof(MainFramePage), Strings.Error_PageFault);
    }

    protected override TabStrip TabStripControl => Tabs;

    protected override Frame NavigationFrame => InnerNavFrame;

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        serviceWait?.Cancel();
        serviceWait = null;
        base.OnUnloaded(e);
    }

    void ShowServiceWaiting(bool waiting)
    {
        WaitingForService.IsVisible = true;
        ServiceProgress.IsVisible = waiting;
        ServiceLoadingText.IsVisible = waiting;
        ServiceErrorText.IsVisible = !waiting;
        ServiceFailureActions.IsVisible = !waiting;
    }

    private async void RetryServiceButton_Click(object? sender, RoutedEventArgs e)
    {
        RetryServiceButton.IsEnabled = false;
        ShowServiceWaiting(true);
        try
        {
            await Plugin.Instance.OnInitializeAsync();
            serviceWait?.Cancel();
            serviceWait = null;
            ShowSelectedPage();
        }
        catch (Exception ex)
        {
            Log.Error(nameof(MainFramePage), ex, "Accelerator service restart failed.");
            if (IsLoaded && !Plugin.Instance.ServicesReady.IsCompletedSuccessfully)
                ShowServiceWaiting(false);
        }
        finally
        {
            RetryServiceButton.IsEnabled = true;
        }
    }

    private async void ViewServiceLogsButton_Click(object? sender, RoutedEventArgs e) => await LogFilesDialog.ShowAsync(this,
        Path.Combine(IApplication.LogDirPath, AssemblyInfo.Accelerator), Strings.CommunityFix_ProxyLog);

    // 与其它插件不同，这里不检查 IsLoaded：ShowSelectedPage 开头自己会判定
    protected override bool ShouldShowPageOnSelectionChanged(SelectionChangedEventArgs e)
        => ReferenceEquals(e.Source, TabStripControl);

    protected override async void ShowSelectedPage()
    {
        if (!IsLoaded || serviceWait != null)
            return;

        if (!Design.IsDesignMode && Plugin.Instance.ServicesReady is { IsCompletedSuccessfully: false } ready)
        {
            using var wait = new CancellationTokenSource();
            serviceWait = wait;
            ShowServiceWaiting(true);
            try
            {
                try
                {
                    await ready.WaitAsync(TimeSpan.FromSeconds(15), wait.Token);
                }
                catch (TimeoutException) when (!ready.IsFaulted)
                {
                    wait.Token.ThrowIfCancellationRequested();
                    ShowServiceWaiting(false);
                    await ready.WaitAsync(wait.Token);
                }

                wait.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (wait.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Error(nameof(MainFramePage), ex, "Accelerator services could not be initialized.");
                if (!wait.IsCancellationRequested)
                    ShowServiceWaiting(false);
                return;
            }
            finally
            {
                if (ReferenceEquals(serviceWait, wait))
                    serviceWait = null;
            }
        }

        WaitingForService.IsVisible = false;
        var pageType = ResolvePageType(TabStripControl.SelectedItem);

        if (pageType is not null && NavigationFrame.CurrentSourcePageType != pageType)
            NavigationFrame.Navigate(pageType, null, FrameEffect.NoTransition);
    }

    protected override Type? ResolvePageType(object? selectedItem) => selectedItem switch
    {
        var item when ReferenceEquals(item, AcceleratorTab) => typeof(AcceleratorPage2),
        var item when ReferenceEquals(item, ScriptTab) => typeof(ScriptPage),
        _ => null,
    };
}
