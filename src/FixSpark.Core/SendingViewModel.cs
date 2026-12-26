using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Jedno zgłoszenie w drodze: czeka, wychodzi albo jest już na GitHubie.</summary>
public sealed partial class SendingItem(Report report) : ObservableObject
{
    private string? _error;

    public Report Report { get; } = report;

    public string Id => Report.Id;

    public string Title => ReportText.Title(Report);

    /// <summary>Zlecone przez osobę i jeszcze bez wyniku.</summary>
    internal bool IsRequested { get; set; }

    internal ReportResult? Result { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "Czeka na wysłanie.";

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

    internal void Load(string? error)
    {
        _error = error;
        OnPropertyChanged(nameof(IsProblem));
    }

    internal void Finish(ReportResult result)
    {
        IsRequested = false;
        if (IsDone)
        {
            return;
        }

        Result = result;
        Load(result.Error);
        NeedsAgreement = result.NeedsConsent || result.NeedsResendConsent;
        IsDone = result.Number is not null;
        OnPropertyChanged(nameof(Url));
    }

    /// <param name="current">Zgłoszenie, które właśnie wychodzi.</param>
    /// <param name="currentTitle">Jego tytuł.</param>
    internal void Refresh(string? current, string? currentTitle)
    {
        IsWorking = !IsDone && (IsRequested || current == Id);
        Status = IsDone ? $"Wysłane jako zgłoszenie #{Result!.Number}."
            : !IsWorking ? _error ?? "Czeka na wysłanie."
            : current is null || current == Id ? "Wysyłam…"
            : $"Czeka na swoją kolej – najpierw kończy się wysyłanie „{currentTitle}”.";
    }
}

/// <summary>
/// Zgłoszenia, które wychodzą albo czekają, z powodem i tym, co osoba może zrobić. Jeden obiekt na cały program,
/// wspólny dla okien.
/// </summary>
/// <param name="onUi">Przechodzi do wątku okna; null = od razu (testy).</param>
public sealed partial class SendingViewModel(ReportQueue queue, ReportSender sender, IDialogs dialogs, Action<Action>? onUi = null) : ObservableObject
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
        try
        {
            var (waiting, unreadable) = await Task.Run(() => (queue.Waiting(), queue.Unreadable()), CancellationToken.None);
            foreach (var queued in waiting.Where(queued => Items.All(item => item.Id != queued.Report.Id)))
            {
                var item = new SendingItem(queued.Report);
                item.Load(queued.LastError);
                Items.Insert(0, item);
            }

            Problem = unreadable.Count == 0
                ? null
                : "Tych zgłoszeń nie da się odczytać, więc nie wyjdą. Zostały na dysku:\n" + string.Join('\n', unreadable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = $"Nie udało się odczytać czekających zgłoszeń: {ex.Message}";
        }

        Refresh();

        // Koniec nie wraca do wątku okna, bo ten może już czekać na zamknięcie programu.
        await sender.KeepSendingAsync(result => _onUi(() => FinishInBackground(result)), cancellationToken).ConfigureAwait(false);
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
        try
        {
            var result = await Task.Run(() => sender.SendAsync(report.Id, _stop), CancellationToken.None);
            item.Finish(result);
        }
        catch (OperationCanceledException)
        {
            // Zamykanie programu; zgłoszenie wyjdzie po następnym uruchomieniu.
            item.IsRequested = false;
        }

        Refresh();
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
                $"Poprzednia próba poszła do repozytorium „{attempt.Repository}” i nie wiadomo, czy się udała. "
                    + "Jeśli zgłoszenie już tam jest, po wysłaniu będą dwa.",
                "Wyślij mimo to",
                "Nie wysyłaj") != 0)
            {
                return;
            }

            await ChangeAsync(() => queue.AllowResend(item.Id, attempt));
        }
        else if (AskPublic(dialogs, item.Report))
        {
            await ChangeAsync(() => queue.AllowPublic(item.Id));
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

    /// <summary>Pytanie o wysłanie do publicznego repozytorium; prawda = osoba się zgadza.</summary>
    internal static bool AskPublic(IDialogs dialogs, Report report)
    {
        var parts = new List<string> { "treść" };
        if (report.Attachments.Count > 0)
        {
            parts.Add("zdjęcia i pliki");
        }

        if (!string.IsNullOrWhiteSpace(report.Context))
        {
            parts.Add("dane z programu (mogą zawierać ceny i koszty)");
        }

        if (!string.IsNullOrWhiteSpace(report.Log))
        {
            parts.Add("ostatnie wpisy dziennika");
        }

        parts.Add($"imię „{report.Person}”");
        if (report.Computer != "")
        {
            parts.Add($"nazwę komputera „{report.Computer}”");
        }

        return dialogs.Ask(
            "Repozytorium jest publiczne",
            $"Zgłoszenie „{ReportText.Title(report)}” zobaczy każdy w internecie. Dotyczy to: {string.Join(", ", parts)}.",
            "Wyślij publicznie",
            "Nie wysyłaj") == 0;
    }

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
