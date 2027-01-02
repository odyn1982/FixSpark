using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Jedno zgłoszenie w drodze: czeka, wychodzi albo jest już na GitHubie.</summary>
public sealed partial class SendingItem(Report report) : ObservableObject
{
    private string? _error;

    // Bez zgody osoby nie wyjdzie, także gdy ostatnia próba nie udała się z innego powodu.
    private bool _needsConsent;

    public Report Report { get; } = report;

    public string Id => Report.Id;

    public string Title => ReportText.Title(Report);

    /// <summary>Zlecone przez osobę i jeszcze bez wyniku.</summary>
    internal bool IsRequested { get; set; }

    internal ReportResult? Result { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "Czeka na wysłanie. Wyjdzie samo.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAgree), nameof(CanRetry))]
    public partial bool IsWorking { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry), nameof(IsProblem))]
    public partial bool IsDone { get; private set; }

    /// <summary>Bez zgody osoby zgłoszenie nie wyjdzie.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAgree), nameof(CanRetry))]
    public partial bool NeedsAgreement { get; private set; }

    public string? Url => Result?.Url;

    public bool CanAgree => NeedsAgreement && !IsWorking;

    public bool CanRetry => !IsDone && !NeedsAgreement && !IsWorking;

    public bool IsProblem => !IsDone && _error is not null;

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => $"{Title}, {Status}";

    internal void Load(string? error, bool needsConsent)
    {
        (_error, _needsConsent) = (error, needsConsent);
        OnPropertyChanged(nameof(IsProblem));
    }

    internal void Finish(ReportResult result)
    {
        IsRequested = false;
        if (IsDone)
        {
            return;
        }

        var asks = result.NeedsConsent || result.NeedsResendConsent || result.Change is not null;
        var isDone = result.Number is not null;
        if (asks || isDone || !NeedsAgreement)
        {
            Result = result;
            NeedsAgreement = asks;
        }

        // Dopiero po wyniku, bo kto czeka na „gotowe”, od razu go czyta.
        IsDone = isDone;
        Load(result.Error, !isDone && (asks || _needsConsent));

        OnPropertyChanged(nameof(Url));
    }

    /// <summary>Osoba się zgodziła, więc kolejna próba zaczyna od nowa.</summary>
    internal void Agree() => (_needsConsent, NeedsAgreement) = (false, false);

    /// <param name="current">Zgłoszenie, które właśnie wychodzi.</param>
    /// <param name="currentTitle">Jego tytuł.</param>
    internal void Refresh(string? current, string? currentTitle)
    {
        IsWorking = !IsDone && (IsRequested || current == Id);
        Status = IsDone ? $"Wysłane jako zgłoszenie #{Result!.Number}." + (Result.Error is null ? "" : $" {Result.Error}")
            : !IsWorking ? Waiting()
            : current is null || current == Id ? "Wysyłam…"
            : $"Czeka na swoją kolej – najpierw kończy się wysyłanie „{currentTitle}”.";

        string Waiting() => _error is null ? "Czeka na wysłanie. Wyjdzie samo."
            : _needsConsent ? _error.EndsWith(ReportSender.WaitsForConsent, StringComparison.Ordinal) ? _error : $"{_error} {ReportSender.WaitsForConsent}"
            : $"{_error} Zgłoszenie czeka, a FixSpark sam spróbuje jeszcze raz.";
    }
}

/// <summary>
/// Zgłoszenia, które wychodzą albo czekają, z powodem i tym, co osoba może zrobić. Jeden obiekt na cały program,
/// wspólny dla okien.
/// </summary>
/// <param name="onUi">Przechodzi do wątku okna; null = od razu (testy).</param>
/// <param name="watch">Zapamiętuje własne zgłoszenia, żeby program nie ogłaszał ich jako nowych.</param>
public sealed partial class SendingViewModel(ReportQueue queue, ReportSender sender, IDialogs dialogs, Action<Action>? onUi = null, NewIssueWatch? watch = null) : ObservableObject
{
    private readonly Action<Action> _onUi = onUi ?? (action => action());
    private CancellationToken _stop;
    private bool _started;

    /// <summary>Od najnowszego.</summary>
    public ObservableCollection<SendingItem> Items { get; } = [];

    /// <summary>Zgłoszenia, których nie da się odczytać; null, gdy takich nie ma.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>
    /// Wczytuje czekające zgłoszenia i wysyła je aż do przerwania. Wywołaj raz w całym programie.
    /// Zadanie kończy się dopiero po <paramref name="cancellationToken"/>.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_started)
        {
            throw new InvalidOperationException("Wysyłka już działa.");
        }

        _started = true;
        _stop = cancellationToken;
        sender.CurrentChanged += () => _onUi(Refresh);
        await LoadAsync();
        Refresh();

        // Koniec nie wraca do wątku okna, bo ten może już czekać na zamknięcie programu.
        await sender.KeepSendingAsync(result => _onUi(() => FinishInBackground(result)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Do kolejki wróciły zgłoszenia z kopii zapasowej: pokazuje je i od razu próbuje wysłać.</summary>
    public async Task SendRestoredAsync()
    {
        var known = Items.ToList();
        await LoadAsync();
        await Task.WhenAll(Items.Except(known).ToList().Select(item => SendAsync(item.Report)));
    }

    private async Task LoadAsync()
    {
        try
        {
            var (waiting, unreadable) = await Task.Run(() => (queue.Waiting(), queue.Unreadable()), CancellationToken.None);
            foreach (var queued in waiting.Where(queued => Items.All(item => item.Id != queued.Report.Id)))
            {
                var item = new SendingItem(queued.Report);
                item.Load(queued.LastError, queued.NeedsConsent);
                Items.Insert(0, item);
            }

            await Task.Run(RememberOwn([.. waiting.Select(queued => queued.Report.Id)]), CancellationToken.None);

            Problem = unreadable.Count == 0
                ? null
                : "Tych zgłoszeń nie da się odczytać, więc nie wyjdą. Zostały na dysku:\n" + string.Join('\n', unreadable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = $"Nie udało się odczytać czekających zgłoszeń: {ex.Message}";
        }
    }

    /// <summary>Wysyła zgłoszenie, które jest już w kolejce. Wynik pokazuje pozycja na liście.</summary>
    public async Task SendAsync(Report report)
    {
        var item = Items.FirstOrDefault(item => item.Id == report.Id);
        if (item is null)
        {
            Items.Insert(0, item = new SendingItem(report));
        }

        item.IsRequested = true;
        Refresh();
        var remember = RememberOwn(report.Id);
        try
        {
            var result = await Task.Run(() =>
            {
                remember(); // Przed wysłaniem, bo program może zginąć, zanim GitHub odpowie.
                return sender.SendAsync(report.Id, _stop);
            }, CancellationToken.None);
            item.Finish(result);
        }
        catch (OperationCanceledException)
        {
            // Zamykanie programu; zgłoszenie wyjdzie po następnym uruchomieniu.
            item.IsRequested = false;
        }

        Refresh();
    }

    /// <returns>Zapis na dysk, do zrobienia w tle.</returns>
    private Action RememberOwn(params string[] ids)
    {
        if (watch is null || ids.Count(watch.AddOwn) == 0)
        {
            return () => { };
        }

        var save = watch.Save();
        return () =>
        {
            try
            {
                save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Najwyżej po ponownym uruchomieniu karta pokaże własne zgłoszenie.
            }
        };
    }

    /// <summary>Pyta o zgodę, której brakuje, i wysyła jeszcze raz.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task AgreeAsync(SendingItem item)
    {
        if (!item.CanAgree || item.Result is not { } result)
        {
            return;
        }

        if (result.UncertainAttempt is { } attempt)
        {
            if (dialogs.Ask(
                "Wysłać mimo to?",
                (attempt.IsFromBackup
                    ? $"To zgłoszenie wróciło z kopii zapasowej, a wcześniej szło do repozytorium „{attempt.Repository}”, którego nie da się teraz sprawdzić. "
                    : $"Poprzednia próba poszła do repozytorium „{attempt.Repository}” i nie wiadomo, czy się udała. ")
                    + "Jeśli zgłoszenie już tam jest, po wysłaniu będą dwa.",
                "Wyślij mimo to",
                "Nie wysyłaj") != 0)
            {
                return;
            }

            await ChangeAsync(() => queue.AllowResend(item.Id, attempt));
        }
        else if (result.Change is { } change)
        {
            if (dialogs.Ask("Zmieniło się miejsce wysyłki",
                $"Poprzednio: {change.Previous?.Describe() ?? "brak pełnych danych"}. Teraz: {change.Next.Describe()}. "
                + "Przesłane wcześniej pliki mogą zostać w dawnym miejscu. Zgody na publikację zostaną wyzerowane.",
                "Zmień miejsce wysyłki", "Nie wysyłaj") != 0) return;
            await ChangeAsync(() => queue.Bind(item.Id, change.Previous, change.Next, confirmed: true));
        }
        else if (AskPublic(dialogs, item.Report, result.Public, result.Unknown, result.Destination?.Files))
        {
            await ChangeAsync(() => queue.AllowPublic(item.Id, result.Public, result.Destination));
        }
        else
        {
            return;
        }

        async Task ChangeAsync(Func<bool> change)
        {
            try
            {
                // Fałsz = zgłoszenie zdążyło się zmienić. Wysyłka powie wtedy, co dalej.
                await Task.Run(change);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Problem = $"Nie udało się zapisać zgody: {ex.Message}";
                return;
            }

            item.Agree();
            await SendAsync(item.Report);
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RetryAsync(SendingItem item) => item.CanRetry ? SendAsync(item.Report) : Task.CompletedTask;

    /// <summary>Wysłane znika z okna, a czekające po pytaniu także z dysku.</summary>
    [RelayCommand]
    private async Task RemoveAsync(SendingItem item)
    {
        if (item.IsWorking)
        {
            return;
        }

        if (!item.IsDone)
        {
            if (dialogs.Ask(
                "Usunąć czekające zgłoszenie?",
                $"„{item.Title}” nie zostanie wysłane, a jego treść i pliki znikną z tego komputera.",
                "Usuń zgłoszenie",
                "Zostaw") != 0)
            {
                return;
            }

            if (item.IsWorking || item.IsDone)
            {
                return; // Wyszło w czasie pytania.
            }

            try
            {
                await Task.Run(() => queue.Remove(item.Id));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Problem = $"Nie udało się usunąć zgłoszenia: {ex.Message}";
                return;
            }
        }

        Items.Remove(item);
    }

    [RelayCommand]
    private void Open(SendingItem item)
    {
        if (item.Url is { } url)
        {
            dialogs.OpenAddress(url);
        }
    }

    [RelayCommand]
    private void HideProblem() => Problem = null;

    /// <summary>Co z tego zgłoszenia zobaczy każdy. Bez plików repozytorium na pliki nie ma znaczenia.</summary>
    internal static PublicPart PublicPartOf(Report report, PublicPart repositories) =>
        repositories == PublicPart.Files && !HasFiles(report) ? PublicPart.None : repositories;

    /// <summary>Pytanie o wysłanie do publicznego repozytorium; prawda = osoba się zgadza.</summary>
    /// <param name="unknown">Repozytorium, którego nie udało się sprawdzić.</param>
    internal static bool AskPublic(IDialogs dialogs, Report report, PublicPart part, PublicPart unknown, string? filesRepository = null)
    {
        // Nazwy komputera tu nie ma, bo do publicznego repozytorium nie idzie nigdy.
        List<string?> files =
        [
            report.Attachments.Count > 0 ? "zdjęcia i pliki" : null,
            string.IsNullOrWhiteSpace(report.Log) ? null : "ostatnie wpisy dziennika",
        ];
        List<string?> content =
        [
            "treść",
            ReportText.Links(report).Count > 0 ? "linki" : null,
            string.IsNullOrWhiteSpace(report.Context) ? null : "dane z programu (mogą zawierać ceny i koszty)",
            $"imię „{report.Person}”",
            "wersję Windows",
            string.IsNullOrWhiteSpace(report.ProgramVersion) ? null : "wersję programu",
        ];
        var title = ReportText.Title(report);
        var text = part switch
        {
            // Za długi opis, linki i dane idą jako pliki.
            PublicPart.Files => $"Pliki ze zgłoszenia „{title}” zobaczy każdy w internecie. Dotyczy to: "
                + $"{List([.. files, .. ReportText.TextFiles(report).Select(file => file.FileName == ReportText.LogFile ? null : $"plik „{file.FileName}”")])}. {PublicParts.TextElsewhere(unknown)}",
            PublicPart.Issues => $"Zgłoszenie „{title}” zobaczy każdy w internecie. Dotyczy to: {List(content)}."
                + (HasFiles(report) ? $" {PublicParts.FilesElsewhere(unknown)}. Ich nazwy będą widoczne." : ""),
            _ => $"Zgłoszenie „{title}” zobaczy każdy w internecie. Dotyczy to: {List([.. content[..3], .. files, .. content[3..]])}.",
        };
        if (dialogs.Ask(PublicParts.Heading(part), text, "Wyślij publicznie", "Nie wysyłaj") != 0) return false;
        return !part.HasFlag(PublicPart.Files) || ReportText.Copies(report, filesRepository) is not { } copies
            || dialogs.Ask("Pełna treść w publicznych plikach", copies, "Opublikuj pełną treść", "Nie wysyłaj") == 0;

        static string List(IEnumerable<string?> parts) => string.Join(", ", parts.OfType<string>());
    }

    private static bool HasFiles(Report report) => report.Attachments.Count > 0 || ReportText.TextFiles(report).Count > 0;

    /// <summary>Gdy osoba zleciła już następną próbę, liczy się tylko jej wynik.</summary>
    private void FinishInBackground(ReportResult result)
    {
        if (Items.FirstOrDefault(item => item.Id == result.Id) is { IsRequested: false } item)
        {
            item.Finish(result);
        }

        Refresh();
    }

    private void Refresh()
    {
        var current = sender.CurrentId;
        var title = Items.FirstOrDefault(item => item.Id == current)?.Title ?? "innego zgłoszenia";
        foreach (var item in Items)
        {
            item.Refresh(current, title);
        }
    }
}
