namespace BD.WTTS.UI.ViewModels;

/// <summary>
/// 游戏加速视图模型
/// </summary>
public sealed partial class GameAcceleratorViewModel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GameAcceleratorViewModel"/> class.
    /// </summary>
    public GameAcceleratorViewModel()
    {
        GameAcceleratorService.Current.Games
            .Connect()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SortAndBind(out _Games, new LastAccelerateTimeComparer())
            .Subscribe();

        GameAcceleratorCommand = ReactiveCommand.Create<XunYouGameViewModel>(app =>
        {
            app.IsAccelerated = !app.IsAccelerated;
        });
    }
}
