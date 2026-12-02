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
            .Subscribe()
            .AddTo(this);

        // 加速必须经由服务命令执行，仅翻转 IsAccelerated 会让界面显示已加速而实际并未加速
        GameAcceleratorCommand = GameAcceleratorService.Current.GameAcceleratorCommand;
    }
}
