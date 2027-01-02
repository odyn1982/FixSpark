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
    private readonly IssueCache _cache;
    private (string Text, ReplyAttempt Attempt)? _proposal;
    internal bool IsProposal { get; private set; }
    private readonly IDialogs _dialogs;
    private readonly Action<IssueData> _changed;
    private readonly Action _gone;

    /// <summary>Pola takie, jakie osoba widziała przed zmianą. Bez tego cudza zmiana wygląda jak zmiana w tym oknie.</summary>
    private readonly Dictionary<string, string> _opened;
    private IssueItem _issue;
    private IssueSource _source;
    private readonly bool _isCut;

    /// <param name="source">Zgłoszenie wczytane przed chwilą.</param>
    /// <param name="changed">Zgłoszenie po każdym zapisie.</param>
    /// <param name="gone">Przy zapisie okazało się, że zgłoszenia już nie ma.</param>
    internal EditIssueViewModel(
        IssueItem issue, IssueSource source, GitHubIssues issues, IssueCache cache, AppSettings settings, IDialogs dialogs, Action<IssueData> changed, Action gone)
    {
        (_issue, _source, _issues, _settings, _dialogs, _changed, _gone) = (issue, source, issues, settings, dialogs, changed, gone);
        _cache = cache;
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
        _opened = Fields().ToDictionary(field => field.Name, field => field.Value);
        var body = IssueBody.Read(source.RawBody);
        (IsWhole, _isCut) = (!body.IsOurs, body.IsCut);
    }

    /// <summary>Wszystko jest zapisane, więc okno ma się zamknąć.</summary>
    public event Action? CloseRequested;

    public string Heading => $"Edytuj zgłoszenie #{_issue.Number}";

    /// <summary>Zgłoszenie nie jest z FixSparka, więc opis to cała treść z GitHuba.</summary>
    public bool IsWhole { get; }

    public string DescriptionNote => _isCut
        ? "To tylko początek opisu. Całość jest w pliku „opis.txt” przy zgłoszeniu, a ten plik się nie zmieni."
        : IsWhole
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
    [NotifyPropertyChangedFor(nameof(SavingText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    public bool IsReady => !IsSaving;

    public string SavingText => IsSaving ? "Zapisuję…" : "Na GitHub idą tylko zmienione pola.";

    internal bool IsSaved { get; private set; }

    internal bool HasChanges => IsTitleChanged || IsDescriptionChanged || Fields().Any(IsChanged);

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
            var propose = IsTitleChanged || IsDescriptionChanged ? _dialogs.ProposeInstead() : false;
            if (propose is null) return;
            if (propose.Value)
            {
                IsSaved = IsProposal = await ProposeAsync();
            }
            else if (await AgreeAsync() && await SaveTextAsync(saved))
            {
                Problem = await SaveFieldsAsync(saved);
                IsSaved = Problem is null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = $"Nie udało się zachować kopii edycji. {SecretRedactor.Text(ex.Message)}";
        }
        catch (IssueChangeException ex)
        {
            Problem = Failed(saved, ex.Message, ex.IsUncertain);
            Show(ex);
        }
        catch (GitHubException ex)
        {
            Problem = Failed(saved, ex.Message);
            Show(new IssueChangeException(ex.Message, null) { IsGone = ex.IsGone });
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

    /// <summary>Pyta raz o wszystko, co zmieniły obie osoby. Zgoda dotyczy tylko tej wersji; po następnej cudzej zmianie pytanie wraca.</summary>
    /// <returns>Fałsz = osoba wróciła do edycji i nic się nie zapisało.</returns>
    private async Task<bool> AgreeAsync()
    {
        while (Fields().Any(IsChanged))
        {
            var issue = _issue;
            var current = await Task.Run(() => _issues.SourceAsync(issue, CancellationToken.None));
            Take(current.Data);
            if (current.Overwrites(_source, IsTitleChanged ? Title : null, IsDescriptionChanged ? Description : null) is (false, false) && !Fields().Any(IsOverwriting))
            {
                break;
            }

            if (!Ask(current))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Pyta, czy zastąpić to, co zmienił ktoś inny.</summary>
    private bool Ask(IssueSource current)
    {
        var (title, description) = current.Overwrites(_source, IsTitleChanged ? Title : null, IsDescriptionChanged ? Description : null);
        var fields = Fields().Where(IsOverwriting).ToList();
        var text = "Od otwarcia tego okna zmieniło się na GitHubie to, co chcesz zapisać. Twoja wersja to zastąpi. Teraz jest tam:";
        text += title ? $"\n\nTytuł: {current.Data.Title}" : "";
        text += fields.Count > 0 ? $"\n\n{string.Join('\n', fields.Select(field => $"{field.Name}: {field.Current}"))}" : "";
        text += description ? $"\n\n{ReportText.Cut(current.Description, MaxShown)}{(current.Description.Length > MaxShown ? "…" : "")}" : "";
        if (_dialogs.Ask("Ktoś zmienił to zgłoszenie", text, "Zapisz moją wersję", "Wróć do edycji") != 0)
        {
            return false;
        }

        // Tylko to, o co było pytanie. Tekst zmieniony od teraz znowu zatrzyma zapis.
        _source = _source with { RawTitle = title ? current.RawTitle : _source.RawTitle, RawBody = description ? current.RawBody : _source.RawBody };
        foreach (var field in fields)
        {
            _opened[field.Name] = field.Current;
        }

        return true;
    }

    private bool IsChanged(Field field) => !IssueItem.IsSame(field.Value, _opened[field.Name]) && !IssueItem.IsSame(field.Value, field.Current);

    private bool IsOverwriting(Field field) => IsChanged(field) && !IssueItem.IsSame(field.Current, _opened[field.Name]);

    /// <returns>Fałsz = osoba wróciła do edycji i nic się nie zapisało.</returns>
    private async Task<bool> ProposeAsync()
    {
        var text = "Propozycja zmian" + (IsTitleChanged ? $"\n\nTytuł: {Title}" : "")
            + (IsDescriptionChanged ? $"\n\nOpis:\n{Description}" : "");
        var id = _proposal is { } prior && prior.Text == text ? prior.Attempt.Id : Guid.NewGuid().ToString("N");
        var options = new ReplyOptions(id, Earlier: _proposal is { } last ? [last.Attempt] : []);
        while (true)
        {
            try
            {
                await _issues.AddCommentAsync(_issue, text, [], CancellationToken.None, options);
                return true;
            }
            catch (PublicRepositoryException ex)
            {
                if (_dialogs.Ask("Propozycja publiczna", $"{ex.Message} Komentarz zobaczy każdy w internecie.",
                    "Wyślij publicznie", "Nie wysyłaj") != 0) return false;
                options = options with { PublicAllowed = ex.Part };
            }
            catch (RepeatReplyException ex)
            {
                if (_dialogs.Ask("Ponowić propozycję?", ex.Message, "Wyślij mimo to", "Nie wysyłaj") != 0) return false;
                options = options with { AllowRepeat = true };
            }
            catch (UncertainReplyException ex)
            {
                if (ex.IsSent) _proposal = (text, new ReplyAttempt(id, _issues.Timestamp));
                Problem = $"Nie wiadomo, czy propozycja dotarła. {ex.Message}";
                return false;
            }
            catch (EarlierReplyException ex)
            {
                _proposal = null;
                Problem = ex.Message;
                return false;
            }
        }
    }

    private async Task<bool> SaveTextAsync(List<string> saved)
    {
        var (title, description, opened) = (IsTitleChanged ? Title : null, IsDescriptionChanged ? Description : null, _source);
        var publicAllowed = false;
        while (title is not null || description is not null)
        {
            try
            {
                var (issue, seen, allowed) = (_issue, opened, publicAllowed);
                var result = await Task.Run(() => _issues.SetTextAsync(issue, seen, title, description, allowed, CancellationToken.None,
                    current => _cache.RememberEdit(current, title, description)));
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
                Take(ex.Current.Data);
                if (!Ask(ex.Current))
                {
                    return false;
                }

                opened = _source;
                publicAllowed = false;
            }
            catch (PublicRepositoryException ex)
            {
                if (_dialogs.Ask(
                    PublicParts.Heading(PublicPart.All), $"{ex.Message} Zmieniony tekst zgłoszenia #{_issue.Number} zobaczy każdy w internecie.", "Zapisz publicznie", "Nie zapisuj") != 0)
                {
                    return false;
                }

                publicAllowed = true;
            }
        }

        return true;
    }

    /// <summary>Etykiety, rodzaj i status po kolei; nieudane nie zatrzymuje następnych.</summary>
    /// <returns>Co się nie udało; null = wszystko jest zapisane.</returns>
    private async Task<string?> SaveFieldsAsync(List<string> saved)
    {
        var failures = new List<string>();
        var isUncertain = false;
        foreach (var field in Fields().Where(IsChanged))
        {
            var issue = _issue;
            try
            {
                Take(await Task.Run(() => field.Save(issue)));
                _opened[field.Name] = field.Value; // Późniejsza cudza zmiana tego pola nie jest już moją.
                saved.Add(field.Name.StartsWith("Model", StringComparison.Ordinal) ? field.Name : field.Name.ToLowerInvariant());
            }
            catch (IssueChangeException ex)
            {
                failures.Add($"{field.Name}: {ex.Message}");
                isUncertain |= ex.IsUncertain;
                Show(ex);
                if (ex.IsGone)
                {
                    break;
                }
            }
        }

        return failures.Count == 0 ? null : Failed(saved, string.Join('\n', failures), isUncertain);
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

    private static string Failed(List<string> saved, string reasons, bool isUncertain = false) => saved.Count == 0 && isUncertain ? reasons :
        (saved.Count == 0 ? "Nic się nie zapisało." : $"Zapisane: {string.Join(", ", saved)}.") + $"\nNie udało się. {reasons}";

    private IEnumerable<Field> Fields()
    {
        yield return new("Status", Status, IssueStatuses.Name(_issue.Status), issue =>
            _issues.SetStatusAsync(issue, IssueStatuses.All.First(status => IssueStatuses.Name(status) == Status), CancellationToken.None));
        yield return new("Rodzaj", Kind, Shown(_issue.Kind), issue => _issues.SetKindAsync(issue, Chosen(Kind), CancellationToken.None));
        yield return Label("Dotyczy", ReportText.AreaPrefix, Area, _issue.Area);
        yield return Label("Serwis", ReportText.ServicePrefix, Service, _issue.Service);
        yield return Label("Model AI", ReportText.ModelPrefix, AiModel, _issue.AiModel);

        Field Label(string name, string prefix, string value, string? current) =>
            new(name, value, Shown(current), issue => _issues.SetLabelAsync(issue, prefix, Chosen(value), CancellationToken.None));

        static string? Chosen(string value) => value == ReportViewModel.None ? null : value;
    }

    /// <param name="Value">Wybór w oknie.</param>
    /// <param name="Current">Co jest na GitHubie, według ostatniej odpowiedzi.</param>
    private sealed record Field(string Name, string Value, string Current, Func<IssueItem, Task<IssueData>> Save);
}
