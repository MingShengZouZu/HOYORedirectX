using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using HOYORedirectX.Core.Config;

namespace HOYORedirectX.App.Views;

public sealed class InverseBoolToVisConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
            catch { }
        }
        return System.Windows.Media.Brushes.SlateGray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class CheckLevelToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is CheckLevel level
            ? level switch
            {
                CheckLevel.Ok => new SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 204, 113)),
                CheckLevel.Warning => new SolidColorBrush(System.Windows.Media.Color.FromRgb(243, 156, 18)),
                _ => new SolidColorBrush(System.Windows.Media.Color.FromRgb(231, 76, 60))
            }
            : System.Windows.Media.Brushes.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class CheckLevelToLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is CheckLevel level
            ? level switch
            {
                CheckLevel.Ok => "通过",
                CheckLevel.Warning => "注意",
                _ => "异常"
            }
            : "";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
