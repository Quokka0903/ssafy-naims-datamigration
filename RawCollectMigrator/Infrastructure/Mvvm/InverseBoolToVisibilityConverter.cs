using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace RawCollectMigrator.Infrastructure.Mvvm;

/// <summary>bool 을 반대로 표시 여부로 바꾼다: true = Collapsed, false = Visible.</summary>
[ValueConversion(typeof(bool), typeof(Visibility))]
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && v != Visibility.Visible;
}
