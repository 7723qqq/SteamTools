namespace BD.WTTS.Converters;

public sealed class VisibleStringConverter : IMultiValueConverter
{
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count >= 2 && values.FirstOrDefault() is bool isVisble)
        {
            if (isVisble)
            {
                return values[1];
            }
            else if (values.Count >= 3)
            {
                return values[2];
            }
            else
            {
                return null;
            }
        }
        // The first value is not a flag yet (an unset binding for example), keep the previous value
        // instead of handing the raw value list to the target.
        return this.DoNothing();
    }

}
