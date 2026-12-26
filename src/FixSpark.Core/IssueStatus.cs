namespace FixSpark.Core;

/// <summary>Status zgłoszenia. FixSpark go nie przechowuje: wynika ze stanu i etykiet na GitHubie.</summary>
public enum IssueStatus
{
    New,
    InProgress,
    ToVerify,
    Done,
    Rejected,
}

/// <summary>Nazwy statusów i to, czym są na GitHubie.</summary>
public static class IssueStatuses
{
    internal const string Prefix = "status";

    public static IReadOnlyList<IssueStatus> All { get; } = Enum.GetValues<IssueStatus>();

    public static string Name(IssueStatus status) => status switch
    {
        IssueStatus.New => "Nowe",
        IssueStatus.InProgress => "W trakcie",
        IssueStatus.ToVerify => "Do sprawdzenia",
        IssueStatus.Done => "Zrobione",
        _ => "Odrzucone",
    };

    public static bool IsClosed(IssueStatus status) => status is IssueStatus.Done or IssueStatus.Rejected;

    /// <summary>Etykieta statusu albo null, gdy status jej nie ma.</summary>
    internal static string? Label(IssueStatus status) => status switch
    {
        IssueStatus.InProgress => Prefix + ": w trakcie",
        IssueStatus.ToVerify => Prefix + ": do sprawdzenia",
        _ => null,
    };

    /// <summary>Czy to jedna z dwóch etykiet FixSparka. Inne „status: …” ktoś zrobił ręcznie, więc zostają.</summary>
    internal static bool IsOwn(string label) => All.Any(status => Label(status) is { } own && IssueItem.IsSame(own, label));

    internal static IssueStatus Read(IssueData issue)
    {
        if (issue.IsClosed)
        {
            // Zamknięte bez powodu to starsze zgłoszenia sprzed wprowadzenia powodów.
            return issue.StateReason is "not_planned" or "duplicate" ? IssueStatus.Rejected : IssueStatus.Done;
        }

        // Przy dwóch etykietach naraz liczy się dalszy etap.
        return Has(IssueStatus.ToVerify) ? IssueStatus.ToVerify : Has(IssueStatus.InProgress) ? IssueStatus.InProgress : IssueStatus.New;

        bool Has(IssueStatus status) => issue.Labels.Contains(Label(status), StringComparer.OrdinalIgnoreCase);
    }
}
