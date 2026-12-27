namespace FixSpark.Core;

/// <summary>Robi kopię raz dziennie: przy starcie i wtedy, gdy program działa dłużej.</summary>
public sealed class BackupSchedule(Backups backups, TimeProvider? time = null)
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Dlaczego ostatnia kopia się nie udała; null, gdy wszystko w porządku.</summary>
    public string? Problem { get; private set; }

    /// <summary>Zmienił się <see cref="Problem"/>. Wywoływane w tle.</summary>
    public event Action? ProblemChanged;

    /// <summary>Kończy się dopiero po przerwaniu.</summary>
    public Task RunAsync(CancellationToken cancellationToken) => Task.Run(async () =>
    {
        try
        {
            while (true)
            {
                MakeDaily();
                await Task.Delay(CheckEvery, _time, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Zamykanie programu.
        }
    }, CancellationToken.None);

    /// <summary>Robi kopię, gdy z dzisiaj nie ma jeszcze żadnej własnej.</summary>
    internal void MakeDaily()
    {
        string? problem = null;
        try
        {
            if (!backups.HasData || backups.ListOwn(backups.Folder).Any(file => file.CreatedAt.Date == _time.GetLocalNow().Date))
            {
                return;
            }

            backups.Make(BackupReason.Daily);
        }
        catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException)
        {
            problem = ex is BackupException ? ex.Message : $"Nie udało się zrobić kopii zapasowej: {DiskError.Text(ex)}";
        }

        if (problem != Problem)
        {
            Problem = problem;
            ProblemChanged?.Invoke();
        }
    }
}
