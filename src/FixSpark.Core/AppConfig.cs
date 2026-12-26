namespace FixSpark.Core;

/// <summary>Wszystkie ustawienia FixSparka.</summary>
/// <param name="BugPrompt">Własne polecenie dla AI przy błędzie; null = <see cref="DefaultPrompts.Bug"/>.</param>
/// <param name="IdeaPrompt">Własne polecenie dla AI przy pomyśle; null = domyślne z <see cref="DefaultPrompts"/>.</param>
public sealed record AppConfig(
    string Person,
    IReadOnlyList<ProgramProfile> Programs,
    IReadOnlyList<AiModel> AiModels,
    string? BugPrompt,
    string? IdeaPrompt,
    string? LastProgramId)
{
    private static readonly string[] BugSkills =
        ["systematic-debugging", "test-driven-development", "verification-before-completion", "requesting-code-review"];

    private static readonly string[] IdeaSkills =
        ["brainstorming", "writing-plans", "test-driven-development", "verification-before-completion", "requesting-code-review"];

    /// <summary>Modele AI wpisane na start.</summary>
    public static IReadOnlyList<AiModel> DefaultAiModels { get; } =
        [new("Claude", "high", BugSkills, IdeaSkills), new("GPT", "high", BugSkills, IdeaSkills)];

    /// <summary>Ustawienia przy pierwszym uruchomieniu.</summary>
    public static AppConfig Default { get; } = new(Environment.UserName, [], DefaultAiModels, null, null, null);
}
