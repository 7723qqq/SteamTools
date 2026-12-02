using System.Collections;
using System.Globalization;
using Avalonia;
using Avalonia.Data;
using BD.WTTS.Converters;

namespace BD.WTTS.UnitTest;

/// <summary>
/// Avalonia 转换器与集合扩展回归测试（任务 AV09）
/// </summary>
public sealed class AV09AvaloniaConvertersTest
{
    static object?[] Materialize(IEnumerable batch) => batch.Cast<object?>().ToArray();

    #region Batch

    /// <summary>
    /// <c>Batch</c> 在 size ≤ 0 时必须立刻失败，原实现会分配长度为 0 的桶并在写入时抛
    /// <see cref="IndexOutOfRangeException"/>，负数则抛 <see cref="OverflowException"/>。
    /// </summary>
    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(int.MinValue)]
    public void BatchRejectsNonPositiveSize(int size)
    {
        var source = new object[] { 1, 2, 3 };
        Assert.That(() => source.Batch(size), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(() => source.Batch(size).ToList(), Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public void BatchKeepsOrderAndSplitsTheTail()
    {
        var batches = new object[] { 1, 2, 3, 4, 5 }.Batch(2).Select(Materialize).ToArray();

        Assert.That(batches, Has.Length.EqualTo(3));
        Assert.That(batches[0], Is.EqualTo(new object?[] { 1, 2 }));
        Assert.That(batches[1], Is.EqualTo(new object?[] { 3, 4 }));
        Assert.That(batches[2], Is.EqualTo(new object?[] { 5 }));
    }

    [Test]
    public void BatchWithExactMultipleDoesNotEmitAnEmptyTail()
    {
        var batches = new object[] { 1, 2, 3, 4 }.Batch(2).Select(Materialize).ToArray();

        Assert.That(batches, Has.Length.EqualTo(2));
        Assert.That(batches.All(x => x.Length == 2), Is.True);
    }

    [Test]
    public void BatchDoesNotReuseTheYieldedBucket()
    {
        var batches = new object[] { 1, 2, 3, 4 }.Batch(2).ToArray();

        Assert.That(Materialize(batches[0]), Is.EqualTo(new object?[] { 1, 2 }));
        Assert.That(Materialize(batches[1]), Is.EqualTo(new object?[] { 3, 4 }));
    }

    [Test]
    public void BatchOfEmptySourceYieldsNothing()
    {
        Assert.That(Array.Empty<object>().Batch(3), Is.Empty);
    }

    #endregion

    #region RangeToSweepConverter

    static object? ConvertSweep(params object?[] values)
        => new RangeToSweepConverter().Convert(values, typeof(double), null, CultureInfo.InvariantCulture);

    [TestCase(0d, 0d, 100d, 0d)]
    [TestCase(50d, 0d, 100d, 180d)]
    [TestCase(100d, 0d, 100d, 360d)]
    [TestCase(50d, 0d, 200d, 90d)]
    public void SweepFollowsTheValueInsideTheRange(double value, double minimum, double maximum, double expected)
    {
        Assert.That(ConvertSweep(value, minimum, maximum), Is.EqualTo(expected));
    }

    /// <summary>
    /// 最小值等于最大值时原实现会除以零，把 NaN 或无穷大交给圆弧几何。
    /// </summary>
    [TestCase(0d, 0d)]
    [TestCase(50d, 50d)]
    [TestCase(100d, 100d)]
    public void DegenerateRangeYieldsNoSweep(double value, double range)
    {
        var result = ConvertSweep(value, range, range);

        Assert.That(result, Is.EqualTo(0d));
        Assert.That(double.IsFinite((double)result!), Is.True);
    }

    [Test]
    public void MissingValuesDoNotThrow()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => ConvertSweep(), Throws.Nothing);
            Assert.That(() => ConvertSweep(50d), Throws.Nothing);
            Assert.That(() => ConvertSweep(50d, 0d), Throws.Nothing);
            Assert.That(() => ConvertSweep(null, null, null), Throws.Nothing);
        });
    }

    [Test]
    public void UnsetValuesFallBackToTheDefaultRange()
    {
        Assert.That(ConvertSweep(50d, AvaloniaProperty.UnsetValue, AvaloniaProperty.UnsetValue), Is.EqualTo(180d));
    }

    #endregion

    #region VisibleStringConverter

    static object? ConvertVisible(params object?[] values)
        => new VisibleStringConverter().Convert(values, typeof(string), null, CultureInfo.InvariantCulture);

    [Test]
    public void VisibleFlagSelectsTheSecondOrThirdValue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ConvertVisible(true, "shown"), Is.EqualTo("shown"));
            Assert.That(ConvertVisible(false, "shown", "hidden"), Is.EqualTo("hidden"));
            Assert.That(ConvertVisible(false, "shown"), Is.Null);
        });
    }

    /// <summary>
    /// 首个值不是布尔值（绑定尚未解析）时原实现把整个 <see cref="IList{T}"/> 返回给绑定目标，
    /// 界面会显示列表的类型名。
    /// </summary>
    [TestCase(null)]
    [TestCase("not a flag")]
    public void NonBooleanFlagKeepsTheCurrentTargetValue(object? flag)
    {
        Assert.That(ConvertVisible(flag, "shown"), Is.SameAs(BindingOperations.DoNothing));
    }

    [Test]
    public void EmptyValuesKeepTheCurrentTargetValue()
    {
        Assert.That(ConvertVisible(), Is.SameAs(BindingOperations.DoNothing));
    }

    #endregion
}
