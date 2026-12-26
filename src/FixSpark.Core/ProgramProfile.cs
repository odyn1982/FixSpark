using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Jeden program z listy: dokąd idą jego zgłoszenia i pliki oraz co można w nich wybrać.</summary>
/// <param name="IssuesRepository">Repozytorium na zgłoszenia w postaci „właściciel/nazwa”.</param>
/// <param name="SeparateFiles">Czy zdjęcia i pliki idą do osobnego repozytorium.</param>
/// <param name="AiRules">Zasady programu dopisywane do każdego polecenia dla AI.</param>
public sealed partial record ProgramProfile(
    string Id,
    string Name,
    string IssuesRepository,
    string? IssuesToken,
    IReadOnlyList<string> Areas,
    IReadOnlyList<string> Services,
    bool SeparateFiles,
    string? FilesRepository,
    string? FilesToken,
    string? ProgramFile,
    string? LogFile,
    string? AiRules)
{
    /// <summary>
    /// Zamienia wpisany tekst na „właściciel/nazwa”. Przyjmuje też wklejony adres strony z github.com.
    /// Zwraca null, gdy to nie jest repozytorium.
    /// </summary>
    public static string? ParseRepository(string? text)
    {
        var match = RepositoryPattern().Match(text?.Trim() ?? "");
        if (!match.Success)
        {
            return null;
        }

        var name = match.Groups["name"].Value;
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return name is "" or "." or ".." ? null : $"{match.Groups["owner"].Value}/{name}";
    }

    [GeneratedRegex(
        @"^(?<page>(?:https?://)?(?:www\.)?github\.com/)?(?<owner>[a-z0-9][a-z0-9_-]{0,38})/(?<name>[a-z0-9._-]{1,100})(?(page)(?:[/?#].*)?)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryPattern();

    /// <summary>Tokenów nie ma w tekście, żeby nie trafiły przypadkiem do dziennika.</summary>
    public override string ToString() => $"{Name} ({IssuesRepository})";
}

/// <summary>Model AI, któremu można przypisać zgłoszenie, z domyślnym stopniem myślenia i skillami.</summary>
public sealed record AiModel(
    string Name,
    string Thinking,
    IReadOnlyList<string> BugSkills,
    IReadOnlyList<string> IdeaSkills);
