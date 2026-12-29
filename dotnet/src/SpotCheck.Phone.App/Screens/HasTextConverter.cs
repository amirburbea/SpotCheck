using System.Globalization;

namespace SpotCheck.Phone.App.Screens;

/// <summary>Hides a label that has nothing to say.</summary>
internal sealed class HasTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => !string.IsNullOrEmpty(value as string);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
