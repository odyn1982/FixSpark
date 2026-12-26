namespace FixSpark.Core;

/// <summary>
/// Okno Ustawień jest jedno: ostatni zapis z dwóch skasowałby programy i tokeny z pierwszego.
/// Zgłoszenie z innego programu czeka na jego zamknięcie. Do użycia z jednego wątku.
/// </summary>
public sealed class SettingsGate
{
    private readonly SingleDialog _dialog = new();
    private readonly TaskCompletionSource _firstClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private SettingsViewModel? _open;
    private int _waiting;

    /// <param name="create">Nowe ustawienia przy każdym otwarciu.</param>
    /// <param name="show">Pokazuje okno i wraca po jego zamknięciu.</param>
    /// <returns>Fałsz, gdy okno już jest otwarte.</returns>
    public bool Show(Func<SettingsViewModel> create, Action<SettingsViewModel> show)
    {
        if (!_dialog.Show(ShowNew))
        {
            return false;
        }

        _firstClosed.TrySetResult();
        return true;

        void ShowNew()
        {
            _open = create();
            _open.HasWaitingData = _waiting > 0;
            try
            {
                show(_open);
            }
            finally
            {
                _open = null;
            }
        }
    }

    /// <summary>Kończy się, gdy Ustawienia są zamknięte.</summary>
    /// <param name="atLeastOnce">Ustawienia dopiero się otworzą, bo nie ma jeszcze programów.</param>
    public async Task WaitUntilClosedAsync(bool atLeastOnce)
    {
        _waiting++;
        _open?.HasWaitingData = true;
        try
        {
            if (atLeastOnce)
            {
                await _firstClosed.Task;
            }

            while (!_dialog.Closed.IsCompleted)
            {
                await _dialog.Closed;
            }
        }
        finally
        {
            _waiting--;
        }
    }
}
