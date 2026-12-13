using System.Globalization;
using System.Windows.Data;

namespace EdgeNotificationHub;

internal sealed class Below : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double size && size < double.Parse((string)parameter, CultureInfo.InvariantCulture);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

internal sealed class CardWidth : IMultiValueConverter
{
    // Saved widths override the style. Fit whole default cards, keeping overflow in the scrolling row.
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        const double minimum = 166;
        if (values is not [double width, int count, bool bar, bool metrics] || count < 1) return minimum;
        // The standard top/bottom strip fits four shortcuts and two meters side by side.
        if (bar) return Math.Floor(width / Math.Min(count, metrics ? 2 : 4));
        int slots = Math.Max(3, (int)(width / minimum));
        double smallest = minimum;
        if (!metrics && count >= 4 && width >= 4 * CardSizing.MinimumWorkWidth)
        {
            slots = Math.Max(4, slots);
            smallest = CardSizing.MinimumWorkWidth;
        }
        return Math.Clamp(Math.Floor(width / Math.Min(count, slots)), smallest, 400);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
