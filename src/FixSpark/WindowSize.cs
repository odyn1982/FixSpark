using System.Windows;

namespace FixSpark;

internal static class WindowSize
{
    /// <summary>Okno nie jest większe niż miejsce na ekranie, np. przy 1366×768 i powiększeniu 150%.</summary>
    public static void FitToScreen(this Window window)
    {
        var area = SystemParameters.WorkArea;
        window.Width = Math.Min(window.Width, area.Width);
        window.Height = Math.Min(window.Height, area.Height);
        window.MinWidth = Math.Min(window.MinWidth, area.Width);
        window.MinHeight = Math.Min(window.MinHeight, area.Height);
    }
}
