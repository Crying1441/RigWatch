using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace RigWatch.App.Theme;

/// <summary>Hides an element but keeps its space, so neighbouring cards stay aligned.</summary>
public sealed class BoolToHiddenConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Hidden;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
