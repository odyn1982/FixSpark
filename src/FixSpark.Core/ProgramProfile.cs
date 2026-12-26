using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Jeden program z listy: dokąd idą jego zgłoszenia i pliki oraz co można w nich wybrać.</summary>
/// <param name="IssuesRepository">Repozytorium na zgłoszenia w postaci „właściciel/nazwa”.</param>
/// <param name="SeparateFiles">Czy zdjęcia i pliki idą do osobnego repozytorium.</param>
/// <param name="AiRules">Zasady programu dopisywane do każdego promptu AI.</param>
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

    /// <summary>
    /// Program, o który chodzi innemu programowi. Program dodany z listy repozytoriów ma nazwę „Moj-Program”,
    /// a tamten może podać „Moj Program”, dlatego po dokładnej nazwie liczy się podobna, a na końcu nazwa repozytorium.
    /// </summary>
    /// <returns>Null, gdy nie pasuje żaden albo nie wiadomo, który z kilku.</returns>
    public static ProgramProfile? Find(IReadOnlyList<ProgramProfile> programs, string name)
    {
        name = name.Trim();
        var bare = Bare(name);
        Func<ProgramProfile, bool>[] rules =
        [
            program => program.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase),
            program => bare != "" && Bare(program.Name) == bare,
            program => bare != "" && ParseRepository(program.IssuesRepository) is { } repository && Bare(repository[(repository.IndexOf('/') + 1)..]) == bare,
        ];
        var fitting = rules.Select(rule => programs.Where(rule).Take(2).ToList()).FirstOrDefault(found => found.Count > 0);
        return fitting is [var only] ? only : null;

        static string Bare(string text) =>
            string.Concat(text.Where(sign => !char.IsWhiteSpace(sign) && sign is not ('-' or '_' or '.'))).ToUpperInvariant();
    }

    /// <summary>Tokenów nie ma w tekście, żeby nie trafiły przypadkiem do dziennika.</summary>
    public override string ToString() => $"{Name} ({IssuesRepository})";
}

/// <summary>Model AI, któremu można przypisać zgłoszenie, z domyślnym stopniem myślenia i skillami.</summary>
/// <param name="ChatLink">Strona, którą otwiera „Otwórz chat”; pusty = tego przycisku nie da się nacisnąć.</param>
public sealed record AiModel(
    string Name,
    string Thinking,
    IReadOnlyList<string> BugSkills,
    IReadOnlyList<string> IdeaSkills,
    string ChatLink = "")
{
    /// <summary>Link gotowy do otwarcia; null, gdy go nie ma albo nie jest adresem https.</summary>
    public string? ChatAddress => Address(ChatLink);

    /// <summary>Link dla modelu o znanej nazwie, np. „Claude Opus”; pusty dla innych.</summary>
    internal static string DefaultChatLink(string name) =>
        name.Contains("Claude", StringComparison.OrdinalIgnoreCase) ? "https://claude.ai/code"
        : name.Contains("GPT", StringComparison.OrdinalIgnoreCase) ? "https://chatgpt.com/codex"
        : "";

    internal static string? Address(string link) =>
        Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => Name;
}
