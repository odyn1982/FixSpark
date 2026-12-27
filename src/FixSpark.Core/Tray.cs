namespace FixSpark.Core;

/// <summary>Ikona przy zegarze.</summary>
public interface ITrayIcon
{
    /// <returns>Fałsz, gdy Windows nie przyjął ikony, np. nie działa pasek zadań.</returns>
    bool Show();

    void Hide();

    /// <summary>Pasek zadań uruchomił się od nowa, więc ikonę trzeba dodać jeszcze raz.</summary>
    /// <returns>Fałsz, gdy Windows jej teraz nie przyjął; prawda także wtedy, gdy ikony ma nie być.</returns>
    bool Renew();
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
    private const int RenewTries = 20;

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

    /// <summary>
    /// Pasek zadań uruchomił się od nowa. Zaraz po starcie potrafi odmówić, więc są kolejne próby,
    /// a gdy żadna się nie uda, wraca schowane okno, bo bez ikony nie byłoby go widać.
    /// </summary>
    public async Task RenewIconAsync(TimeProvider? time = null)
    {
        for (var left = RenewTries; !_icon.Renew(); left--)
        {
            if (left == 0)
            {
                if (Window is { IsHidden: true } hidden)
                {
                    hidden.Restore();
                }

                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), time ?? TimeProvider.System);
        }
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
