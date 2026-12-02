using Avalonia;
using Avalonia.Controls;
using BD.WTTS.UI.Views.Controls;

namespace BD.WTTS.UnitTest;

/// <summary>
/// <c>FixedWrapPanel</c> 布局回归测试（任务 AV09）
/// </summary>
public sealed class AV09FixedWrapPanelTest
{
    static FixedWrapPanel CreatePanel(int itemsPerLine, double spacing, int children = 3)
    {
        var panel = new FixedWrapPanel { ItemsPerLine = itemsPerLine, Spacing = spacing };
        for (var i = 0; i < children; i++)
            panel.Children.Add(new Border { Width = 10, Height = 10 });
        return panel;
    }

    /// <summary>
    /// <c>Spacing</c> 参与测量与排列，原实现只对 <c>ItemsPerLine</c> 声明了 AffectsMeasure，
    /// 运行时修改间距不会重新布局。
    /// </summary>
    [Test]
    public void SpacingChangeInvalidatesMeasure()
    {
        var panel = CreatePanel(itemsPerLine: 2, spacing: 0);
        panel.Measure(new Size(100, 100));
        Assert.That(panel.IsMeasureValid, Is.True);

        panel.Spacing = 5;

        Assert.That(panel.IsMeasureValid, Is.False);
    }

    /// <summary>
    /// <c>ItemsPerLine</c> 变化同样必须使布局失效（原有行为，防止修复时回退）。
    /// </summary>
    [Test]
    public void ItemsPerLineChangeInvalidatesMeasure()
    {
        var panel = CreatePanel(itemsPerLine: 2, spacing: 5);
        panel.Measure(new Size(100, 100));
        Assert.That(panel.IsMeasureValid, Is.True);

        panel.ItemsPerLine = 3;

        Assert.That(panel.IsMeasureValid, Is.False);
    }

    /// <summary>
    /// <c>ItemsPerLine</c> 为 0 时原实现会除以零，子项以无限宽度排列；为负数时得到负宽度。
    /// </summary>
    [TestCase(0)]
    [TestCase(-2)]
    public void NonPositiveItemsPerLineArrangesFiniteChildBounds(int itemsPerLine)
    {
        // 没有固定宽度的子项会填满分配到的矩形，可以直接观察面板算出的列宽
        var panel = new FixedWrapPanel { ItemsPerLine = itemsPerLine, Spacing = 5 };
        panel.Children.Add(new Border());
        panel.Children.Add(new Border());
        panel.Measure(new Size(100, 100));
        panel.Arrange(new Rect(0, 0, 100, 100));

        var widths = panel.Children.Cast<Control>().Select(x => x.Bounds.Width).ToArray();

        Assert.That(widths, Is.All.EqualTo(100d));
    }

    [Test]
    public void NonPositiveItemsPerLineStaysMeasurable()
    {
        var panel = CreatePanel(itemsPerLine: 0, spacing: 5);
        panel.Measure(new Size(100, 100));
        var size = panel.DesiredSize;

        Assert.That(double.IsFinite(size.Width), Is.True, $"width was {size.Width}");
        Assert.That(double.IsFinite(size.Height), Is.True, $"height was {size.Height}");
    }

    [Test]
    public void NonPositiveItemsPerLineStaysArrangeable()
    {
        var panel = CreatePanel(itemsPerLine: 0, spacing: 5);
        panel.Measure(new Size(100, 100));

        Assert.That(() => panel.Arrange(new Rect(0, 0, 100, 100)), Throws.Nothing);
        Assert.That(panel.Bounds.Width, Is.EqualTo(100d));
    }

    [Test]
    public void MeasureSumsChildWidthsAndSpacing()
    {
        var panel = CreatePanel(itemsPerLine: 2, spacing: 10, children: 2);

        panel.Measure(new Size(110, 50));
        var size = panel.DesiredSize;

        // 2 个 10 宽的子项加 1 个 10 的间距
        Assert.That(size.Width, Is.EqualTo(30d));
        Assert.That(size.Height, Is.EqualTo(10d));
    }

    [Test]
    public void SpacingIsAppliedBetweenLines()
    {
        var panel = CreatePanel(itemsPerLine: 2, spacing: 10, children: 4);

        panel.Measure(new Size(110, 50));
        var size = panel.DesiredSize;

        // 两行各 10 高，中间 1 个 10 的间距
        Assert.That(size.Height, Is.EqualTo(30d));
    }
}
