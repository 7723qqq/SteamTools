using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ReactiveUI.Avalonia.Reactive;
using System.CommandLine;

namespace BD.WTTS.UI.Views.Controls;

public partial class GameAppItem : UserControl
{
    private static readonly ImmutableSolidColorBrush HighPingBrush = new(0xFFFF4F58);
    private static readonly ImmutableSolidColorBrush NormalPingBrush = new(0xFF47A42B);

    /// <summary>
    /// 延迟无效时显示的占位文本
    /// </summary>
    public const string InvalidPingText = "--";

    /// <summary>
    /// 延迟配色，values[0] 为 <see cref="XunYouGameViewModel.PingValue"/>，values[1] 为 <see cref="XunYouGameViewModel.PingValueIsInvalid"/>
    /// </summary>
    /// <remarks>
    /// <see cref="XunYouGameViewModel.SetPingValue(uint)"/> 在延迟无效（≥1000ms）时会把 <see cref="XunYouGameViewModel.PingValue"/> 归零，
    /// 只绑定数值会把无效延迟显示成健康的 0ms，因此无效状态必须单独参与转换。
    /// </remarks>
    public static Avalonia.Data.Converters.IMultiValueConverter PingBrushConverter { get; } = new PingBrushValueConverter();

    /// <summary>
    /// 延迟文本，绑定同 <see cref="PingBrushConverter"/>
    /// </summary>
    public static Avalonia.Data.Converters.IMultiValueConverter PingTextConverter { get; } = new PingTextValueConverter();

    public static IValueConverter AccelerateOrStopTextConverter { get; } = new FuncValueConverter<bool, string>(
        static accelerated => accelerated ? Strings.GameAccelerator_Stop : Strings.GameAccelerator_Accelerate);

    sealed class PingBrushValueConverter : Avalonia.Data.Converters.IMultiValueConverter
    {
        public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
            => PingTextValueConverter.IsInvalid(values) || (values.Count > 0 && values[0] is uint ping && ping > 120)
                ? HighPingBrush
                : NormalPingBrush;
    }

    sealed class PingTextValueConverter : Avalonia.Data.Converters.IMultiValueConverter
    {
        public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
            => IsInvalid(values) ? InvalidPingText : values.Count > 0 ? values[0]?.ToString() : null;

        internal static bool IsInvalid(IList<object?> values) => values.Count > 1 && values[1] is true;
    }

    public static readonly StyledProperty<ICommand?> ButtonCommandProperty =
        AvaloniaProperty.Register<GameAppItem, ICommand?>(nameof(ButtonCommand), null, inherits: false, BindingMode.OneWay, null, null, enableDataValidation: true);

    public ICommand? ButtonCommand
    {
        get
        {
            return GetValue(ButtonCommandProperty);
        }

        set
        {
            SetValue(ButtonCommandProperty, value);
        }
    }

    public GameAppItem()
    {
        InitializeComponent();

#if DEBUG
        var data = new XunYouGameViewModel()
        {
            Id = 26276,
            Model = new XunYouGame
            {
                Id = 26276,
                Name = "VALORANT瓦洛兰特-Riot|Epic",
                IconUrl = "http://update.xunyou.com/gamelogo2014/26276.ico",
                LogoUrl = "https://image.xunyou.com/images/client/7/logo/26276.png",
                LogoMD5 = "https://www.xunyou.com/client/7/cover/26276.json",
                PicUrl = "https://image.xunyou.com/images/client/7/cover/26276.png",
                PicMD5 = "https://www.xunyou.com/client/7/logo/26276.json",
            },
            IsAccelerated = false,
            LastAccelerateTime = DateTime.Now.AddHours(-12),
            SelectedArea = new XunYouGameArea { Id = 1 },
            SelectedServer = new XunYouGameServer { Id = 2 },
        };

        Design.SetDataContext(this, data);
#endif
    }
}
