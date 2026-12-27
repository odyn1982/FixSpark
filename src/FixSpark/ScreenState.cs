using System.Runtime.InteropServices;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Czy Windows pozwala teraz pokazać powiadomienie.</summary>
internal sealed class ScreenState : IScreenState
{
    private const int Accepts = 5; // QUNS_ACCEPTS_NOTIFICATIONS; pozostałe to m.in. blokada, pełny ekran, prezentacja i ciche godziny.

    public bool AcceptsNotifications => SHQueryUserNotificationState(out var state) != 0 || state is Accepts or 0;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
