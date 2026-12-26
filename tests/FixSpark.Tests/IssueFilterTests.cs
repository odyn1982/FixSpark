using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class IssueFilterTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private static readonly IssueItem Plain = new(
        "p1", "ktos/repo", 12, "Zła kwota ŁÓDŹ", "W treści jest FV/2026", "Błąd", "API", "Sklep", "Claude",
        IssueStatus.New, "jan", Day, Day, 0, "https://github.com/ktos/repo/issues/12", ["ważne"]);

    [Fact]
    public void Filters_combine()
    {
        var filter = new IssueFilter { Programs = ["p1", "p2"], Kinds = ["Błąd"], Areas = ["api"], Authors = ["jan"], Labels = ["inna", "ważne"] };

        Assert.True(filter.Matches(Plain));
        Assert.False(filter.Matches(Plain with { ProgramId = "p3" }));
        Assert.False(filter.Matches(Plain with { Kind = "Pomysł" }));
        Assert.False(filter.Matches(Plain with { Area = null }));
        Assert.False(filter.Matches(Plain with { Author = "ola" }));
        Assert.False(filter.Matches(Plain with { OtherLabels = [] }));
        Assert.False((filter with { Services = ["Inny"] }).Matches(Plain));
        Assert.False((filter with { Statuses = [IssueStatus.ToVerify] }).Matches(Plain));
    }

    [Fact]
    public void None_finds_issues_without_the_value()
    {
        var bare = Plain with { ProgramId = "", Kind = null, Area = null, Service = null, AiModel = null, Author = "", OtherLabels = [] };
        foreach (var filter in new IssueFilter[]
        {
            new() { Programs = [""] }, new() { Kinds = [""] }, new() { Areas = [""] }, new() { Services = [""] },
            new() { AiModels = [""] }, new() { Authors = [""] }, new() { Labels = [""] },
        })
        {
            Assert.True(filter.Matches(bare), filter.ToString());
            Assert.False(filter.Matches(Plain), filter.ToString());
        }
    }

    /// <summary>Etykieta na GitHubie ma najwyżej 50 znaków, a na liście jest pełna nazwa z ustawień.</summary>
    [Fact]
    public void Shortened_label_matches_the_whole_name()
    {
        var name = "Bardzo długa nazwa modelu, której GitHub nie zmieści w etykiecie";
        var cut = ReportText.Label("model", name)["model: ".Length..];

        Assert.True(new IssueFilter { AiModels = [name] }.Matches(Plain with { AiModel = cut }));
        Assert.True(new IssueFilter { AiModels = [cut] }.Matches(Plain with { AiModel = name }));
    }

    [Fact]
    public void Active_tab_holds_in_progress_and_to_verify()
    {
        var active = new IssueFilter { Tab = IssueTab.Active };
        var open = new IssueFilter { Tab = IssueTab.Open };
        var closed = new IssueFilter { Tab = IssueTab.Closed };

        Assert.Equal([IssueStatus.InProgress, IssueStatus.ToVerify], IssueStatuses.All.Where(status => active.Matches(Plain with { Status = status })));
        Assert.Equal([IssueStatus.New, IssueStatus.InProgress, IssueStatus.ToVerify], IssueStatuses.All.Where(status => open.Matches(Plain with { Status = status })));
        Assert.Equal([IssueStatus.Done, IssueStatus.Rejected], IssueStatuses.All.Where(status => closed.Matches(Plain with { Status = status })));
    }

    [Theory]
    [InlineData("12", true)]
    [InlineData("#12", true)]
    [InlineData("1", false)]
    [InlineData("łódź", true)]
    [InlineData(" fv/2026 ", true)]
    [InlineData("2026", true)]
    [InlineData("nie ma", false)]
    [InlineData("  ", true)]
    public void Search_finds_number_title_and_body(string text, bool isFound) =>
        Assert.Equal(isFound, new IssueFilter { Search = text }.Matches(Plain));

    [Theory]
    [InlineData(IssueSort.Newest, "3,2,1")]
    [InlineData(IssueSort.Oldest, "1,2,3")]
    [InlineData(IssueSort.RecentlyUpdated, "2,3,1")]
    [InlineData(IssueSort.LeastRecentlyUpdated, "1,3,2")]
    [InlineData(IssueSort.MostComments, "1,3,2")]
    public void Sorting_matches_its_name(IssueSort sort, string expected)
    {
        IssueItem[] issues =
        [
            Plain with { Number = 1, CreatedAt = Day, UpdatedAt = Day, Comments = 5 },
            Plain with { Number = 2, CreatedAt = Day.AddHours(1), UpdatedAt = Day.AddHours(9), Comments = 0 },
            Plain with { Number = 3, CreatedAt = Day.AddHours(2), UpdatedAt = Day.AddHours(3), Comments = 0 },
        ];

        Assert.Equal(expected, string.Join(',', issues.Order(IssueFilter.Order(sort)).Select(issue => issue.Number)));
    }
}
