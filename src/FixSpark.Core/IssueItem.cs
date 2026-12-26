namespace FixSpark.Core;

/// <summary>Zgłoszenie tak, jak podał je GitHub. W tej postaci leży też w pamięci na dysku.</summary>
/// <param name="Repository">Repozytorium z ustawień, w postaci „właściciel/nazwa”.</param>
/// <param name="StateReason">Powód zamknięcia: completed, not_planned, duplicate; przy otwartych reopened albo null.</param>
/// <param name="Author">Login z GitHuba.</param>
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
/// <param name="Author">Imię osoby zgłaszającej z treści, a gdy go tam nie ma, login z GitHuba.</param>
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
        var labels = issue.Labels.Where(label => !IssueStatuses.IsOwn(label)).ToList();

        var owner = programs.FirstOrDefault(program => Take(ReportText.Label(ReportText.ProgramPrefix, program.Name)))
            ?? (programs.Count == 1 ? programs[0] : null);
        var area = Value(ReportText.AreaPrefix);
        var service = Value(ReportText.ServicePrefix);
        var model = Value(ReportText.ModelPrefix);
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
            IssueBody.Read(issue.Body).Person ?? issue.Author,
            issue.CreatedAt,
            issue.UpdatedAt,
            issue.Comments,
            issue.Url,
            labels);

        // Wartość z ustawień jest ważniejsza niż etykieta zrobiona ręcznie. Mogła być skrócona do limitu GitHuba, więc wraca pełna nazwa.
        string? Value(string prefix)
        {
            var known = Known(prefix, issue.Repository, config).ToList();
            var found = labels.Find(label => known.Exists(value => IsLabelOf(label, prefix, value))) ?? labels.Find(label => IsPrefixed(label, prefix));
            if (found is null)
            {
                return null;
            }

            labels.Remove(found);
            return known.Find(value => IsLabelOf(found, prefix, value)) ?? found[(prefix.Length + 1)..].Trim();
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

    /// <summary>Czy wybór innej wartości ma zdjąć tę etykietę: ma wartość z ustawień albo tę, którą widać w <paramref name="seen"/>.</summary>
    internal static bool IsReplaceable(string label, string prefix, IssueItem seen, AppConfig config)
    {
        var shown = prefix switch
        {
            ReportText.AreaPrefix => seen.Area,
            ReportText.ServicePrefix => seen.Service,
            _ => seen.AiModel,
        };
        return Known(prefix, seen.Repository, config).Append(shown).OfType<string>().Any(value => IsLabelOf(label, prefix, value));
    }

    private static IEnumerable<string> Known(string prefix, string repository, AppConfig config)
    {
        var programs = config.Programs.Where(program => ReportSender.IsRepository(program, repository));
        return prefix switch
        {
            ReportText.AreaPrefix => programs.SelectMany(program => program.Areas),
            ReportText.ServicePrefix => programs.SelectMany(program => program.Services),
            _ => config.AiModels.Select(model => model.Name),
        };
    }

    /// <summary>Odstępy po dwukropku nie mają znaczenia, bo ktoś mógł wpisać etykietę ręcznie.</summary>
    private static bool IsLabelOf(string label, string prefix, string value) =>
        IsPrefixed(label, prefix) && IsSame(label[(prefix.Length + 1)..].Trim(), ReportText.Label(prefix, value)[(prefix.Length + 1)..].Trim());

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
