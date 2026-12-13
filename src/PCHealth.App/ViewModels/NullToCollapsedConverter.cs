using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PCHealth.App.ViewModels;

/// <summary>
/// Visible when the value is non-null (and not an empty string), Collapsed otherwise.
/// With ConverterParameter "invert", the other way round.
/// </summary>
public sealed class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool present = value is not null && value is not string { Length: 0 };
        if (parameter is "invert") present = !present;
        return present ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
