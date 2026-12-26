using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FixSpark;

/// <summary>Pokazuje element, gdy wartość coś zawiera: prawda, niepusty tekst, liczba większa od zera albo niepusta lista.</summary>
[ValueConversion(typeof(object), typeof(Visibility))]
public sealed class ShownConverter : IValueConverter
{
    /// <summary>Odwrotnie: pokazuje element, gdy wartość jest pusta.</summary>
    public bool WhenEmpty { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isEmpty = value is null or false or 0
            || (value is string text && string.IsNullOrWhiteSpace(text))
            || value is ICollection { Count: 0 };
        return isEmpty == WhenEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
