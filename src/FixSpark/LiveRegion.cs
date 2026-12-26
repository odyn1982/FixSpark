using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace FixSpark;

/// <summary>
/// Komunikat, który czytnik ekranu odczytuje po każdej zmianie. Samo AutomationProperties.LiveSetting nie wystarcza,
/// bo WPF nie zgłasza, że tekst się zmienił.
/// </summary>
public static class LiveRegion
{
    /// <summary>Polite: po tym, co czytnik właśnie mówi. Assertive: od razu.</summary>
    public static readonly DependencyProperty SettingProperty = DependencyProperty.RegisterAttached(
        "Setting", typeof(AutomationLiveSetting), typeof(LiveRegion), new PropertyMetadata(AutomationLiveSetting.Off, OnSettingChanged));

    // Wiązanie do własnego tekstu, bo nie trzyma elementu w pamięci tak jak DependencyPropertyDescriptor.
    private static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(LiveRegion), new PropertyMetadata(null, OnTextChanged));

    public static AutomationLiveSetting GetSetting(DependencyObject element) => (AutomationLiveSetting)element.GetValue(SettingProperty);

    public static void SetSetting(DependencyObject element, AutomationLiveSetting value) => element.SetValue(SettingProperty, value);

    private static void OnSettingChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        AutomationProperties.SetLiveSetting(element, (AutomationLiveSetting)e.NewValue);
        BindingOperations.SetBinding(
            element, TextProperty, new Binding { Path = new PropertyPath(TextBlock.TextProperty), RelativeSource = RelativeSource.Self, Mode = BindingMode.OneWay });
    }

    private static void OnTextChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty((string?)e.NewValue))
        {
            return;
        }

        // Komunikat bywa ukryty, dopóki jest pusty, więc najpierw musi się pokazać.
        var text = (TextBlock)element;
        text.Dispatcher.BeginInvoke(
            () =>
            {
                if (text.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                {
                    UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                }
            },
            DispatcherPriority.Background);
    }
}
