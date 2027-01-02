using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Które zgłoszenia są nowe i kiedy o nich mówić.</summary>
public sealed class NewIssueTests : IDisposable
{
    private readonly Desk _desk = new(Desk.Program());
    private readonly List<string> _told = [];

    public void Dispose() => _desk.Dispose();

    [Fact]
    public async Task Only_issues_which_came_after_the_first_loading_are_new()
    {
        await _desk.Ui;
        _desk.GitHub.Add("Stare");
        var list = await Start();
        Assert.Empty(_told);

        _desk.GitHub.Add("Nowe");
        _desk.GitHub.Add("Nowsze");
        await list.RefreshAsync(whole: false);
        Assert.Equal(["Nowsze", "Nowe"], _told);

        await list.RefreshAsync(whole: true);
        Assert.Equal(2, _told.Count);
    }

    [Fact]
    public async Task First_issue_of_an_empty_repository_is_new()
    {
        await _desk.Ui;
        var list = await Start();

        _desk.GitHub.Add("Pierwsze");
        await list.RefreshAsync(whole: true);

        Assert.Equal(["Pierwsze"], _told);
    }

    [Fact]
    public async Task Issues_from_the_time_when_the_program_was_off_are_told_once()
    {
        await _desk.Ui;
        _desk.GitHub.Add("Stare");
        await Stop(await Start());

        _desk.GitHub.Add("W nocy");
        await Stop(await Start());
        Assert.Equal(["W nocy"], _told);

        await Start();
        Assert.Single(_told);
    }

    /// <summary>Karta mogła czekać na koniec prezentacji, a program został w tym czasie zamknięty.</summary>
    [Fact]
    public async Task Issue_not_shown_yet_is_told_after_a_restart()
    {
        await _desk.Ui;
        await Stop(await Start(marks: false));
        _desk.GitHub.Add("Nowe");
        await Stop(await Start(marks: false));
        Assert.Equal(["Nowe"], _told);

        await Stop(await Start());
        Assert.Equal(["Nowe", "Nowe"], _told);

        await Start();
        Assert.Equal(2, _told.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closed_reopened_and_deleted_issues_are_not_new(bool isDeleted)
    {
        await _desk.Ui;
        var list = await Start();
        var issue = _desk.GitHub.Add("Zamknięte od razu");
        issue["state"] = "closed";
        await list.RefreshAsync(whole: true);

        if (isDeleted)
        {
            _desk.GitHub.Issues.Clear();
            await list.RefreshAsync(whole: true);
            Assert.Empty(list.Rows);
            _desk.GitHub.Issues.Add(issue);
        }

        issue["state"] = "open";
        issue["state_reason"] = "reopened";
        await list.RefreshAsync(whole: true);

        Assert.Single(list.Rows);
        Assert.Empty(_told);
    }

    /// <summary>GitHub potrafi pokazać na liście późniejsze zgłoszenie przed wcześniejszym, a numery pull requestów nigdy na nią nie trafiają.</summary>
    [Fact]
    public async Task Late_issue_with_a_lower_number_is_new()
    {
        await _desk.Ui;
        _desk.GitHub.Add("Stare");
        var list = await Start();
        var late = _desk.GitHub.Add("Spóźnione");
        _desk.GitHub.Add("Zmiana kodu")["pull_request"] = new JsonObject { ["url"] = "x" };
        _desk.GitHub.Add("Wcześniejsze");
        _desk.GitHub.Issues.Remove(late);
        await list.RefreshAsync(whole: true);
        Assert.Equal(["Wcześniejsze"], _told);

        _desk.GitHub.Issues.Add(late);
        await list.RefreshAsync(whole: true);
        await list.RefreshAsync(whole: true);

        Assert.Equal(["Wcześniejsze", "Spóźnione"], _told);
    }

    [Fact]
    public async Task Own_report_is_not_new()
    {
        await _desk.Ui;
        var list = await Start();
        var report = await _desk.TypedAsync();

        await report.SendCommand.ExecuteAsync(null);
        await Desk.UntilAsync(() => list.Rows.Count == 1);
        await list.RefreshAsync(whole: true);
        await Stop(list);
        await Start();

        Assert.Empty(_told);
    }

    [Fact]
    public async Task Own_report_is_not_new_when_the_program_closes_right_after_sending()
    {
        await _desk.Ui;
        var list = await Start();
        _desk.GitHub.Before = request => request.Query.Contains("state=all") ? FakeGitHub.Reply(502, "x") : null;
        var report = await _desk.TypedAsync();
        await report.SendCommand.ExecuteAsync(null);
        await Desk.UntilAsync(() => list.Rows.Count == 1);
        await Stop(list);
        _desk.GitHub.Before = null;

        await Start();

        Assert.Empty(_told);
    }

    /// <summary>Zgłoszenie wysłane z otwartego okna, gdy lista była już zamknięta.</summary>
    [Fact]
    public async Task Own_report_sent_without_the_list_is_not_new_after_a_restart()
    {
        await _desk.Ui;
        var list = await Start();
        Assert.True(await list.CloseAsync());
        var report = await _desk.TypedAsync();
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Single(_desk.GitHub.Issues);
        _desk.GitHub.Add("Cudze");
        _desk.Restart();

        await Start();

        Assert.Equal(["Cudze"], _told);
    }

    /// <summary>W innym obserwowanym repozytorium ma nowy numer, więc poznać je można tylko po znaku.</summary>
    [Fact]
    public async Task Own_report_transferred_on_GitHub_is_not_new()
    {
        await _desk.Ui;
        await _desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(), Desk.Program("p2", "Drugi") with { IssuesRepository = "ktos/pliki" }] });
        var list = await Start();
        var report = await _desk.TypedAsync();
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        await Desk.UntilAsync(() => list.Rows.Count == 1);
        await Stop(list);
        var body = (string)Assert.Single(_desk.GitHub.Issues)["body"]!;
        _desk.GitHub.Issues.Clear();
        _desk.GitHub.Add("Cudze", repository: "ktos/pliki");
        _desk.GitHub.Add("Moje", body, repository: "ktos/pliki");

        await Start();

        Assert.Equal(["Cudze"], _told);
    }

    /// <summary>Program zginął po utworzeniu Issue, a przed odpowiedzią GitHuba.</summary>
    [Fact]
    public async Task Own_report_is_remembered_before_it_goes_out()
    {
        await _desk.Ui;
        var known = false;
        _desk.GitHub.Before = request =>
        {
            known |= request.Method == "POST" && !new NewIssueWatch(_desk.Folder.Path).AddOwn(_desk.Queue.Waiting()[0].Report.Id);
            return null;
        };
        var report = await _desk.TypedAsync();
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.True(known);
    }

    [Fact]
    public void Memory_of_own_reports_has_a_limit_and_an_older_state_does_not_replace_a_newer()
    {
        var watch = new NewIssueWatch(_desk.Folder.Path);
        for (var number = 0; number < NewIssueWatch.MaxOwn; number++)
        {
            Assert.True(watch.AddOwn("a" + number));
        }

        var older = watch.Save();
        Assert.True(watch.AddOwn("nowe"));
        watch.Save()();
        older();

        var saved = new NewIssueWatch(_desk.Folder.Path);
        Assert.False(saved.AddOwn("nowe"));
        Assert.False(saved.AddOwn("a1"));
        Assert.True(saved.AddOwn("a0"));
        Assert.True(new FileInfo(StateFile).Length < 20_000);
    }

    /// <summary>Issue powstało, ale odpowiedź GitHuba jeszcze nie dotarła albo zginęła.</summary>
    [Fact]
    public async Task Own_report_seen_before_its_answer_is_not_new()
    {
        await _desk.Ui;
        var list = await Start();
        _desk.GitHub.After = request =>
        {
            if (request.Method == "POST" && request.Path.EndsWith("/issues", StringComparison.Ordinal))
            {
                throw new HttpRequestException("zerwane");
            }
        };
        var report = await _desk.TypedAsync();
        await report.SendCommand.ExecuteAsync(null);
        await Desk.UntilAsync(() => _desk.GitHub.Issues.Count == 1 && !_desk.Sending.Items.Any(item => item.IsWorking));

        await list.RefreshAsync(whole: true);

        Assert.Single(list.Rows);
        Assert.Empty(_told);
    }

    [Fact]
    public async Task Added_program_starts_without_news()
    {
        await _desk.Ui;
        _desk.GitHub.Add("Cudze", repository: "ktos/pliki");
        var list = await Start();
        var (one, two) = (_desk.Settings.Current.Programs[0], Desk.Program("p2", "Drugi") with { IssuesRepository = "ktos/pliki" });

        await _desk.Settings.UpdateAsync(config => config with { Programs = [one, two] });
        await list.RefreshAsync(whole: true);
        Assert.Single(list.Rows);
        Assert.Empty(_told);

        // Usunięty i dodany ponownie też zaczyna od nowa.
        await _desk.Settings.UpdateAsync(config => config with { Programs = [one] });
        await list.RefreshAsync(whole: true);
        _desk.GitHub.Add("W przerwie", repository: "ktos/pliki");
        await _desk.Settings.UpdateAsync(config => config with { Programs = [one, two] });
        await list.RefreshAsync(whole: true);
        Assert.Equal(2, list.Rows.Count);
        Assert.Empty(_told);
    }

    /// <summary>Wersja 1.0 zostawiła listę na dysku, więc wiadomo, co osoba już widziała.</summary>
    [Fact]
    public async Task After_an_update_the_saved_list_says_what_is_known()
    {
        await _desk.Ui;
        _desk.GitHub.Add("Stare");
        await Stop(await Start());
        File.Delete(StateFile);
        _desk.GitHub.Add("Nowe");

        await Start();

        Assert.Equal(["Nowe"], _told);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"Repositories":null,"Own":[]}""")]
    [InlineData("""{"Repositories":{"ktos/repo":null},"Own":[]}""")]
    [InlineData("""{"Repositories":{"ktos/repo":{"Highest":0}},"Own":[]}""")]
    public async Task Damaged_memory_does_not_flood_the_person(string text)
    {
        await _desk.Ui;
        _desk.GitHub.Add("Stare");
        await Stop(await Start());
        File.WriteAllText(StateFile, text);

        await Start();

        Assert.Empty(_told);
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData(1, 1)]
    [InlineData(30, 30)]
    [InlineData(0, 5)]
    [InlineData(-3, 5)]
    [InlineData(7, 5)]
    public void Only_listed_intervals_are_accepted(int? saved, int expected)
    {
        var path = _desk.Folder.File("ustawienia.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["RefreshMinutes"] = saved;
        File.WriteAllText(path, json.ToJsonString());

        Assert.Equal(expected, _desk.Store.Load().RefreshMinutes);
        Assert.True(_desk.Store.Load().Notify);
    }

    [Fact]
    public async Task Chosen_interval_works_at_once()
    {
        await _desk.Ui;
        foreach (var minutes in AppConfig.RefreshChoices)
        {
            _desk.Time.Endless.Add(TimeSpan.FromMinutes(minutes));
        }

        var list = await Start();
        using var stop = new CancellationTokenSource();
        var refreshing = list.KeepRefreshingAsync(stop.Token);
        Assert.Equal(TimeSpan.FromMinutes(5), _desk.Time.Waits[^1]);

        await _desk.Settings.UpdateAsync(config => config with { RefreshMinutes = 1 });
        await Desk.UntilAsync(() => _desk.Time.Waits[^1] == TimeSpan.FromMinutes(1));

        Assert.Equal(1, _desk.Store.Load().RefreshMinutes);
        await stop.CancelAsync();
        await refreshing;
    }

    /// <summary>Co minutę wystarczy jedno krótkie zapytanie; całość co 5 minut, żeby znikały usunięte.</summary>
    [Fact]
    public async Task Frequent_refreshing_asks_only_for_changes()
    {
        await _desk.Ui;
        _desk.GitHub.Add("a");
        var list = await Start();
        for (var minute = 1; minute <= 10; minute++)
        {
            _desk.GitHub.Now = _desk.Time.Now += TimeSpan.FromMinutes(1);
            _desk.GitHub.Requests.Clear();
            await list.RefreshAsync(whole: false);

            var isWhole = minute % 5 == 0;
            Assert.Equal(!isWhole, _desk.GitHub.Requests.Count == 1 && _desk.GitHub.Requests[0].Query.Contains("&since="));
        }
        await list.CacheSaving;
    }

    private string StateFile => _desk.Folder.File("powiadomienia.json");

    private async Task<IssueListViewModel> Start(bool marks = true)
    {
        var list = _desk.NewList();
        list.Arrived += rows =>
        {
            _told.AddRange(rows.Select(row => row.Title));
            if (marks)
            {
                list.MarkShown(rows);
            }
        };
        await list.StartAsync();
        await list.CacheSaving;
        return list;
    }

    /// <summary>Koniec programu. Następny start czyta z dysku.</summary>
    private async Task Stop(IssueListViewModel list)
    {
        Assert.True(await list.CloseAsync());
        _desk.Restart();
    }
}
