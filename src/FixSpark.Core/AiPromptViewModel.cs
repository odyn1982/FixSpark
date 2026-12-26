using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Skill do zaznaczenia w oknie „Polecenie dla AI”.</summary>
public sealed partial class SkillChoice(string name, bool isChecked, Action changed) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = isChecked;

    partial void OnIsCheckedChanged(bool value) => changed();
}

/// <summary>Okno „Polecenie dla AI”. Kopiuje tekst do schowka i niczego nie zmienia na GitHubie.</summary>
public sealed partial class AiPromptViewModel : ObservableObject
{
    private const string BrainstormSkill = "brainstorming";

    private readonly AppSettings _settings;
    private readonly ProgramProfile _program;
    private readonly IReadOnlyList<(IssueItem Issue, IReadOnlyList<string> Comments)> _issues;
    private readonly IClipboardText _clipboard;
    private readonly string? _note;
    private bool _isFilling = true;

    /// <param name="program">Program wszystkich zgłoszeń.</param>
    /// <param name="note">Czego nie udało się dołączyć; null, gdy jest wszystko.</param>
    public AiPromptViewModel(
        AppSettings settings, ProgramProfile program, IReadOnlyList<(IssueItem Issue, IReadOnlyList<string> Comments)> issues, IClipboardText clipboard, string? note = null)
    {
        (_settings, _program, _issues, _clipboard, _note) = (settings, program, issues, clipboard, note);
        IsIdea = AiPrompt.IsIdea(issues.Select(issue => issue.Issue));

        var config = settings.Current;
        var assigned = issues.Select(issue => issue.Issue.AiModel).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is [{ } only] ? only : null;
        var chosen = assigned ?? config.LastAiModel;
        chosen = string.IsNullOrEmpty(chosen) ? ReportViewModel.None : chosen;
        chosen = config.AiModels.FirstOrDefault(model => IssueItem.IsSame(model.Name, chosen))?.Name ?? chosen;
        Models = [.. config.AiModels.Select(model => model.Name).Prepend(ReportViewModel.None).Append(chosen).Distinct(StringComparer.OrdinalIgnoreCase)];
        Model = chosen;
        Fill();
    }

    public string Heading => _issues.Count == 1
        ? $"Polecenie dla AI – zgłoszenie #{_issues[0].Issue.Number}"
        : $"Polecenie dla AI – zgłoszenia {string.Join(", ", _issues.Select(issue => $"#{issue.Issue.Number}"))}";

    /// <summary>Pomysł albo zadanie; tylko wtedy jest pole „Zacznij od burzy mózgów”.</summary>
    public bool IsIdea { get; }

    public IReadOnlyList<string> Models { get; }

    [ObservableProperty]
    public partial string Model { get; set; }

    /// <summary>Podpowiedzi; można też wpisać własny.</summary>
    public IReadOnlyList<string> ThinkingLevels { get; } = ["low", "medium", "high", "extra"];

    [ObservableProperty]
    public partial string Thinking { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<SkillChoice> Skills { get; private set; } = [];

    [ObservableProperty]
    public partial string NewSkill { get; set; } = "";

    [ObservableProperty]
    public partial bool Brainstorm { get; set; } = true;

    [ObservableProperty]
    public partial string Extra { get; set; } = "";

    /// <summary>Tekst do skopiowania; można go poprawić.</summary>
    [ObservableProperty]
    public partial string Preview { get; set; } = "";

    /// <summary>Podgląd ma ręczne poprawki, więc zmiana pól go nie nadpisuje.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RebuildCommand))]
    public partial bool IsEdited { get; private set; }

    [ObservableProperty]
    public partial string? Warning { get; private set; }

    /// <summary>Wynik kopiowania.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial bool IsError { get; private set; }

    private AiModel? ModelSettings => _settings.Current.AiModels.FirstOrDefault(model => IssueItem.IsSame(model.Name, Model));

    partial void OnModelChanged(string value)
    {
        if (!_isFilling)
        {
            Fill();
        }
    }

    partial void OnThinkingChanged(string value) => Build();

    partial void OnExtraChanged(string value) => Build();

    partial void OnBrainstormChanged(bool value)
    {
        if (_isFilling)
        {
            return;
        }

        _isFilling = true;
        foreach (var skill in Skills.Where(skill => IsBrainstorm(skill.Name)))
        {
            skill.IsChecked = value;
        }

        _isFilling = false;
        Build();
    }

    partial void OnPreviewChanged(string value)
    {
        if (!_isFilling)
        {
            IsEdited = true;
            Message = null;
        }
    }

    private static bool IsBrainstorm(string skill) => skill.EndsWith(BrainstormSkill, StringComparison.OrdinalIgnoreCase);

    /// <summary>Stopień myślenia i skille wybranego modelu: ostatni wybór, a gdy go nie ma, ustawienia.</summary>
    private void Fill()
    {
        _isFilling = true;
        var config = _settings.Current;
        var (thinking, skills) = FromSettings();
        var last = config.AiChoices?.FirstOrDefault(choice => IsSameChoice(choice)
            && choice.SettingsThinking == thinking && choice.SettingsSkills.SequenceEqual(skills));
        Thinking = last?.Thinking ?? thinking;
        Brainstorm = last?.Brainstorm ?? true;
        var chosen = last?.Skills ?? skills;

        // Zaznaczone na początku, a potem reszta znanych, żeby dało się je dołożyć bez wpisywania.
        Skills =
        [
            .. chosen.Concat(skills)
                .Concat(config.AiModels.SelectMany(model => IsIdea ? model.IdeaSkills : model.BugSkills))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(skill => new SkillChoice(skill, chosen.Contains(skill, StringComparer.OrdinalIgnoreCase), Build)),
        ];
        _isFilling = false;
        Build();
    }

    private (string Thinking, IReadOnlyList<string> Skills) FromSettings() =>
        ModelSettings is { } model ? (model.Thinking, IsIdea ? model.IdeaSkills : model.BugSkills) : ("", []);

    private bool IsSameChoice(AiChoice choice) => choice.IsIdea == IsIdea && IssueItem.IsSame(choice.Model, Model);

    private void Build()
    {
        if (_isFilling || IsEdited)
        {
            return;
        }

        var template = AiPrompt.Template(_settings.Current, IsIdea, Brainstorm);
        var options = new AiPromptOptions(
            Model == ReportViewModel.None ? null : Model, Thinking, [.. Skills.Where(skill => skill.IsChecked).Select(skill => skill.Name)], Brainstorm, Extra);
        _isFilling = true;
        Preview = AiPrompt.Text(template, _program, options, _issues);
        _isFilling = false;
        Message = null;

        var unknown = AiPrompt.UnknownPlaceholders(template);
        var warnings = new[]
        {
            _note,
            unknown.Count == 0 ? null : $"FixSpark nie zna nazw: {string.Join(", ", unknown)}. Zostały w poleceniu bez zmian. Popraw szablon w Ustawieniach.",
        };
        Warning = warnings.Any(text => text is not null) ? string.Join('\n', warnings.Where(text => text is not null)) : null;
    }

    [RelayCommand]
    private void AddSkill()
    {
        var name = ReportText.OneLine(NewSkill);
        if (name.Length == 0)
        {
            return;
        }

        if (Skills.FirstOrDefault(skill => IssueItem.IsSame(skill.Name, name)) is { } existing)
        {
            existing.IsChecked = true;
        }
        else
        {
            Skills = [.. Skills, new SkillChoice(name, true, Build)];
            Build();
        }

        NewSkill = "";
    }

    /// <summary>Składa podgląd od nowa z pól; ręczne poprawki znikają.</summary>
    [RelayCommand(CanExecute = nameof(IsEdited))]
    private void Rebuild()
    {
        IsEdited = false;
        Build();
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        try
        {
            // Klucz mógł trafić do podglądu przy ręcznym poprawianiu.
            _clipboard.Write(AiPrompt.HideTokens(Preview, _program));
        }
        catch (ExternalException)
        {
            (IsError, Message) = (true, "Schowek jest zajęty przez inny program. Spróbuj jeszcze raz za chwilę.");
            return;
        }

        (IsError, Message) = (false, "Skopiowane. Wklej polecenie w programie AI.");
        try
        {
            var (thinking, skills) = FromSettings();
            var choice = new AiChoice(Model, IsIdea, Thinking, [.. Skills.Where(skill => skill.IsChecked).Select(skill => skill.Name)], Brainstorm, thinking, skills);
            var last = Model == ReportViewModel.None ? "" : Model;
            await _settings.UpdateAsync(config => config with
            {
                LastAiModel = last,
                AiChoices = [.. (config.AiChoices ?? []).Where(other => !IsSameChoice(other)), choice],
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message += $" Nie udało się zapamiętać wyboru: {ex.Message}";
        }
    }
}
