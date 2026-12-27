using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Zakładka „Kopie zapasowe” w Ustawieniach. Folder i liczbę kopii zapisuje dopiero „Zapisz”.</summary>
public sealed partial class BackupsViewModel : ObservableObject
{
    private readonly Backups _backups;
    private readonly IDialogs _dialogs;
    private readonly string _opened;

    internal BackupsViewModel(Backups backups, AppSettings settings, IDialogs dialogs)
    {
        _backups = backups;
        _dialogs = dialogs;
        _opened = backups.Folder;
        Folder = _opened;
        Kept = settings.Current.BackupsKept;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseDefaultCommand))]
    public partial string Folder { get; set; }

    public IReadOnlyList<int> KeptChoices => AppConfig.BackupChoices;

    [ObservableProperty]
    public partial int Kept { get; set; }

    /// <summary>Kiedy była ostatnia kopia albo co się nie udało.</summary>
    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool IsError { get; private set; }

    /// <summary>Czy w Ustawieniach są niezapisane zmiany.</summary>
    internal Func<bool>? HasUnsaved { get; init; }

    /// <summary>Ustawienia wróciły z kopii, więc okno pokazuje stare.</summary>
    internal Action? Restored { get; init; }

    internal event Action? FolderChanged;

    /// <summary>Wartość do ustawień: null = domyślny folder.</summary>
    internal string? FolderSetting => IsDefault ? null : Folder.Trim();

    private bool IsDefault => string.IsNullOrWhiteSpace(Folder) || string.Equals(Path.TrimEndingDirectorySeparator(Folder.Trim()), _backups.DefaultFolder, StringComparison.OrdinalIgnoreCase);

    private string Place => FolderSetting ?? _backups.DefaultFolder;

    /// <summary>Odczytuje datę ostatniej własnej kopii.</summary>
    public async Task RefreshAsync()
    {
        var folder = Place;
        try
        {
            var (last, hasOther) = await Task.Run(() => (_backups.ListOwn(folder).FirstOrDefault(), Backups.List(folder).Count > 0));
            Say(last is null ? hasOther ? "Nie ma jeszcze żadnej kopii tego FixSparka." : "Nie ma jeszcze żadnej kopii." : $"Ostatnia kopia: {RestoreViewModel.Date(last.CreatedAt)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say($"Nie da się odczytać folderu z kopiami: {DiskError.Text(ex)}", isError: true);
        }
    }

    /// <returns>Dlaczego w tym folderze nie da się trzymać kopii; null, gdy się da albo osoba go nie zmieniła.</returns>
    internal async Task<string?> FindMistakeAsync()
    {
        var folder = Place;
        if (folder == _opened || IsDefault)
        {
            return null; // Odłączony dysk nie może blokować zapisu innych ustawień.
        }

        if (!Path.IsPathFullyQualified(folder))
        {
            return "Kopie zapasowe: podaj pełną ścieżkę folderu, np. D:\\Kopie.";
        }

        try
        {
            if (_backups.IsInData(folder))
            {
                return "Kopie zapasowe: wybierz folder poza danymi programu, a najlepiej na innym dysku.";
            }

            await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                using var probe = new FileStream(SafeFile.TemporaryPath(Path.Combine(folder, "proba")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            });
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"Kopie zapasowe: w tym folderze nie da się zapisać. {DiskError.Text(ex)}";
        }
    }

    [RelayCommand]
    private async Task MakeAsync()
    {
        var folder = Place;
        Say("Robię kopię…");
        try
        {
            await Task.Run(() => _backups.Make(BackupReason.Daily, folder));
        }
        catch (BackupException ex)
        {
            Say(ex.Message, isError: true);
            return;
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task PickFolderAsync()
    {
        if (_dialogs.PickFolder("Folder na kopie zapasowe", Place) is { } folder)
        {
            Folder = folder;
            await RefreshAsync();
        }
    }

    private bool CanUseDefault => !IsDefault;

    [RelayCommand(CanExecute = nameof(CanUseDefault))]
    private Task UseDefaultAsync()
    {
        Folder = _backups.DefaultFolder;
        return RefreshAsync();
    }

    /// <summary>Wcześniejszy błąd dotyczył poprzedniego folderu.</summary>
    partial void OnFolderChanged(string value)
    {
        if (IsError)
        {
            (IsError, Status) = (false, null);
        }

        FolderChanged?.Invoke();
    }

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        var folder = Place;
        try
        {
            await Task.Run(() => Directory.CreateDirectory(folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Say($"Nie da się otworzyć folderu: {DiskError.Text(ex)}", isError: true);
            return;
        }

        _dialogs.OpenFolder(folder);
    }

    /// <summary>Otwiera okno z listą kopii.</summary>
    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (HasUnsaved?.Invoke() == true && _dialogs.Ask(
            "Porzucić niezapisane zmiany?",
            "Przywrócenie ustawień z kopii zastąpi to, co jest teraz w tym oknie.",
            "Przejdź do kopii",
            "Wróć do ustawień") != 0)
        {
            return;
        }

        var restore = new RestoreViewModel(_backups, _dialogs, Place);
        _dialogs.ShowRestore(restore);
        if (restore.HasRestoredSettings)
        {
            Restored?.Invoke();
        }
        else
        {
            await RefreshAsync();
        }
    }

    private void Say(string text, bool isError = false) => (IsError, Status) = (isError, text);
}
