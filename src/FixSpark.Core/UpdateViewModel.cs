using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Nowa wersja programu: pasek w oknie głównym i część Ustawień. Jeden obiekt na cały program.</summary>
/// <param name="program">Null, gdy tej kopii nie da się aktualizować, np. działa prosto z archiwum zip.</param>
public sealed partial class UpdateViewModel(
    Version current, ReleaseSource source, ProgramUpdate? program, AppSettings settings, Backups backups, IDialogs dialogs, TimeProvider? time = null) : ObservableObject
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Czeka na koniec trwającej wysyłki.</summary>
    public Func<CancellationToken, Task> WaitForSending { get; init; } = _ => Task.CompletedTask;

    /// <summary>Zamyka okna z pytaniami o niezapisane, podmienia program i uruchamia nowy. Fałsz, gdy osoba wolała zostać.</summary>
    public Func<ProgramUpdate, Version, Task<bool>> Install { get; init; } = (_, _) => Task.FromResult(false);

    public string CurrentText => $"Masz wersję {current.ToString(3)}.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BarText), nameof(IsBarShown), nameof(HasNewer))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    public partial Release? Newer { get; private set; }

    public bool HasNewer => Newer is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBarShown))]
    public partial bool IsHidden { get; private set; }

    public bool IsBarShown => HasNewer && (!IsHidden || IsWorking);

    /// <summary>Co się teraz dzieje, np. „Pobieram…”.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BarText))]
    public partial string? Progress { get; private set; }

    public string BarText => Progress ?? $"Jest wersja {Newer?.Version.ToString(3)}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBarShown))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand), nameof(CheckCommand))]
    public partial bool IsWorking { get; private set; }

    /// <summary>Wynik „Sprawdź teraz”.</summary>
    [ObservableProperty]
    public partial string? Status { get; private set; }

    /// <summary>Strona, gdy jest tag bez pliku.</summary>
    [ObservableProperty]
    public partial string? StatusPage { get; private set; }

    private CancellationTokenSource? _stop;
    private long? _checked;

    /// <summary>Sprawdza przy starcie i co 24 godziny, dopóki opcja jest włączona. Kłopoty pomija.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await LookAsync(cancellationToken);
                await Task.Delay(LookEvery, _time, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Zamykanie programu.
        }
    }

    /// <summary>Sprawdza po cichu, gdy minęła doba.</summary>
    internal async Task LookAsync(CancellationToken cancellationToken)
    {
        if (!settings.Current.CheckUpdates || IsWorking || (_checked is { } last && _time.GetElapsedTime(last) < CheckEvery))
        {
            return;
        }

        try
        {
            var found = await Task.Run(() => source.CheckAsync(withTags: false, cancellationToken), cancellationToken);
            Take(found.Newest);
        }
        catch (UpdateException)
        {
            // Następna próba za godzinę.
        }
    }

    private void Take(Release? newest)
    {
        _checked = _time.GetTimestamp();
        if (IsWorking)
        {
            return; // Osoba właśnie pobiera tamto wydanie.
        }

        var newer = newest?.Version > current ? newest : null;
        if (newer?.Version != Newer?.Version)
        {
            IsHidden = false;
        }

        Newer = newer;
    }

    private bool CanCheck => !IsWorking;

    /// <summary>„Sprawdź teraz”: mówi też, dlaczego się nie da.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        (Status, StatusPage) = ("Sprawdzam…", null);
        try
        {
            var found = await Task.Run(() => source.CheckAsync(withTags: true, CancellationToken.None));
            Take(found.Newest);
            var isEmptyTagNewer = Newer is null && ReleaseSource.ParseTag(found.EmptyTag) > current;
            (Status, StatusPage) =
                Newer is not null ? ($"Jest wersja {Newer.Version.ToString(3)}.", null)
                : isEmptyTagNewer ? ($"Jest tag {found.EmptyTag}, ale bez pliku do pobrania.", $"{ReleaseSource.Page}/tag/{Uri.EscapeDataString(found.EmptyTag!)}")
                : found.Newest is null ? ("Nie ma jeszcze żadnego wydania na GitHubie.", null)
                : ("Masz najnowszą wersję.", (string?)null);
        }
        catch (UpdateException ex)
        {
            Status = ex.Message;
        }
    }

    private bool CanUpdate => HasNewer && !IsWorking;

    /// <summary>Pobiera, sprawdza, robi kopię zapasową i podmienia program. Do podmiany wszystko da się przerwać.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        var release = Newer!;
        var version = release.Version.ToString(3);
        using var stop = new CancellationTokenSource();
        _stop = stop;
        IsWorking = true;
        try
        {
            if (program is null)
            {
                throw new UpdateException("FixSpark działa prosto z archiwum zip albo z folderu tymczasowego. Najpierw wypakuj go do zwykłego folderu.");
            }

            Progress = $"Pobieram wersję {version}…";
            var percent = new Progress<int>(done => Progress = Progress?.StartsWith("Pobieram", StringComparison.Ordinal) == true ? $"Pobieram wersję {version}… {done}%" : Progress);
            await Task.Run(program.CheckPlace, stop.Token);
            var file = await Task.Run(() => source.DownloadAsync(release, program.Folder, ((IProgress<int>)percent).Report, stop.Token), stop.Token);
            Progress = "Sprawdzam nową wersję…";
            await Task.Run(() => program.Prepare(file, release.Version), stop.Token);
            Progress = "Czekam na koniec wysyłki…";
            await WaitForSending(stop.Token);
            Progress = "Robię kopię zapasową…";
            var copy = await Task.Run(() => backups.MakeAnywhere(BackupReason.BeforeUpdate), stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (backups.Elsewhere(copy) is { } gone && dialogs.Ask(
                "Kopia jest w innym miejscu",
                $"W „{gone}” nie da się teraz zapisać, więc kopia sprzed aktualizacji jest w „{copy}”.",
                "Aktualizuj",
                "Nie teraz") != 0)
            {
                return;
            }

            _stop = null;
            Progress = $"Uruchamiam wersję {version}…";
            await Install(program, release.Version);
        }
        catch (OperationCanceledException)
        {
            // Osoba przerwała; pasek zostaje.
        }
        catch (Exception ex) when (ex is UpdateException or BackupException)
        {
            Progress = null;
            if (dialogs.Ask("Aktualizacja się nie udała", $"{ex.Message}\n\nFixSpark działa dalej w wersji {current.ToString(3)}.", "Otwórz stronę wydania", "Zamknij") == 0)
            {
                dialogs.OpenAddress(release.Page);
            }
        }
        finally
        {
            _stop = null;
            Progress = null;
            IsWorking = false;
        }
    }

    [RelayCommand]
    private void Stop() => _stop?.Cancel();

    [RelayCommand]
    private void ShowNews() => dialogs.OpenAddress(Newer?.Page ?? ReleaseSource.Page);

    [RelayCommand]
    private void OpenStatusPage() => dialogs.OpenAddress(StatusPage ?? ReleaseSource.Page);

    [RelayCommand]
    private void HideBar() => IsHidden = true;
}
