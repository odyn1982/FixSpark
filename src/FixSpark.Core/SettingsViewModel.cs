using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Token w ustawieniach. Można go wpisać albo usunąć, ale nie da się go stąd odczytać.</summary>
public sealed partial class TokenEditor : ObservableObject
{
    private readonly string? _saved;
    private readonly bool _isUnreadable;
    private readonly bool _isNew;
    private string? _entered;
    private bool _isCleared;

    /// <param name="saved">Token programu; przy dodanym programie jeszcze niezapisany.</param>
    internal TokenEditor(string? saved, bool isUnreadable, bool isNew)
    {
        _isNew = isNew;
        _saved = saved;
        _isUnreadable = isUnreadable;
    }

    /// <summary>Token został wpisany albo usunięty.</summary>
    internal event Action? Changed;

    internal string? Value => _entered ?? (_isCleared ? null : _saved);

    public bool HasToken => Value is not null;

    public string Status =>
        _entered is not null ? "Nowy token wpisany. Zapisze się po „Zapisz”."
        : _isCleared ? "Token zostanie usunięty po „Zapisz”."
        : _saved is not null && _isNew ? "Token jest wpisany. Zapisze się po „Zapisz”."
        : _saved is not null ? "Token jest zapisany. Wpisz nowy tylko wtedy, gdy chcesz go zmienić."
        : _isUnreadable ? "Token jest z innego komputera albo konta Windows. Wpisz go jeszcze raz."
        : "Brak tokenu.";

    /// <summary>Przyjmuje tekst z pola hasła. Puste pole przywraca zapisany token.</summary>
    public void Enter(string text)
    {
        _entered = text.Trim() is { Length: > 0 } token ? token : null;
        Notify();
    }

    [RelayCommand(CanExecute = nameof(HasToken))]
    private void Clear()
    {
        _entered = null;
        _isCleared = true;
        Notify();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(HasToken));
        OnPropertyChanged(nameof(Status));
        ClearCommand.NotifyCanExecuteChanged();
        Changed?.Invoke();
    }
}

/// <summary>Jeden program w trakcie zmian w ustawieniach.</summary>
public sealed partial class ProgramEditor : ObservableObject
{
    private readonly bool _isNew;
    private int _version;

    /// <param name="settings">Null, gdy programu nie ma jeszcze w ustawieniach.</param>
    internal ProgramEditor(ProgramProfile program, AppSettings? settings)
    {
        _isNew = settings is null;
        Id = program.Id;
        IssuesToken = new TokenEditor(program.IssuesToken, settings?.HasUnreadableToken(Id, files: false) == true, _isNew);
        FilesToken = new TokenEditor(program.FilesToken, settings?.HasUnreadableToken(Id, files: true) == true, _isNew);
        Name = program.Name;
        IssuesRepository = program.IssuesRepository;
        Areas = TextLines.Join(program.Areas);
        Services = TextLines.Join(program.Services);
        SeparateFiles = program.SeparateFiles;
        FilesRepository = program.FilesRepository ?? "";
        ProgramFile = program.ProgramFile ?? "";
        LogFile = program.LogFile ?? "";
        AiRules = program.AiRules ?? "";
        IssuesToken.Changed += ForgetCheck;
        FilesToken.Changed += ForgetCheck;
    }

    public string Id { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    public partial string Name { get; set; } = "";

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "(bez nazwy)" : Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTokenWarning))]
    public partial string IssuesRepository { get; set; } = "";

    public TokenEditor IssuesToken { get; }

    [ObservableProperty]
    public partial string Areas { get; set; } = "";

    [ObservableProperty]
    public partial string Services { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTokenWarning), nameof(IsSameRepository))]
    public partial bool SeparateFiles { get; set; }

    /// <summary>Druga połowa wyboru: zdjęcia i pliki idą do tego samego repozytorium.</summary>
    public bool IsSameRepository
    {
        get => !SeparateFiles;
        set => SeparateFiles = value ? false : SeparateFiles;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTokenWarning))]
    public partial string FilesRepository { get; set; } = "";

    public TokenEditor FilesToken { get; }

    [ObservableProperty]
    public partial string ProgramFile { get; set; } = "";

    [ObservableProperty]
    public partial string LogFile { get; set; } = "";

    [ObservableProperty]
    public partial string AiRules { get; set; } = "";

    /// <summary>Token z prawem zapisu plików dotyczy repozytorium ze zgłoszeniami, więc pozwala zmienić w nim kod.</summary>
    public bool ShowsTokenWarning => !SeparateFiles
        || (ProgramProfile.ParseRepository(FilesRepository) is { } files
            && string.Equals(files, ProgramProfile.ParseRepository(IssuesRepository), StringComparison.OrdinalIgnoreCase));

    /// <summary>Wynik „Sprawdź połączenie”; null, gdy od sprawdzenia coś się zmieniło.</summary>
    [ObservableProperty]
    public partial string? CheckResult { get; private set; }

    [ObservableProperty]
    public partial bool IsCheckGood { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PublicWarning), nameof(PublicNote))]
    private partial PublicPart Public { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PublicWarning))]
    private partial PublicPart Unknown { get; set; }

    public string? PublicNote => PublicParts.Note(Public);

    /// <summary>Co zobaczy każdy w internecie; null, gdy nic.</summary>
    public string? PublicWarning => PublicParts.Warning(Public, Unknown) is { } warning ? $"{warning} FixSpark zapyta o zgodę przed wysłaniem." : null;

    [ObservableProperty]
    public partial bool IsChecking { get; private set; }

    /// <summary>Tak nazywa wiersz czytnik ekranu.</summary>
    public override string ToString() => DisplayName;

    /// <summary>Program w postaci do zapisu, z poprawionym zapisem repozytoriów.</summary>
    internal ProgramProfile Build() => new(
        Id,
        Name.Trim(),
        ProgramProfile.ParseRepository(IssuesRepository) ?? IssuesRepository.Trim(),
        IssuesToken.Value,
        TextLines.Split(Areas),
        TextLines.Split(Services),
        SeparateFiles,
        Text(ProgramProfile.ParseRepository(FilesRepository) ?? FilesRepository),
        FilesToken.Value,
        Text(ProgramFile),
        Text(LogFile),
        Text(AiRules));

    /// <summary>Dodany teraz i niczym nie wypełniony; przy zapisie jest pomijany.</summary>
    internal bool IsBlank => IsOnlyToken && !IssuesToken.HasToken;

    /// <summary>Dodany teraz, a wpisany jest najwyżej token do zgłoszeń, np. po to, żeby pobrać nim listę repozytoriów.</summary>
    internal bool IsOnlyToken =>
        _isNew && !FilesToken.HasToken
        && new[] { Name, IssuesRepository, Areas, Services, FilesRepository, ProgramFile, LogFile, AiRules }.All(string.IsNullOrWhiteSpace);

    /// <summary>Pierwszy błąd do poprawienia albo null.</summary>
    internal string? FindMistake()
    {
        return string.IsNullOrWhiteSpace(Name) ? "Wpisz nazwę programu."
            : ProgramProfile.ParseRepository(IssuesRepository) is null
                ? $"{Name.Trim()}: wpisz repozytorium na zgłoszenia w postaci właściciel/nazwa."
            : SeparateFiles && ProgramProfile.ParseRepository(FilesRepository) is null
                ? $"{Name.Trim()}: wpisz repozytorium na zdjęcia i pliki w postaci właściciel/nazwa."
            : IsWrong(IssuesToken) || (SeparateFiles && IsWrong(FilesToken))
                ? $"{Name.Trim()}: Token ma odstępy albo niedozwolone znaki. Wklej go jeszcze raz."
            : null;

        static bool IsWrong(TokenEditor token) => token.Value is { } value && !GitHubClient.IsToken(value);
    }

    internal async Task CheckAsync(GitHubClient gitHub)
    {
        ForgetCheck();
        var version = _version;
        var program = Build();
        IsChecking = true;
        string result;
        var (isGood, part, unknown) = (false, PublicPart.None, PublicPart.None);
        try
        {
            var check = await Task.Run(() => gitHub.CheckAsync(program, CancellationToken.None));
            (isGood, part, unknown) = (check.Missing.Count == 0, check.Public, check.Unknown);
            result = isGood
                ? $"Połączenie działa. {(part == PublicPart.None ? "Repozytorium jest prywatne." : PublicParts.Heading(part) + ".")} Prawo zapisu sprawdzi dopiero pierwsze zgłoszenie."
                : "Brakuje:\n" + string.Join('\n', check.Missing.Select(missing => "• " + missing));
        }
        catch (Exception ex) when (ex is GitHubException or OperationCanceledException)
        {
            result = ex is GitHubException ? ex.Message : "GitHub nie odpowiedział na czas.";
        }
        finally
        {
            IsChecking = false;
        }

        if (version == _version)
        {
            (CheckResult, IsCheckGood, Public, Unknown) = (result, isGood, part, unknown);
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IssuesRepository) or nameof(FilesRepository) or nameof(SeparateFiles))
        {
            ForgetCheck();
        }
    }

    private static string? Text(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void ForgetCheck()
    {
        _version++;
        (CheckResult, IsCheckGood, Public, Unknown) = (null, false, PublicPart.None, PublicPart.None);
    }
}

/// <summary>Model AI w trakcie zmian w ustawieniach.</summary>
public sealed partial class ModelEditor : ObservableObject
{
    internal ModelEditor(AiModel model)
    {
        Name = model.Name;
        Thinking = model.Thinking;
        BugSkills = TextLines.Join(model.BugSkills);
        IdeaSkills = TextLines.Join(model.IdeaSkills);
        ChatLink = model.ChatLink;
        ThinkingLevels = [.. AppConfig.ThinkingLevels.Append(model.Thinking).Where(level => level.Length > 0).Distinct()];
    }

    /// <summary>Stopnie myślenia do wyboru, także własny wpisany wcześniej w pliku.</summary>
    public IReadOnlyList<string> ThinkingLevels { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    public partial string Name { get; set; } = "";

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "(bez nazwy)" : Name;

    [ObservableProperty]
    public partial string Thinking { get; set; } = "";

    [ObservableProperty]
    public partial string BugSkills { get; set; } = "";

    [ObservableProperty]
    public partial string IdeaSkills { get; set; } = "";

    [ObservableProperty]
    public partial string ChatLink { get; set; } = "";

    /// <summary>Tak nazywa wiersz czytnik ekranu.</summary>
    public override string ToString() => DisplayName;

    internal AiModel Build() => new(Name.Trim(), Thinking.Trim(), TextLines.Split(BugSkills), TextLines.Split(IdeaSkills), ChatLink.Trim());
}

/// <summary>Co ile odświeża się lista.</summary>
public sealed record RefreshChoice(int Minutes)
{
    public override string ToString() => Minutes == 1 ? "1 minutę" : $"{Minutes} minut";
}

/// <summary>Okno ustawień. Nic się nie zapisuje przed „Zapisz”.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly ReportQueue _queue;
    private readonly GitHubClient _gitHub;
    private readonly IDialogs _dialogs;
    private readonly string _opened;
    private readonly bool _isFirst;

    /// <summary>Błąd o folderze kopii pokazany po „Zapisz”; znika razem z tym folderem.</summary>
    private string? _backupMistake;

    public SettingsViewModel(AppSettings settings, ReportQueue queue, GitHubClient gitHub, IDialogs dialogs, Backups backups)
    {
        _settings = settings;
        _queue = queue;
        _gitHub = gitHub;
        _dialogs = dialogs;
        Backup = new BackupsViewModel(backups, settings, dialogs)
        {
            HasUnsaved = () => HasChanges,
            Restored = () => CloseRequested?.Invoke(),
        };
        Backup.FolderChanged += () => Error = Error == _backupMistake ? null : Error;
        var config = settings.Current;
        Person = config.Person;
        AddComputer = config.AddComputer;
        MinimizeToTray = config.MinimizeToTray;
        CloseToTray = config.CloseToTray;
        Notify = config.Notify;
        CheckUpdates = config.CheckUpdates;
        RefreshEvery = new(config.RefreshMinutes);
        Programs = [.. config.Programs.Select(program => new ProgramEditor(program, settings))];
        Selected = Programs.FirstOrDefault(program => program.Id == config.LastProgramId) ?? Programs.FirstOrDefault();
        Models = [.. config.AiModels.Select(model => new ModelEditor(model))];
        SelectedModel = Models.FirstOrDefault();
        BugPrompt = config.BugPrompt ?? DefaultPrompts.Bug;
        IdeaPrompt = config.IdeaPrompt ?? DefaultPrompts.Idea;
        _isFirst = Programs.Count == 0;
        if (_isFirst)
        {
            Add(); // Pierwsze uruchomienie: od razu puste pola do wypełnienia.
        }

        _opened = Snapshot();
    }

    /// <summary>Okno ma się zamknąć: ustawienia są zapisane albo osoba zrezygnowała.</summary>
    public event Action? CloseRequested;

    [ObservableProperty]
    public partial string Person { get; set; } = "";

    [ObservableProperty]
    public partial bool AddComputer { get; set; }

    [ObservableProperty]
    public partial bool MinimizeToTray { get; set; }

    [ObservableProperty]
    public partial bool CloseToTray { get; set; }

    [ObservableProperty]
    public partial bool Notify { get; set; }

    [ObservableProperty]
    public partial bool CheckUpdates { get; set; }

    public IReadOnlyList<RefreshChoice> RefreshChoices { get; } = [.. AppConfig.RefreshChoices.Select(minutes => new RefreshChoice(minutes))];

    [ObservableProperty]
    public partial RefreshChoice RefreshEvery { get; set; }

    public ObservableCollection<ProgramEditor> Programs { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelected))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateCommand), nameof(DeleteCommand))]
    public partial ProgramEditor? Selected { get; set; }

    public bool HasSelected => Selected is not null;

    public ObservableCollection<ModelEditor> Models { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedModel))]
    [NotifyCanExecuteChangedFor(nameof(DeleteModelCommand))]
    public partial ModelEditor? SelectedModel { get; set; }

    public bool HasSelectedModel => SelectedModel is not null;

    [ObservableProperty]
    public partial string BugPrompt { get; set; } = "";

    [ObservableProperty]
    public partial string IdeaPrompt { get; set; } = "";

    /// <summary>Dlaczego nie da się zapisać; null, gdy wszystko w porządku.</summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>Inny program przekazał zgłoszenie, a ono czeka na zamknięcie tego okna.</summary>
    [ObservableProperty]
    public partial bool HasWaitingData { get; internal set; }

    public BackupsViewModel Backup { get; }

    public UpdateViewModel? NewVersion { get; init; }

    /// <summary>Zakładka: 0 programy, 1 modele AI, 2 prompty, 3 kopie zapasowe, 4 ogólne.</summary>
    [ObservableProperty]
    public partial int Tab { get; set; }

    public bool HasChanges => Snapshot() != _opened;

    [RelayCommand]
    private void Add()
    {
        var program = NewProgram("", "", null, []);
        Programs.Add(program);
        Selected = program;
    }

    private static ProgramEditor NewProgram(string name, string repository, string? token, IReadOnlyList<string> areas) =>
        new(new ProgramProfile(NewId(), name, repository, token, areas, [], false, null, null, null, null, null), null);

    /// <summary>Okno jest już widoczne. Bez programów od razu pokazuje listę repozytoriów.</summary>
    public void Open()
    {
        if (_isFirst)
        {
            AddFromGitHub();
        }
    }

    /// <summary>Wybrane repozytoria stają się programami na liście; zapisuje je dopiero „Zapisz”.</summary>
    [RelayCommand]
    private void AddFromGitHub()
    {
        using var repositories = new AddRepositoriesViewModel(new RepositoryList(_gitHub), [.. Programs.Select(program => program.Build())], _dialogs);
        _dialogs.ShowAddRepositories(repositories);
        if (repositories.Chosen.Count == 0)
        {
            return;
        }

        foreach (var blank in Programs.Where(program => program.IsOnlyToken).ToList())
        {
            Programs.Remove(blank);
        }

        var first = Programs.Count;
        foreach (var (repository, token) in repositories.Chosen)
        {
            Programs.Add(NewProgram(FreeName(repository.FullName), repository.FullName, token, AppConfig.DefaultAreas));
        }

        Selected = Programs[first];
    }

    /// <summary>„nazwa”, a gdy jest zajęta, „nazwa (właściciel)” i kolejne numery.</summary>
    private string FreeName(string repository)
    {
        var (owner, name) = (repository.Split('/')[0], repository.Split('/')[1]);
        var free = name;
        for (var number = 1; Programs.Any(program => IsNamed(program, free)); number++)
        {
            free = number == 1 ? $"{name} ({owner})" : $"{name} ({owner}) {number}";
        }

        return free;
    }

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private void Duplicate()
    {
        var source = Selected!.Build();
        var name = source.Name + " – kopia";
        for (var number = 2; Programs.Any(program => IsNamed(program, name)); number++)
        {
            name = $"{source.Name} – kopia {number}";
        }

        var copy = new ProgramEditor(source with { Id = NewId(), Name = name }, null);
        Programs.Insert(Programs.IndexOf(Selected) + 1, copy);
        Selected = copy;
    }

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private async Task DeleteAsync()
    {
        var program = Selected!;
        int waiting;
        try
        {
            waiting = await Task.Run(() => _queue.Waiting().Count(queued => queued.Report.ProgramId == program.Id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"Nie udało się sprawdzić czekających zgłoszeń: {ex.Message}";
            return;
        }

        if (waiting > 0 && _dialogs.Ask(
            "Usunąć program?",
            $"Na wysłanie w programie „{program.DisplayName}” czeka {Count(waiting)}. Bez programu na liście nie wyjdą. "
                + "Wyjdą, gdy dodasz program o tej samej nazwie.",
            "Usuń program",
            "Zostaw") != 0)
        {
            return;
        }

        var index = Programs.IndexOf(program);
        if (index >= 0)
        {
            Programs.RemoveAt(index);
            Selected = Programs.ElementAtOrDefault(Math.Min(index, Programs.Count - 1));
        }

        static string Count(int count) => count switch
        {
            1 => "1 zgłoszenie",
            _ when count % 10 is >= 2 and <= 4 && count % 100 is < 12 or > 14 => $"{count} zgłoszenia",
            _ => $"{count} zgłoszeń",
        };
    }

    [RelayCommand]
    private void AddModel()
    {
        var model = new ModelEditor(new AiModel("", "high", AppConfig.DefaultAiModels[0].BugSkills, AppConfig.DefaultAiModels[0].IdeaSkills));
        Models.Add(model);
        SelectedModel = model;
    }

    /// <summary>Zgłoszenia, które mają już ten model, zostają bez zmian.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedModel))]
    private void DeleteModel()
    {
        var index = Models.IndexOf(SelectedModel!);
        Models.RemoveAt(index);
        SelectedModel = Models.ElementAtOrDefault(Math.Min(index, Models.Count - 1));
    }

    [RelayCommand]
    private void RestoreBugPrompt() => BugPrompt = DefaultPrompts.Bug;

    [RelayCommand]
    private void RestoreIdeaPrompt() => IdeaPrompt = DefaultPrompts.Idea;

    [RelayCommand]
    private Task CheckAsync() => Selected?.CheckAsync(_gitHub) ?? Task.CompletedTask;

    [RelayCommand]
    private void PickProgramFile()
    {
        if (Selected is { } program && _dialogs.PickFile("Plik programu", "Programy|*.exe|Wszystkie pliki|*.*") is { } path)
        {
            program.ProgramFile = path;
        }
    }

    [RelayCommand]
    private void PickLogFile()
    {
        if (Selected is { } program && _dialogs.PickFile("Plik dziennika", "Dzienniki|*.log;*.txt|Wszystkie pliki|*.*") is { } path)
        {
            program.LogFile = path;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        if (FindMistake() is { } mistake)
        {
            Error = mistake;
            return;
        }

        if (await Backup.FindMistakeAsync() is { } backupMistake)
        {
            (Tab, Error) = (3, _backupMistake = backupMistake);
            return;
        }

        var (backupFolder, backupsKept, checkUpdates) = (Backup.FolderSetting, Backup.Kept, CheckUpdates);
        var programs = Programs.Where(program => !program.IsBlank).Select(program => program.Build()).ToList();
        var models = Models.Select(model => model.Build()).ToList();
        var (toTray, closeToTray, notify, minutes) = (MinimizeToTray, CloseToTray, Notify, RefreshEvery.Minutes);
        var (person, addComputer, bug, idea) = (Person.Trim(), AddComputer, Prompt(BugPrompt, DefaultPrompts.Bug), Prompt(IdeaPrompt, DefaultPrompts.Idea));
        try
        {
            await _settings.UpdateAsync(config => config with
            {
                Person = person,
                AddComputer = addComputer,
                Programs = programs,
                AiModels = models,
                BugPrompt = bug,
                IdeaPrompt = idea,
                MinimizeToTray = toTray,
                CloseToTray = closeToTray,
                Notify = notify,
                RefreshMinutes = minutes,
                BackupFolder = backupFolder,
                BackupsKept = backupsKept,
                CheckUpdates = checkUpdates,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Error = $"Nie udało się zapisać ustawień: {ex.Message}";
            return;
        }

        CloseRequested?.Invoke();

        // Pole tekstowe w Windows zmienia końce wierszy, a to nie jest zmiana promptu.
        static string? Prompt(string text, string standard)
        {
            text = text.ReplaceLineEndings("\n");
            return string.IsNullOrWhiteSpace(text) || text == standard.ReplaceLineEndings("\n") ? null : text;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (CanClose())
        {
            CloseRequested?.Invoke();
        }
    }

    /// <summary>Pyta, gdy są niezapisane zmiany.</summary>
    public bool CanClose() =>
        !HasChanges || _dialogs.Ask(
            "Zamknąć bez zapisu?",
            "Zmiany w ustawieniach nie są jeszcze zapisane.",
            "Zamknij bez zapisu",
            "Wróć do ustawień") == 0;

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static bool IsNamed(ProgramEditor program, string name) =>
        string.Equals(program.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Szuka pierwszego błędu i pokazuje miejsce, w którym jest.</summary>
    private string? FindMistake()
    {
        foreach (var program in Programs.Where(program => !program.IsBlank))
        {
            var mistake = program.FindMistake()
                ?? (Programs.Any(other => other != program && IsNamed(other, program.Name))
                    ? $"Dwa programy mają taką samą nazwę „{program.Name.Trim()}”. Zmień jedną z nich."
                    : null);
            if (mistake is not null)
            {
                Tab = 0;

                // Przy powtórzonej nazwie poprawia się raczej wpis dodany później.
                Selected = program.FindMistake() is null ? Programs.Last(other => IsNamed(other, program.Name)) : program;
                return mistake;
            }
        }

        foreach (var model in Models)
        {
            var isRepeated = Models.Any(other =>
                other != model && string.Equals(other.Name.Trim(), model.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            var mistake = string.IsNullOrWhiteSpace(model.Name) && !isRepeated ? "Wpisz nazwę modelu AI."
                : isRepeated ? $"Dwa modele mają taką samą nazwę „{model.Name.Trim()}”."
                : !string.IsNullOrWhiteSpace(model.ChatLink) && AiModel.Address(model.ChatLink) is null ? $"{model.Name.Trim()}: link do chatu musi być adresem https://, bez hasła w środku."
                : null;
            if (mistake is not null)
            {
                Tab = 1;
                SelectedModel = model;
                return mistake;
            }
        }

        return null;
    }

    /// <summary>Wszystkie pola w jednym tekście, tylko do porównania w pamięci.</summary>
    private string Snapshot() => System.Text.Json.JsonSerializer.Serialize(new
    {
        Person,
        AddComputer,
        MinimizeToTray,
        CloseToTray,
        Notify,
        RefreshEvery.Minutes,
        Backup.FolderSetting,
        Backup.Kept,
        CheckUpdates,
        Programs = Programs.Select(program => program.Build()),
        Models = Models.Select(model => model.Build()),
        Bug = BugPrompt.ReplaceLineEndings("\n"),
        Idea = IdeaPrompt.ReplaceLineEndings("\n"),
    });
}

/// <summary>Lista w polu tekstowym: po jednej pozycji w wierszu.</summary>
internal static class TextLines
{
    public static string Join(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);

    /// <summary>Bez pustych i powtórzonych.</summary>
    public static IReadOnlyList<string> Split(string text) =>
        [.. text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct()];
}
