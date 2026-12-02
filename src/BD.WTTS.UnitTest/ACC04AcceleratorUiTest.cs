using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using BD.WTTS.UI.Views.Controls;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 加速器界面回归测试（任务 ACC04）
/// </summary>
public sealed class ACC04AcceleratorUiTest
{
    static readonly Color HighPingColor = Color.Parse("#FFFF4F58");

    static readonly Color NormalPingColor = Color.Parse("#FF47A42B");

    static object? ConvertPing(IMultiValueConverter converter, uint pingValue, bool pingValueIsInvalid, Type targetType)
        => converter.Convert(new object?[] { pingValue, pingValueIsInvalid }, targetType, null, CultureInfo.InvariantCulture);

    /// <summary>
    /// <c>XunYouGameViewModel.SetPingValue</c> 在延迟 ≥1000ms 时会把 <c>PingValue</c> 归零并置 <c>PingValueIsInvalid</c>，
    /// 游戏卡片必须显示占位符与高延迟配色，而不是健康的 0ms。
    /// </summary>
    [Test]
    public void InvalidPingRendersPlaceholderAndHighPingBrush()
    {
        var text = ConvertPing(GameAppItem.PingTextConverter, pingValue: 0u, pingValueIsInvalid: true, typeof(string));
        Assert.That(text, Is.EqualTo(GameAppItem.InvalidPingText));

        var brush = ConvertPing(GameAppItem.PingBrushConverter, pingValue: 0u, pingValueIsInvalid: true, typeof(IBrush));
        Assert.That(brush, Is.InstanceOf<ImmutableSolidColorBrush>());
        Assert.That(((ImmutableSolidColorBrush)brush!).Color, Is.EqualTo(HighPingColor));
    }

    [TestCase(0u, "0")]
    [TestCase(35u, "35")]
    [TestCase(120u, "120")]
    [TestCase(999u, "999")]
    public void ValidPingRendersMeasuredValue(uint pingValue, string expected)
    {
        var text = ConvertPing(GameAppItem.PingTextConverter, pingValue, pingValueIsInvalid: false, typeof(string));
        Assert.That(text, Is.EqualTo(expected));
    }

    [TestCase(0u, false, false)]
    [TestCase(120u, false, false)]
    [TestCase(121u, false, true)]
    [TestCase(999u, false, true)]
    [TestCase(0u, true, true)]
    [TestCase(30u, true, true)]
    public void PingBrushFollowsThresholdUnlessPingIsInvalid(uint pingValue, bool pingValueIsInvalid, bool highPing)
    {
        var brush = ConvertPing(GameAppItem.PingBrushConverter, pingValue, pingValueIsInvalid, typeof(IBrush));
        Assert.That(brush, Is.InstanceOf<ImmutableSolidColorBrush>());
        Assert.That(((ImmutableSolidColorBrush)brush!).Color, Is.EqualTo(highPing ? HighPingColor : NormalPingColor));
    }

    /// <summary>
    /// 缺少绑定值时不能抛异常，界面回退到默认行为。
    /// </summary>
    [Test]
    public void MissingValuesDoNotThrow()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => GameAppItem.PingTextConverter.Convert(new object?[] { null, null }, typeof(string), null, CultureInfo.InvariantCulture), Throws.Nothing);
            Assert.That(() => GameAppItem.PingBrushConverter.Convert(new object?[] { null, null }, typeof(IBrush), null, CultureInfo.InvariantCulture), Throws.Nothing);
            Assert.That(GameAppItem.PingBrushConverter.Convert(new object?[] { null, null }, typeof(IBrush), null, CultureInfo.InvariantCulture), Is.InstanceOf<ImmutableSolidColorBrush>());
        });
    }
}
