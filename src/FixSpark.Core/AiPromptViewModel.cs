using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Skill do zaznaczenia w oknie „Prompt AI”.</summary>
public sealed partial class SkillChoice(string name, bool isChecked, Action changed) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = isChecked;

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => Name;

    partial void OnIsCheckedChanged(bool value) => changed();
}

/// <summary>Okno „Prompt AI”. Kopiuje tekst do schowka; na GitHubie zmienia najwyżej model przy zgłoszeniu.</summary>
public sealed partial class AiPromptViewModel : ObservableObject
{
    private const string BrainstormSkill = "brainstorming";

    // Przy wielu zgłoszeniach prompt ma miliony znaków, więc przy pisaniu składa się dopiero po chwili bez klawiszy.
    private static readonly TimeSpan TypingDelay = TimeSpan.FromMilliseconds(300);

    private readonly AppSettings _settings;
    private readonly IClipboardText _clipboard;
    private readonly IDialogs _dialogs;
    private readonly string? _note;
    private readonly TimeProvider _time;
    private readonly AiPromptIssues _prepared;
    private readonly Func<string, Task<string?>>? _saveModel;
    private Task _savingModel = Task.CompletedTask;
    private CancellationTokenSource? _typing;
    private bool _isFilling = true;
    private string? _copied;
    private CancellationTokenSource? _building;
    private bool _closed;
    internal Task Building { get; private set; } = Task.CompletedTask;

    public void Stop()
    {
        _closed = true;
        _typing?.Cancel();
        _building?.Cancel();
    }

    /// <param name="issues">Z <see cref="AiPrompt.Prepare"/>; przy wielu zgłoszeniach warto je przygotować w tle.</param>
    /// <param name="note">Czego nie udało się dołączyć; null, gdy jest wszystko.</param>
    /// <param name="saveModel">Zapisuje model przy tych zgłoszeniach; daje komunikat, a null, gdy nie było czego zmieniać. Nieudany zapis = <see cref="IssueChangeException"/>.</param>
    public AiPromptViewModel(
        AppSettings settings, AiPromptIssues issues, IClipboardText clipboard, IDialogs dialogs, string? note = null, TimeProvider? time = null,
        Func<string, Task<string?>>? saveModel = null)
    {
        _saveModel = saveModel;
        SaveModel = settings.Current.SaveAiModel;
        (_settings, _prepared, _clipboard, _dialogs, _note) = (settings, issues, clipboard, dialogs, note);
        _time = time ?? TimeProvider.System;
        IsIdea = AiPrompt.IsIdea(Issues.Select(issue => issue.Issue));

        var config = settings.Current;
        var assigned = Issues.Select(issue => issue.Issue.AiModel).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is [{ } only] ? only : null;
        var chosen = assigned ?? config.LastAiModel;
        chosen = string.IsNullOrEmpty(chosen) ? ReportViewModel.None : chosen;
        chosen = config.AiModels.FirstOrDefault(model => IssueItem.IsSame(model.Name, chosen))?.Name ?? chosen;
        Models = [.. config.AiModels.Select(model => model.Name).Prepend(ReportViewModel.None).Append(chosen).Distinct(StringComparer.OrdinalIgnoreCase)];
        Model = chosen;
        Fill();
    }

    public string Heading => Issues.Count == 1
        ? $"Prompt AI – zgłoszenie #{Issues[0].Issue.Number}"
        : $"Prompt AI – zgłoszenia {string.Join(", ", Issues.Select(issue => $"#{issue.Issue.Number}"))}";

    /// <summary>Pomysł albo zadanie; tylko wtedy jest pole „Zacznij od burzy mózgów”.</summary>
    public bool IsIdea { get; }

    public IReadOnlyList<string> Models { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChatTip))]
    [NotifyPropertyChangedFor(nameof(ChatProblem))]
    [NotifyCanExecuteChangedFor(nameof(OpenChatCommand))]
    public partial string Model { get; set; }

    /// <summary>Co zrobi „Otwórz chat” albo dlaczego nie można go nacisnąć.</summary>
    public string ChatTip => Model == ReportViewModel.None ? "Wybierz model, żeby otworzyć jego chat."
        : ModelSettings?.ChatAddress is { } address ? $"Kopiuje prompt i otwiera {new Uri(address).Host}"
        : $"Model „{Model}” nie ma linku do chatu. Wpisz go w Ustawieniach, w zakładce „Modele AI”.";

    /// <summary>Dlaczego nie można nacisnąć „Otwórz chat”; null, gdy można.</summary>
    public string? ChatProblem => CanOpenChat() ? null : ChatTip;

    public string SaveModelText => Issues.Count == 1 ? "Zap_isz ten model przy zgłoszeniu" : $"Zap_isz ten model przy tych zgłoszeniach ({Issues.Count})";

    /// <summary>„Otwórz chat” i „Kopiuj” zapisują model przy zgłoszeniu, gdy jest tam inny.</summary>
    [ObservableProperty]
    public partial bool SaveModel { get; set; }

    /// <summary>Podpowiedzi; można też wpisać własny.</summary>
    public IReadOnlyList<string> ThinkingLevels { get; } = AppConfig.ThinkingLevels;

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

    /// <summary>Zapis po „Kopiuj” i „Otwórz chat”; może trwać dłużej niż okno.</summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    /// <summary>Ostatni zapis modelu się nie udał: powód do pokazania na liście, gdy tego okna już nie ma.</summary>
    internal string? SaveProblem { get; private set; }

    private IReadOnlyList<(IssueItem Issue, IReadOnlyList<string> Comments)> Issues => _prepared.Issues;

    private AiModel? ModelSettings => _settings.Current.AiModels.FirstOrDefault(model => IssueItem.IsSame(model.Name, Model));

    partial void OnModelChanged(string value)
    {
        if (!_isFilling)
        {
            Fill();
        }
    }

    partial void OnThinkingChanged(string value) => BuildLater();

    partial void OnExtraChanged(string value) => BuildLater();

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
            _building?.Cancel();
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

    private async void BuildLater()
    {
        if (_closed || _isFilling || IsEdited)
        {
            return;
        }

        _building?.Cancel();
        _typing?.Cancel();
        var typing = _typing = new CancellationTokenSource();
        try
        {
            await Task.Delay(TypingDelay, _time, typing.Token);
        }
        catch (OperationCanceledException)
        {
            return; // Był następny klawisz albo podgląd jest już złożony.
        }

        if (!typing.IsCancellationRequested)
        {
            Build();
        }
    }

    private void Build()
    {
        _typing?.Cancel();
        _typing = null;
        if (_closed || _isFilling || IsEdited)
        {
            return;
        }

        var template = AiPrompt.Template(_settings.Current, IsIdea, Brainstorm);
        var options = new AiPromptOptions(
            Model == ReportViewModel.None ? null : Model, Thinking, [.. Skills.Where(skill => skill.IsChecked).Select(skill => skill.Name)], Brainstorm, Extra);
        _building?.Cancel();
        _building = new CancellationTokenSource();
        Building = BuildAsync(template, options, _building.Token);
    }

    private async Task BuildAsync(string template, AiPromptOptions options, CancellationToken token)
    {
        string preview;
        try
        {
            preview = Issues.Count >= 10
                ? await Task.Run(() => AiPrompt.Text(template, _prepared, options, token), token)
                : AiPrompt.Text(template, _prepared, options, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }

        if (token.IsCancellationRequested || IsEdited || _closed) return;
        _isFilling = true;
        Preview = preview;
        _isFilling = false;
        Message = null;

        var unknown = AiPrompt.UnknownPlaceholders(template);
        var warnings = new[]
        {
            _note,
            unknown.Count == 0 ? null : $"FixSpark nie zna nazw: {string.Join(", ", unknown)}. Zostały w prompcie bez zmian. Popraw szablon w Ustawieniach.",
        };
        Warning = warnings.Any(text => text is not null) ? string.Join('\n', warnings.Where(text => text is not null)) : null;
    }

    /// <summary>Pyta, gdy ręczne poprawki nie są skopiowane. Fałsz = okno ma zostać.</summary>
    public bool CanClose() =>
        !IsEdited || Preview == _copied || _dialogs.Ask(
            "Zamknąć bez kopiowania?",
            "Podgląd ma ręczne poprawki, których nie ma w schowku. Po zamknięciu okna znikną.",
            "Zamknij bez kopiowania",
            "Wróć do promptu") == 0;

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
    private Task CopyAsync() => Saving = Task.WhenAll(Saving, CopyAsync(null));

    private bool CanOpenChat() => ModelSettings?.ChatAddress is not null;

    /// <summary>Promptu nie ma w adresie, bo trafiłby do historii przeglądarki; osoba wkleja go sama.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenChat))]
    private Task OpenChatAsync() => Saving = Task.WhenAll(Saving, CopyAsync(ModelSettings?.ChatAddress));

    /// <param name="chat">Strona do otwarcia po skopiowaniu; null = tylko skopiuj.</param>
    private async Task CopyAsync(string? chat)
    {
        var selected = Model;
        Task current;
        do
        {
            if (_typing is not null) Build();
            current = Building;
            await current;
            if (_closed || selected != Model) return;
        }
        while (_typing is not null || current != Building);

        try
        {
            // Klucz mógł trafić do podglądu przy ręcznym poprawianiu.
            _clipboard.Write(AiPrompt.HideTokens(Preview, _prepared.Program));
        }
        catch (ExternalException)
        {
            (IsError, Message) = (true, $"Schowek jest zajęty przez inny program{(chat is null ? "" : ", więc chat się nie otworzył")}. Spróbuj jeszcze raz za chwilę.");
            return;
        }

        _copied = Preview;
        (IsError, Message) = (false, chat is null ? "Skopiowane. Wklej prompt w programie AI." : "Skopiowane. Wklej prompt w otwartym chacie (Ctrl+V).");
        if (chat is not null)
        {
            _dialogs.OpenAddress(chat);
        }

        try
        {
            var (thinking, skills) = FromSettings();
            var choice = new AiChoice(Model, IsIdea, Thinking, [.. Skills.Where(skill => skill.IsChecked).Select(skill => skill.Name)], Brainstorm, thinking, skills);
            var last = Model == ReportViewModel.None ? "" : Model;
            await _settings.UpdateAsync(config => config with
            {
                LastAiModel = last,
                SaveAiModel = SaveModel,
                AiChoices = [.. (config.AiChoices ?? []).Where(other => !IsSameChoice(other)), choice],
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message += $" Nie udało się zapamiętać wyboru: {ex.Message}";
        }

        if (SaveModel && selected != ReportViewModel.None && _saveModel is not null)
        {
            // Drugie naciśnięcie w czasie zapisu czeka, bo inaczej oba zapisywałyby to samo.
            await (_savingModel = SaveAsync(_savingModel, selected));
        }
    }

    private async Task SaveAsync(Task previous, string model)
    {
        await previous;
        var said = Message;
        try
        {
            (Message, SaveProblem) = ($"{said} Zapisuję model przy zgłoszeniu…", null);
            var result = await _saveModel!(model);
            Message = result is null ? said : $"{said} {result}";
        }
        catch (IssueChangeException ex)
        {
            SaveProblem = $"Nie udało się zapisać modelu. {ex.Message}";
            (IsError, Message) = (true, $"{said} {SaveProblem}");
        }
    }
}
