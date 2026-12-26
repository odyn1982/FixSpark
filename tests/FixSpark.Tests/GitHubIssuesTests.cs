using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class GitHubIssuesTests
{
    private static readonly string[] OwnLabels = ["dotyczy: API", "serwis: Sklep", "model: Claude"];

    private readonly FakeGitHub _gitHub = new();
    private readonly ManualTime _time = new();
    private AppConfig _config = AppConfig.Default with { Programs = [Desk.Program()] };

    private GitHubClient Client => field ??= new GitHubClient(new HttpClient(_gitHub), _time);

    private GitHubIssues Issues => field ??= new GitHubIssues(Client, () => _config, _time);

    [Fact]
    public async Task Pull_requests_are_not_issues()
    {
        _gitHub.Add("Zgłoszenie");
        _gitHub.Add("Zmiana kodu")["pull_request"] = new JsonObject { ["url"] = "x" };

        Assert.Equal("Zgłoszenie", Assert.Single((await Load()).Issues).Title);
    }

    [Fact]
    public async Task All_pages_are_read()
    {
        for (var i = 0; i < 230; i++)
        {
            _gitHub.Add("Zgłoszenie " + i);
        }

        var batch = await Load();

        Assert.Equal(Enumerable.Range(1, 230), batch.Issues.Select(issue => issue.Number).Order());
        Assert.Contains("state=all", _gitHub.Sent("GET", "/issues").First().Query);
        Assert.Contains("per_page=100", _gitHub.Sent("GET", "/issues").First().Query);
        Assert.Equal(_gitHub.Now, batch.ServerTime);
    }

    [Fact]
    public async Task Link_to_the_next_page_is_followed_with_the_token()
    {
        _gitHub.Before = request =>
        {
            if (!request.Path.EndsWith("/issues", StringComparison.Ordinal))
            {
                return null;
            }

            var isSecond = request.Query.Contains("page=2", StringComparison.Ordinal);
            var response = FakeGitHub.Json(200, new JsonArray(Issue(isSecond ? 2 : 1)));
            if (!isSecond)
            {
                response.Headers.Add("Link", "<https://api.github.com/repos/ktos/repo/issues?page=2>; rel=\"next\"");
            }

            return response;
        };

        Assert.Equal(2, (await Load()).Issues.Count);
        Assert.All(_gitHub.Requests, request => Assert.Equal(Sample.Token, request.Token));
    }

    [Fact]
    public async Task Refresh_reads_only_what_changed()
    {
        _gitHub.Add("Stare")["updated_at"] = _gitHub.Now.AddDays(-2);
        _gitHub.Add("Zmienione");

        var batch = await Issues.LoadAsync(Desk.Program(), _gitHub.Now.AddMinutes(-5), default);

        Assert.Equal("Zmienione", Assert.Single(batch.Issues).Title);
        Assert.Contains("since=2026-12-26T14:05:00Z", _gitHub.Requests[0].Query);
    }

    [Theory]
    [InlineData(IssueStatus.New, "open", null, null)]
    [InlineData(IssueStatus.InProgress, "open", null, "status: w trakcie")]
    [InlineData(IssueStatus.ToVerify, "open", null, "status: do sprawdzenia")]
    [InlineData(IssueStatus.Done, "closed", "completed", null)]
    [InlineData(IssueStatus.Rejected, "closed", "not_planned", null)]
    public async Task Statuses_map_both_ways(IssueStatus status, string state, string? reason, string? label)
    {
        // Z każdego innego statusu na ten.
        foreach (var other in IssueStatuses.All.Where(other => other != status))
        {
            _gitHub.Issues.Clear();
            var issue = _gitHub.Add("x");
            await Issues.SetStatusAsync(await Only(), other, default);

            var changed = await Issues.SetStatusAsync(await Only(), status, default);

            Assert.Equal(state, (string?)issue["state"]);
            Assert.Equal(label is null ? [] : [label], FakeGitHub.LabelsOf(issue));
            if (reason is not null)
            {
                Assert.Equal(reason, (string?)issue["state_reason"]);
            }

            Assert.Equal(status, IssueItem.From(changed, _config).Status);
            Assert.Equal(status, (await Only()).Status);
        }
    }

    [Theory]
    [InlineData("duplicate", IssueStatus.Rejected)]
    [InlineData(null, IssueStatus.Done)]
    public async Task Closed_on_github_is_recognised(string? reason, IssueStatus status)
    {
        var issue = _gitHub.Add("x");
        issue["state"] = "closed";
        issue["state_reason"] = reason;

        Assert.Equal(status, (await Only()).Status);
    }

    [Fact]
    public async Task Setting_a_status_changes_only_the_status_label()
    {
        var issue = _gitHub.Add("x", labels: [.. OwnLabels, "ważne", "status: w trakcie"]);

        await Issues.SetStatusAsync(await Only(), IssueStatus.ToVerify, default);

        Assert.Equal([.. OwnLabels, "ważne", "status: do sprawdzenia"], FakeGitHub.LabelsOf(issue));
        Assert.DoesNotContain(_gitHub.Requests, request => request.Method == "PUT");
        Assert.Empty(_gitHub.Sent("PATCH", ""));
    }

    /// <summary>Takiej etykiety FixSpark nie zakłada, więc zmiana statusu jej nie rusza, a osoba ją widzi.</summary>
    [Theory]
    [InlineData(IssueStatus.New, null)]
    [InlineData(IssueStatus.ToVerify, "status: do sprawdzenia")]
    [InlineData(IssueStatus.Done, null)]
    public async Task Status_label_made_by_hand_stays_and_is_shown(IssueStatus status, string? label)
    {
        var issue = _gitHub.Add("x", labels: ["status: blocked", "Status: W Trakcie", "status:w trakcie"]);
        var seen = await Only();
        Assert.Equal(["status: blocked", "status:w trakcie"], seen.OtherLabels);

        await Issues.SetStatusAsync(seen, status, default);

        Assert.Equal(["status: blocked", "status:w trakcie", .. label is null ? Array.Empty<string>() : [label]], FakeGitHub.LabelsOf(issue));
    }

    [Theory]
    [InlineData("model", "Claude", "GPT")]
    [InlineData("dotyczy", "API", "Faktury")]
    [InlineData("serwis", "Sklep", "Magazyn")]
    public async Task Second_label_made_by_hand_is_not_removed_with_the_shown_one(string prefix, string first, string next)
    {
        _config = _config with { Programs = [Desk.Program() with { Areas = ["API", "Faktury"], Services = ["Sklep", "Magazyn"] }] };
        var issue = _gitHub.Add("x", labels: [$"{prefix}: ręczna", $"{prefix}: {first}"]);
        Assert.Equal([$"{prefix}: ręczna"], (await Only()).OtherLabels);

        await Issues.SetLabelAsync(await Only(), prefix, next, default);

        Assert.Equal([$"{prefix}: ręczna", $"{prefix}: {next}"], FakeGitHub.LabelsOf(issue));
        Assert.Equal([$"{prefix}: ręczna"], (await Only()).OtherLabels);

        // Dopiero sama jest pokazana jako wartość, więc wybór innej ją zastępuje.
        await Issues.SetLabelAsync(await Only(), prefix, null, default);
        Assert.Equal([$"{prefix}: ręczna"], FakeGitHub.LabelsOf(issue));
        Assert.Empty((await Only()).OtherLabels);
        await Issues.SetLabelAsync(await Only(), prefix, first, default);
        Assert.Equal([$"{prefix}: {first}"], FakeGitHub.LabelsOf(issue));
    }

    /// <summary>Ktoś dodał ją na GitHubie już po wczytaniu listy, więc osoba w FixSparku jej nie widziała.</summary>
    [Fact]
    public async Task Label_that_was_not_seen_is_not_removed()
    {
        var issue = _gitHub.Add("x", labels: ["model:v1"]);
        var seen = await Only();
        Assert.Equal("v1", seen.AiModel);
        ((JsonArray)issue["labels"]!).Add(Label("model: v2"));

        await Issues.SetLabelAsync(seen, "model", "GPT", default);

        Assert.Equal(["model: v2", "model: GPT"], FakeGitHub.LabelsOf(issue));
    }

    [Fact]
    public async Task Reopening_restores_an_open_status()
    {
        var issue = _gitHub.Add("x");
        issue["state"] = "closed";
        issue["state_reason"] = "completed";

        var changed = await Issues.SetStatusAsync(await Only(), IssueStatus.InProgress, default);

        Assert.Equal("reopened", (string?)Assert.Single(_gitHub.Sent("PATCH", "")).Json["state_reason"]);
        Assert.Equal(IssueStatus.InProgress, IssueItem.From(changed, _config).Status);
        Assert.Equal("open", (string?)issue["state"]);
    }

    [Fact]
    public async Task Issue_changed_on_github_keeps_its_new_labels()
    {
        var issue = _gitHub.Add("x", labels: ["status: w trakcie"]);
        var seen = await Only();
        issue["title"] = "Nowy tytuł";
        issue["labels"] = new JsonArray(Label("status: do sprawdzenia"), Label("pilne"));

        var changed = await Issues.SetStatusAsync(seen, IssueStatus.New, default);

        Assert.Equal(["pilne"], FakeGitHub.LabelsOf(issue));
        Assert.Equal(["pilne"], changed.Labels);
        Assert.Equal("Nowy tytuł", changed.Title);
    }

    [Fact]
    public async Task Label_removed_meanwhile_is_not_an_error()
    {
        _gitHub.Add("x", labels: ["status: w trakcie"]);
        _gitHub.Before = request => request.Method == "DELETE" ? FakeGitHub.Reply(404, "Label does not exist") : null;

        Assert.Empty((await Issues.SetStatusAsync(await Only(), IssueStatus.New, default)).Labels);
    }

    [Fact]
    public async Task Half_done_change_says_so_and_shows_what_github_has()
    {
        _gitHub.Add("x", labels: ["status: w trakcie"]);
        var issue = await Only();
        _gitHub.Before = request => request.Method == "DELETE" ? FakeGitHub.Reply(403, "Resource not accessible") : null;

        var error = await Assert.ThrowsAsync<IssueChangeException>(() => Issues.SetStatusAsync(issue, IssueStatus.ToVerify, default));

        Assert.Contains("częściowo", error.Message);
        Assert.Contains("Issues – Read and write", error.Message);
        Assert.Equal(["status: w trakcie", "status: do sprawdzenia"], error.Current!.Labels);
    }

    [Fact]
    public async Task Lost_answer_says_that_the_result_is_unknown()
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.After = request => _ = request.Method == "POST" ? throw new HttpRequestException("x") : 0;

        var error = await Assert.ThrowsAsync<IssueChangeException>(() => Issues.SetStatusAsync(issue, IssueStatus.InProgress, default));

        Assert.Contains("Nie wiadomo", error.Message);
    }

    [Fact]
    public async Task Request_timeout_at_github_says_that_the_result_is_unknown()
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(408, "x") : null;

        var error = await Assert.ThrowsAsync<IssueChangeException>(() => Issues.SetStatusAsync(issue, IssueStatus.InProgress, default));

        Assert.Contains("Nie wiadomo", error.Message);
    }

    /// <summary>GitHub przeniósł zgłoszenie do innego repozytorium: zmiana nie może trafić w cudze.</summary>
    [Fact]
    public async Task Transferred_issue_is_not_changed()
    {
        var issue = _gitHub.Add("x");
        var seen = await Only();
        issue["html_url"] = "https://github.com/ktos/inne/issues/9";

        await Assert.ThrowsAsync<IssueChangeException>(() => Issues.SetStatusAsync(seen, IssueStatus.Done, default));

        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Two_programs_in_one_repository_are_split_by_their_label()
    {
        var name = "Drugi program o nazwie dłuższej niż pięćdziesiąt znaków";
        _config = _config with { Programs = [Desk.Program(), Desk.Program("p2", name)] };
        _gitHub.Add("a", labels: ["program: mój program"]);
        _gitHub.Add("b", labels: [ReportText.Label("program", name), "pilne"]);
        _gitHub.Add("c");
        _gitHub.Add("d", labels: ["program: Usunięty"]);

        var issues = (await Load()).Issues.Select(issue => IssueItem.From(issue, _config)).OrderBy(issue => issue.Title).ToList();

        Assert.Equal(["p1", "p2", "", ""], issues.Select(issue => issue.ProgramId));
        Assert.Equal(["pilne"], issues[1].OtherLabels);
        Assert.Equal(["program: Usunięty"], issues[3].OtherLabels);
    }

    [Fact]
    public async Task Issue_added_on_github_without_labels_is_listed()
    {
        var added = _gitHub.Add("Z przeglądarki", body: null);
        added["user"] = null;

        var issue = await Only();

        Assert.Equal(("p1", "Z przeglądarki", "", ""), (issue.ProgramId, issue.Title, issue.Body, issue.Author));
        Assert.Equal((null, null, null, null), (issue.Kind, issue.Area, issue.Service, issue.AiModel));
        Assert.Equal(IssueStatus.New, issue.Status);
    }

    [Theory]
    [InlineData("Bug", null, "Błąd")]
    [InlineData(null, "bug", "Błąd")]
    [InlineData("Feature", null, "Pomysł")]
    [InlineData(null, "Enhancement", "Pomysł")]
    [InlineData("Task", null, "Zadanie")]
    [InlineData("Bug", "bug", "Błąd")]
    [InlineData("Pytanie", null, "Pytanie")]
    public async Task Github_type_and_our_label_give_the_same_kind(string? type, string? label, string kind)
    {
        _gitHub.Add("x", labels: label is null ? [] : [label], type: type);

        var issue = await Only();

        Assert.Equal(kind, issue.Kind);
        Assert.Empty(issue.OtherLabels);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Kind_can_be_changed_with_types_and_without(bool hasTypes)
    {
        _gitHub.Types = hasTypes ? new JsonArray(new JsonObject { ["name"] = "Bug" }, new JsonObject { ["name"] = "Feature" }) : null;
        var issue = _gitHub.Add("x", labels: ["bug", "ważne"]);

        var changed = await Issues.SetKindAsync(await Only(), IssueKinds.Idea, default);

        Assert.Equal(IssueKinds.Idea, IssueItem.From(changed, _config).Kind);
        Assert.Equal(hasTypes ? ["ważne"] : ["ważne", "enhancement"], FakeGitHub.LabelsOf(issue));

        changed = await Issues.SetKindAsync(await Only(), null, default);

        Assert.Null(IssueItem.From(changed, _config).Kind);
        Assert.Equal(["ważne"], FakeGitHub.LabelsOf(issue));
    }

    [Fact]
    public async Task Kind_without_a_type_or_a_label_is_refused()
    {
        _gitHub.Add("x");
        var issue = await Only();

        var error = await Assert.ThrowsAsync<IssueChangeException>(() => Issues.SetKindAsync(issue, IssueKinds.Task, default));

        Assert.Contains("Zadanie", error.Message);
        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Issue_has_at_most_one_ai_model()
    {
        var issue = _gitHub.Add("x", labels: ["model: Claude", "Model: GPT", "dotyczy: API"]);

        await Issues.SetLabelAsync(await Only(), "model", "Inny", default);
        Assert.Equal(["dotyczy: API", "model: Inny"], FakeGitHub.LabelsOf(issue));

        await Issues.SetLabelAsync(await Only(), "model", null, default);
        Assert.Equal(["dotyczy: API"], FakeGitHub.LabelsOf(issue));
    }

    /// <summary>GitHub potrafi pominąć etykietę bez błędu. Wtedy poprzednia zostaje, a osoba dowiaduje się, że nic się nie zmieniło.</summary>
    [Fact]
    public async Task Label_ignored_by_GitHub_is_reported_and_the_old_one_stays()
    {
        var issue = _gitHub.Add("x", labels: ["model: Claude"]);
        _gitHub.Before = request => request.Method == "POST" ? FakeGitHub.Json(200, issue["labels"]!.DeepClone()) : null;
        var seen = await Only();

        var error = await Assert.ThrowsAsync<IssueChangeException>(() => Issues.SetLabelAsync(seen, "model", "GPT", default));

        Assert.Contains("nie dodał etykiety „model: GPT”", error.Message);
        Assert.DoesNotContain("częściowo", error.Message);
        Assert.Equal(["model: Claude"], FakeGitHub.LabelsOf(issue));
    }

    [Fact]
    public async Task Long_value_is_shown_whole_and_not_added_twice()
    {
        var area = "Bardzo długa nazwa obszaru, której GitHub nie zmieści w etykiecie";
        _config = _config with { Programs = [Desk.Program() with { Areas = [area] }] };
        var issue = _gitHub.Add("x");

        await Issues.SetLabelAsync(await Only(), "dotyczy", area, default);
        await Issues.SetLabelAsync(await Only(), "dotyczy", area, default);

        Assert.Equal(area, (await Only()).Area);
        Assert.Equal([ReportText.Label("dotyczy", area)], FakeGitHub.LabelsOf(issue));
        Assert.Single(_gitHub.Writes);
    }

    [Fact]
    public async Task Labels_added_by_hand_are_kept_when_one_is_changed()
    {
        var issue = _gitHub.Add("x", labels: ["ważne", "klient/A b", .. OwnLabels]);

        await Issues.SetOtherLabelAsync(await Only(), "klient/A b", false, default);
        await Issues.SetOtherLabelAsync(await Only(), "nowa", true, default);

        Assert.Equal(["ważne", .. OwnLabels, "nowa"], FakeGitHub.LabelsOf(issue));
        Assert.Equal(["ważne", "nowa"], (await Only()).OtherLabels);
    }

    [Fact]
    public async Task Repository_without_access_says_what_is_missing()
    {
        _gitHub.Before = _ => FakeGitHub.Reply(404, "Not Found");

        var error = await Assert.ThrowsAsync<GitHubException>(Load);

        Assert.Contains("ktos/repo", error.Message);
        Assert.Contains("Issues – Read and write", error.Message);
    }

    [Fact]
    public async Task Comments_are_read_in_order()
    {
        _gitHub.Add("x");
        _gitHub.Comments["ktos/repo#1"] = [FakeGitHub.Comment("Pierwsza", "ola", _gitHub.Now), FakeGitHub.Comment("Druga", "jan", _gitHub.Now)];

        Assert.Equal(["ola: Pierwsza", "jan: Druga"], (await Issues.CommentsAsync(await Only(), default)).Select(comment => $"{comment.Author}: {comment.Body}"));
    }

    [Fact]
    public async Task Reply_with_a_picture_puts_the_file_on_its_own_branch()
    {
        _gitHub.Add("x");

        var comment = await Issues.AddCommentAsync(await Only(), "Gotowe, @ktos.\nhasło: tajne1", [Sample.File("zrzut.png", "obraz", isImage: true), Sample.File("dane.txt", "tekst")], default, new ReplyOptions("o1"));

        Assert.All(_gitHub.Files.Keys, key => Assert.Contains(":zgloszenia-pliki:Mój program/2026/12/odpowiedz-o1-", key));
        Assert.Equal(2, _gitHub.Files.Count);
        Assert.Contains("![zrzut.png](https://github.com/ktos/repo/blob/zgloszenia-pliki/", comment.Body);
        Assert.Contains("?raw=true)", comment.Body);
        Assert.Contains("[dane.txt](https://github.com/", comment.Body);
        Assert.DoesNotContain("@ktos", (string)_gitHub.Comments["ktos/repo#1"][0]!["body"]!, StringComparison.Ordinal);
        Assert.DoesNotContain("tajne1", comment.Body);
    }

    [Fact]
    public async Task Reply_goes_to_a_public_repository_only_after_consent()
    {
        _gitHub.Repositories["ktos/repo"]["private"] = false;
        _gitHub.Add("x");
        var issue = await Only();

        await Assert.ThrowsAsync<PublicRepositoryException>(() => Issues.AddCommentAsync(issue, "Tekst", [], default, new ReplyOptions("o1")));
        Assert.Empty(_gitHub.Writes);

        await Issues.AddCommentAsync(issue, "Tekst", [], default, new ReplyOptions("o1", PublicAllowed: PublicPart.All));
        Assert.Single(_gitHub.Comments["ktos/repo#1"]);
    }

    [Fact]
    public async Task Reply_with_a_lost_answer_is_not_added_twice()
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.After = request => _ = request.Method == "POST" ? throw new HttpRequestException("x") : 0;
        Assert.True((await Assert.ThrowsAsync<UncertainReplyException>(() => Issues.AddCommentAsync(issue, "Tekst", [], default, new ReplyOptions("o1")))).IsSent);
        _gitHub.After = null;

        var comment = await Issues.AddCommentAsync(issue, "Tekst", [], default, new ReplyOptions("o1", Earlier: [new ReplyAttempt("o1", _time.GetTimestamp())]));

        Assert.StartsWith("Tekst", comment.Body);
        Assert.Single(_gitHub.Comments["ktos/repo#1"]);
    }

    /// <summary>Po tych odpowiedziach odpowiedź mogła jednak powstać, więc druga próba musi najpierw jej poszukać.</summary>
    [Theory]
    [InlineData(200)]
    [InlineData(408)]
    [InlineData(502)]
    public async Task Reply_with_an_unclear_answer_is_not_added_twice(int status)
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(status, "x") : null;

        var error = await Assert.ThrowsAsync<UncertainReplyException>(() => Issues.AddCommentAsync(issue, "Tekst", [], default, new ReplyOptions("o1")));

        Assert.True(error.IsSent);
    }

    [Fact]
    public async Task Refused_reply_is_surely_not_added()
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(422, "x") : null;

        await Assert.ThrowsAsync<GitHubException>(() => Issues.AddCommentAsync(issue, "Tekst", [], default, new ReplyOptions("o1")));
    }

    [Fact]
    public async Task Repository_made_public_while_reply_files_are_sent_stops_the_reply()
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.After = request =>
        {
            if (request.Method == "PUT")
            {
                _gitHub.Repositories["ktos/repo"]["private"] = false;
            }
        };

        await Assert.ThrowsAsync<PublicRepositoryException>(() => Issues.AddCommentAsync(issue, "Tekst", [Sample.File("a.txt", "x")], default, new ReplyOptions("o1")));

        Assert.Empty(_gitHub.Sent("POST", "/comments"));
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    public async Task Deleted_issue_is_named_when_replies_are_read_or_sent(int status)
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.Before = request => request.Path.Contains("/issues/1", StringComparison.Ordinal) ? FakeGitHub.Reply(status, "x") : null;

        Assert.Contains("Zgłoszenia nie ma już", (await Assert.ThrowsAsync<GitHubException>(() => Issues.CommentsAsync(issue, default))).Message);
        Assert.Contains("Zgłoszenia nie ma już", (await Assert.ThrowsAsync<GitHubException>(() => Issues.AddCommentAsync(issue, "Tekst", [], default))).Message);

        // Zniknęło dopiero po sprawdzeniu.
        _gitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(status, "x") : null;
        Assert.Contains("Zgłoszenia nie ma już", (await Assert.ThrowsAsync<GitHubException>(() => Issues.AddCommentAsync(issue, "Tekst", [], default))).Message);
    }

    [Fact]
    public async Task Reply_does_not_follow_a_transferred_issue()
    {
        var issue = _gitHub.Add("x");
        var seen = await Only();
        issue["html_url"] = "https://github.com/ktos/inne/issues/9";

        var error = await Assert.ThrowsAsync<GitHubException>(() => Issues.AddCommentAsync(seen, "Tekst", [Sample.File("a.txt", "x")], default));

        Assert.Contains("przeniesione", error.Message);
        Assert.Empty(_gitHub.Writes);
    }

    [Theory]
    [InlineData("https://github.com/ktos/repo/blob/zgloszenia-pliki/M%C3%B3j%20program/a%23b.png?raw=true")]
    [InlineData("https://github.com/KTOS/Repo/raw/zgloszenia-pliki/M%C3%B3j%20program/a%23b.png")]
    [InlineData("https://raw.githubusercontent.com/ktos/repo/zgloszenia-pliki/M%C3%B3j%20program/a%23b.png")]
    public async Task Picture_from_a_private_repository_is_loaded_through_the_api(string address)
    {
        _gitHub.Files["ktos/repo:zgloszenia-pliki:Mój program/a#b.png"] = "obraz";
        _gitHub.Add("x");

        var picture = await Issues.PictureAsync(await Only(), address, default);

        Assert.Equal("obraz", System.Text.Encoding.UTF8.GetString(picture!));
        Assert.All(_gitHub.Requests, request => Assert.Equal("api.github.com", request.Host));
    }

    [Fact]
    public async Task Picture_from_the_separate_repository_uses_its_own_token()
    {
        _config = _config with { Programs = [Sample.Profile()] };
        _gitHub.Files["ktos/pliki:main:a.png"] = "obraz";
        _gitHub.Add("x");

        Assert.NotNull(await Issues.PictureAsync(await Only(), "https://github.com/ktos/pliki/blob/main/a.png?raw=true", default));
        Assert.Equal("github_pat_testtesttesttest", _gitHub.Requests[^1].Token);
    }

    [Theory]
    [InlineData("https://example.com/ktos/repo/blob/main/a.png")]
    [InlineData("https://github.com.example.com/ktos/repo/blob/main/a.png")]
    [InlineData("https://ktos@github.com/ktos/repo/blob/main/a.png")]
    [InlineData("https://github.com:444/ktos/repo/blob/main/a.png")]
    [InlineData("http://github.com/ktos/repo/blob/main/a.png")]
    [InlineData("https://github.com/obcy/repo/blob/main/a.png")]
    [InlineData("https://raw.githubusercontent.com/obcy/repo/main/a.png")]
    [InlineData("https://github.com/user-attachments/assets/123")]
    [InlineData("https://github.com/ktos/repo/blob/main/%2e%2e%2f%2e%2e/a.png")]
    [InlineData("https://github.com/ktos/repo/settings/a/b.png")]
    [InlineData("file:///C:/a.png")]
    [InlineData("")]
    public async Task Token_is_not_sent_to_other_hosts(string address)
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.Requests.Clear();

        Assert.Null(await Issues.PictureAsync(issue, address, default));
        Assert.Empty(_gitHub.Requests);
    }

    /// <summary>Program z osobnym repozytorium na pliki ma dwa dozwolone adresy, a nie dowolny.</summary>
    [Fact]
    public async Task Token_of_the_files_repository_is_not_used_for_another_one()
    {
        _config = AppConfig.Default with { Programs = [Sample.Profile()] };
        _gitHub.Repositories["ktos/obce"] = FakeGitHub.Repository(3);
        _gitHub.Files["ktos/obce:main:a.png"] = "obraz";
        _gitHub.Files["ktos/pliki:main:a.png"] = "obraz";
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.Requests.Clear();

        Assert.Null(await Issues.PictureAsync(issue, "https://github.com/ktos/obce/blob/main/a.png", default));
        Assert.Empty(_gitHub.Requests);
        Assert.NotNull(await Issues.PictureAsync(issue, "https://github.com/ktos/pliki/blob/main/a.png", default));
    }

    [Fact]
    public async Task Redirect_to_another_host_does_not_get_the_token()
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.Requests.Clear();
        _gitHub.Before = _ =>
        {
            var response = FakeGitHub.Reply(302, "x");
            response.Headers.Location = new Uri("https://obcy.example.com/a.png");
            return response;
        };

        await Assert.ThrowsAsync<GitHubException>(() => Issues.PictureAsync(issue, "https://github.com/ktos/repo/blob/main/a.png", default));

        Assert.Equal("api.github.com", Assert.Single(_gitHub.Requests).Host);
    }

    [Theory]
    [InlineData("https://github.com/ktos/repo", true)]
    [InlineData("https://GitHub.com/ktos/repo/issues/1", true)]
    [InlineData("http://github.com/ktos/repo", false)]
    [InlineData("https://github.com@example.com/", false)]
    [InlineData("https://github.com.example.com/", false)]
    [InlineData("https://github.com:8080/", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData(null, false)]
    public void Repository_links_open_only_github(string? address, bool isGitHub) => Assert.Equal(isGitHub, GitHubIssues.IsGitHub(address));

    /// <summary>Kto tylko czyta, nigdy nie ma udanego zapisu, więc wydłużanie przerw kończy też spokojna godzina.</summary>
    [Fact]
    public async Task Breaks_start_again_from_a_minute_after_a_quiet_hour()
    {
        _gitHub.Before = _ => FakeGitHub.Reply(429, "x");
        await AssertBreak("14:11");
        _time.Now += TimeSpan.FromMinutes(1);
        await AssertBreak("14:13");
        _time.Now += TimeSpan.FromMinutes(2 + 59);
        await AssertBreak("15:16");
        _time.Now += TimeSpan.FromMinutes(4 + 61);
        await AssertBreak("16:18");

        async Task AssertBreak(string hour) =>
            Assert.Contains(hour, (await Assert.ThrowsAsync<GitHubException>(Load)).Message);
    }

    [Fact]
    public async Task Cache_keeps_texts_but_never_tokens_and_a_damaged_one_is_reloaded()
    {
        using var folder = new TempFolder();
        var cache = new IssueCache(folder.Path);
        _gitHub.Add("Zażółć", labels: ["ważne"]);
        var issues = (await Load()).Issues;

        cache.Save(new CachedRepository("ktos/repo", _gitHub.Now, _gitHub.Now, ["ważne"], issues));

        var file = Assert.Single(Directory.GetFiles(folder.Path, "*", SearchOption.AllDirectories));
        Assert.DoesNotContain("ghp_", File.ReadAllText(file));
        var loaded = new IssueCache(folder.Path).Load("KTOS/repo")!;
        Assert.Equal(("Zażółć", _gitHub.Now), (Assert.Single(loaded.Issues).Title, loaded.LoadedAt));
        Assert.Null(cache.Load("ktos/inne"));

        foreach (var damaged in new[] { "{", "null", "{}", """{"Repository":"ktos/repo","Issues":[null]}""" })
        {
            File.WriteAllText(file, damaged);
            Assert.Null(cache.Load("ktos/repo"));
        }

        cache.KeepOnly(["ktos/repo"]);
        Assert.True(File.Exists(file));
        cache.KeepOnly([]);
        Assert.False(File.Exists(file));
    }

    private static JsonObject Issue(int number) => new()
    {
        ["number"] = number, ["title"] = "x", ["html_url"] = $"https://github.com/ktos/repo/issues/{number}", ["state"] = "open",
        ["created_at"] = "2026-12-26T14:00:00Z", ["updated_at"] = "2026-12-26T14:00:00Z",
    };

    private static JsonObject Label(string name) => new() { ["name"] = name };

    private Task<IssueBatch> Load() => Issues.LoadAsync(_config.Programs[0], null, default);

    private async Task<IssueItem> Only() => IssueItem.From(Assert.Single((await Load()).Issues), _config);

    /// <summary>Przestawienie zegara w czasie przerwy nie może jej skrócić ani wydłużyć o dni.</summary>
    [Theory]
    [InlineData(-30)]
    [InlineData(30)]
    public async Task Changed_clock_does_not_change_the_break(int days)
    {
        _gitHub.Add("x");
        var issue = await Only();
        _gitHub.Before = _ => FakeGitHub.Reply(429, "x", ("Retry-After", "60"));
        await Assert.ThrowsAsync<GitHubException>(() => Issues.CommentsAsync(issue, default));
        _gitHub.Before = null;
        _gitHub.Requests.Clear();

        _time.ClockShift = TimeSpan.FromDays(days);
        _time.Now = _time.Now.AddSeconds(50);
        await Assert.ThrowsAsync<GitHubException>(() => Issues.CommentsAsync(issue, default));
        Assert.Empty(_gitHub.Requests);

        _time.Now = _time.Now.AddSeconds(11);
        await Issues.CommentsAsync(issue, default);
        Assert.Single(_gitHub.Requests);
    }
}
