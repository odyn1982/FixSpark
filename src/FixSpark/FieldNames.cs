using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FixSpark;

/// <summary>Podaje czytnikowi ekranu nazwę pola z jego etykiety. Włącza to wspólny styl etykiety.</summary>
public static class FieldNames
{
    /// <summary>Pole, do którego prowadzi etykieta.</summary>
    public static readonly DependencyProperty FieldProperty = DependencyProperty.RegisterAttached(
        "Field", typeof(UIElement), typeof(FieldNames), new PropertyMetadata(null, OnFieldChanged));

    public static UIElement? GetField(DependencyObject element) => (UIElement?)element.GetValue(FieldProperty);

    public static void SetField(DependencyObject element, UIElement? value) => element.SetValue(FieldProperty, value);

    private static void OnFieldChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is UIElement field)
        {
            AutomationProperties.SetLabeledBy(field, (Label)element);
        }
    }
}
