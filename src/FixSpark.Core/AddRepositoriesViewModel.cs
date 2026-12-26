using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Jedno repozytorium na liście do wyboru. Zostaje tym samym obiektem, gdy dochodzą listy z innych tokenów.</summary>
public sealed class RepositoryRow : ObservableObject
{
    private readonly Action _changed;
    private readonly TimeZoneInfo _zone;
    private bool _isSelected;

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => Description;

    internal RepositoryRow(RepositoryItem item, string token, string? tokenLabel, bool isForFiles, TimeZoneInfo zone, Action changed)
    {
        (Item, Token, TokenLabel, IsForFiles, _zone, _changed) = (item, token, tokenLabel, isForFiles, zone, changed);
    }

    public RepositoryItem Item { get; private set; }

    /// <summary>Token, który dostanie program.</summary>
    internal string Token { get; private set; }

    /// <summary>Skąd jest ten token; null, gdy repozytorium pokazał tylko jeden.</summary>
    internal string? TokenLabel { get; private set; }

    /// <summary>Któryś program trzyma w nim zdjęcia i pliki, więc raczej nie jest osobnym programem.</summary>
    internal bool IsForFiles { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value && CanSelect))
            {
                OnPropertyChanged(nameof(Description));
                _changed();
            }
        }
    }

    public bool CanSelect => !Item.IsAdded && Item.Blocked is null;

    /// <summary>Dlaczego nie można go zaznaczyć albo na co uważać; null, gdy to zwykłe repozytorium.</summary>
    public string? Note => Item.IsAdded ? "dodane" : Item.Blocked ?? (IsForFiles ? "repozytorium na pliki" : null);

    public string Visibility => Item.IsPrivate ? "prywatne" : "publiczne";

    /// <summary>Dzień ostatniej zmiany kodu.</summary>
    public string Date => Item.PushedAt is { } pushed ? TimeZoneInfo.ConvertTime(pushed, _zone).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "";

    /// <summary>Podpowiedź: cała nazwa, a przy kilku tokenach także ten wybrany.</summary>
    public string Tip => TokenLabel is null ? Item.FullName : $"{Item.FullName}\n{TokenLabel}";

    /// <summary>Cały wiersz dla czytnika ekranu.</summary>
    public string Description => string.Join(
        ", ",
        new[] { CanSelect ? IsSelected ? "zaznaczone" : "niezaznaczone" : null, Item.FullName, Visibility, Date, Note, TokenLabel }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>To samo repozytorium po dojściu kolejnej listy.</summary>
    internal void Update(RepositoryItem item, string token, string? tokenLabel)
    {
        Token = token;
        if (item == Item && tokenLabel == TokenLabel)
        {
            return;
        }

        (Item, TokenLabel) = (item, tokenLabel);
        _isSelected &= CanSelect;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>
/// Okno z repozytoriami do dodania jako programy. Listę pobiera samo: z tokenów zapisanych w programach i z wklejonego.
/// Niczego nie zapisuje; wybór odbiera <see cref="SettingsViewModel"/>.
/// </summary>
/// <param name="programs">Programy z ustawień, także jeszcze niezapisane.</param>
public sealed partial class AddRepositoriesViewModel(
    RepositoryList list, IReadOnlyList<ProgramProfile> programs, IDialogs dialogs, TimeProvider? time = null) : ObservableObject, IDisposable
{
    // Uprawnienia dla najprostszego układu: pliki w tym samym repozytorium co zgłoszenia.
    private const string TokenPage = "https://github.com/settings/personal-access-tokens/new?name=FixSpark&issues=write&contents=write";

    // Token wpisywany ręcznie nie może wychodzić do GitHuba po kawałku.
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(600);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<string> _added =
        programs.Select(program => ProgramProfile.ParseRepository(program.IssuesRepository)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _files =
        programs.Where(program => program.SeparateFiles).Select(program => ProgramProfile.ParseRepository(program.FilesRepository)).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    // Od najważniejszego: gdy repozytorium widzi kilka tokenów, program dostaje pierwszy.
    private readonly List<Source> _sources = [];
    private Source? _entered;
    private Source? _pasted;
    private bool _isPastedKnown;
    private IReadOnlyList<RepositoryRow> _all = [];

    /// <summary>Okno ma się zamknąć.</summary>
    public event Action? CloseRequested;

    /// <summary>Repozytoria pasujące do wyszukiwania.</summary>
    public ObservableCollection<RepositoryRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    /// <summary>Któraś lista jeszcze się pobiera albo czeka na koniec wpisywania tokenu.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SelectAllCommand))]
    public partial bool IsLoading { get; private set; }

    /// <summary>Uwaga nad niepustą listą: jeszcze nie jest cała albo wklejony token nic nie dodał.</summary>
    [ObservableProperty]
    public partial string? ListNote { get; private set; }

    /// <summary>Których list nie udało się pobrać i dlaczego.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>Co powiedzieć zamiast pustej listy.</summary>
    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    public partial string AddText { get; private set; } = "Dodaj";

    /// <summary>Wybór po „Dodaj”; pusty, gdy osoba zrezygnowała.</summary>
    internal IReadOnlyList<(RepositoryItem Repository, string Token)> Chosen { get; private set; } = [];

    /// <summary>Pobieranie po wklejeniu tokenu.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    private bool IsLoaded => !IsLoading;

    private bool HasSelected => _all.Any(row => row.IsSelected);

    /// <summary>Pobiera listy ze wszystkich tokenów z ustawień, najpierw tych do zgłoszeń.</summary>
    public async Task StartAsync()
    {
        var saved = programs.Select(program => (Name: Named(program), Token: program.IssuesToken))
            .Concat(programs.Select(program => (Name: Named(program), Token: program.FilesToken)))
            .Where(item => !string.IsNullOrWhiteSpace(item.Token))
            .GroupBy(item => item.Token!.Trim(), item => item.Name);
        _sources.AddRange(saved.Select(group => new Source(group.Key, Label([.. group.Distinct()]), _stop.Token)));
        Refresh();
        await Task.WhenAll(_sources.ToList().Select(LoadAsync));

        static string Named(ProgramProfile program) => string.IsNullOrWhiteSpace(program.Name) ? "(bez nazwy)" : program.Name;

        static string Label(IReadOnlyList<string> names) =>
            names.Count == 1 ? $"Token programu „{names[0]}”" : $"Token programów {string.Join(", ", names.Select(name => $"„{name}”"))}";
    }

    /// <summary>
    /// Przyjmuje tekst z pola hasła i pobiera listę, gdy tekst się ustali. Listy pobrane wcześniej zostają,
    /// więc można po kolei wkleić tokeny do kilku kont.
    /// </summary>
    public void Enter(string text)
    {
        if (_entered is { Items: null } unfinished)
        {
            unfinished.Stop.Cancel();
            _sources.Remove(unfinished);
        }

        (_entered, _pasted) = (null, null);
        var token = text.Trim();
        if (token.Length > 0)
        {
            var known = _sources.Find(source => source.Token == token);
            if (known is null)
            {
                _entered = known = new Source(token, "Wklejony token", _stop.Token);
            }

            // Wklejony teraz jest ważniejszy, także gdy był już w ustawieniach.
            _sources.Remove(known);
            _sources.Insert(0, known);
            (_pasted, _isPastedKnown) = (known, known.Items is not null);
            Loading = known.Items is null && !known.IsLoading ? LoadAfterPauseAsync(known) : Task.CompletedTask;
        }

        Refresh();

        async Task LoadAfterPauseAsync(Source source)
        {
            source.IsWaiting = true;
            try
            {
                await Task.Delay(TypingPause, _time, source.Stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                source.IsWaiting = false;
            }

            await LoadAsync(source);
        }
    }

    /// <summary>Przerywa pobieranie; wywołaj po zamknięciu okna.</summary>
    public void Dispose() => _stop.Cancel();

    partial void OnSearchChanged(string value) => ShowRows();

    /// <summary>Zaznacza tylko to, co widać po wyszukaniu, i dopiero gdy lista jest cała.</summary>
    [RelayCommand(CanExecute = nameof(IsLoaded))]
    private void SelectAll() => Select(Rows.Where(row => !row.IsForFiles), true);

    [RelayCommand]
    private void UnselectAll() => Select(Rows, false);

    [RelayCommand]
    private Task ReloadAsync() => Task.WhenAll(_sources.Where(source => source is { IsLoading: false, IsWaiting: false }).ToList().Select(LoadAsync));

    [RelayCommand]
    private void CreateToken() => dialogs.OpenAddress(TokenPage);

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private void Add()
    {
        Chosen = [.. _all.Where(row => row.IsSelected).Select(row => (row.Item, row.Token))];
        CloseRequested?.Invoke();
    }

    private static void Select(IEnumerable<RepositoryRow> rows, bool isSelected)
    {
        foreach (var row in rows)
        {
            row.IsSelected = isSelected;
        }
    }

    private async Task LoadAsync(Source source)
    {
        var stop = source.Stop.Token;
        if (stop.IsCancellationRequested || source.IsLoading)
        {
            return;
        }

        (source.IsLoading, source.Error) = (true, null);
        Refresh();
        try
        {
            source.Items = await Task.Run(() => list.LoadAsync(source.Token, stop), stop);
        }
        catch (GitHubException ex)
        {
            source.Error = ex.Message;
        }
        catch (OperationCanceledException)
        {
            // Zamknięte okno albo inny token w polu.
        }

        source.IsLoading = false;
        if (!stop.IsCancellationRequested)
        {
            Refresh();
        }
    }

    /// <summary>Składa listy ze wszystkich tokenów w jedną; wiersze, które już były, zostają.</summary>
    private void Refresh()
    {
        var before = _all.ToDictionary(row => row.Item.FullName, StringComparer.OrdinalIgnoreCase);
        _all =
        [
            .. from source in _sources
               from item in source.Items ?? []
               group (Item: item, Source: source) by item.FullName.ToUpperInvariant() into same
               orderby same.Key
               select Row([.. same]),
        ];
        IsLoading = _sources.Any(source => source.IsLoading || source.IsWaiting);
        var problems = _sources.Where(source => source.Error is not null).Select(source => $"{source.Label}: {source.Error}").ToList();
        Problem = problems.Count == 0 ? null : string.Join('\n', problems);
        ListNote = _all.Count == 0 ? null
            : IsLoading ? "Pobieram dalsze repozytoria…"
            : _pasted is { Items: { } items } && (_isPastedKnown || items.All(IsKnown)) ? "Wklejony token nie pokazuje żadnych nowych repozytoriów."
            : null;
        ShowRows();

        RepositoryRow Row(IReadOnlyList<(RepositoryItem Item, Source Source)> same)
        {
            var best = same.FirstOrDefault(found => found.Item.Blocked is null, same[0]);
            var item = best.Item with { IsAdded = _added.Contains(best.Item.FullName) };
            var label = same.Any(found => found.Source != best.Source) ? best.Source.Label : null;
            if (!before.TryGetValue(item.FullName, out var row))
            {
                return new RepositoryRow(item, best.Source.Token, label, _files.Contains(item.FullName), _time.LocalTimeZone, ShowCount);
            }

            row.Update(item, best.Source.Token, label);
            return row;
        }

        bool IsKnown(RepositoryItem item) => _sources.Any(
            source => source != _pasted && source.Items?.Any(other => string.Equals(other.FullName, item.FullName, StringComparison.OrdinalIgnoreCase)) == true);
    }

    private void ShowRows()
    {
        var text = Search.Trim();
        Show([.. _all.Where(row => row.Item.FullName.Contains(text, StringComparison.OrdinalIgnoreCase))]);
        EmptyText = Rows.Count > 0 ? null
            : _all.Count > 0 ? $"Żadne repozytorium nie pasuje do „{text}”."
            : IsLoading ? "Pobieram listę repozytoriów…"
            : _sources.Count == 0 ? "Wklej token, a lista repozytoriów pobierze się sama."
            : Problem is not null ? "Nie udało się pobrać listy."
            : "Token nie widzi żadnego repozytorium. Na GitHubie wybierz w nim repozytoria w części „Repository access”.";
        ShowCount();
    }

    /// <summary>Zmienia tylko to, co trzeba: nowa lista zabrałaby fokus i bieżący wiersz.</summary>
    private void Show(IReadOnlyList<RepositoryRow> rows)
    {
        var wanted = rows.ToHashSet();
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(Rows[i]))
            {
                Rows.RemoveAt(i);
            }
        }

        // Obie listy mają tę samą kolejność, więc brakuje tylko wierszy pomiędzy.
        for (var i = 0; i < rows.Count; i++)
        {
            if (i == Rows.Count || Rows[i] != rows[i])
            {
                Rows.Insert(i, rows[i]);
            }
        }
    }

    private void ShowCount()
    {
        var count = _all.Count(row => row.IsSelected);
        var hidden = count - Rows.Count(row => row.IsSelected);
        AddText = count == 0 ? "Dodaj" : $"Dodaj ({count})";
        Summary = _all.Count == 0 ? "" : $"Repozytoria: {_all.Count} · zaznaczone: {count}{(hidden > 0 ? $", w tym {hidden} ukryte przez wyszukiwanie" : "")}";
        AddCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Token i to, co pokazał.</summary>
    private sealed class Source(string token, string label, CancellationToken stop)
    {
        public string Token { get; } = token;

        public string Label { get; } = label;

        public CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(stop);

        public bool IsLoading { get; set; }

        /// <summary>Czeka na koniec wpisywania.</summary>
        public bool IsWaiting { get; set; }

        /// <summary>Null, dopóki lista się nie pobrała.</summary>
        public IReadOnlyList<RepositoryItem>? Items { get; set; }

        public string? Error { get; set; }
    }
}
