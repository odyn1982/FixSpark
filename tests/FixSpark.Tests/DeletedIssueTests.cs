using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Zgłoszenie usunięte na GitHubie ma zniknąć z listy, a to, które istnieje, ma na niej zostać.</summary>
public sealed class DeletedIssueTests
{
    [Fact]
    public async Task Refresh_drops_a_deleted_issue_everywhere()
    {
        using var desk = new Desk(Desk.Program());
        var (list, gone) = await StartedAsync(desk);
        list.Select([list.Rows[0]]);
        desk.GitHub.Issues.Remove(gone);

        await list.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["#1"], list.Rows.Select(row => row.Number));
        Assert.Null(list.Details);
        Assert.False(list.HasSelection);
        await list.CacheSaving;
        Assert.Single(new IssueCache(desk.Folder.Path).Load("ktos/repo")!.Issues);
    }

    [Fact]
    public async Task Start_and_the_five_minute_refresh_drop_it_too()
    {
        using var desk = new Desk(Desk.Program());
        var (list, gone) = await StartedAsync(desk);
        await list.CacheSaving;
        desk.GitHub.Issues.Remove(gone);

        desk.Time.Now += TimeSpan.FromMinutes(5);
        await list.RefreshAsync();
        var next = desk.NewList();
        await next.StartAsync();

        Assert.Single(list.Rows);
        Assert.Single(next.Rows);
    }

    /// <summary>Lista z GitHuba bywa spóźniona albo niepełna, więc o brakujące FixSpark pyta jeszcze po numerze.</summary>
    [Fact]
    public async Task Issue_missing_on_the_list_but_alive_stays()
    {
        using var desk = new Desk(Desk.Program());
        var (list, _) = await StartedAsync(desk);
        desk.GitHub.HideIssues = true;

        await list.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, list.Rows.Count);
    }

    [Fact]
    public async Task Incomplete_answer_does_not_clear_a_long_list_and_a_real_clean_up_does()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        for (var i = 0; i < 40; i++)
        {
            desk.GitHub.Add("a" + i);
        }

        var list = desk.NewList();
        await list.StartAsync();
        desk.GitHub.HideIssues = true;
        var before = desk.GitHub.Requests.Count;
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(40, list.Rows.Count);
        Assert.True(desk.GitHub.Requests.Count - before < 15);

        desk.GitHub.Issues.Clear();
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(list.Rows);
    }

    /// <summary>Jedno świeżo wysłane, którego lista z GitHuba jeszcze nie pokazuje, nie zatrzymuje sprawdzania usuniętych.</summary>
    [Fact]
    public async Task Many_deleted_issues_go_away_at_once_next_to_a_fresh_one()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        for (var i = 0; i < 20; i++)
        {
            desk.GitHub.Add("a" + i);
        }

        var list = desk.NewList();
        await list.StartAsync();
        var fresh = desk.GitHub.Issues[^1];
        for (var i = 0; i < 15; i++)
        {
            desk.GitHub.Issues.RemoveAt(2);
        }

        desk.GitHub.Before = request => request.Path.EndsWith("/issues", StringComparison.Ordinal) && request.Method == "GET"
            ? FakeGitHub.Json(200, new JsonArray([.. desk.GitHub.Issues.Where(issue => issue != fresh).Select(issue => issue.DeepClone())])) : null;
        await list.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["#20", "#19", "#18", "#2", "#1"], list.Rows.Select(row => row.Number));
    }

    [Theory]
    [InlineData("status")]
    [InlineData("odpowiedź")]
    [InlineData("prompt")]
    public async Task Action_on_a_deleted_issue_says_so_and_drops_it(string action)
    {
        using var desk = new Desk(Desk.Program());
        var (list, gone) = await StartedAsync(desk);
        list.Select([list.Rows[0]]);
        desk.GitHub.Issues.Remove(gone);

        string? message;
        if (action == "status")
        {
            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)list.StatusMenu.Choices.First(choice => choice.Name == "W trakcie").Command).ExecuteAsync(null);
            message = list.Message;
        }
        else if (action == "prompt")
        {
            await list.PromptCommand.ExecuteAsync(null);
            message = list.Message;
            Assert.Null(desk.Dialogs.Prompt);
        }
        else
        {
            var details = list.Details!;
            details.ReplyText = "Tekst";
            await details.SendReplyCommand.ExecuteAsync(null);
            message = details.ReplyProblem;
            Assert.Equal("Tekst", details.ReplyText);
        }

        Assert.Contains("usunięte na GitHubie", message);
        await Desk.UntilAsync(() => list.Rows.Count == 1);
        Assert.Equal(["#1"], list.Rows.Select(row => row.Number));
        Assert.Empty(desk.GitHub.Writes);
    }

    [Fact]
    public async Task Started_reply_to_a_deleted_issue_stays_and_is_announced()
    {
        using var desk = new Desk(Desk.Program());
        var (list, gone) = await StartedAsync(desk);
        var (deleted, other) = (list.Rows[0], list.Rows[1]);
        list.Select([deleted]);
        list.Details!.ReplyText = "Zaczęty tekst";
        list.Select([other]);
        desk.GitHub.Issues.Remove(gone);

        await list.RefreshCommand.ExecuteAsync(null);

        Assert.Contains("#2", list.Message);
        Assert.Contains("odpowied", list.Message);
        Assert.Equal(deleted, list.Details?.Row);
        Assert.Equal("Zaczęty tekst", list.Details!.ReplyText);
        Assert.Empty(list.SelectedRows);

        // Po wyborze innego zgłoszenia i odznaczeniu tekst nadal jest osiągalny.
        list.Select([other]);
        list.Select([]);
        Assert.Equal(deleted, list.Details?.Row);

        // Bez tekstu nie ma czego pokazywać.
        list.Details!.ReplyText = "";
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.Null(list.Details);
    }

    [Fact]
    public async Task Message_about_a_deleted_issue_goes_away_with_the_reply()
    {
        using var desk = new Desk(Desk.Program());
        var (list, gone) = await StartedAsync(desk);
        list.Select([list.Rows[0]]);
        list.Details!.ReplyText = "Zaczęty tekst";
        desk.GitHub.Issues.Remove(gone);
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.Contains("#2", list.Message);

        desk.Dialogs.Answers.Enqueue("Pisz dalej");
        list.Details!.CancelReplyCommand.Execute(null);
        Assert.NotNull(list.Message);
        desk.Dialogs.Answers.Enqueue("Usuń odpowiedź");
        list.Details!.CancelReplyCommand.Execute(null);

        Assert.Null(list.Message);
        Assert.Null(list.Details);
    }

    [Fact]
    public async Task Long_list_asks_every_five_minutes_only_for_changes()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        for (var i = 0; i < 301; i++)
        {
            desk.GitHub.Add("a" + i);
        }

        var list = desk.NewList();
        await list.StartAsync();
        await list.RefreshAsync();
        Assert.Contains("since", desk.GitHub.Requests.Last(request => request.Query.Contains("state=all")).Query);
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.DoesNotContain("since", desk.GitHub.Requests.Last(request => request.Query.Contains("state=all")).Query);
    }

    private static async Task<(IssueListViewModel List, JsonObject Newest)> StartedAsync(Desk desk)
    {
        await desk.Ui;
        desk.GitHub.Add("zostaje");
        var newest = desk.GitHub.Add("znika");
        var list = desk.NewList();
        await list.StartAsync();
        return (list, newest);
    }
}
