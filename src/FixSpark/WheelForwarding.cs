using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FixSpark;

/// <summary>
/// Kółko myszy nad polem albo listą, której nie ma już gdzie przewinąć, przewija całe okno.
/// Bez tego WPF zatrzymuje je w środku, także nad pustym opisem, a nad zamkniętą listą rozwijaną zmienia wybór.
/// </summary>
public static class WheelForwarding
{
    /// <summary>Lista rozwijana, gdy jest zamknięta, oddaje kółko oknu. Włącza to wspólny styl.</summary>
    public static readonly DependencyProperty SkipsClosedListProperty = DependencyProperty.RegisterAttached(
        "SkipsClosedList", typeof(bool), typeof(WheelForwarding), new PropertyMetadata(false, OnSkipsClosedListChanged));

    public static bool GetSkipsClosedList(DependencyObject element) => (bool)element.GetValue(SkipsClosedListProperty);

    public static void SetSkipsClosedList(DependencyObject element, bool value) => element.SetValue(SkipsClosedListProperty, value);

    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));

    private static void OnSkipsClosedListChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var list = (ComboBox)element;
        list.PreviewMouseWheel -= OnListWheel;
        if (e.NewValue is true)
        {
            list.PreviewMouseWheel += OnListWheel;
        }
    }

    private static void OnListWheel(object sender, MouseWheelEventArgs e)
    {
        var list = (ComboBox)sender;
        if (!list.IsDropDownOpen)
        {
            Scroll(Outer(list), e);
        }
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        if (Outer(e.OriginalSource as DependencyObject) != viewer
            || (e.Delta > 0 ? viewer.VerticalOffset > 0 : viewer.VerticalOffset < viewer.ScrollableHeight)
            || Outer(Parent(viewer)) is not { } outer)
        {
            return;
        }

        Scroll(outer, e);
    }

    private static void Scroll(ScrollViewer? outer, MouseWheelEventArgs e)
    {
        e.Handled = true;
        outer?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
    }

    private static ScrollViewer? Outer(DependencyObject? element)
    {
        while (element is not (null or ScrollViewer))
        {
            element = Parent(element);
        }

        return element as ScrollViewer;
    }

    private static DependencyObject? Parent(DependencyObject element) =>
        element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
}
