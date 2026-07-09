using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace MyFreeBikeControlApp.ViewModels;

/// <summary>Bool → Visibility (true = Visible, false = Collapsed). Singleton for x:Static use.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public static readonly BoolToVisibilityConverter Instance = new();

    public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        => (value is true) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        => value is Visibility.Visible;
}

/// <summary>Bool → Opacity used to gray out unbound rows (true = 0.45, false = 1.0).</summary>
public sealed class BoolToOpacityConverter : IValueConverter
{
    public static readonly BoolToOpacityConverter Instance = new();

    public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        => (value is true) ? 0.45 : 1.0;

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
