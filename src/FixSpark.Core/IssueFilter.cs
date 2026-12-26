using System.Text.Json.Serialization;

namespace FixSpark.Core;

/// <summary>Zakładki z licznikami. <see cref="Active"/> to „W trakcie” i „Do sprawdzenia”; te zgłoszenia są też w <see cref="Open"/>.</summary>
public enum IssueTab
{
    Open,
    Active,
    Closed,
}

public enum IssueSort
{
    Newest,
    Oldest,
    RecentlyUpdated,
    LeastRecentlyUpdated,
    MostComments,
}

/// <summary>Kolumny, po których można sortować.</summary>
public enum IssueColumn
{
    Number,
    Program,
    Kind,
    Title,
    Status,
    AiModel,
    Author,
    Updated,
}

/// <summary>
/// Wybór na liście zgłoszeń. Pusta lista = wszystkie, a pusty tekst na liście = zgłoszenia bez tej wartości („brak”).
/// Kilka wartości jednego filtra to „albo”, a różne filtry muszą pasować naraz.
/// </summary>
public sealed record IssueFilter
{
    public const string None = "";

    public IssueTab Tab { get; init; }

    public IssueSort Sort { get; init; }

    /// <summary>Sortowanie po nagłówku kolumny zamiast <see cref="Sort"/>.</summary>
    public IssueColumn? Column { get; init; }

    public bool IsDescending { get; init; }

    /// <summary>Identyfikatory programów.</summary>
    public IReadOnlyList<string> Programs { get; init; } = [];

    public IReadOnlyList<IssueStatus> Statuses { get; init; } = [];

    public IReadOnlyList<string> Kinds { get; init; } = [];

    public IReadOnlyList<string> Areas { get; init; } = [];

    public IReadOnlyList<string> Services { get; init; } = [];

    public IReadOnlyList<string> AiModels { get; init; } = [];

    /// <summary>Zobacz <see cref="IssueItem.Author"/>.</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>Szukany tekst: numer (także z „#”) albo część tytułu lub treści.</summary>
    public string Search { get; init; } = "";

    [JsonIgnore]
    public bool IsEmpty =>
        Programs.Count + Statuses.Count + Kinds.Count + Areas.Count + Services.Count + AiModels.Count + Authors.Count + Labels.Count == 0
        && string.IsNullOrWhiteSpace(Search);

    public bool Matches(IssueItem issue) => IsIn(issue, Tab) && MatchesOutsideTab(issue);

    /// <summary>Czy zgłoszenie jest w zakładce, bez patrzenia na pozostałe filtry.</summary>
    public static bool IsIn(IssueItem issue, IssueTab tab) => tab switch
    {
        IssueTab.Open => !issue.IsClosed,
        IssueTab.Active => issue.Status is IssueStatus.InProgress or IssueStatus.ToVerify,
        _ => issue.IsClosed,
    };

    /// <summary>Wszystkie filtry oprócz zakładki; z tego są liczniki na zakładkach.</summary>
    public bool MatchesOutsideTab(IssueItem issue) =>
        (Programs.Count == 0 || Programs.Contains(issue.ProgramId))
        && (Statuses.Count == 0 || Statuses.Contains(issue.Status))
        && Has(Kinds, issue.Kind)
        && Has(Areas, issue.Area, ReportText.AreaPrefix)
        && Has(Services, issue.Service, ReportText.ServicePrefix)
        && Has(AiModels, issue.AiModel, ReportText.ModelPrefix)
        && Has(Authors, issue.Author)
        && (Labels.Count == 0 || (issue.OtherLabels.Count == 0 ? Labels.Contains(None) : issue.OtherLabels.Any(label => Has(Labels, label))))
        && IsFound(issue);

    /// <summary>Kolejność zgłoszeń; przy równych decyduje data i numer, żeby lista nie skakała.</summary>
    public static IComparer<IssueItem> Order(IssueSort sort) => Comparer<IssueItem>.Create((a, b) =>
    {
        var result = sort switch
        {
            IssueSort.Oldest => a.CreatedAt.CompareTo(b.CreatedAt),
            IssueSort.RecentlyUpdated => b.UpdatedAt.CompareTo(a.UpdatedAt),
            IssueSort.LeastRecentlyUpdated => a.UpdatedAt.CompareTo(b.UpdatedAt),
            IssueSort.MostComments => b.Comments.CompareTo(a.Comments),
            _ => 0,
        };
        return result != 0 ? result : Newest(a, b);
    });

    internal static int Newest(IssueItem a, IssueItem b)
    {
        var result = b.CreatedAt.CompareTo(a.CreatedAt);
        result = result != 0 ? result : b.Number.CompareTo(a.Number);
        return result != 0 ? result : string.CompareOrdinal(a.Repository, b.Repository);
    }

    /// <summary>Plik ustawień mógł zmienić ktoś ręcznie albo starsza wersja, więc puste miejsca znikają.</summary>
    internal IssueFilter Cleaned() => this with
    {
        Tab = Enum.IsDefined(Tab) ? Tab : IssueTab.Open,
        Sort = Enum.IsDefined(Sort) ? Sort : IssueSort.Newest,
        Column = Column is { } column && Enum.IsDefined(column) ? column : null,
        Programs = Clean(Programs),
        Statuses = [.. (Statuses ?? []).Where(Enum.IsDefined)],
        Kinds = Clean(Kinds),
        Areas = Clean(Areas),
        Services = Clean(Services),
        AiModels = Clean(AiModels),
        Authors = Clean(Authors),
        Labels = Clean(Labels),
        Search = Search ?? "",
    };

    private static IReadOnlyList<string> Clean(IReadOnlyList<string>? values) => [.. (values ?? []).Where(value => value is not null)];

    /// <param name="prefix">Dla naszych etykiet: wartość na GitHubie mogła zostać skrócona, więc porównywane są całe etykiety.</param>
    private static bool Has(IReadOnlyList<string> chosen, string? value, string? prefix = null)
    {
        if (chosen.Count == 0)
        {
            return true;
        }

        foreach (var wanted in chosen)
        {
            if (IssueItem.IsSame(wanted, value ?? None)
                || (prefix is not null && wanted.Length > 0 && !string.IsNullOrEmpty(value)
                    && IssueItem.IsSame(ReportText.Label(prefix, wanted), ReportText.Label(prefix, value))))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsFound(IssueItem issue)
    {
        var text = Search.Trim();
        if (text.Length == 0)
        {
            return true;
        }

        var number = text.StartsWith('#') ? text[1..] : text;
        return (int.TryParse(number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var wanted) && wanted == issue.Number)
            || issue.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
            || issue.Body.Contains(text, StringComparison.OrdinalIgnoreCase);
    }
}
