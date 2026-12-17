using System.Globalization;
using System.Windows;
using System.Windows.Data;
using ReleaseBuilder.Core;

namespace ReleaseBuilder;

public sealed class NumberHeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is double number ? number.ToString(culture) : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = (System.Convert.ToString(value, culture) ?? "").Trim().Replace(',', '.');
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !ReleaseOptions.IsValidNumberHeight(number))
            return DependencyProperty.UnsetValue;
        return number;
    }
}
