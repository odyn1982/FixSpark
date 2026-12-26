namespace FixSpark.Core;

/// <summary>Ikona przy zegarze.</summary>
public interface ITrayIcon
{
    /// <returns>Fałsz, gdy Windows nie przyjął ikony, np. nie działa pasek zadań.</returns>
    bool Show();

    void Hide();
}

/// <summary>Okno, które można schować do ikony przy zegarze.</summary>
public interface ITrayWindow
{
    bool IsHidden { get; }

    void Hide();

    void Minimize();

    /// <summary>Pokazuje okno na wierzchu.</summary>
    void Restore();
}

/// <summary>Kiedy okno chowa się do zasobnika i kiedy widać w nim ikonę. Schowanego okna bez ikony nie dałoby się przywrócić.</summary>
public sealed class Tray
{
    private readonly AppSettings _settings;
    private readonly ITrayIcon _icon;

    public Tray(AppSettings settings, ITrayIcon icon)
    {
        (_settings, _icon) = (settings, icon);
        settings.Changed += Update;
        Update();
    }

    /// <summary>Okno główne; null, gdy jest zamknięte.</summary>
    public ITrayWindow? Window { get; set; }

    /// <summary>Osoba wybrała „Zakończ”, więc zamykanie naprawdę zamyka.</summary>
    public bool IsQuitting { get; set; }

    /// <summary>Okno zostało zminimalizowane.</summary>
    public void OnMinimized()
    {
        if (_settings.Current.MinimizeToTray && _icon.Show())
        {
            Window?.Hide();
        }
    }

    /// <summary>Osoba zamyka okno.</summary>
    /// <returns>Prawda = program działa dalej, więc okno ma się nie zamykać.</returns>
    public bool HoldsClosing()
    {
        if (IsQuitting || !_settings.Current.CloseToTray)
        {
            return false;
        }

        if (_icon.Show())
        {
            Window?.Hide();
        }
        else
        {
            Window?.Minimize();
        }

        return true;
    }

    public void Restore()
    {
        Window?.Restore();
        Update();
    }

    private void Update()
    {
        if (_settings.Current is { MinimizeToTray: true } or { CloseToTray: true } || Window is { IsHidden: true })
        {
            _icon.Show();
        }
        else
        {
            _icon.Hide();
        }
    }
}
