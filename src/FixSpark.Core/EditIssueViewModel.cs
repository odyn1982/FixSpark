using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Okno „Edytuj zgłoszenie”: wszystkie pola naraz i jeden zapis. Na GitHub idą tylko zmienione.</summary>
public sealed partial class EditIssueViewModel : ObservableObject
{
    // Tyle cudzego tekstu mieści się w pytaniu.
    private const int MaxShown = 1500;

    private readonly GitHubIssues _issues;
    private readonly AppSettings _settings;
    private readonly IDialogs _dialogs;
    private readonly Action<IssueData> _changed;
    private readonly Action _gone;
    private IssueItem _issue;
    private IssueSource _source;
    private bool _publicAllowed;

    /// <param name="source">Zgłoszenie wczytane przed chwilą.</param>
    /// <param name="changed">Zgłoszenie po każdym zapisie.</param>
    /// <param name="gone">Przy zapisie okazało się, że zgłoszenia już nie ma.</param>
    internal EditIssueViewModel(
        IssueItem issue, IssueSource source, GitHubIssues issues, AppSettings settings, IDialogs dialogs, Action<IssueData> changed, Action gone)
    {
        (_issue, _source, _issues, _settings, _dialogs, _changed, _gone) = (issue, source, issues, settings, dialogs, changed, gone);
        var config = settings.Current;
        var programs = config.Programs.Where(program => ReportSender.IsRepository(program, issue.Repository)).ToList();
        var owners = programs.Where(program => program.Id == issue.ProgramId).ToList();
        owners = owners.Count > 0 ? owners : programs;
        Kinds = Choices(IssueKinds.All, issue.Kind);
        Areas = Choices(owners.SelectMany(program => program.Areas), issue.Area);
        Services = Choices(owners.SelectMany(program => program.Services), issue.Service);
        AiModels = Choices(config.AiModels.Select(model => model.Name), issue.AiModel);
        (Title, Description) = (source.Data.Title, source.Description);
        (Kind, Area, Service, AiModel, Status) = (Shown(issue.Kind), Shown(issue.Area), Shown(issue.Service), Shown(issue.AiModel), IssueStatuses.Name(issue.Status));
        IsWhole = !IssueBody.Read(source.RawBody).IsOurs;
    }

    /// <summary>Wszystko jest zapisane, więc okno ma się zamknąć.</summary>
    public event Action? CloseRequested;

    public string Heading => $"Edytuj zgłoszenie #{_issue.Number}";

    /// <summary>Zgłoszenie nie jest z FixSparka, więc opis to cała treść z GitHuba.</summary>
    public bool IsWhole { get; }

    public string DescriptionNote => IsWhole
        ? "To cała treść z GitHuba, razem ze znakami formatowania."
        : "Zdjęcia, pliki, linki i dane dopisane przez FixSpark zostają bez zmian.";

    public IReadOnlyList<string> Kinds { get; }

    public IReadOnlyList<string> Areas { get; }

    public IReadOnlyList<string> Services { get; }

    public IReadOnlyList<string> AiModels { get; }

    public IReadOnlyList<string> Statuses { get; } = [.. IssueStatuses.All.Select(IssueStatuses.Name)];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Description { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Kind { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Area { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Service { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string AiModel { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Status { get; set; } = "";

    /// <summary>Co się nie zapisało i dlaczego.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    public bool IsReady => !IsSaving;

    internal bool IsSaved { get; private set; }

    internal bool HasChanges => IsTitleChanged || IsDescriptionChanged || Fields().Any(item => item.IsChanged);

    /// <summary>Zamknięcie okna teraz coś by zgubiło.</summary>
    internal bool IsWaiting => IsSaving || HasChanges;

    private bool IsTitleChanged => Title != _source.Data.Title;

    // Pole w oknie zamienia końce wierszy na te z Windows.
    private bool IsDescriptionChanged => ReportText.Lines(Description) != _source.Description;

    /// <summary>Pyta o niezapisane zmiany. Fałsz = okno ma zostać.</summary>
    public bool CanClose()
    {
        if (IsSaving)
        {
            Problem = "Zapis jeszcze trwa. Poczekaj chwilę.";
            return false;
        }

        return IsSaved || !HasChanges || _dialogs.Ask("Zamknąć bez zapisania?", "Zmian w tym zgłoszeniu nie ma jeszcze na GitHubie. Po zamknięciu okna znikną.", "Zamknij bez zapisania", "Wróć do edycji") == 0;
    }

    internal void SayWindowsIsClosing() =>
        Problem = "Windows chce się zamknąć, a zmiany w tym zgłoszeniu nie są zapisane. Zapisz je albo zamknij to okno, a potem zamknij Windows jeszcze raz.";

    private static IReadOnlyList<string> Choices(IEnumerable<string> known, string? current) =>
        [.. known.Append(current).OfType<string>().Prepend(ReportViewModel.None).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static string Shown(string? value) => value ?? ReportViewModel.None;

    private bool CanSave() => !IsSaving && HasChanges;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        Problem = FindMistake();
        if (Problem is not null)
        {
            return;
        }

        IsSaving = true;
        var saved = new List<string>();
        try
        {
            if (await SaveTextAsync(saved))
            {
                Problem = await SaveFieldsAsync(saved);
                IsSaved = Problem is null;
            }
        }
        catch (IssueChangeException ex)
        {
            Problem = Failed(saved, ex.Message);
            Show(ex);
        }
        finally
        {
            IsSaving = false;
        }

        if (IsSaved)
        {
            CloseRequested?.Invoke();
        }
    }

    private string? FindMistake() =>
        string.IsNullOrWhiteSpace(Title) ? "Wpisz tytuł."
        : IsDescriptionChanged && !IsWhole && string.IsNullOrWhiteSpace(Description) ? "Wpisz opis."
        : null;

    /// <returns>Fałsz = osoba wróciła do edycji i nic się nie zapisało.</returns>
    private async Task<bool> SaveTextAsync(List<string> saved)
    {
        var (title, description, opened) = (IsTitleChanged ? Title : null, IsDescriptionChanged ? Description : null, _source);
        while (title is not null || description is not null)
        {
            try
            {
                var (issue, seen, allowed) = (_issue, opened, _publicAllowed);
                var result = await Task.Run(() => _issues.SetTextAsync(issue, seen, title, description, allowed, CancellationToken.None));
                saved.AddRange(new[] { title is null ? null : "tytuł", description is null ? null : "opis" }.OfType<string>());

                // GitHub ma tekst z ukrytymi sekretami, więc pola pokazują to, co naprawdę jest zapisane.
                _source = result;
                Title = result.Data.Title;
                Description = result.Description;
                Take(result.Data);
                break;
            }
            catch (IssueConflictException ex)
            {
                if (_dialogs.Ask("Ktoś zmienił to zgłoszenie", Theirs(ex.Current, title is not null, description is not null), "Zapisz moją wersję", "Wróć do edycji") != 0)
                {
                    return false;
                }

                opened = ex.Current; // Zgoda dotyczy tylko tej wersji; po następnej cudzej zmianie pytanie wróci.
            }
            catch (PublicRepositoryException ex)
            {
                if (_dialogs.Ask(
                    PublicParts.Heading(PublicPart.All), $"{ex.Message} Zmieniony tekst zgłoszenia #{_issue.Number} zobaczy każdy w internecie.", "Zapisz publicznie", "Nie zapisuj") != 0)
                {
                    return false;
                }

                _publicAllowed = true;
            }
        }

        return true;
    }

    /// <summary>Etykiety, rodzaj i status po kolei; nieudane nie zatrzymuje następnych.</summary>
    /// <returns>Co się nie udało; null = wszystko jest zapisane.</returns>
    private async Task<string?> SaveFieldsAsync(List<string> saved)
    {
        var failures = new List<string>();
        foreach (var field in Fields().Where(field => field.IsChanged))
        {
            var issue = _issue;
            try
            {
                Take(await Task.Run(() => field.Save(issue)));
                saved.Add(field.Name.StartsWith("Model", StringComparison.Ordinal) ? field.Name : field.Name.ToLowerInvariant());
            }
            catch (IssueChangeException ex)
            {
                failures.Add($"{field.Name}: {ex.Message}");
                Show(ex);
                if (ex.IsGone)
                {
                    break;
                }
            }
        }

        return failures.Count == 0 ? null : Failed(saved, string.Join('\n', failures));
    }

    private void Show(IssueChangeException error)
    {
        if (error.Current is { } current)
        {
            Take(current);
        }

        if (error.IsGone)
        {
            _gone();
        }
    }

    private void Take(IssueData data)
    {
        _issue = IssueItem.From(data, _settings.Current);
        _changed(data);
    }

    private static string Failed(List<string> saved, string reasons) =>
        (saved.Count == 0 ? "Nic się nie zapisało." : $"Zapisane: {string.Join(", ", saved)}.") + $"\nNie udało się. {reasons}";

    private static string Theirs(IssueSource current, bool title, bool description)
    {
        var text = "Od otwarcia tego okna zmienił się na GitHubie tekst, który chcesz zapisać. Twoja wersja go zastąpi. Teraz jest tam:";
        text += title ? $"\n\nTytuł: {current.Data.Title}" : "";
        text += description ? $"\n\n{ReportText.Cut(current.Description, MaxShown)}{(current.Description.Length > MaxShown ? "…" : "")}" : "";
        return text;
    }

    private IEnumerable<Field> Fields()
    {
        yield return new("Status", Status != IssueStatuses.Name(_issue.Status), issue =>
            _issues.SetStatusAsync(issue, IssueStatuses.All.First(status => IssueStatuses.Name(status) == Status), CancellationToken.None));
        yield return new("Rodzaj", IsChanged(Kind, _issue.Kind), issue => _issues.SetKindAsync(issue, Chosen(Kind), CancellationToken.None));
        yield return Label("Dotyczy", ReportText.AreaPrefix, Area, _issue.Area);
        yield return Label("Serwis", ReportText.ServicePrefix, Service, _issue.Service);
        yield return Label("Model AI", ReportText.ModelPrefix, AiModel, _issue.AiModel);

        Field Label(string name, string prefix, string value, string? current) =>
            new(name, IsChanged(value, current), issue => _issues.SetLabelAsync(issue, prefix, Chosen(value), CancellationToken.None));

        static bool IsChanged(string value, string? current) => !IssueItem.IsSame(value, Shown(current));

        static string? Chosen(string value) => value == ReportViewModel.None ? null : value;
    }

    private sealed record Field(string Name, bool IsChanged, Func<IssueItem, Task<IssueData>> Save);
}
