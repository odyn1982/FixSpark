namespace FixSpark.Core;

/// <summary>Wszystkie ustawienia FixSparka.</summary>
/// <param name="BugPrompt">Własny prompt AI przy błędzie; null = <see cref="DefaultPrompts.Bug"/>.</param>
/// <param name="IdeaPrompt">Własny prompt AI przy pomyśle; null = domyślne z <see cref="DefaultPrompts"/>.</param>
/// <param name="Filter">Ostatni wybór na liście zgłoszeń.</param>
/// <param name="LastAiModel">Model wybrany ostatnio w oknie „Prompt AI”; null albo pusty = żaden.</param>
/// <param name="AiChoices">Ostatnie wybory w tym oknie, osobno dla modelu i rodzaju zgłoszenia.</param>
/// <param name="AddComputer">Czy zgłoszenie ma nazwę komputera. W publicznym repozytorium nie ma jej nigdy.</param>
/// <param name="DetailsShare">Jaką część wysokości listy i szczegółów razem zajmują w głównym oknie szczegóły.</param>
/// <param name="SaveAiModel">Czy model wybrany w oknie „Prompt AI” zapisuje się przy zgłoszeniu.</param>
/// <param name="MinimizeToTray">Zminimalizowane okno znika z paska zadań i zostaje tylko ikona przy zegarze.</param>
/// <param name="CloseToTray">Przycisk ✕ chowa okno zamiast kończyć program.</param>
/// <param name="Notify">Pokazuj kartę o nowych zgłoszeniach.</param>
/// <param name="RefreshMinutes">Co ile minut odświeża się lista; jedna z <see cref="AppConfig.RefreshChoices"/>.</param>
/// <param name="BackupFolder">Folder na kopie zapasowe; null = „kopie” w folderze danych.</param>
/// <param name="CheckUpdates">Sprawdzaj nowe wersje przy starcie i raz na dobę.</param>
/// <param name="BackupsKept">Ile kopii trzymać; jedna z <see cref="AppConfig.BackupChoices"/>.</param>
public sealed record AppConfig(
    string Person,
    IReadOnlyList<ProgramProfile> Programs,
    IReadOnlyList<AiModel> AiModels,
    string? BugPrompt,
    string? IdeaPrompt,
    string? LastProgramId,
    IssueFilter? Filter = null,
    string? LastAiModel = null,
    IReadOnlyList<AiChoice>? AiChoices = null,
    bool AddComputer = true,
    double DetailsShare = AppConfig.DefaultDetailsShare,
    bool SaveAiModel = true,
    bool MinimizeToTray = false,
    bool CloseToTray = false,
    bool Notify = true,
    int RefreshMinutes = AppConfig.DefaultRefreshMinutes,
    string? BackupFolder = null,
    int BackupsKept = AppConfig.DefaultBackupsKept,
    bool CheckUpdates = true)
{
    public const double DefaultDetailsShare = 0.4;
    public const int DefaultRefreshMinutes = 5;

    public static IReadOnlyList<int> RefreshChoices { get; } = [1, 5, 15, 30];

    public const int DefaultBackupsKept = 14;

    public static IReadOnlyList<int> BackupChoices { get; } = [3, 7, 14, 30, 90];

    private static readonly string[] BugSkills =
        ["systematic-debugging", "test-driven-development", "verification-before-completion", "requesting-code-review"];

    private static readonly string[] IdeaSkills =
        ["brainstorming", "writing-plans", "test-driven-development", "verification-before-completion", "requesting-code-review"];

    /// <summary>Modele AI wpisane na start.</summary>
    public static IReadOnlyList<AiModel> DefaultAiModels { get; } =
        [Model("Claude"), Model("GPT")];

    private static AiModel Model(string name) => new(name, "high", BugSkills, IdeaSkills, AiModel.DefaultChatLink(name));

    /// <summary>Stopnie myślenia do wyboru; można też wpisać własny.</summary>
    public static IReadOnlyList<string> ThinkingLevels { get; } = ["low", "medium", "high", "extra"];

    /// <summary>Lista „Dotyczy” programu dodanego z GitHuba; można ją zmienić w Ustawieniach.</summary>
    public static IReadOnlyList<string> DefaultAreas { get; } = ["Interfejs", "Działanie", "Dane", "Inne"];

    /// <summary>Ustawienia przy pierwszym uruchomieniu.</summary>
    public static AppConfig Default { get; } = new(Environment.UserName, [], DefaultAiModels, null, null, null);
}

/// <summary>Co osoba wybrała w oknie „Prompt AI” dla tego modelu i rodzaju zgłoszenia.</summary>
/// <param name="SettingsThinking">Stopień myślenia i skille z ustawień w chwili wyboru: gdy osoba je potem zmieni, liczą się ustawienia.</param>
public sealed record AiChoice(
    string Model, bool IsIdea, string Thinking, IReadOnlyList<string> Skills, bool Brainstorm, string SettingsThinking, IReadOnlyList<string> SettingsSkills);
