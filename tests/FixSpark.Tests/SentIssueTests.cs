using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>GitHub dodaje nowe zgłoszenie do listy z opóźnieniem, a osoba ma je zobaczyć od razu.</summary>
public sealed class SentIssueTests
{
    [Fact]
    public async Task Sent_issue_is_on_the_list_and_selected_before_GitHub_lists_it()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var list = desk.NewList();
        await list.StartAsync();
        desk.GitHub.HideIssues = true;

        await SendAsync(desk);
        await Desk.UntilAsync(() => list.Rows.Count == 1 && !list.IsLoading);

        Assert.Equal(list.Rows, list.SelectedRows);
        Assert.Equal(list.Rows[0], list.Details?.Row);
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.Single(list.Rows);

        // Kopia na dysku też już je ma.
        await list.CacheSaving;
        Assert.Single(new IssueCache(desk.Folder.Path).Load("ktos/repo")!.Issues);
    }

    [Fact]
    public async Task Sent_issue_stays_when_GitHub_cannot_say_whether_it_exists_and_goes_when_it_was_deleted()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var list = desk.NewList();
        await list.StartAsync();
        desk.GitHub.HideIssues = true;
        await SendAsync(desk);
        await Desk.UntilAsync(() => list.Rows.Count == 1 && !list.IsLoading);

        desk.GitHub.Before = request => request.Path.EndsWith("/issues/1", StringComparison.Ordinal) ? FakeGitHub.Reply(502, "Bad gateway") : null;
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.Single(list.Rows);

        desk.GitHub.Before = null;
        desk.GitHub.Issues.Clear();
        await list.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(list.Rows);
    }

    [Fact]
    public async Task Sent_issue_shows_up_while_the_first_loading_is_still_going_on()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("Starsze");
        using var gate = new ManualResetEventSlim();
        var list = desk.NewList(new GateHandler(desk.GitHub, request =>
        {
            if (request.RequestUri!.Query.Contains("state=all"))
            {
                gate.Wait(TimeSpan.FromSeconds(20));
            }

            return null;
        }));
        desk.GitHub.HideIssues = true;
        var starting = list.StartAsync();

        await SendAsync(desk);
        await Desk.UntilAsync(() => list.Rows.Count == 1);
        Assert.False(starting.IsCompleted);

        desk.GitHub.HideIssues = false;
        gate.Set();
        await starting;
        Assert.Equal(["#2", "#1"], list.Rows.Select(row => row.Number));
    }

    /// <summary>Wysłane w tle i takie, którego GitHub jeszcze nie umie podać: druga próba.</summary>
    [Fact]
    public async Task Issue_sent_in_the_background_does_not_take_the_selection()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("Starsze");
        await desk.Queue.AddAsync(Sample.Report() with { ProgramName = "Mój program" }, [], default);
        var list = desk.NewList();
        await list.StartAsync();
        var older = list.Rows[0];
        list.Select([older]);
        desk.GitHub.HideIssues = true;
        var tries = 0;
        desk.GitHub.Before = request => request.Path.EndsWith("/issues/2", StringComparison.Ordinal) && ++tries == 1 ? FakeGitHub.Reply(404, "Not Found") : null;
        using var stop = new CancellationTokenSource();

        var sending = desk.Sending.StartAsync(stop.Token);
        await Desk.UntilAsync(() => list.Rows.Count == 2);

        Assert.Equal([older], list.SelectedRows);
        Assert.True(tries >= 2);
        await stop.CancelAsync();
        await sending;
    }

    /// <summary>Wysyłka znajduje program także po nazwie, więc lista też.</summary>
    [Fact]
    public async Task Report_of_a_program_added_again_appears_at_once()
    {
        using var desk = new Desk(Desk.Program("nowy"));
        await desk.Ui;
        await desk.Queue.AddAsync(Sample.Report() with { ProgramId = "dawny", ProgramName = "Mój program" }, [], default);
        var list = desk.NewList();
        await list.StartAsync();
        desk.GitHub.HideIssues = true;
        using var stop = new CancellationTokenSource();

        var sending = desk.Sending.StartAsync(stop.Token);
        await Desk.UntilAsync(() => desk.Sending.Items.Any(item => item.IsDone));
        await list.RefreshAsync(whole: true);
        await Desk.UntilAsync(() => list.Rows.Count == 1);

        await stop.CancelAsync();
        await sending;
    }

    [Fact]
    public async Task Sent_issue_hidden_by_the_filters_is_announced()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var list = desk.NewList();
        await list.StartAsync();
        list.Search = "czegoś takiego nie ma";

        await SendAsync(desk);
        await Desk.UntilAsync(() => list.Message is not null);

        Assert.Contains("#1", list.Message);
        Assert.Contains("filtry", list.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(list.SelectedRows);
    }

    private static async Task SendAsync(Desk desk)
    {
        var report = await desk.TypedAsync();
        await report.SendCommand.ExecuteAsync(null);
        await Desk.UntilAsync(() => desk.Sending.Items.Any(item => item.IsDone));
    }
}
