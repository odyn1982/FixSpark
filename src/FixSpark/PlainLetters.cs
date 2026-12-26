using System.Windows;
using System.Windows.Input;

namespace FixSpark;

/// <summary>
/// Sama litera nie naciska przycisków. WPF robi to także bez Alt, gdy kursor nie stoi w polu tekstowym,
/// więc jedno „w” na przycisku wysłałoby zgłoszenie do internetu.
/// </summary>
internal static class PlainLetters
{
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(Window), UIElement.TextInputEvent, new TextCompositionEventHandler(OnText));

    /// <summary>Tu dochodzi tylko tekst, którego nie wzięło żadne pole ani lista. Litera z Alt jest w SystemText.</summary>
    private static void OnText(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length > 0 && e.SystemText.Length == 0)
        {
            e.Handled = true;
        }
    }
}
