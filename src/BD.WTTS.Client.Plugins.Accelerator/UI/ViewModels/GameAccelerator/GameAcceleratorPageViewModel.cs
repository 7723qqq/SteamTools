namespace BD.WTTS.UI.ViewModels;

public sealed partial class GameAcceleratorPageViewModel
{
    public GameAcceleratorPageViewModel()
    {
        //GameAcceleratorService.Current.LoadGames();

        GameAcceleratorService.Current.Games
              .Connect()
              .ObserveOn(RxSchedulers.MainThreadScheduler)
              .SortAndBind(out _Games, new LastAccelerateTimeComparer())
              .Subscribe()
              .AddTo(this);
    }
}
