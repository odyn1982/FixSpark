namespace FixSpark.Core;

/// <summary>Okno, które może być otwarte tylko raz, choć prosi o nie kilka miejsc. Do użycia z jednego wątku.</summary>
public sealed class SingleDialog
{
    private TaskCompletionSource? _open;

    /// <summary>Kończy się, gdy okno się zamknie; bez otwartego okna już jest zakończone.</summary>
    public Task Closed => _open?.Task ?? Task.CompletedTask;

    /// <param name="show">Pokazuje okno i wraca po jego zamknięciu.</param>
    /// <returns>Fałsz, gdy okno już jest otwarte.</returns>
    public bool Show(Action show)
    {
        if (_open is not null)
        {
            return false;
        }

        var open = _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            show();
        }
        finally
        {
            _open = null;
            open.SetResult();
        }

        return true;
    }
}
