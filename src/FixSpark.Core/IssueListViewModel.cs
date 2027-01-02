using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Pozycja listy sortowania; null = według nagłówka kolumny.</summary>
public sealed record SortChoice(string Name, IssueSort? Sort)
{
    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => Name;
}

/// <summary>Nagłówki kolumn, ze strzałką przy tej, według której lista jest posortowana.</summary>
public sealed record IssueHeaders(string Number, string Program, string Kind, string Title, string Status, string AiModel, string Author, string Updated);

/// <summary>Okno główne: zgłoszenia ze wszystkich programów, filtry, zmiany i szczegóły.</summary>
/// <param name="picture">Robi obraz dla okna; null, gdy to nie jest obraz. Wywoływane w tle.</param>
public sealed partial class IssueListViewModel : ObservableObject
{
    public const string NoProgram = "(brak programu)";

    private const string Different = "różne";
    private const int MaxLoads = 4;
    private const int MaxNumbers = 40;

    // O tyle brakujących zgłoszeń FixSpark pyta po numerze przy jednym odświeżeniu.
    private const int MaxChecks = 10;
    private const int MaxTens = 5;

    // Do tylu zgłoszeń w repozytorium całość to najwyżej 3 strony, więc nie ma na czym oszczędzać.
    private const int MaxWhole = 300;

    // Tyle razy na godzinę FixSpark pyta najwyżej o same zmiany; GitHub pozwala na 5000 zapytań.
    private const int MaxAsksPerHour = 1500;

    // Całą krótką listę wczytuje co 5 minut; pół minuty zapasu na samo wczytywanie. Częstsze odświeżanie bierze tylko zmiany.
    private static readonly TimeSpan ShortListEvery = TimeSpan.FromMinutes(4.5);

    // Bez internetu przy uruchomieniu lista ma się pojawić zaraz po jego powrocie.
    private static readonly TimeSpan[] OfflineEvery = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1)];
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    // Zmiany z ostatnich minut GitHub może pokazać na liście z opóźnieniem.
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    // Samo pobieranie zmian nie mówi o zgłoszeniach usuniętych i przeniesionych, więc przy długiej liście całość wczytuje się co jakiś czas.
    private static readonly TimeSpan WholeEvery = TimeSpan.FromHours(1);

    // Zaraz po wysłaniu GitHub może jeszcze nie znać zgłoszenia nawet po numerze.
    private static readonly TimeSpan[] SentPauses = [TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8)];

    // Godziny na GitHubie są co do sekundy i z różnych serwerów.
    private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(2);

    private readonly AppSettings _settings;
    private readonly GitHubIssues _issues;
    private readonly IssueCache _cache;
    private readonly NewIssueWatch _watch;
    private readonly IClipboardFiles _clipboard;
    private readonly IClipboardText _clipboardText;
    private readonly IDialogs _dialogs;
    private readonly Func<byte[], object?> _picture;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, int> _nextCheck = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Loaded> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IssueDetailsViewModel> _replies = [];
    private readonly HashSet<SendingItem> _watched = [];
    private CancellationTokenSource _saveDelay = new();
    private IssueFilter _filter = new();
    private AppConfig _shown = AppConfig.Default;
    private IReadOnlyList<ProgramProfile>? _loadedPrograms;
    private Task _refreshing = Task.CompletedTask;
    private Task? _nextRefresh;
    private bool _nextIsWhole;
    private Task _filterWriting = Task.CompletedTask;
    private bool _isFilterSaved = true;
    private bool _isShowing;
    private bool _isRestoring;
    private bool _stopsChanging;
    private CancellationTokenSource? _preparing;
    private bool _isClosing;
    private bool _hasLoaded;
    private bool _isOffline;
    private EditIssueViewModel? _editing;
    private CancellationTokenSource? _refreshWait;
    private IReadOnlyList<IssueRow> _toShow = [];
    private Task _changing = Task.CompletedTask;
    private Task _savingModel = Task.CompletedTask;
    private bool _hasUnsavedModel;
    private string? _lostMessage;
    private string? _heldMessage;
    private long _change;
    private double _detailsShare;
    private int _refreshMinutes;

    public IssueListViewModel(
        AppSettings settings, GitHubIssues issues, IssueCache cache, NewIssueWatch watch, SendingViewModel sending, IClipboardFiles clipboard, IClipboardText clipboardText,
        IDialogs dialogs, Func<byte[], object?> picture, TimeProvider? time = null)
    {
        (_settings, _issues, _cache, _watch, _clipboard, _clipboardText, _dialogs, _picture) = (settings, issues, cache, watch, clipboard, clipboardText, dialogs, picture);
        _time = time ?? TimeProvider.System;
        Sending = sending;
        ProgramFilter = new FilterMenu("Program", OnFilterChanged, "Wszystkie");
        StatusFilter = new FilterMenu("Status", OnFilterChanged);
        KindFilter = new FilterMenu("Rodzaj", OnFilterChanged);
        AreaFilter = new FilterMenu("Dotyczy", OnFilterChanged);
        ServiceFilter = new FilterMenu("Serwis", OnFilterChanged);
        ModelFilter = new FilterMenu("Model AI", OnFilterChanged);
        AuthorFilter = new FilterMenu("Autor", OnFilterChanged);
        LabelFilter = new FilterMenu("Etykiety", OnFilterChanged);
        _isRestoring = true; // Otwarcie okna to nie zmiana filtrów, więc nie ma czego zapisywać.
        SelectedSort = SortChoices[0];
        Headers = MakeHeaders();
        _detailsShare = settings.Current.DetailsShare;
        Restore(settings.Current.Filter ?? new IssueFilter());
        settings.Changed += OnSettingsChanged;
        sending.Items.CollectionChanged += OnSendingChanged;
        OnSendingChanged(null, null);
    }

    /// <summary>Przyszły nowe zgłoszenia, o których osoba jeszcze nie wie.</summary>
    public event Action<IReadOnlyList<IssueRow>>? Arrived;

    /// <summary>Osoba dowiedziała się o tych zgłoszeniach.</summary>
    public void MarkShown(IReadOnlyList<IssueRow> rows)
    {
        foreach (var row in rows)
        {
            _watch.MarkShown(row.Issue.Repository, row.Issue.Number);
        }

        InCache(_watch.Save());
    }

    /// <summary>Czy zgłoszenie dalej jest na GitHubie i nikt go nie zamknął.</summary>
    public bool IsCurrent(IssueRow row) => !row.Issue.IsClosed && AllRows().Contains(row);

    /// <summary>Zaznacza jedno zgłoszenie, a gdy ukrywają je filtry, mówi o tym.</summary>
    public void ShowIssues(IReadOnlyList<IssueRow> rows)
    {
        _toShow = [.. rows.Where(AllRows().Contains)];
        if (_toShow is [var only] && Rows.Contains(only))
        {
            SetSelection([only]);
            ShowDetails();
        }

        ShowHiddenText();
    }

    /// <summary>Nowe zgłoszenia, których nie widać przez filtry albo zakładkę; null, gdy widać wszystkie.</summary>
    [ObservableProperty]
    public partial string? HiddenText { get; private set; }

    [RelayCommand]
    private void ShowHidden()
    {
        var rows = _toShow;
        var tab = new[] { IssueTab.Open, IssueTab.Active, IssueTab.Closed }.FirstOrDefault(tab => rows.Any(row => IssueFilter.IsIn(row.Issue, tab)));
        Restore(new IssueFilter { Tab = tab, Sort = _filter.Sort, Column = _filter.Column, IsDescending = _filter.IsDescending });
        OnFilterChanged();
        ShowIssues(rows);
    }

    [RelayCommand]
    private void HideHidden()
    {
        _toShow = [];
        ShowHiddenText();
    }

    private void ShowHiddenText()
    {
        var hidden = _toShow.Except(Rows).ToList();
        HiddenText = hidden switch
        {
            [] => null,
            [var only] => $"Zgłoszenie {only.Number} ukrywają filtry albo wybrana zakładka.",
            _ => $"Nowe zgłoszenia, które ukrywają filtry albo wybrana zakładka: {hidden.Count}.",
        };
        if (hidden.Count == 0)
        {
            _toShow = [];
        }
    }

    /// <summary>Zgłoszenia, które czekają albo właśnie wyszły; są nad listą.</summary>
    public SendingViewModel Sending { get; }

    public FilterMenu ProgramFilter { get; }

    public FilterMenu StatusFilter { get; }

    public FilterMenu KindFilter { get; }

    public FilterMenu AreaFilter { get; }

    public FilterMenu ServiceFilter { get; }

    public FilterMenu ModelFilter { get; }

    public FilterMenu AuthorFilter { get; }

    public FilterMenu LabelFilter { get; }

    public ActionMenu StatusMenu { get; } = new();

    public ActionMenu KindMenu { get; } = new();

    public ActionMenu AreaMenu { get; } = new();

    public ActionMenu ServiceMenu { get; } = new();

    public ActionMenu ModelMenu { get; } = new();

    public ActionMenu LabelMenu { get; } = new();

    public IReadOnlyList<SortChoice> SortChoices { get; } =
    [
        new("Najnowsze", IssueSort.Newest),
        new("Najstarsze", IssueSort.Oldest),
        new("Ostatnio zmienione", IssueSort.RecentlyUpdated),
        new("Najdawniej zmienione", IssueSort.LeastRecentlyUpdated),
        new("Najwięcej odpowiedzi", IssueSort.MostComments),
        new("Według kolumny", null),
    ];

    /// <summary>Widoczne zgłoszenia. Nowa lista jest tylko wtedy, gdy coś doszło, znikło albo zmieniło miejsce.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<IssueRow> Rows { get; private set; } = [];

    /// <summary>Zaznaczone. Po zmianie <see cref="Rows"/> okno ma zaznaczyć je na nowo.</summary>
    public IReadOnlyList<IssueRow> SelectedRows { get; private set; } = [];

    public bool HasSelection => SelectedRows.Count > 0;

    public string? SelectionText => SelectedRows.Count > 1 ? $"Zaznaczone: {SelectedRows.Count}" : null;

    /// <summary>Szczegóły jednego zaznaczonego zgłoszenia.</summary>
    [ObservableProperty]
    public partial IssueDetailsViewModel? Details { get; private set; }

    [ObservableProperty]
    public partial int OpenCount { get; private set; }

    [ObservableProperty]
    public partial int ActiveCount { get; private set; }

    [ObservableProperty]
    public partial int ClosedCount { get; private set; }

    [ObservableProperty]
    public partial IssueHeaders Headers { get; private set; }

    [ObservableProperty]
    public partial SortChoice SelectedSort { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    public bool IsOpenTab
    {
        get => _filter.Tab == IssueTab.Open;
        set => SetTab(value, IssueTab.Open);
    }

    public bool IsActiveTab
    {
        get => _filter.Tab == IssueTab.Active;
        set => SetTab(value, IssueTab.Active);
    }

    public bool IsClosedTab
    {
        get => _filter.Tab == IssueTab.Closed;
        set => SetTab(value, IssueTab.Closed);
    }

    /// <summary>Podział wysokości okna; zobacz <see cref="AppConfig.DetailsShare"/>.</summary>
    public double DetailsShare
    {
        get => _detailsShare;
        set
        {
            if (SetProperty(ref _detailsShare, value))
            {
                SaveLater();
            }
        }
    }

    /// <summary>Strony wybranego programu; pusta lista, gdy wybranych jest kilka.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<MenuChoice> ProgramLinks { get; private set; } = [];

    /// <summary>Strony programu, z którego są zaznaczone zgłoszenia.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<MenuChoice> RowLinks { get; private set; } = [];

    /// <summary>Repozytoria, których nie udało się odświeżyć, z powodem.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>Wiadomość z uruchomienia, np. gdzie są teraz dane; zostaje, aż osoba ją ukryje.</summary>
    [ObservableProperty]
    public partial string? Notice { get; set; }

    /// <summary>Pasek o nowej wersji programu.</summary>
    public UpdateViewModel? NewVersion { get; init; }

    /// <summary>Dlaczego dzisiejsza kopia zapasowa się nie udała.</summary>
    [ObservableProperty]
    public partial string? BackupProblem { get; set; }

    [RelayCommand]
    private void HideBackupProblem() => BackupProblem = null;

    /// <summary>Z kiedy jest lista i ile z niej widać.</summary>
    [ObservableProperty]
    public partial string? Note { get; private set; }

    /// <summary>Dlaczego lista jest pusta; null, gdy coś na niej jest.</summary>
    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>Wynik ostatniej czynności.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial bool IsError { get; private set; }

    /// <summary>Trwa zmiana zaznaczonych zgłoszeń.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange), nameof(CanStop))]
    [NotifyCanExecuteChangedFor(nameof(PromptCommand), nameof(EditCommand))]
    public partial bool IsChanging { get; private set; }

    /// <summary>Trwa zbieranie odpowiedzi do promptu AI.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange), nameof(CanStop))]
    [NotifyCanExecuteChangedFor(nameof(PromptCommand), nameof(EditCommand))]
    private partial bool IsPreparing { get; set; }

    /// <summary>Trwa coś, co można przerwać.</summary>
    public bool CanStop => IsChanging || IsPreparing;

    /// <summary>Można zmienić zaznaczone.</summary>
    public bool CanChange => HasSelection && !CanStop;

    /// <summary>Zapis filtrów do ustawień; nie kończy się wyjątkiem.</summary>
    internal Task FilterSaving { get; private set; } = Task.CompletedTask;

    /// <summary>Zapis kopii na dysku; nie kończy się wyjątkiem.</summary>
    internal Task CacheSaving { get; private set; } = Task.CompletedTask;

    /// <summary>Pokazuje ostatnio wczytaną listę, a potem ją odświeża.</summary>
    public async Task StartAsync()
    {
        IsLoading = true;
        var config = _settings.Current;
        var repositories = Repositories(config).Select(group => group.Key).ToList();
        var cached = await Task.Run(() => repositories.Select(_cache.Load).OfType<CachedRepository>().ToList());
        foreach (var copy in cached)
        {
            // Zgłoszenie wysłane w tle mogło już trafić na listę.
            var loaded = LoadedFor(copy.Repository);
            (loaded.LoadedAt, loaded.FullAt, loaded.Labels) = (copy.LoadedAt, copy.FullAt, copy.Labels);
            foreach (var issue in copy.Issues.Where(issue => !loaded.Rows.ContainsKey(issue.Number)))
            {
                loaded.Rows[issue.Number] = NewRow(issue);
            }

            _watch.Begin(copy.Repository, copy.Issues.Select(issue => issue.Number));
        }

        ShowData();
        if (_settings.Current.Programs.Count == 0)
        {
            _dialogs.ShowSettings();
        }

        await RefreshAsync(whole: true);
    }

    /// <summary>Odświeża tak często, jak jest w ustawieniach, a bez połączenia z GitHubem częściej, aż do przerwania.</summary>
    public async Task KeepRefreshingAsync(CancellationToken cancellationToken)
    {
        var tries = 0;
        try
        {
            while (true)
            {
                tries = _isOffline ? tries + 1 : 0;
                await WaitAsync();
                await RefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Zamykanie okna.
        }

        // Zmiana w ustawieniach działa od razu, a nie dopiero po starym odstępie.
        async Task WaitAsync()
        {
            while (true)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _refreshWait = wait;
                try
                {
                    await Task.Delay(tries == 0 ? RefreshEvery() : OfflineEvery[Math.Min(tries, OfflineEvery.Length) - 1], _time, wait.Token);
                    return;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Nowy odstęp.
                }
                finally
                {
                    _refreshWait = null;
                }
            }
        }
    }

    /// <summary>Przy bardzo wielu repozytoriach odświeża rzadziej, żeby nie przekroczyć limitu GitHuba.</summary>
    private TimeSpan RefreshEvery()
    {
        _refreshMinutes = _settings.Current.RefreshMinutes;
        var allowed = TimeSpan.FromHours((double)Repositories(_settings.Current).Count() / MaxAsksPerHour);
        var chosen = TimeSpan.FromMinutes(_refreshMinutes);
        return chosen > allowed ? chosen : allowed;
    }

    /// <summary>Wczytuje listę z GitHuba. W czasie wczytywania ustawia się w kolejce, bo trwające mogło już ominąć nową zmianę.</summary>
    /// <param name="whole">Koniecznie wszystko, więc znikają też zgłoszenia usunięte i przeniesione na GitHubie. Bez tego długa lista pobiera tylko zmiany.</param>
    internal Task RefreshAsync(bool whole = false)
    {
        if (_refreshing.IsCompleted && _nextRefresh is null)
        {
            return _refreshing = LoadAllAsync(whole);
        }

        _nextIsWhole |= whole;
        return _nextRefresh ??= NextAsync();

        async Task NextAsync()
        {
            await _refreshing;
            whole = _nextIsWhole;
            (_nextRefresh, _nextIsWhole) = (null, false);
            await (_refreshing = LoadAllAsync(whole));
        }
    }

    /// <summary>Zaznaczenie zrobione w oknie.</summary>
    public void Select(IReadOnlyList<IssueRow> rows)
    {
        if (!_isShowing && !rows.ToHashSet().SetEquals(SelectedRows))
        {
            // W kolejności z listy, a nie klikania: w niej idą zmiany i zgłoszenia w prompcie AI.
            var chosen = rows.ToHashSet();
            SetSelection([.. Rows.Where(chosen.Contains)]);
            ShowDetails();
        }
    }

    /// <summary>Pyta o niewysłane odpowiedzi i trwającą zmianę, kończy to, co właśnie jest w drodze, i zapisuje filtry.</summary>
    /// <returns>Fałsz = okno ma zostać.</returns>
    public async Task<bool> CloseAsync()
    {
        if (IsChanging && _dialogs.Ask(
            "Przerwać zmianę zgłoszeń?", "Trwa zmiana zaznaczonych zgłoszeń. Te, które już są zmienione, takie zostaną.", "Przerwij i zamknij", "Zostań") != 0)
        {
            return false;
        }

        var replies = Unsent();
        var sending = replies.Where(details => details.IsSending).ToList();
        if (sending.Count > 0 && _dialogs.Ask(
            "Zamknąć w czasie wysyłania?",
            $"Odpowiedź do {string.Join(", ", sending.Select(details => details.Row.Number))} właśnie się wysyła. FixSpark poczeka na nią kilka sekund.",
            "Zamknij",
            "Zostań") != 0)
        {
            return false;
        }

        var unsent = replies.Where(details => details is { IsSending: false, HasReply: true }).Except(sending).ToList();
        if (unsent.Count > 0 && _dialogs.Ask(
            "Zamknąć bez wysłania odpowiedzi?",
            $"Niewysłana odpowiedź do: {string.Join(", ", unsent.Select(details => details.Row.Number))}. Po zamknięciu okna zniknie.",
            "Zamknij bez wysłania",
            "Zostań") != 0)
        {
            return false;
        }

        _stopsChanging = _isClosing = true;
        _hasUnsavedModel = false;
        await Task.WhenAny(Task.WhenAll(sending.Select(details => details.Sending).Append(_changing).Append(_savingModel)), Task.Delay(CloseWait, _time));
        var failed = sending.Where(details => details is { IsSending: false, HasReply: true }).ToList();
        if (failed.Count > 0)
        {
            _isClosing = false;
            var reasons = failed.Select(details => details.ReplyProblem is { } problem ? $"\n{details.Row.Number}: {problem}" : "");
            Say($"Okno zostaje otwarte, bo nie udało się wysłać odpowiedzi do {string.Join(", ", failed.Select(details => details.Row.Number))}.{string.Concat(reasons)}", isError: true);
            return false;
        }

        if (_hasUnsavedModel)
        {
            _isClosing = false; // Powód jest już w wiadomości na dole.
            return false;
        }

        _settings.Changed -= OnSettingsChanged;
        Sending.Items.CollectionChanged -= OnSendingChanged;
        foreach (var item in _watched)
        {
            item.PropertyChanged -= OnSendingItemChanged;
        }

        await _stop.CancelAsync();
        await _saveDelay.CancelAsync();
        Details?.StopLoading();
        await SaveFilterAsync();
        await CacheSaving;
        return true;
    }

    /// <summary>Zamykanie zada pytanie o to, co widać w tym oknie, więc schowane trzeba najpierw pokazać.</summary>
    public bool AsksBeforeClosing => IsChanging || Unsent().Count > 0;

    /// <summary>Windows chce się zamknąć. Prawda = nie teraz, bo odpowiedź nie jest wysłana, a szkicu nie ma; okno mówi dlaczego.</summary>
    public bool HoldsWindows()
    {
        if (_editing is { IsWaiting: true })
        {
            _editing.SayWindowsIsClosing();
            return true;
        }

        return SayHeld();
    }

    /// <returns>Fałsz, gdy nie ma już niewysłanych odpowiedzi.</returns>
    private bool SayHeld()
    {
        if (Unsent() is not { Count: > 0 } replies)
        {
            return false;
        }

        // Wysyłanej nie da się już anulować.
        var message = "Windows chce się zamknąć.";
        if (Numbers(isSending: true) is { Length: > 0 } sending)
        {
            message += $" Odpowiedź do {sending} właśnie się wysyła. Poczekaj chwilę i zamknij Windows jeszcze raz.";
        }

        if (Numbers(isSending: false) is { Length: > 0 } unsent)
        {
            message += $" Odpowiedź do {unsent} nie jest wysłana i zniknęłaby. Wyślij ją albo usuń przyciskiem „Anuluj” pod jej polem.";
        }

        Say(_heldMessage = message, isError: true);
        return true;

        string Numbers(bool isSending) => string.Join(", ", replies.Where(details => details.IsSending == isSending).Select(details => details.Row.Number));
    }

    /// <summary>Odpowiedzi, których nie ma jeszcze na GitHubie, także przy zgłoszeniach, których teraz nie widać.</summary>
    private List<IssueDetailsViewModel> Unsent() => [.. _replies.Append(Details).OfType<IssueDetailsViewModel>().Distinct().Where(details => details.HasReply)];

    partial void OnSearchChanged(string value) => OnFilterChanged();

    partial void OnSelectedSortChanged(SortChoice value)
    {
        if (_isRestoring || value is null)
        {
            return;
        }

        _filter = value.Sort is { } sort
            ? _filter with { Sort = sort, Column = null }
            : _filter with { Column = _filter.Column ?? IssueColumn.Number, IsDescending = _filter.Column is null || _filter.IsDescending };
        OnFilterChanged();
    }

    private static IEnumerable<IGrouping<string, ProgramProfile>> Repositories(AppConfig config) => config.Programs
        .Where(program => ProgramProfile.ParseRepository(program.IssuesRepository) is not null)
        .GroupBy(program => ProgramProfile.ParseRepository(program.IssuesRepository)!, StringComparer.OrdinalIgnoreCase);

    private static string Count(int count) => count switch
    {
        1 => "1 zgłoszenie",
        _ when count % 10 is >= 2 and <= 4 && count % 100 is < 12 or > 14 => $"{count} zgłoszenia",
        _ => $"{count} zgłoszeń",
    };

    private Loaded LoadedFor(string repository) =>
        _loaded.TryGetValue(repository, out var known) ? known : _loaded[repository] = new Loaded(repository);

    private IEnumerable<IssueRow> AllRows() => _loaded.Values.SelectMany(loaded => loaded.Rows.Values);

    private IssueRow NewRow(IssueData issue) => new(issue, _settings.Current, _time.GetUtcNow(), _time.LocalTimeZone);

    private void Update(IssueRow row, IssueData data) => row.Update(data, _settings.Current, _time.GetUtcNow(), _time.LocalTimeZone);

    private void Say(string message, bool isError = false) => (IsError, Message) = (isError, message);

    [RelayCommand]
    private void HideMessage() => Message = null;

    /// <summary>Osoba zamknęła wiadomość o miejscu danych.</summary>
    public Action? NoticeHidden { get; init; }

    [RelayCommand]
    private void HideNotice()
    {
        Notice = null;
        NoticeHidden?.Invoke();
    }

    [RelayCommand]
    private void NewReport() => _dialogs.ShowReport();

    [RelayCommand]
    private void ShowSettings() => _dialogs.ShowSettings();

    // ---- Wczytywanie ----

    [RelayCommand]
    private Task RefreshAsync() => RefreshAsync(whole: true);

    /// <summary>Repozytoria wczytują się obok siebie, więc jedno niedostępne nie zatrzymuje pozostałych.</summary>
    private async Task LoadAllAsync(bool whole)
    {
        var config = _settings.Current;
        _loadedPrograms = config.Programs;
        IsLoading = true;
        ShowEmptyText(); // Mogło trwać już wcześniej, a programy doszły dopiero teraz.
        var isOffline = false;
        using var slots = new SemaphoreSlim(MaxLoads);
        try
        {
            var problems = await Task.WhenAll(Repositories(config).Select(LoadAsync));
            _stop.Token.ThrowIfCancellationRequested();
            Problems =
            [
                .. problems.OfType<(string Repository, string Reason)>().GroupBy(problem => problem.Reason, problem => problem.Repository).Select(ProblemText),
                .. config.Programs.Where(program => ProgramProfile.ParseRepository(program.IssuesRepository) is null)
                    .Select(program => $"Popraw nazwę repozytorium w ustawieniach programu „{program.Name}”."),
            ];
        }
        catch (OperationCanceledException)
        {
            return; // Okno jest zamknięte.
        }

        (_hasLoaded, _isOffline) = (true, isOffline);
        IsLoading = false;

        // Od wczoraj „dziś” mogło zmienić się na „wczoraj”.
        foreach (var row in AllRows())
        {
            Update(row, row.Data);
        }

        ShowData();
        TellAboutNew();

        async Task<(string, string)?> LoadAsync(IGrouping<string, ProgramProfile> programs)
        {
            await slots.WaitAsync(_stop.Token);
            try
            {
                _loaded.TryGetValue(programs.Key, out var known);
                var since = whole || known is not { IsLoaded: true } || IsWholeDue(known) ? (DateTimeOffset?)null : known.LoadedAt - Overlap;
                var started = _change;
                var (batch, program) = await Task.Run(() => LoadWithAnyTokenAsync([.. programs], since));
                if (ReferenceEquals(config.Programs, _settings.Current.Programs) || Repositories(_settings.Current).Any(group => IssueItem.IsSame(group.Key, programs.Key)))
                {
                    var kept = since is null ? await FindMissingAsync(programs.Key, program, batch) : [];
                    Apply(programs.Key, batch, kept, since is null, started);
                }

                return null;
            }
            catch (GitHubException ex)
            {
                isOffline |= ex.Status is null or >= System.Net.HttpStatusCode.InternalServerError;
                return (programs.Key, ex.Message);
            }
            finally
            {
                slots.Release();
            }
        }

        string ProblemText(IGrouping<string, string> problem)
        {
            var stale = problem.Select(_loaded.GetValueOrDefault).OfType<Loaded>().Where(loaded => loaded.IsLoaded).Select(loaded => loaded.LoadedAt).ToList();
            return $"Nie udało się odświeżyć: {string.Join(", ", problem)}. {problem.Key}"
                + (stale.Count == 0 ? "" : $" Widać stan z {Dates.Full(stale.Min(), _time.LocalTimeZone)}.");
        }
    }

    private bool IsWholeDue(Loaded loaded) => loaded.Rows.Count > MaxWhole
        ? loaded.LoadedAt - loaded.FullAt > WholeEvery
        : (_time.GetUtcNow() - loaded.FullHere).Duration() >= ShortListEvery;

    private void TellAboutNew()
    {
        var arrived = _loaded.Values.SelectMany(loaded => loaded.Arrived.Select(loaded.Rows.GetValueOrDefault).OfType<IssueRow>())
            .OrderByDescending(row => row.Issue.CreatedAt).ThenByDescending(row => row.Issue.Number).ToList();
        foreach (var loaded in _loaded.Values)
        {
            loaded.Arrived = [];
        }

        if (arrived.Count > 0 && !_isClosing)
        {
            Arrived?.Invoke(arrived);
        }
    }

    /// <summary>Kilka programów może mieć to samo repozytorium; wystarczy, że jeden token działa.</summary>
    private async Task<(IssueBatch Batch, ProgramProfile Program)> LoadWithAnyTokenAsync(IReadOnlyList<ProgramProfile> programs, DateTimeOffset? since)
    {
        var candidates = programs.OrderByDescending(program => !string.IsNullOrWhiteSpace(program.IssuesToken)).DistinctBy(program => program.IssuesToken?.Trim()).ToList();
        for (var i = 0; ; i++)
        {
            try
            {
                return (await _issues.LoadAsync(candidates[i], since, _stop.Token).ConfigureAwait(false), candidates[i]);
            }
            catch (GitHubException ex) when (i < candidates.Count - 1
                && ex.Status is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound)
            {
                // Następny token.
            }
        }
    }

    /// <summary>
    /// Pyta po numerze o zgłoszenia, których nie ma na pełnej liście z GitHuba. Lista bywa spóźniona przy nowych i może przyjść niepełna,
    /// więc sam brak na niej to jeszcze nie usunięcie.
    /// </summary>
    /// <param name="program">Ten, którego token wczytał listę.</param>
    /// <returns>Te, które mają zostać: istnieją albo nie udało się sprawdzić.</returns>
    private async Task<IReadOnlyList<IssueData>> FindMissingAsync(string repository, ProgramProfile program, IssueBatch batch)
    {
        var listed = batch.Issues.Select(issue => issue.Number).ToHashSet();
        var missing = _loaded.GetValueOrDefault(repository)?.Rows.Values.Select(row => row.Data).Where(issue => !listed.Contains(issue.Number))
            .OrderByDescending(issue => issue.Number).ToList() ?? [];
        if (_nextCheck.Remove(repository, out var from))
        {
            var start = missing.FindIndex(issue => issue.Number <= from);
            if (start > 0) missing = [.. missing.Skip(start), .. missing.Take(start)];
        }

        var (kept, inTen) = (new List<IssueData>(), 0);
        for (var i = 0; i < missing.Count; i++)
        {
            if (i > 0 && i % MaxChecks == 0)
            {
                if (inTen == MaxChecks || i == MaxChecks * MaxTens)
                {
                    _nextCheck[repository] = missing[i].Number;
                    return [.. kept, .. missing.Skip(i)]; // Lista jest niepełna; o pozostałe zapytają następne odświeżenia.
                }
            }

            inTen = i % MaxChecks == 0 ? 0 : inTen;
            var issue = missing[i];
            try
            {
                var fresh = await Task.Run(() => _issues.FindAsync(program, issue.Number, _stop.Token));
                if (IssueItem.IsSame(fresh.Url, issue.Url))
                {
                    kept.Add(fresh);
                    inTen++;
                }
            }
            catch (GitHubException ex)
            {
                if (!ex.IsGone)
                {
                    kept.Add(issue);
                    inTen++;
                }
            }
        }

        return kept;
    }

    /// <param name="kept">Zgłoszenia, których nie ma w <paramref name="batch"/>, a mają zostać.</param>
    /// <param name="started">Zmiana, która była ostatnia, gdy wczytywanie się zaczęło.</param>
    private void Apply(string repository, IssueBatch batch, IReadOnlyList<IssueData> kept, bool whole, long started)
    {
        var loaded = LoadedFor(repository);
        foreach (var issue in batch.Issues.Concat(kept))
        {
            if (!loaded.Rows.TryGetValue(issue.Number, out var row))
            {
                loaded.Rows[issue.Number] = NewRow(issue);
            }
            else if (row.Change <= started && row.Data.UpdatedAt - issue.UpdatedAt <= Tolerance)
            {
                Update(row, issue);
            }
        }

        if (whole)
        {
            var gone = new HashSet<IssueRow>();
            var present = batch.Issues.Concat(kept).Select(issue => issue.Number).ToHashSet();
            foreach (var row in loaded.Rows.Values.Where(row => row.Change <= started && !present.Contains(row.Data.Number)).ToList())
            {
                loaded.Rows.Remove(row.Data.Number);
                gone.Add(row);
            }

            // Tekst ma zostać, choć nie ma go już dokąd wysłać.
            if (Unsent().Exists(details => gone.Contains(details.Row)))
            {
                SayLost();
                if (Details is not { HasReply: true })
                {
                    SetSelection([]);
                }
            }
        }

        loaded.LoadedAt = batch.ServerTime ?? _time.GetUtcNow();
        (loaded.FullAt, loaded.FullHere) = whole ? (loaded.LoadedAt, _time.GetUtcNow()) : (loaded.FullAt, loaded.FullHere);
        loaded.Labels = batch.Labels ?? loaded.Labels;
        SaveCache(loaded);
        loaded.Arrived = _watch.Find(repository, [.. batch.Issues.Concat(kept)]);
        InCache(_watch.Save());
    }

    /// <summary>Mówi o odpowiedziach do zgłoszeń, których już nie ma, albo usuwa tę wiadomość, gdy nie ma już odpowiedzi.</summary>
    private void SayLost()
    {
        var known = AllRows().ToHashSet();
        var lost = Unsent().Select(details => details.Row).Where(row => !known.Contains(row)).Select(row => row.Number).ToList();
        _lostMessage = lost.Count == 0 ? null
            : $"Zgłoszenia {string.Join(", ", lost)} nie ma już na GitHubie, a odpowiedź nie jest wysłana. Tekst jest w szczegółach, gdy nic nie jest zaznaczone na liście. Skopiuj go albo usuń przyciskiem „Anuluj”.";
        (IsError, Message) = (lost.Count > 0, _lostMessage);
    }

    private void OnReplyDropped()
    {
        if (Message is not null && Message == _lostMessage)
        {
            SayLost();
        }
        else if (Message is not null && Message == _heldMessage && !SayHeld())
        {
            (IsError, Message) = (false, null);
        }

        if (!HasSelection)
        {
            ShowDetails();
        }
    }

    /// <summary>Kopia na dysku zapisuje się w tle, po kolei. To tylko kopia, więc nieudany zapis niczego nie psuje.</summary>
    private void SaveCache(Loaded loaded)
    {
        if (!loaded.IsLoaded)
        {
            return; // Jest tylko wysłane przed chwilą; całość zapisze się po wczytaniu.
        }

        var copy = new CachedRepository(loaded.Repository, loaded.LoadedAt, loaded.FullAt, loaded.Labels, [.. loaded.Rows.Values.Select(row => row.Data)]);
        InCache(() => _cache.Save(copy));
    }

    private void InCache(Action action)
    {
        CacheSaving = RunAsync(CacheSaving);

        async Task RunAsync(Task previous)
        {
            await previous.ConfigureAwait(false);
            try
            {
                await Task.Run(action).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Następne odświeżenie spróbuje jeszcze raz.
            }
        }
    }

    private void OnSettingsChanged()
    {
        var config = _settings.Current;
        if (config.RefreshMinutes != _refreshMinutes)
        {
            _refreshWait?.Cancel();
        }

        if (_loadedPrograms is null)
        {
            return; // Lista dopiero się otwiera i zaraz sama weźmie aktualne ustawienia.
        }

        var isLoaded = ReferenceEquals(config.Programs, _loadedPrograms);
        if (isLoaded && ReferenceEquals(config.Programs, _shown.Programs) && ReferenceEquals(config.AiModels, _shown.AiModels))
        {
            return; // Zapisały się tylko filtry albo ostatni wybór.
        }

        var kept = Repositories(config).Select(group => group.Key).ToList();
        foreach (var gone in _loaded.Keys.Where(repository => !kept.Contains(repository, StringComparer.OrdinalIgnoreCase)).ToList())
        {
            _loaded.Remove(gone);
        }

        foreach (var row in AllRows())
        {
            Update(row, row.Data);
        }

        InCache(() => _cache.KeepOnly(kept));
        _watch.KeepOnly(kept);
        InCache(_watch.Save());
        if (!isLoaded)
        {
            _ = RefreshAsync(); // Przed pokazaniem, żeby pusta lista od razu mówiła, że się wczytuje.
        }

        ShowData();
    }

    private void OnSendingChanged(object? sender, NotifyCollectionChangedEventArgs? e)
    {
        foreach (var item in _watched.Except(Sending.Items).ToList())
        {
            item.PropertyChanged -= OnSendingItemChanged;
            _watched.Remove(item);
        }

        foreach (var item in Sending.Items.Where(_watched.Add))
        {
            item.PropertyChanged += OnSendingItemChanged;
        }
    }

    private void OnSendingItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SendingItem.IsDone) && sender is SendingItem { IsDone: true } item)
        {
            _ = ShowSentAsync(item);
        }
    }

    /// <summary>
    /// Wstawia wysłane zgłoszenie do listy, nie czekając, aż GitHub je na niej pokaże. Nie kończy się wyjątkiem:
    /// gdy się nie uda, zgłoszenie przyjdzie ze zwykłym odświeżaniem.
    /// </summary>
    private async Task ShowSentAsync(SendingItem item)
    {
        try
        {
            foreach (var pause in SentPauses)
            {
                await Task.Delay(pause, _time, _stop.Token);
                if (ReportSender.ProgramOf(_settings.Current, item.Report) is not { } program || item.Result?.Number is not { } number)
                {
                    break;
                }

                try
                {
                    var issue = await Task.Run(() => _issues.FindAsync(program, number, _stop.Token));

                    // Po zmianie repozytorium w ustawieniach ten sam numer jest czymś innym.
                    if (IssueItem.IsSame(issue.Url, item.Url ?? ""))
                    {
                        AddSent(issue);
                    }

                    break;
                }
                catch (GitHubException)
                {
                    // Następna próba.
                }
            }

            await RefreshAsync();
        }
        catch (OperationCanceledException)
        {
            // Okno jest zamknięte.
        }
    }

    private void AddSent(IssueData issue)
    {
        if (!Repositories(_settings.Current).Any(group => IssueItem.IsSame(group.Key, issue.Repository)))
        {
            return; // Program zniknął z ustawień w czasie pytania.
        }

        var loaded = LoadedFor(issue.Repository);
        if (!loaded.Rows.TryGetValue(issue.Number, out var row))
        {
            row = loaded.Rows[issue.Number] = NewRow(issue);
            row.Change = ++_change;
        }

        ShowData();
        SaveChanged([row]);
        if (Rows.Contains(row))
        {
            if (!HasSelection && Details is null)
            {
                SetSelection([row]);
                ShowDetails();
            }
        }
        else if (!CanStop)
        {
            Say($"Zgłoszenie {row.Number} jest wysłane, ale ukrywają je filtry albo wybrana zakładka.");
        }
    }

    // ---- Filtry i widok ----

    private void SetTab(bool isSelected, IssueTab tab)
    {
        if (isSelected && _filter.Tab != tab)
        {
            _filter = _filter with { Tab = tab };
            OnFilterChanged();
        }
    }

    private void Restore(IssueFilter filter)
    {
        _isRestoring = true;
        _filter = filter;
        ProgramFilter.SetChosen(filter.Programs);
        StatusFilter.SetChosen(filter.Statuses.Select(status => status.ToString()));
        KindFilter.SetChosen(filter.Kinds);
        AreaFilter.SetChosen(filter.Areas);
        ServiceFilter.SetChosen(filter.Services);
        ModelFilter.SetChosen(filter.AiModels);
        AuthorFilter.SetChosen(filter.Authors);
        LabelFilter.SetChosen(filter.Labels);
        Search = filter.Search;
        SelectedSort = SortChoices.First(choice => choice.Sort == (filter.Column is null ? filter.Sort : null));
        _isRestoring = false;
        SetFilterValues();
    }

    /// <summary>Zostawia zakładkę i kolejność.</summary>
    [RelayCommand(CanExecute = nameof(CanClearFilters))]
    private void ClearFilters()
    {
        Restore(new IssueFilter { Tab = _filter.Tab, Sort = _filter.Sort, Column = _filter.Column, IsDescending = _filter.IsDescending });
        OnFilterChanged();
    }

    private bool CanClearFilters() => !_filter.IsEmpty;

    [RelayCommand]
    private void SortBy(string? name)
    {
        if (!Enum.TryParse<IssueColumn>(name, out var column))
        {
            return;
        }

        // Przy numerze i dacie ciekawsze są największe.
        var isDescending = _filter.Column == column ? !_filter.IsDescending : column is IssueColumn.Number or IssueColumn.Updated;
        _filter = _filter with { Column = column, IsDescending = isDescending };
        _isRestoring = true;
        SelectedSort = SortChoices[^1];
        _isRestoring = false;
        OnFilterChanged();
    }

    private void ReadFilter() => _filter = _filter with
    {
        Programs = [.. ProgramFilter.Chosen],
        Statuses = [.. StatusFilter.Chosen.Select(Enum.Parse<IssueStatus>)],
        Kinds = [.. KindFilter.Chosen],
        Areas = [.. AreaFilter.Chosen],
        Services = [.. ServiceFilter.Chosen],
        AiModels = [.. ModelFilter.Chosen],
        Authors = [.. AuthorFilter.Chosen],
        Labels = [.. LabelFilter.Chosen],
        Search = Search,
    };

    private void OnFilterChanged()
    {
        if (_isRestoring)
        {
            return;
        }

        ReadFilter();
        Show();
        SaveLater();
    }

    /// <summary>Filtry i podział okna zapisują się razem, chwilę po ostatniej zmianie.</summary>
    private void SaveLater()
    {
        _isFilterSaved = false;
        _saveDelay.Cancel();
        _saveDelay = new CancellationTokenSource();
        FilterSaving = SaveLaterAsync(_saveDelay.Token);

        async Task SaveLaterAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(SaveDelay, _time, cancellationToken);
                await SaveFilterAsync();
            }
            catch (OperationCanceledException)
            {
                // Zapisze to następna zmiana albo zamknięcie okna.
            }
        }
    }

    /// <summary>Kończy się dopiero po zapisie, także tym, który zaczął ktoś wcześniej.</summary>
    private Task SaveFilterAsync() => _isFilterSaved ? _filterWriting : _filterWriting = WriteFilterAsync();

    private async Task WriteFilterAsync()
    {
        _isFilterSaved = true;
        try
        {
            // Filtr czytany dopiero przy zapisie: dwa zapisy naraz nie zostawią starszego.
            await _settings.UpdateAsync(config => config with { Filter = _filter, DetailsShare = _detailsShare });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _isFilterSaved = false;
            Say($"Nie udało się zapamiętać filtrów: {ex.Message}", isError: true);
        }
    }

    /// <summary>Po zmianie danych: wartości w filtrach, wiersze, szczegóły i menu.</summary>
    private void ShowData()
    {
        _shown = _settings.Current;
        SetFilterValues();
        ReadFilter();
        Show();
        if (!HasSelection && Details is not { HasReply: true })
        {
            ShowDetails();
        }

        Details?.Refresh();
        ShowMenus();
    }

    private void SetFilterValues()
    {
        var config = _settings.Current;
        var issues = AllRows().Select(row => row.Issue).ToList();
        var hasNoProgram = issues.Exists(issue => issue.ProgramId.Length == 0) || Repositories(config).Any(group => group.Count() > 1);
        ProgramFilter.SetValues(
            [.. config.Programs.Select(program => (program.Id, program.Name)), .. hasNoProgram ? new[] { ("", NoProgram) } : []], keepChosen: false);
        StatusFilter.SetValues(IssueStatuses.All.Select(status => (status.ToString(), IssueStatuses.Name(status))));
        Set(KindFilter, IssueKinds.All, issue => issue.Kind);
        Set(AreaFilter, config.Programs.SelectMany(program => program.Areas), issue => issue.Area);
        Set(ServiceFilter, config.Programs.SelectMany(program => program.Services), issue => issue.Service);
        Set(ModelFilter, config.AiModels.Select(model => model.Name), issue => issue.AiModel);
        AuthorFilter.SetChosen(AuthorFilter.Chosen.SelectMany(NamesOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        AuthorFilter.SetValues(Sorted(issues.Select(issue => issue.Author)).Select(author => (author, author)).Prepend((IssueFilter.None, ReportViewModel.None)));
        LabelFilter.SetValues(Sorted(issues.SelectMany(issue => issue.OtherLabels)).Select(label => (label, label)).Prepend((IssueFilter.None, ReportViewModel.None)));

        // Starsze wersje zapamiętywały login zamiast imienia; imiona z tego konta wybierają te same zgłoszenia.
        IEnumerable<string> NamesOf(string chosen)
        {
            var names = issues.Exists(issue => IssueItem.IsSame(issue.Author, chosen)) ? []
                : AllRows().Where(row => IssueItem.IsSame(row.Data.Author, chosen)).Select(row => row.Author).ToList();
            return names.Count == 0 ? [chosen] : names;
        }

        void Set(FilterMenu menu, IEnumerable<string> known, Func<IssueItem, string?> value) => menu.SetValues(
            known.Concat(Sorted(issues.Select(value))).Select(name => (name, name)).Prepend((IssueFilter.None, ReportViewModel.None)));
    }

    private static IEnumerable<string> Sorted(IEnumerable<string?> values) =>
        values.Where(value => !string.IsNullOrEmpty(value)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);

    private void Show()
    {
        var found = AllRows().Where(row => _filter.MatchesOutsideTab(row.Issue)).ToList();
        OpenCount = found.Count(row => IssueFilter.IsIn(row.Issue, IssueTab.Open));
        ActiveCount = found.Count(row => IssueFilter.IsIn(row.Issue, IssueTab.Active));
        ClosedCount = found.Count(row => IssueFilter.IsIn(row.Issue, IssueTab.Closed));
        var next = found.Where(row => IssueFilter.IsIn(row.Issue, _filter.Tab)).Order(RowOrder()).ToList();
        if (!next.SequenceEqual(Rows))
        {
            var selected = SelectedRows;
            _isShowing = true;
            Rows = next;
            _isShowing = false;
            var visible = next.ToHashSet();
            SetSelection([.. selected.Where(visible.Contains)]);

            // Zaczęta odpowiedź zostaje w oknie, także gdy jej zgłoszenie zniknęło z listy.
            if (HasSelection || Details is not { HasReply: true })
            {
                ShowDetails();
            }
        }

        ShowEmptyText();
        var times = _loaded.Values.Where(loaded => loaded.IsLoaded).Select(loaded => loaded.LoadedAt).ToList();
        var all = _loaded.Values.Sum(loaded => loaded.Rows.Count);
        Note = times.Count == 0 ? null : $"Stan z {Dates.Full(times.Min(), _time.LocalTimeZone)} · widać {Rows.Count} z {all}";
        Headers = MakeHeaders();
        ProgramLinks = _filter.Programs is [{ Length: > 0 } only] ? Links(_settings.Current.Programs.FirstOrDefault(program => program.Id == only))
            : _filter.Programs.Count == 0 && _settings.Current.Programs is [var single] ? Links(single)
            : [];
        OnPropertyChanged(nameof(IsOpenTab));
        OnPropertyChanged(nameof(IsActiveTab));
        OnPropertyChanged(nameof(IsClosedTab));
        ClearFiltersCommand.NotifyCanExecuteChanged();
        ShowHiddenText();
    }

    partial void OnIsLoadingChanged(bool value) => ShowEmptyText();

    private void ShowEmptyText() => EmptyText = Rows.Count > 0 ? null
        : _settings.Current.Programs.Count == 0 ? "Dodaj program w Ustawieniach, żeby zobaczyć jego zgłoszenia."
        : AllRows().Any() ? (_filter.IsEmpty ? "W tej zakładce nie ma zgłoszeń." : "Żadne zgłoszenie w tej zakładce nie pasuje do filtrów.")
        : IsLoading && (!_hasLoaded || Repositories(_settings.Current).Any(group => _loaded.GetValueOrDefault(group.Key) is not { IsLoaded: true })) ? "Wczytuję zgłoszenia…"
        : Problems.Count > 0 ? "Nie udało się wczytać zgłoszeń." : "Nie ma jeszcze żadnych zgłoszeń.";

    private Comparer<IssueRow> RowOrder()
    {
        if (_filter.Column is not { } column)
        {
            var order = IssueFilter.Order(_filter.Sort);
            return Comparer<IssueRow>.Create((a, b) => order.Compare(a.Issue, b.Issue));
        }

        var direction = _filter.IsDescending ? -1 : 1;
        return Comparer<IssueRow>.Create((a, b) =>
        {
            var result = column switch
            {
                IssueColumn.Number => a.Issue.Number.CompareTo(b.Issue.Number),
                IssueColumn.Program => Compare(a.Program, b.Program),
                IssueColumn.Kind => Compare(a.Kind, b.Kind),
                IssueColumn.Title => Compare(a.Title, b.Title),
                IssueColumn.Status => a.Issue.Status.CompareTo(b.Issue.Status),
                IssueColumn.AiModel => Compare(a.AiModel, b.AiModel),
                IssueColumn.Author => Compare(a.Author, b.Author),
                _ => a.Issue.UpdatedAt.CompareTo(b.Issue.UpdatedAt),
            };
            return result != 0 ? result * direction : IssueFilter.Newest(a.Issue, b.Issue);
        });

        static int Compare(string? a, string? b) => StringComparer.CurrentCultureIgnoreCase.Compare(a, b);
    }

    private IssueHeaders MakeHeaders()
    {
        return new(
            Name(IssueColumn.Number, "Nr"), Name(IssueColumn.Program, "Program"), Name(IssueColumn.Kind, "Rodzaj"), Name(IssueColumn.Title, "Tytuł"),
            Name(IssueColumn.Status, "Status"), Name(IssueColumn.AiModel, "Model AI"), Name(IssueColumn.Author, "Autor"), Name(IssueColumn.Updated, "Zmiana"));

        string Name(IssueColumn column, string name) => _filter.Column != column ? name : name + (_filter.IsDescending ? " ▼" : " ▲");
    }

    // ---- Zaznaczenie, szczegóły i menu ----

    private void SetSelection(IReadOnlyList<IssueRow> rows)
    {
        SelectedRows = rows;
        OnPropertyChanged(nameof(SelectedRows));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(CanChange));
        OpenCommand.NotifyCanExecuteChanged();
        ReplyCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        PromptCommand.NotifyCanExecuteChanged();
        ShowMenus();
    }

    private void ShowDetails()
    {
        var row = SelectedRows is [var only] ? only : null;
        if (row is null && Details is not { HasReply: true })
        {
            // Zaczęta odpowiedź do zgłoszenia, którego nie da się już zaznaczyć.
            row = _replies.Find(details => details.HasReply && !AllRows().Contains(details.Row))?.Row;
        }

        if (Details?.Row == row)
        {
            return;
        }

        if (Details is { } previous)
        {
            previous.StopLoading();
            _replies.Remove(previous);
            if (previous.HasReply)
            {
                _replies.Add(previous); // Tekst czeka na powrót do tego zgłoszenia.
            }
        }

        Details = row is null ? null
            : _replies.Find(details => details.Row == row)
                ?? new IssueDetailsViewModel(row, _issues, _clipboard, _dialogs, _picture, _time, (comments, message) => OnReplied(row, comments, message), OnReplyFailed, () => _ = RefreshAsync(whole: true));
        if (Details is { } details)
        {
            details.ReplyDropped -= OnReplyDropped;
            details.ReplyDropped += OnReplyDropped;
            details.Refresh();
            details.StartLoading();
        }
    }

    private void OnReplied(IssueRow row, IReadOnlyList<IssueComment> comments, string message)
    {
        var data = row.Data;
        SetChanged(row, data with { Comments = data.Comments + comments.Count, UpdatedAt = comments.Select(comment => comment.CreatedAt).Append(data.UpdatedAt).Max() });
        Say(message);
        ShowData();
        SaveChanged([row]);
    }

    /// <summary>Gdy osoba patrzy już na inne zgłoszenie, powód spod pola odpowiedzi nie jest widoczny.</summary>
    private void OnReplyFailed(IssueDetailsViewModel details, string problem, bool isGone)
    {
        if (isGone)
        {
            _ = RefreshAsync(whole: true);
        }

        if (details != Details)
        {
            Say($"{details.Row.Number}: {problem} Tekst jest przy tym zgłoszeniu.", isError: true);
        }
    }

    private void ShowMenus()
    {
        var config = _settings.Current;
        var issues = SelectedRows.Select(row => row.Issue).ToList();
        var repositories = issues.Select(issue => issue.Repository).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var programs = config.Programs.Where(program => repositories.Any(repository => ReportSender.IsRepository(program, repository))).ToList();
        var owners = programs.Where(program => issues.Exists(issue => issue.ProgramId == program.Id)).ToList();
        owners = owners.Count > 0 ? owners : programs;

        Set(StatusMenu, "Status", IssueStatuses.All.Select(IssueStatuses.Name), issue => IssueStatuses.Name(issue.Status), hasNone: false, (issue, name) =>
            _issues.SetStatusAsync(issue, IssueStatuses.All.First(status => IssueStatuses.Name(status) == name), CancellationToken.None));
        Set(KindMenu, "Rodzaj", IssueKinds.All, issue => issue.Kind, hasNone: true, (issue, name) => _issues.SetKindAsync(issue, name, CancellationToken.None));
        SetLabel(AreaMenu, "Dotyczy", ReportText.AreaPrefix, owners.SelectMany(program => program.Areas), issue => issue.Area);
        SetLabel(ServiceMenu, "Serwis", ReportText.ServicePrefix, owners.SelectMany(program => program.Services), issue => issue.Service);
        SetLabel(ModelMenu, "Model AI", ReportText.ModelPrefix, config.AiModels.Select(model => model.Name), issue => issue.AiModel);

        // Nasze etykiety mają własne menu, więc tu są tylko pozostałe.
        var ours = new[] { ReportText.AreaPrefix, ReportText.ServicePrefix, ReportText.ModelPrefix, ReportText.ProgramPrefix };
        var labels = Sorted(_loaded.Values.Where(loaded => repositories.Contains(loaded.Repository)).SelectMany(loaded => loaded.Labels)
            .Where(label => !IssueStatuses.IsOwn(label) && !ours.Any(prefix => IssueItem.IsPrefixed(label, prefix)) && !IssueKinds.All.Any(kind => IssueKinds.Label(kind) is { } own && IssueItem.IsSame(own, label)))
            .Concat(AllRows().Where(row => repositories.Contains(row.Issue.Repository)).SelectMany(row => row.Issue.OtherLabels)));
        LabelMenu.Set("Etykiety", labels.Select(label =>
        {
            var isOnAll = issues.TrueForAll(issue => issue.OtherLabels.Contains(label, StringComparer.OrdinalIgnoreCase));
            return new MenuChoice(label, isOnAll, new AsyncRelayCommand(() => ChangeAsync(
                isOnAll ? $"zdjąć etykietę „{label}”" : $"dodać etykietę „{label}”", issue => _issues.SetOtherLabelAsync(issue, label, !isOnAll, CancellationToken.None))));
        }));

        var first = SelectedRows.Count > 0 ? SelectedRows[0].Issue : null;
        RowLinks = first is not null && issues.TrueForAll(issue => IssueItem.IsSame(issue.Repository, first.Repository) && issue.ProgramId == first.ProgramId)
            ? Links(ProgramOf(first))
            : [];

        void SetLabel(ActionMenu menu, string title, string prefix, IEnumerable<string> known, Func<IssueItem, string?> value) =>
            Set(menu, title, known, value, hasNone: true, (issue, name) => _issues.SetLabelAsync(issue, prefix, name, CancellationToken.None));

        void Set(ActionMenu menu, string title, IEnumerable<string> known, Func<IssueItem, string?> value, bool hasNone, Func<IssueItem, string?, Task<IssueData>> change)
        {
            var current = issues.Select(issue => value(issue) ?? ReportViewModel.None).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var names = known.Concat(Sorted(issues.Select(value))).Prepend(hasNone ? ReportViewModel.None : null).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
            menu.Set(
                current.Count == 0 ? title : $"{title}: {(current.Count == 1 ? current[0] : Different)}",
                names.Select(name => new MenuChoice(name, current.Count == 1 && IssueItem.IsSame(current[0], name), new AsyncRelayCommand(() =>
                    ChangeAsync($"ustawić „{title}: {name}”", issue => change(issue, name == ReportViewModel.None ? null : name))))));
        }
    }

    /// <summary>Program zgłoszenia; gdy nie wiadomo który, sam adres repozytorium i token, bez nazwy i zasad.</summary>
    private ProgramProfile? ProgramOf(IssueItem issue)
    {
        var programs = _settings.Current.Programs;
        return programs.FirstOrDefault(program => program.Id == issue.ProgramId)
            ?? (programs.FirstOrDefault(program => ReportSender.IsRepository(program, issue.Repository)) is { } other
                ? other with { Name = "", AiRules = null, SeparateFiles = false }
                : null);
    }

    private List<MenuChoice> Links(ProgramProfile? program)
    {
        if (program is null || ProgramProfile.ParseRepository(program.IssuesRepository) is not { } repository)
        {
            return [];
        }

        var page = "https://github.com/" + repository;
        List<MenuChoice> links = [Link("Repozytorium", page), Link("Issues", page + "/issues"), Link("Wydania", page + "/releases")];
        if (program.SeparateFiles && ProgramProfile.ParseRepository(program.FilesRepository) is { } files)
        {
            links.Add(Link("Pliki zgłoszeń", "https://github.com/" + files));
        }

        return links;

        MenuChoice Link(string name, string address) => new(name, false, new RelayCommand(() => OpenGitHub(address)));
    }

    private void OpenGitHub(string address)
    {
        if (GitHubIssues.IsGitHub(address))
        {
            _dialogs.OpenAddress(address);
        }
        else
        {
            Say("Ten adres nie prowadzi do GitHuba, więc FixSpark go nie otworzy.", isError: true);
        }
    }

    private bool IsOneSelected() => SelectedRows.Count == 1;

    [RelayCommand(CanExecute = nameof(IsOneSelected))]
    private void Open() => OpenGitHub(SelectedRows[0].Issue.Url);

    private bool CanEdit() => CanChange && SelectedRows.Count == 1;

    /// <summary>Otwiera okno „Edytuj zgłoszenie” z tym, co jest teraz na GitHubie.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task EditAsync()
    {
        var row = SelectedRows[0];
        var issue = row.Issue;
        var place = _dialogs.Place;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        IssueSource source;
        (_preparing, IsPreparing) = (stop, true);
        try
        {
            Say($"Wczytuję {row.Number}…");
            source = await Task.Run(() => _issues.SourceAsync(issue, stop.Token));
        }
        catch (OperationCanceledException)
        {
            Say("Przerwane.");
            return;
        }
        catch (GitHubException ex)
        {
            Say($"Nie da się teraz edytować {row.Number}. {ex.Message}", isError: true);
            if (ex.IsGone)
            {
                _ = RefreshAsync(whole: true);
            }

            return;
        }
        finally
        {
            (_preparing, IsPreparing) = (null, false);
        }

        Message = null;
        OnEdited(row, source.Data);
        if (!Equals(place, _dialogs.Place))
        {
            // Osoba robi już coś innego, a okno edycji przejęłoby jej klawisze.
            Say($"{row.Number} jest gotowe do edycji. Naciśnij F2 albo „Edytuj”.");
            return;
        }

        _editing = new EditIssueViewModel(row.Issue, source, _issues, _cache, _settings, _dialogs, data => OnEdited(row, data), () => _ = RefreshAsync(whole: true));
        var editing = _editing;
        _editing.CloseRequested += () => Say(editing.IsProposal ? $"Propozycja zmian w komentarzu do {row.Number}." : $"Zmienione: {row.Number}.{(Rows.Contains(row) ? "" : " Ukrywają je teraz filtry albo wybrana zakładka.")}");
        try
        {
            _dialogs.ShowEditIssue(_editing);
        }
        finally
        {
            _editing = null;
        }
    }

    private void OnEdited(IssueRow row, IssueData data)
    {
        SetChanged(row, data);
        ShowData();
        SaveChanged([row]);
    }

    [RelayCommand(CanExecute = nameof(IsOneSelected))]
    private void Reply() => Details?.StartReply();

    /// <summary>Otwiera okno „Prompt AI” dla zaznaczonych zgłoszeń jednego programu.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task PromptAsync()
    {
        var rows = SelectedRows;
        var issues = rows.Select(row => row.Issue).ToList();
        if (issues.Exists(issue => issue.ProgramId != issues[0].ProgramId || !IssueItem.IsSame(issue.Repository, issues[0].Repository)))
        {
            Say("Prompt AI może dotyczyć tylko jednego programu naraz. Zaznacz zgłoszenia jednego programu.", isError: true);
            return;
        }

        if (ProgramOf(issues[0]) is not { } program)
        {
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        AiPromptViewModel prompt;
        (_preparing, IsPreparing) = (stop, true);
        try
        {
            prompt = await PreparePromptAsync(program, rows, issues, stop.Token);
        }
        catch (OperationCanceledException)
        {
            Say("Przerwane. Prompt nie jest złożony.");
            return;
        }
        catch (GitHubException ex)
        {
            Say($"Prompt nie jest złożony. {ex.Message}", isError: true);
            _ = RefreshAsync(whole: true);
            return;
        }
        finally
        {
            (_preparing, IsPreparing) = (null, false);
        }

        Message = null;
        _dialogs.ShowAiPrompt(prompt);
        if (!prompt.Saving.IsCompleted)
        {
            _savingModel = TellAsync(_savingModel);
        }

        // Okna już nie ma, więc nieudany zapis widać tutaj.
        async Task TellAsync(Task previous)
        {
            await previous;
            await prompt.Saving;
            if (prompt.SaveProblem is { } problem)
            {
                _hasUnsavedModel = true;
                Say(problem, isError: true);
            }
        }
    }

    private async Task<AiPromptViewModel> PreparePromptAsync(ProgramProfile program, IReadOnlyList<IssueRow> rows, List<IssueItem> issues, CancellationToken cancellationToken)
    {
        var ready = new List<(IssueItem, IReadOnlyList<string>)>();
        var (count, next) = (issues.Count(issue => issue.Comments > 0), 0);
        var missing = new List<int>();
        var reason = "";
        var isOnline = true;
        foreach (var issue in issues)
        {
            IReadOnlyList<string> comments = [];
            if (issue.Comments == 0 && isOnline)
            {
                try
                {
                    await Task.Run(() => _issues.FreshAsync(issue, cancellationToken));
                }
                catch (GitHubException ex) when (!ex.IsGone)
                {
                    isOnline = false; // Prompt da się złożyć z tego, co jest na liście.
                }
            }

            if (issue.Comments > 0)
            {
                Say(count == 1 ? "Pobieram odpowiedzi…" : $"Pobieram odpowiedzi… {++next} z {count}");
                try
                {
                    var loaded = await Task.Run(() => _issues.CommentsAsync(issue, cancellationToken));
                    comments = [.. loaded.Select(comment => $"{comment.Author} ({Dates.Full(comment.CreatedAt, _time.LocalTimeZone)}):\n{comment.Body}")];
                }
                catch (GitHubException ex) when (!ex.IsGone)
                {
                    missing.Add(issue.Number);
                    reason = ex.Message;
                }
            }

            ready.Add((issue, comments));
        }

        Say("Składam prompt…");
        var prepared = await Task.Run(() => AiPrompt.Prepare(program, ready, cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var note = missing.Count == 0 ? null
            : $"W prompcie nie ma odpowiedzi do {string.Join(", ", missing.Select(number => $"#{number}"))}, bo nie udało się ich pobrać. {reason}";
        return new AiPromptViewModel(_settings, prepared, _clipboardText, _dialogs, note, _time, model => SaveModelAsync(rows, model));
    }

    /// <summary>Model wybrany w oknie „Prompt AI”.</summary>
    /// <exception cref="IssueChangeException">Choć jedno się nie udało; pozostałe są zapisane.</exception>
    private async Task<string?> SaveModelAsync(IReadOnlyList<IssueRow> rows, string model)
    {
        var (done, failures, isGone) = (new List<IssueRow>(), new List<string>(), false);
        foreach (var row in rows.Where(row => !IssueItem.IsSame(row.Issue.AiModel ?? "", model)).ToList())
        {
            var issue = row.Issue;
            try
            {
                SetChanged(row, await Task.Run(() => _issues.SetLabelAsync(issue, ReportText.ModelPrefix, model, CancellationToken.None)));
                done.Add(row);
            }
            catch (IssueChangeException ex)
            {
                isGone |= ex.IsGone;
                failures.Add($"{row.Number}: {ex.Message}");
                if (ex.Current is { } current)
                {
                    SetChanged(row, current);
                }
            }
        }

        ShowData();
        SaveChanged(rows);
        if (isGone)
        {
            _ = RefreshAsync(whole: true);
        }

        return failures.Count > 0 ? throw new IssueChangeException(string.Join('\n', failures), null)
            : done.Count == 0 ? null
            : $"Model „{model}” jest zapisany przy {string.Join(", ", done.Take(MaxNumbers).Select(row => row.Number))}.";
    }

    // ---- Zmiany na GitHubie ----

    /// <summary>Kończy zmianę kilku zgłoszeń po tym, które jest w trakcie, albo składanie promptu AI.</summary>
    [RelayCommand]
    private void Stop()
    {
        _stopsChanging = true;
        _preparing?.Cancel();
    }

    /// <summary>Zmienia zaznaczone po kolei. Nieudane nie zatrzymuje następnych, a na końcu widać każde z powodem.</summary>
    /// <param name="what">Co zrobić, np. „ustawić „Status: Nowe””.</param>
    private async Task ChangeAsync(string what, Func<IssueItem, Task<IssueData>> change)
    {
        var rows = SelectedRows;
        if (!CanChange || _isClosing)
        {
            return;
        }

        var isOneProgram = rows.All(row => row.Program == rows[0].Program);
        if (rows.Count > 1 && _dialogs.Ask(
            "Zmienić kilka zgłoszeń?", $"FixSpark ma {what} w: {Numbers(rows)}.", $"Zmień {Count(rows.Count)}", "Nie zmieniaj") != 0)
        {
            return;
        }

        var finished = new TaskCompletionSource();
        _changing = finished.Task;
        IsChanging = true;
        _stopsChanging = false;
        var (done, touched, failures) = (new List<IssueRow>(), new List<IssueRow>(), new List<string>());
        var (next, isGone) = (0, false);
        try
        {
            for (; next < rows.Count && !_stopsChanging; next++)
            {
                var row = rows[next];
                Say(rows.Count == 1 ? $"Zmieniam {row.Number}…" : $"Zmieniam {row.Number} ({next + 1} z {rows.Count})…");
                try
                {
                    var issue = row.Issue;
                    SetChanged(row, await Task.Run(() => change(issue)));
                    done.Add(row);
                    touched.Add(row);
                }
                catch (IssueChangeException ex)
                {
                    isGone |= ex.IsGone;
                    failures.Add($"{row.Number}{(isOneProgram ? "" : $" ({row.Program})")}: {ex.Message}");
                    if (ex.Current is { } current)
                    {
                        SetChanged(row, current);
                        touched.Add(row);
                    }
                }
            }
        }
        finally
        {
            IsChanging = false;
            Message = null;
            ShowData();
            SaveChanged(touched);
            finished.SetResult();
        }

        var lines = new List<string>();
        if (rows.Count > 1)
        {
            lines.Add($"Zmienione: {done.Count} z {rows.Count}.");
        }
        else if (done.Count == 1)
        {
            lines.Add($"Zmienione: {rows[0].Number}.");
        }

        if (next < rows.Count)
        {
            lines.Add($"Przerwane. Bez zmian: {Numbers(rows.Skip(next))}.");
        }

        if (failures.Count > 0)
        {
            lines.Add("Nie udało się:");
            lines.AddRange(failures);
        }

        var hidden = done.Except(Rows).ToList();
        if (hidden.Count > 0)
        {
            var tabs = hidden.Where(row => _filter.MatchesOutsideTab(row.Issue)).Select(row => row.Issue.IsClosed ? "Zamknięte" : "Otwarte").Distinct().ToList();
            lines.Add(tabs.Count == 1 ? $"Zakładka „{tabs[0]}” ma teraz: {Numbers(hidden)}." : $"Filtry ukrywają teraz: {Numbers(hidden)}.");
        }

        Say(string.Join('\n', lines), isError: failures.Count > 0);
        if (isGone)
        {
            _ = RefreshAsync(whole: true);
        }

        // Dwa programy mogą mieć zgłoszenia z tym samym numerem.
        string Numbers(IEnumerable<IssueRow> rows) => string.Join(
            "; ", rows.GroupBy(row => row.Program).Select(group => (isOneProgram ? "" : group.Key + ": ") + Short([.. group])));

        static string Short(IReadOnlyList<IssueRow> rows) =>
            string.Join(", ", rows.Take(MaxNumbers).Select(row => row.Number)) + (rows.Count > MaxNumbers ? $" i {rows.Count - MaxNumbers} innych" : "");
    }

    private void SetChanged(IssueRow row, IssueData data)
    {
        row.Change = ++_change;
        Update(row, data);
    }

    private void SaveChanged(IReadOnlyList<IssueRow> rows)
    {
        foreach (var loaded in _loaded.Values.Where(loaded => rows.Any(row => loaded.Rows.ContainsValue(row))))
        {
            SaveCache(loaded);
        }
    }

    /// <summary>Wczytane zgłoszenia jednego repozytorium.</summary>
    private sealed class Loaded(string repository)
    {
        public string Repository { get; } = repository;

        public DateTimeOffset LoadedAt { get; set; }

        public DateTimeOffset FullAt { get; set; }

        /// <summary>To samo według zegara tego komputera; puste po uruchomieniu.</summary>
        public DateTimeOffset FullHere { get; set; }

        /// <summary>Numery nowych, o których trzeba powiedzieć.</summary>
        public IReadOnlyList<int> Arrived { get; set; } = [];

        /// <summary>Czy całość była już kiedyś wczytana; bez tego są tu najwyżej zgłoszenia wysłane przed chwilą.</summary>
        public bool IsLoaded => FullAt != default;

        public IReadOnlyList<string> Labels { get; set; } = [];

        public Dictionary<int, IssueRow> Rows { get; } = [];
    }
}
