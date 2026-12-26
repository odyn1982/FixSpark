using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FixSpark;

/// <summary>
/// Kółko myszy nad polem albo listą, której nie ma już gdzie przewinąć, przewija całe okno.
/// Bez tego WPF zatrzymuje je w środku, także nad pustym opisem.
/// </summary>
internal static class WheelForwarding
{
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        if (Outer(e.OriginalSource as DependencyObject) != viewer
            || (e.Delta > 0 ? viewer.VerticalOffset > 0 : viewer.VerticalOffset < viewer.ScrollableHeight)
            || Outer(Parent(viewer)) is not { } outer)
        {
            return;
        }

        e.Handled = true;
        outer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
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
