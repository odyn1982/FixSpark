using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Kopia na liście do przywrócenia.</summary>
public sealed record BackupRow(string Path, string Text)
{
    public override string ToString() => Text;
}

/// <summary>Okno „Przywróć z kopii”.</summary>
public sealed partial class RestoreViewModel(Backups backups, IDialogs dialogs, string folder) : ObservableObject
{
    public event Action? CloseRequested;

    public ObservableCollection<BackupRow> Rows { get; } = [];

    [ObservableProperty]
    public partial BackupRow? Selected { get; set; }

    /// <summary>Sprawdzona zawartość wybranej kopii.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContent), nameof(SettingsText), nameof(WaitingText), nameof(HasSettings), nameof(HasWaiting), nameof(HasDraft), nameof(TokensText), nameof(OriginText))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial BackupContent? Content { get; private set; }

    public bool HasContent => Content is not null;

    public bool HasSettings => Content?.Settings is not null;

    public bool HasWaiting => Content?.Waiting.Count > 0;

    public bool HasDraft => Content?.HasDraft == true;

    public string SettingsText => $"Ustawienia (programy: {Content?.Settings?.Programs.Count ?? 0})";

    public string WaitingText => $"Zgłoszenia, które czekały na wysłanie: {Content?.Waiting.Count ?? 0}";

    public string? TokensText => Content?.LostTokens > 0
        ? "Tokeny w tej kopii są z innego komputera albo konta Windows. Po przywróceniu wklej je ponownie w Ustawieniach."
        : null;

    /// <summary>Skąd jest cudza kopia; null dla własnej.</summary>
    public string? OriginText => Content is not { IsOwn: false } other ? null
        : other.IsFromHere ? "Ta kopia jest z innego folderu FixSparka na tym komputerze."
        : $"Ta kopia jest z komputera „{other.Computer}”.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial bool WithSettings { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial bool WithWaiting { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial bool WithDraft { get; set; }

    /// <summary>Co się teraz dzieje albo dlaczego nie ma czego wybrać.</summary>
    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial bool IsRestoring { get; private set; }

    public bool IsReady => !IsRestoring;

    /// <summary>Ustawienia wróciły, więc otwarte okno Ustawień pokazuje stare.</summary>
    internal bool HasRestoredSettings { get; private set; }

    /// <summary>Sprawdzanie wybranej kopii.</summary>
    internal Task Checking { get; private set; } = Task.CompletedTask;

    internal static string Date(DateTime date) => date.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Wczytuje listę własnych kopii i zaznacza najnowszą. Cudze wskazuje się plikiem.</summary>
    public async Task StartAsync()
    {
        var hasOther = false;
        try
        {
            (var own, hasOther) = await Task.Run(() => (backups.ListOwn(folder), Backups.List(folder).Count > 0));
            foreach (var file in own)
            {
                var reason = file.Reason switch
                {
                    BackupReason.BeforeRestore => "przed przywróceniem · ",
                    BackupReason.BeforeUpdate => "przed aktualizacją · ",
                    _ => "",
                };
                Rows.Add(new(file.Path, $"{Date(file.CreatedAt)} · {reason}{FileSize.Text(file.Size)}"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"Nie da się odczytać folderu z kopiami: {DiskError.Text(ex)}";
            return;
        }

        if (Rows.Count == 0)
        {
            Status = hasOther ? "W tym folderze są tylko kopie innych komputerów albo innego FixSparka. Wskażesz je przez „Inny plik…”."
                : $"W „{folder}” nie ma jeszcze kopii. Jeśli masz ją gdzie indziej, wybierz „Inny plik…”.";
        }

        Selected ??= Rows.FirstOrDefault();
    }

    partial void OnSelectedChanged(BackupRow? value) => Checking = CheckAsync(value);

    private async Task CheckAsync(BackupRow? row)
    {
        (Content, Error, Status) = (null, null, null);
        (WithSettings, WithWaiting, WithDraft) = (false, false, false);
        if (row is null)
        {
            return;
        }

        Status = "Sprawdzam kopię…";
        BackupContent? content = null;
        string? error = null;
        try
        {
            content = await Task.Run(() => backups.Check(row.Path));
        }
        catch (BackupException ex)
        {
            error = ex.Message;
        }

        if (row == Selected)
        {
            (Content, Error, Status) = (content, error, null);
            WithSettings = HasSettings;
        }
    }

    [RelayCommand]
    private void PickFile()
    {
        if (dialogs.PickFile("Kopia zapasowa FixSparka", "Kopie FixSparka|*.zip|Wszystkie pliki|*.*") is not { } path)
        {
            return;
        }

        var row = Rows.FirstOrDefault(row => string.Equals(row.Path, path, StringComparison.OrdinalIgnoreCase));
        if (row is null)
        {
            Rows.Insert(0, row = new(path, $"{Path.GetFileName(path)} · {Path.GetDirectoryName(path)}"));
        }

        Selected = row;
    }

    private bool CanRestore => HasContent && !IsRestoring && (WithSettings || WithWaiting || WithDraft);

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync()
    {
        var choice = new RestoreChoice(WithSettings, WithWaiting, WithDraft);
        var needsTokens = choice.Settings && TokensText is not null;
        (IsRestoring, Error, Status) = (true, null, "Przywracam…");
        RestoreResult result;
        try
        {
            result = await backups.RestoreAsync(Selected!.Path, choice);
        }
        catch (BackupException ex)
        {
            Error = ex.Message;
            return;
        }
        finally
        {
            (IsRestoring, Status) = (false, null);
        }

        HasRestoredSettings = choice.Settings;
        string?[] lines =
        [
            choice.Settings ? "Wróciły ustawienia." : null,
            needsTokens ? "Tokeny są z innego komputera albo konta Windows. Wklej je ponownie w Ustawieniach." : null,
            result.Waiting > 0 ? $"Do kolejki wróciło zgłoszeń: {result.Waiting}. FixSpark najpierw sprawdzi, czy nie ma ich już na GitHubie." : null,
            result.AlreadyWaiting > 0 ? $"Zgłoszenia, które już czekają, zostały bez zmian: {result.AlreadyWaiting}." : null,
            result.Damaged > 0 ? $"Uszkodzone zgłoszenia, które nie wróciły: {result.Damaged}." : null,
            result.Draft switch
            {
                true => "Szkic otworzy się przy następnym nowym zgłoszeniu.",
                false => "Szkic nie wrócił, bo masz już nowszy.",
                null => null,
            },
            backups.Elsewhere(result.Copy) is { } gone
                ? $"\nW „{gone}” nie da się teraz zapisać, więc poprzedni stan jest w kopii „{result.Copy}”."
                : $"\nPoprzedni stan jest w kopii „{Path.GetFileName(result.Copy)}”.",
        ];
        dialogs.Ask("Przywrócono z kopii", string.Join('\n', lines.OfType<string>()), "Zamknij");
        CloseRequested?.Invoke();
    }
}
