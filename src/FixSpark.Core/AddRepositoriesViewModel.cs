using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Jedno repozytorium na liście do wyboru.</summary>
public sealed class RepositoryRow : ObservableObject
{
    private readonly Action _changed;
    private bool _isSelected;

    internal RepositoryRow(RepositoryItem item, string token, TimeZoneInfo zone, bool isSelected, Action changed)
    {
        (Item, Token, _changed) = (item, token, changed);
        _isSelected = isSelected && CanSelect;
        Date = item.PushedAt is { } pushed ? TimeZoneInfo.ConvertTime(pushed, zone).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "";
    }

    public RepositoryItem Item { get; }

    /// <summary>Token, który to repozytorium pokazał.</summary>
    internal string Token { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value && CanSelect))
            {
                _changed();
            }
        }
    }

    public bool CanSelect => !Item.IsAdded && Item.Blocked is null;

    /// <summary>Dlaczego nie można go zaznaczyć; null, gdy można.</summary>
    public string? Note => Item.IsAdded ? "dodane" : Item.Blocked;

    public string Visibility => Item.IsPrivate ? "prywatne" : "publiczne";

    /// <summary>Dzień ostatniej zmiany kodu.</summary>
    public string Date { get; }

    /// <summary>Cały wiersz dla czytnika ekranu.</summary>
    public string Description => string.Join(", ", new[] { Item.FullName, Visibility, Date, Note }.Where(part => !string.IsNullOrEmpty(part)));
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

    // Od najważniejszego: gdy repozytorium widzi kilka tokenów, program dostaje pierwszy.
    private readonly List<Source> _sources = [];
    private Source? _entered;
    private IReadOnlyList<RepositoryRow> _all = [];

    /// <summary>Okno ma się zamknąć.</summary>
    public event Action? CloseRequested;

    /// <summary>Repozytoria pasujące do wyszukiwania.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<RepositoryRow> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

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

    private bool HasSelected => _all.Any(row => row.IsSelected);

    /// <summary>Pobiera listy ze wszystkich tokenów z ustawień, najpierw tych do zgłoszeń.</summary>
    public async Task StartAsync()
    {
        var saved = programs.Select(program => (program.Name, Token: program.IssuesToken))
            .Concat(programs.Select(program => (program.Name, Token: program.FilesToken)))
            .Where(item => !string.IsNullOrWhiteSpace(item.Token))
            .GroupBy(item => item.Token!.Trim(), item => item.Name);
        _sources.AddRange(saved.Select(group => new Source(group.Key, Label([.. group.Distinct()]), _stop.Token)));
        Refresh();
        await Task.WhenAll(_sources.ToList().Select(LoadAsync));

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

        _entered = null;
        var token = text.Trim();
        if (token.Length > 0)
        {
            var known = _sources.Find(source => source.Token == token);
            if (known is null)
            {
                _entered = known = new Source(token, "Wklejony token", _stop.Token);
                _sources.Insert(0, known);
            }

            Loading = LoadAfterPauseAsync(known);
        }

        Refresh();

        async Task LoadAfterPauseAsync(Source source)
        {
            try
            {
                await Task.Delay(TypingPause, _time, source.Stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (source.Items is null && !source.IsLoading)
            {
                await LoadAsync(source);
            }
        }
    }

    /// <summary>Przerywa pobieranie; wywołaj po zamknięciu okna.</summary>
    public void Dispose() => _stop.Cancel();

    partial void OnSearchChanged(string value) => ShowRows();

    /// <summary>Zaznacza tylko to, co widać po wyszukaniu.</summary>
    [RelayCommand]
    private void SelectAll() => Select(true);

    [RelayCommand]
    private void UnselectAll() => Select(false);

    [RelayCommand]
    private Task ReloadAsync() => Task.WhenAll(_sources.Where(source => !source.IsLoading).ToList().Select(LoadAsync));

    [RelayCommand]
    private void CreateToken() => dialogs.OpenAddress(TokenPage);

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private void Add()
    {
        Chosen = [.. _all.Where(row => row.IsSelected).Select(row => (row.Item, row.Token))];
        CloseRequested?.Invoke();
    }

    private void Select(bool isSelected)
    {
        foreach (var row in Rows)
        {
            row.IsSelected = isSelected;
        }
    }

    private async Task LoadAsync(Source source)
    {
        var stop = source.Stop.Token;
        if (stop.IsCancellationRequested)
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

    /// <summary>Składa listy ze wszystkich tokenów w jedną; zaznaczenie zostaje.</summary>
    private void Refresh()
    {
        var selected = _all.Where(row => row.IsSelected).Select(row => row.Item.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _all =
        [
            .. from source in _sources
               from item in source.Items ?? []
               group (item, source.Token) by item.FullName.ToUpperInvariant() into same
               orderby same.Key
               let best = same.OrderBy(found => found.item.Blocked is null ? 0 : 1).First()
               let item = best.item with { IsAdded = _added.Contains(best.item.FullName) }
               select new RepositoryRow(item, best.Token, _time.LocalTimeZone, selected.Contains(item.FullName), ShowCount),
        ];
        IsLoading = _sources.Any(source => source.IsLoading);
        var problems = _sources.Where(source => source.Error is not null).Select(source => $"{source.Label}: {source.Error}").ToList();
        Problem = problems.Count == 0 ? null : string.Join('\n', problems);
        ShowRows();
    }

    private void ShowRows()
    {
        var text = Search.Trim();
        Rows = [.. _all.Where(row => row.Item.FullName.Contains(text, StringComparison.OrdinalIgnoreCase))];
        EmptyText = Rows.Count > 0 ? null
            : _all.Count > 0 ? $"Żadne repozytorium nie pasuje do „{text}”."
            : IsLoading ? "Pobieram listę repozytoriów…"
            : _sources.Count == 0 ? "Wklej token, a lista repozytoriów pobierze się sama."
            : Problem is not null ? "Nie udało się pobrać listy."
            : _sources.All(source => source.Items is null) ? null
            : "Token nie widzi żadnego repozytorium. Na GitHubie wybierz w nim repozytoria w części „Repository access”.";
        ShowCount();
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

        /// <summary>Null, dopóki lista się nie pobrała.</summary>
        public IReadOnlyList<RepositoryItem>? Items { get; set; }

        public string? Error { get; set; }
    }
}
