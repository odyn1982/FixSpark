namespace FixSpark.Core;

/// <summary>Zgłoszenie tak, jak podał je GitHub. W tej postaci leży też w pamięci na dysku.</summary>
/// <param name="Repository">Repozytorium z ustawień, w postaci „właściciel/nazwa”.</param>
/// <param name="StateReason">Powód zamknięcia: completed, not_planned, duplicate; przy otwartych reopened albo null.</param>
/// <param name="Type">Typ zgłoszenia na GitHubie, np. Bug; null, gdy go nie ma.</param>
public sealed record IssueData(
    string Repository,
    int Number,
    string Title,
    string Body,
    bool IsClosed,
    string? StateReason,
    string? Type,
    IReadOnlyList<string> Labels,
    string Author,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Comments,
    string Url);

/// <summary>Odpowiedź pod zgłoszeniem.</summary>
public sealed record IssueComment(string Author, DateTimeOffset CreatedAt, string Body);

/// <summary>Zgłoszenie na liście.</summary>
/// <param name="ProgramId">Pusty, gdy repozytorium ma kilka programów, a etykieta nie mówi, którego dotyczy.</param>
/// <param name="Kind">Błąd, Pomysł, Zadanie albo inna nazwa typu z GitHuba; null, gdy go nie ma.</param>
/// <param name="OtherLabels">Etykiety, które nie są naszymi: statusem, obszarem, serwisem, modelem, programem ani rodzajem.</param>
public sealed record IssueItem(
    string ProgramId,
    string Repository,
    int Number,
    string Title,
    string Body,
    string? Kind,
    string? Area,
    string? Service,
    string? AiModel,
    IssueStatus Status,
    string Author,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Comments,
    string Url,
    IReadOnlyList<string> OtherLabels)
{
    public bool IsClosed => IssueStatuses.IsClosed(Status);

    /// <summary>Odczytuje program, rodzaj, status i nasze etykiety według aktualnych ustawień.</summary>
    internal static IssueItem From(IssueData issue, AppConfig config)
    {
        var programs = config.Programs.Where(program => ReportSender.IsRepository(program, issue.Repository)).ToList();
        var labels = issue.Labels.Where(label => !IsPrefixed(label, IssueStatuses.Prefix)).ToList();

        var owner = programs.FirstOrDefault(program => Take(ReportText.Label(ReportText.ProgramPrefix, program.Name)))
            ?? (programs.Count == 1 ? programs[0] : null);
        var area = Value(ReportText.AreaPrefix, programs.SelectMany(program => program.Areas));
        var service = Value(ReportText.ServicePrefix, programs.SelectMany(program => program.Services));
        var model = Value(ReportText.ModelPrefix, config.AiModels.Select(model => model.Name));
        return new IssueItem(
            owner?.Id ?? "",
            issue.Repository,
            issue.Number,
            issue.Title,
            issue.Body,
            Kind(),
            area,
            service,
            model,
            IssueStatuses.Read(issue),
            issue.Author,
            issue.CreatedAt,
            issue.UpdatedAt,
            issue.Comments,
            issue.Url,
            labels);

        // Etykieta mogła być skrócona do limitu GitHuba, więc wraca pełna nazwa z ustawień.
        string? Value(string prefix, IEnumerable<string> known)
        {
            if (labels.Find(label => IsPrefixed(label, prefix)) is not { } found)
            {
                return null;
            }

            labels.Remove(found);
            return known.FirstOrDefault(value => IsSame(ReportText.Label(prefix, value), found)) ?? found[(prefix.Length + 1)..].Trim();
        }

        string? Kind()
        {
            var fromType = issue.Type is { } type ? IssueKinds.Name(type) : null;
            var kind = fromType ?? IssueKinds.All.FirstOrDefault(name => IssueKinds.Label(name) is { } label && labels.Any(other => IsSame(other, label)));
            if (kind is not null && IssueKinds.Label(kind) is { } own)
            {
                Take(own);
            }

            return kind;
        }

        bool Take(string label) => labels.RemoveAll(other => IsSame(other, label)) > 0;
    }

    /// <summary>GitHub nie rozróżnia wielkości liter w etykietach.</summary>
    internal static bool IsSame(string label, string other) => string.Equals(label, other, StringComparison.OrdinalIgnoreCase);

    internal static bool IsPrefixed(string label, string prefix) =>
        label.Length > prefix.Length + 1 && label[prefix.Length] == ':' && label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Rodzaje zgłoszeń: nazwa po polsku, typ na GitHubie i etykieta zastępcza.</summary>
public static class IssueKinds
{
    public const string Bug = "Błąd";
    public const string Idea = "Pomysł";
    public const string Task = "Zadanie";

    public static IReadOnlyList<string> All { get; } = [Bug, Idea, Task];

    internal static string Name(string type) => All.FirstOrDefault(name => IssueItem.IsSame(Type(name), type)) ?? type;

    internal static string Type(string name) => name switch
    {
        Bug => "Bug",
        Idea => "Feature",
        Task => "Task",
        _ => name,
    };

    /// <summary>Etykieta dla repozytorium bez typów; null, gdy taki rodzaj jej nie ma.</summary>
    internal static string? Label(string name) => name switch
    {
        Bug => "bug",
        Idea => "enhancement",
        _ => null,
    };
}
