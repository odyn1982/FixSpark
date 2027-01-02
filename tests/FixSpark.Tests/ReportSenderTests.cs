using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class ReportSenderTests : IDisposable
{
    private const string FilesToken = "github_pat_testtesttesttest";
    private const string Folder = "Mój program/2026/12/abc123/";

    private readonly TempFolder _folder = new();
    private readonly FakeGitHub _gitHub = new();
    private readonly ManualTime _time = new();
    private readonly ReportQueue _queue;
    private readonly ReportSender _sender;
    private AppConfig _config = AppConfig.Default with { Programs = [Same()] };

    public ReportSenderTests()
    {
        _queue = new ReportQueue(_folder.Path);
        _sender = Sender();
    }

    public void Dispose() => _folder.Dispose();

    /// <summary>Pliki w tym samym repozytorium co zgłoszenia.</summary>
    private static ProgramProfile Same(string id = "p1") =>
        Sample.Profile(id) with { SeparateFiles = false, FilesRepository = null, FilesToken = null };

    private ReportSender Sender() => new(new HttpClient(_gitHub), _queue, () => _config, _time);

    private Task Add(Report? report = null, params AttachmentSource[] files) => _queue.AddAsync(report ?? Sample.Report(), files, default);

    private Task<ReportResult> Send() => _sender.SendAsync("abc123", default);

    private QueuedReport Waiting() => Assert.Single(_queue.Waiting());

    /// <summary>Niepewna próba sprzed godziny.</summary>
    private void MarkUncertain(string id, string repository = "ktos/repo", int repositoryId = 1) =>
        Assert.True(_queue.MarkUncertain(id, new(repository, repositoryId, _time.Now.AddHours(-1))));

    private void AssertWaits(ReportResult result, string reason)
    {
        Assert.Null(result.Number);
        Assert.Contains(reason, result.Error);
        Assert.Equal(result.Error, Waiting().LastError);
    }

    [Fact]
    public async Task Same_repository_puts_files_on_their_own_branch_never_on_the_default_one()
    {
        _gitHub.Branches.Add("ktos/repo:" + FakeGitHub.FilesBranch);
        await Add(Sample.Report() with { Log = "wiersz dziennika" }, Sample.File("zrzut (1) #2.png", "obraz", true), Sample.File("dane.csv", "a;b"));

        var result = await Send();

        Assert.Equal(new ReportResult("abc123", 1, "https://github.com/ktos/repo/issues/1", null), result);
        Assert.Empty(_queue.Waiting());
        Assert.Equal(
            new Dictionary<string, string>
            {
                [$"ktos/repo:zgloszenia-pliki:{Folder}zrzut (1) #2.png"] = "obraz",
                [$"ktos/repo:zgloszenia-pliki:{Folder}dane.csv"] = "a;b",
                [$"ktos/repo:zgloszenia-pliki:{Folder}dziennik.txt"] = "wiersz dziennika",
            },
            _gitHub.Files);
        Assert.All(_gitHub.Requests, request => Assert.Equal(Sample.Token, request.Token));

        var issue = Assert.Single(_gitHub.Sent("POST", "/issues")).Json;
        Assert.Equal("Zła kwota", (string)issue["title"]!);
        var body = (string)issue["body"]!;
        Assert.Contains("/blob/zgloszenia-pliki/", body);
        Assert.Contains("/zrzut%20%281%29%20%232.png?raw=true)", body);
        Assert.Contains("dane.csv)", body);
        Assert.Contains("dziennik.txt)", body);
        Assert.DoesNotContain("TYMCZASOWY", body);
        Assert.Contains(ReportText.Marker("abc123"), body);
    }

    [Theory]
    [InlineData("ktos/repo")]
    [InlineData("KTOS/Repo")]
    [InlineData("ktos/stara-nazwa")]
    public async Task Separate_files_pointing_at_the_same_repository_still_use_their_own_branch(string name)
    {
        _gitHub.Repositories[name] = FakeGitHub.Repository(1);
        _gitHub.Branches.Add($"{name}:main");
        _config = _config with { Programs = [Sample.Profile() with { FilesRepository = name }] };
        await Add(files: Sample.File("a.txt", "a"));

        Assert.Null((await Send()).Error);

        Assert.All(_gitHub.Sent("PUT", ""), request => Assert.Equal("zgloszenia-pliki", (string?)request.Json["branch"]));
    }

    [Fact]
    public async Task Files_branch_set_as_the_default_one_stops_the_report()
    {
        _gitHub.Repositories["ktos/repo"]["default_branch"] = "zgloszenia-pliki";
        await Add(files: Sample.File("a.txt", "a"));

        AssertWaits(await Send(), "domyślną");
        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Separate_repository_uses_its_own_token()
    {
        _config = _config with { Programs = [Sample.Profile()] };
        await Add(files: Sample.File("a.txt", "a"));

        Assert.Equal(1, (await Send()).Number);

        Assert.Equal("a", _gitHub.Files[$"ktos/pliki:main:{Folder}a.txt"]);
        Assert.Null(Assert.Single(_gitHub.Sent("PUT", "")).Json["branch"]);
        Assert.All(_gitHub.Requests, request =>
            Assert.Equal(request.Path.StartsWith("/repos/ktos/pliki", StringComparison.Ordinal) ? FilesToken : Sample.Token, request.Token));
    }

    [Fact]
    public async Task Missing_branch_is_created_once_without_the_code_history()
    {
        await Add(files: [Sample.File("a.txt", "a"), Sample.File("b.txt", "b")]);

        Assert.Null((await Send()).Error);

        var tree = Assert.Single(_gitHub.Sent("POST", "/git/trees")).Json;
        Assert.Null(tree["base_tree"]);
        Assert.Single(tree["tree"]!.AsArray());
        var commit = Assert.Single(_gitHub.Sent("POST", "/git/commits")).Json;
        Assert.Equal("drzewo", (string)commit["tree"]!);
        Assert.Empty(commit["parents"]!.AsArray());
        var reference = Assert.Single(_gitHub.Sent("POST", "/git/refs")).Json;
        Assert.Equal("refs/heads/zgloszenia-pliki", (string)reference["ref"]!);
        Assert.Equal("zapis", (string)reference["sha"]!);
        Assert.Equal(2, _gitHub.Files.Count);
    }

    [Fact]
    public async Task Branch_created_by_someone_else_in_the_meantime_is_used()
    {
        _gitHub.After = request =>
        {
            if (request.Path.EndsWith("/git/commits", StringComparison.Ordinal))
            {
                _gitHub.Branches.Add("ktos/repo:zgloszenia-pliki");
            }
        };
        await Add(files: Sample.File("a.txt", "a"));

        Assert.Null((await Send()).Error);
    }

    [Fact]
    public async Task Empty_repository_says_what_to_do()
    {
        _gitHub.Branches.Clear();
        await Add(files: Sample.File("a.txt", "a"));

        AssertWaits(await Send(), "jest puste");
        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Conflict_is_retried_three_times()
    {
        _config = _config with { Programs = [Sample.Profile()] };
        var conflicts = 3;
        _gitHub.Before = request => request.Method == "PUT" && conflicts-- > 0 ? FakeGitHub.Reply(409, "Conflict") : null;
        await Add(files: Sample.File("a.txt", "a"));
        Assert.Null((await Send()).Error);
        Assert.Equal(4, _gitHub.Sent("PUT", "").Count());

        conflicts = 100;
        await Add(files: Sample.File("a.txt", "a"), report: Sample.Report("nowe"));
        Assert.Contains("409", (await _sender.SendAsync("nowe", default)).Error);
        Assert.Equal(8, _gitHub.Sent("PUT", "").Count());
    }

    private void LoseTheAnswerOnce(string method, string pathEnd)
    {
        var lost = false;
        _gitHub.After = request =>
        {
            if (!lost && request.Method == method && request.Path.EndsWith(pathEnd, StringComparison.Ordinal))
            {
                lost = true;
                throw new HttpRequestException("połączenie zerwane");
            }
        };
    }

    [Theory]
    [InlineData("open")]
    [InlineData("closed")]
    public async Task Lost_answer_does_not_create_a_second_issue(string state)
    {
        LoseTheAnswerOnce("POST", "/issues");
        await Add();

        AssertWaits(await Send(), "Nie wiadomo");
        Assert.NotNull(Waiting().Uncertain);
        _gitHub.Issues[0]["state"] = state;
        for (var i = 0; i < 205; i++)
        {
            _gitHub.AddIssue(i % 2 == 0 ? null : "inne");
        }

        var result = await Sender().SendAsync("abc123", default); // także po ponownym uruchomieniu

        Assert.Equal(new ReportResult("abc123", 1, "https://github.com/ktos/repo/issues/1", null), result);
        Assert.Single(_gitHub.Sent("POST", "/issues"));
        Assert.Empty(_queue.Waiting());
        var search = _gitHub.Sent("GET", "/issues").ToList();
        Assert.Equal(3, search.Count);
        Assert.All(search, request => Assert.Contains("state=all", request.Query));
        Assert.Contains("since=2026-12-19T14:04:00Z", search[0].Query);
    }

    [Fact]
    public async Task Next_page_is_the_one_github_points_to_and_only_on_its_own_host()
    {
        await Add();
        MarkUncertain("abc123");
        var next = "https://api.github.com/repos/ktos/repo/issues?after=KURSOR";
        _gitHub.Before = request => (request.Method, request.Path) switch
        {
            ("GET", "/repos/ktos/repo/issues") when !request.Query.Contains("KURSOR") => WithNext(),
            _ => null,
        };
        _gitHub.AddIssue(ReportText.Marker("abc123"));
        Assert.Equal(1, (await Send()).Number);

        await Add(Sample.Report("nowe"));
        MarkUncertain("nowe");
        next = "https://example.com/issues?after=KURSOR";
        Assert.NotNull((await _sender.SendAsync("nowe", default)).Error);
        Assert.All(_gitHub.Requests, request => Assert.Equal("api.github.com", request.Host));
        Assert.Empty(_gitHub.Writes);

        HttpResponseMessage WithNext()
        {
            var response = FakeGitHub.Json(200, new JsonArray());
            response.Headers.TryAddWithoutValidation("Link", $"<{next}>; rel=\"next\", <https://api.github.com/x>; rel=\"last\"");
            return response;
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Only_issues_count_as_found(bool isPullRequest, int number)
    {
        await Add();
        MarkUncertain("abc123");
        _gitHub.AddIssue(ReportText.Marker("abc123"))["pull_request"] = isPullRequest ? new JsonObject() : null;

        var result = await Send();
        if (isPullRequest)
        {
            Assert.True(result.NeedsResendConsent);
            Assert.True(_queue.AllowResend("abc123", result.UncertainAttempt!));
            result = await Send();
        }
        Assert.Equal(number, result.Number);
    }

    [Fact]
    public async Task Failed_search_posts_nothing()
    {
        await Add();
        MarkUncertain("abc123");
        foreach (var status in new[] { 403, 404, 500, 200 })
        {
            _gitHub.Before = request => request.Path.EndsWith("/issues", StringComparison.Ordinal) ? FakeGitHub.Reply(status, "x") : null;
            Assert.NotNull((await Send()).Error);
        }

        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Clock_set_ahead_searches_all_issues()
    {
        await Add(Sample.Report() with { CreatedAt = _gitHub.Now.AddDays(30) });
        MarkUncertain("abc123");
        _gitHub.AddIssue(ReportText.Marker("abc123"));

        Assert.Equal(1, (await Send()).Number);
        Assert.DoesNotContain("since", Assert.Single(_gitHub.Sent("GET", "/issues")).Query);
    }

    [Fact]
    public async Task Fresh_uncertain_attempt_is_not_repeated_before_github_can_show_the_issue()
    {
        await Add();
        _gitHub.Before = request => request.Method == "POST" ? throw new HttpRequestException("zerwane") : null;
        Assert.NotNull((await Send()).Error);
        _gitHub.Before = null;

        AssertWaits(await Send(), "minut");
        Assert.Single(_gitHub.Writes);

        _time.Now += TimeSpan.FromMinutes(1);
        Assert.True(_queue.AllowResend("abc123", Assert.IsType<UncertainIssue>((await Send()).UncertainAttempt)));
        Assert.Equal(1, (await Send()).Number);
    }

    [Fact]
    public async Task Unsaved_mark_posts_nothing()
    {
        await Add();
        _gitHub.Before = request =>
        {
            if (request.Path.EndsWith("/issue-types", StringComparison.Ordinal))
            {
                _queue.Remove("abc123");
            }

            return null;
        };

        Assert.NotNull((await Send()).Error);
        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Calls_at_the_same_time_create_one_issue()
    {
        await Add(files: Sample.File("a.txt", "a"));

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(Send)));
        var waiting = await _sender.SendWaitingAsync(default);

        Assert.All(results, result => Assert.Equal(1, result.Number));
        Assert.Empty(waiting);
        Assert.Single(_gitHub.Issues);

        await Add(Sample.Report("nowe"));
        await Task.WhenAll(Task.Run(() => _sender.SendWaitingAsync(default)), Task.Run(() => _sender.SendAsync("nowe", default)));
        Assert.Equal(2, _gitHub.Issues.Count);
    }

    [Fact]
    public async Task Restart_sends_only_the_missing_files()
    {
        var fail = true;
        _gitHub.Before = request => fail && request.Path.EndsWith("b.txt", StringComparison.Ordinal) ? throw new HttpRequestException("x") : null;
        await Add(files: [Sample.File("a.png", "a", true), Sample.File("b.txt", "b"), Sample.File("c.txt", "c")]);
        Assert.NotNull((await Send()).Error);
        Assert.Equal("a.png", Assert.Single(Waiting().Sent).FileName);
        _gitHub.Requests.Clear();
        fail = false;

        Assert.Equal(1, (await Sender().SendAsync("abc123", default)).Number);

        Assert.Equal(["b.txt", "c.txt"], _gitHub.Sent("PUT", "").Select(request => Path.GetFileName(request.Path)));
        var body = (string)Assert.Single(_gitHub.Sent("POST", "/issues")).Json["body"]!;
        Assert.Contains("a.png?raw=true)", body);
        Assert.Contains("b.txt)", body);
    }

    [Fact]
    public async Task File_that_arrived_despite_a_lost_answer_is_linked()
    {
        LoseTheAnswerOnce("PUT", "a.png");
        await Add(files: Sample.File("a.png", "a", true));
        Assert.NotNull((await Send()).Error);
        Assert.Empty(Waiting().Sent);

        Assert.Equal(1, (await Send()).Number);

        Assert.Contains("/blob/zgloszenia-pliki/", (string)_gitHub.Issues[0]["body"]!);
        var checks = _gitHub.Sent("GET", "a.png").ToList();
        Assert.Equal(2, checks.Count);
        Assert.All(checks, request => Assert.Equal("?ref=zgloszenia-pliki", request.Query));
        Assert.Contains("raw", checks.Last().Accept);
    }

    [Theory]
    [InlineData("PUT", 403, "Contents – Read and write")]
    [InlineData("PUT", 404, "Contents – Read and write")]
    [InlineData("POST", 403, "Issues – Read and write")]
    [InlineData("POST", 404, "Issues – Read and write")]
    public async Task Missing_permission_is_named(string method, int status, string permission)
    {
        _config = _config with { Programs = [Sample.Profile()] };
        _gitHub.Before = request => request.Method == method
            ? FakeGitHub.Reply(status, "Resource not accessible by personal access token")
            : null;
        await Add(files: Sample.File("a.txt", "a"));

        var result = await Send();

        AssertWaits(result, permission);
        Assert.Contains(method == "PUT" ? "ktos/pliki" : "ktos/repo", result.Error);
        Assert.Contains("Resource not accessible", result.Error);
        Assert.Empty(_gitHub.Issues);
    }

    [Fact]
    public async Task Refusal_before_sending_says_why()
    {
        await Add();
        _gitHub.Repositories["ktos/repo"]["has_issues"] = false;
        AssertWaits(await Send(), "wyłączone Issues");

        _gitHub.Repositories["ktos/repo"]["has_issues"] = true;
        _gitHub.Repositories["ktos/repo"]["archived"] = true;
        AssertWaits(await Send(), "zarchiwizowane");

        _gitHub.Repositories.Remove("ktos/repo");
        AssertWaits(await Send(), "nie widzi repozytorium „ktos/repo”");

        _gitHub.Before = _ => FakeGitHub.Reply(401, "Bad credentials");
        AssertWaits(await Send(), "nie przyjął tokenu");
        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Removed_program_keeps_its_report_and_says_why()
    {
        var program = Same();
        await Add(files: Sample.File("a.txt", "a"));

        _config = _config with { Programs = [Same("inny") with { Name = "Inny" }] };
        AssertWaits(await Send(), "„Mój program” nie ma już na liście");
        _config = _config with { Programs = [program with { IssuesToken = null }] };
        AssertWaits(await Send(), "Brakuje tokenu");
        _config = _config with { Programs = [program with { IssuesToken = "ghp_test\ntest" }] };
        AssertWaits(await Send(), "niedozwolone znaki");
        _config = _config with { Programs = [program with { IssuesRepository = "repo" }] };
        AssertWaits(await Send(), "Popraw repozytorium");
        Assert.Empty(_gitHub.Requests);
        _config = _config with { Programs = [program with { SeparateFiles = true, FilesRepository = "ktos/pliki" }] };
        AssertWaits(await Send(), "Brakuje tokenu do repozytorium „ktos/pliki”");
        Assert.Empty(_gitHub.Writes);

        // Program dodany od nowa pod tą samą nazwą ma inny identyfikator.
        _config = _config with { Programs = [Same("nowy")] };
        Assert.Equal(1, (await Send()).Number);
    }

    [Fact]
    public async Task No_internet_keeps_the_report()
    {
        await Add(files: Sample.File("a.txt", "a"));
        _gitHub.Before = _ => throw new HttpRequestException("Nie ma takiego hosta");
        AssertWaits(await Send(), "Nie można połączyć się z GitHubem");

        _gitHub.Before = _ => throw new TaskCanceledException("limit czasu");
        AssertWaits(await Send(), "nie odpowiedział na czas");

        _gitHub.Before = _ => FakeGitHub.Reply(503, "Unavailable");
        AssertWaits(await Send(), "503");
        Assert.Null(Waiting().Uncertain);

        _gitHub.Before = null;
        Assert.Equal(1, Assert.Single(await _sender.SendWaitingAsync(default)).Number);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_is_not_an_error_of_the_report(bool brokenConnection)
    {
        await Add();
        using var cancelled = new CancellationTokenSource();
        _gitHub.After = _ =>
        {
            cancelled.Cancel();
            if (brokenConnection)
            {
                throw new HttpRequestException("zerwane");
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sender.SendAsync("abc123", cancelled.Token));

        Assert.Null(Waiting().LastError);
    }

    [Fact]
    public async Task Rejected_labels_do_not_stop_the_issue()
    {
        _gitHub.Types = [new JsonObject { ["name"] = "Bug", ["is_enabled"] = true }];
        _gitHub.Before = request => request.Method == "POST" && request.Json["labels"] is not null
            ? FakeGitHub.Reply(422, "Validation Failed")
            : null;
        await Add();

        Assert.Equal(1, (await Send()).Number);

        var posts = _gitHub.Sent("POST", "/issues").ToList();
        Assert.Equal(3, posts.Count);
        Assert.Equal("Bug", (string?)posts[0].Json["type"]);
        Assert.Null(posts[1].Json["type"]);
        Assert.Null(posts[2].Json["type"]);

        _gitHub.Before = request => request.Method == "POST" && request.Json["type"] is not null ? FakeGitHub.Reply(422, "x") : null;
        await Add(Sample.Report("nowe"));
        Assert.Equal(2, (await _sender.SendAsync("nowe", default)).Number);
        Assert.Equal(
            ["dotyczy: Interfejs", "serwis: Sklep", "model: Claude", "bug"],
            _gitHub.Sent("POST", "/issues").Last().Json["labels"]!.AsArray().Select(label => (string)label!));

        _gitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(422, "Zły tytuł") : null;
        await Add(Sample.Report("trzecie"));
        Assert.Contains("Zły tytuł", (await _sender.SendAsync("trzecie", default)).Error);
    }

    [Theory]
    [InlineData(ReportKind.Bug, "Bug")]
    [InlineData(ReportKind.Idea, "Feature")]
    public async Task Kind_goes_as_the_github_type_when_the_repository_has_it(ReportKind kind, string type)
    {
        _gitHub.Types =
        [
            new JsonObject { ["name"] = "Bug", ["is_enabled"] = true },
            new JsonObject { ["name"] = "Feature", ["is_enabled"] = true },
        ];
        await Add(Sample.Report() with { Kind = kind });

        await Send();

        var issue = Assert.Single(_gitHub.Sent("POST", "/issues")).Json;
        Assert.Equal(type, (string?)issue["type"]);
        Assert.Equal(["dotyczy: Interfejs", "serwis: Sklep", "model: Claude"], issue["labels"]!.AsArray().Select(label => (string)label!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Repository_without_types_gets_the_kind_label(bool disabled)
    {
        _gitHub.Types = disabled ? [new JsonObject { ["name"] = "Feature", ["is_enabled"] = false }] : null;
        await Add(Sample.Report() with { Kind = ReportKind.Idea });

        await Send();

        var issue = Assert.Single(_gitHub.Sent("POST", "/issues")).Json;
        Assert.Null(issue["type"]);
        Assert.Contains("enhancement", issue["labels"]!.AsArray().Select(label => (string)label!));
    }

    [Fact]
    public async Task Shared_repository_adds_the_program_label()
    {
        _config = _config with { Programs = [Same(), Same("p2") with { Name = "Inny", IssuesRepository = "KTOS/repo" }] };
        await Add();

        await Send();

        Assert.Contains("program: Mój program", _gitHub.Sent("POST", "/issues").Single().Json["labels"]!.AsArray().Select(label => (string)label!));
    }

    [Fact]
    public async Task One_failure_does_not_stop_the_rest()
    {
        await Add(Sample.Report("a") with { ProgramId = "brak", ProgramName = "Brak" });
        await Add(Sample.Report("b"), Sample.File("a.txt", "a"));
        await Add(Sample.Report("c"));
        File.Delete(Path.Combine(_folder.Path, "kolejka", "b", "pliki", "a.txt"));

        var results = await _sender.SendWaitingAsync(default);

        Assert.Equal(["a", "b", "c"], results.Select(result => result.Id).Order());
        Assert.Contains("„a.txt”", results.Single(result => result.Id == "b").Error);
        Assert.Equal(1, results.Single(result => result.Id == "c").Number);
        Assert.Equal(2, _queue.Waiting().Count);
    }

    [Fact]
    public async Task Connection_check_names_what_is_missing_and_creates_nothing()
    {
        var client = new GitHubClient(new HttpClient(_gitHub), _time);
        Assert.Equal([], (await client.CheckAsync(Sample.Profile(), default)).Missing);
        Assert.Equal(PublicPart.None, (await client.CheckAsync(Same(), default)).Public);

        _gitHub.Before = request => request.Path.Contains("/issues") || request.Path.Contains("/git/ref/")
            ? FakeGitHub.Reply(403, "Resource not accessible by personal access token")
            : null;
        var missing = (await client.CheckAsync(Sample.Profile(), default)).Missing;
        Assert.Equal(2, missing.Count);
        Assert.Contains("Issues – Read and write", missing[0]);
        Assert.Contains("ktos/repo", missing[0]);
        Assert.Contains("Contents – Read and write", missing[1]);
        Assert.Contains("ktos/pliki", missing[1]);

        _gitHub.Before = null;
        _gitHub.Repositories["ktos/repo"]["has_issues"] = false;
        _gitHub.Repositories["ktos/pliki"]["private"] = false;
        _gitHub.Repositories["ktos/pliki"]["permissions"]!["push"] = false;
        var check = await client.CheckAsync(Sample.Profile(), default);
        Assert.Equal((PublicPart.Files, PublicPart.None), (check.Public, check.Unknown));
        Assert.Contains("Issues", check.Missing[0]);
        Assert.Contains("Contents", check.Missing[1]);

        _gitHub.Repositories.Remove("ktos/repo");
        Assert.Contains("ktos/repo", Assert.Single((await client.CheckAsync(Same(), default)).Missing));
        Assert.Contains("token", Assert.Single((await client.CheckAsync(Same() with { IssuesToken = " " }, default)).Missing));
        Assert.Contains("właściciel/nazwa", Assert.Single((await client.CheckAsync(Same() with { IssuesRepository = "x" }, default)).Missing));

        _gitHub.Before = _ => FakeGitHub.Reply(401, "Bad credentials");
        Assert.Contains("token", Assert.Single((await client.CheckAsync(Same(), default)).Missing));
        _gitHub.Before = _ => throw new HttpRequestException("x");
        await Assert.ThrowsAsync<GitHubException>(() => client.CheckAsync(Same(), default));
        Assert.Empty(_gitHub.Writes);
    }

    [Theory]
    [InlineData(Sample.Token)]
    [InlineData("zwykly-wzor-testowy-1")]
    public async Task Token_never_appears_in_an_error(string token)
    {
        _config = _config with { Programs = [Same() with { IssuesToken = token }] };
        await Add();
        foreach (var status in new[] { 400, 401, 403, 404, 409, 422, 429, 500 })
        {
            foreach (var path in new[] { "/repos/ktos/repo", "/issues" })
            {
                _time.Now += TimeSpan.FromDays(1);
                _gitHub.Before = request => request.Path.EndsWith(path, StringComparison.Ordinal)
                    ? FakeGitHub.Reply(status, new string('x', 290) + $" {token} password=TAJNE {token}")
                    : null;
                var error = (await Send()).Error!;
                Assert.DoesNotContain(token[..8], error);
                Assert.DoesNotContain("TAJNE", error);
                Assert.Equal(error, Waiting().LastError);
            }
        }

        _gitHub.Before = _ => throw new HttpRequestException(token);
        Assert.DoesNotContain(token, (await Send()).Error);
    }

    [Theory]
    [InlineData("https://example.com/repos/ktos/repo")]
    [InlineData("http://api.github.com/repos/ktos/repo")]
    public async Task Redirect_to_another_host_does_not_get_the_token(string location)
    {
        await Add();
        _gitHub.Before = _ => FakeGitHub.Reply(301, "Moved", ("Location", location));

        AssertWaits(await Send(), "przeniósł");
        Assert.Single(_gitHub.Requests);
    }

    [Fact]
    public async Task Renamed_repository_is_followed_with_the_same_method()
    {
        await Add();
        _gitHub.Repositories["ktos/nowe"] = _gitHub.Repositories["ktos/repo"];
        _gitHub.Before = request => request.Path.StartsWith("/repos/ktos/repo", StringComparison.Ordinal)
            ? FakeGitHub.Reply(request.Method == "GET" ? 301 : 307, "Moved", ("Location", request.Path.Replace("ktos/repo", "ktos/nowe") + request.Query))
            : null;

        Assert.Equal(1, (await Send()).Number);
        Assert.Equal("Zła kwota", (string)_gitHub.Sent("POST", "ktos/nowe/issues").Single().Json["title"]!);
    }

    [Fact]
    public async Task Public_repository_without_consent_sends_nothing()
    {
        foreach (var name in new[] { "ktos/repo", "ktos/pliki" })
        {
            _config = _config with { Programs = [Sample.Profile()] };
            _gitHub.Repositories["ktos/repo"]["private"] = name != "ktos/repo";
            _gitHub.Repositories["ktos/pliki"]["private"] = name != "ktos/pliki";
            if (_queue.Waiting().Count == 0)
            {
                await Add(files: Sample.File("a.txt", "a"));
            }

            var result = await Send();

            AssertWaits(result, "publiczne");
            Assert.True(result.NeedsConsent);
            Assert.Empty(_gitHub.Writes);
        }

        Assert.True(_queue.AllowPublic("abc123", PublicPart.All));
        Assert.False(_queue.AllowPublic("brak", PublicPart.All));
        Assert.Equal(1, (await Send()).Number);
    }

    /// <summary>„Osobne” repozytorium na pliki to to samo repozytorium z tym samym tokenem. Pytanie ma mówić też o plikach.</summary>
    [Theory]
    [InlineData(true, PublicPart.All, PublicPart.None)]
    [InlineData(false, PublicPart.Issues, PublicPart.Files)]
    public async Task Consent_question_covers_files_going_to_the_same_repository(bool hasFile, PublicPart isPublic, PublicPart unknown)
    {
        var program = Sample.Profile();
        _config = _config with { Programs = [program with { FilesRepository = program.IssuesRepository, FilesToken = program.IssuesToken }] };
        _gitHub.Repositories["ktos/repo"]["private"] = false;
        await Add(files: hasFile ? [Sample.File("a.txt", "a")] : []);

        var result = await Send();

        Assert.Equal((isPublic, unknown), (result.Public, result.Unknown));
        Assert.Empty(_gitHub.Writes);
    }

    public static TheoryData<int, string, string, double> Limits => new()
    {
        { 429, "Retry-After", "120", 120 },
        { 403, "Retry-After", "7200", 7200 },
        { 403, "x-ratelimit-reset", "1798295400", 1200 }, // 14:30 UTC
        { 429, "", "", 60 },
        { 403, "", "", 60 },
    };

    [Theory]
    [MemberData(nameof(Limits))]
    public async Task Rate_limit_waits_as_long_as_github_asks(int status, string header, string value, double seconds)
    {
        await Add();
        await Add(Sample.Report("drugie"));
        _gitHub.Before = _ => header.Length == 0
            ? FakeGitHub.Reply(status, "You have exceeded a secondary rate limit")
            : FakeGitHub.Reply(status, "API rate limit exceeded", ("x-ratelimit-remaining", "0"), (header, value));

        Assert.All(await _sender.SendWaitingAsync(default), result => Assert.Contains("GitHub prosi o przerwę", result.Error));
        Assert.Single(_gitHub.Requests);
        _gitHub.Before = null;

        _time.Now += TimeSpan.FromSeconds(seconds - 1);
        await _sender.SendWaitingAsync(default);
        Assert.Single(_gitHub.Requests);

        _time.Now += TimeSpan.FromSeconds(1);
        Assert.Equal(2, (await _sender.SendWaitingAsync(default)).Count(result => result.Number is not null));
    }

    [Fact]
    public async Task Wrong_clock_does_not_change_the_length_of_the_break()
    {
        await Add();
        _time.Now += TimeSpan.FromHours(-3);
        _gitHub.Before = _ => FakeGitHub.Reply(403, "x", ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", "1798295400"));

        AssertWaits(await Send(), "Kolejna próba po 11:30.");
    }

    [Fact]
    public async Task Waiting_reports_are_tried_at_start_and_every_five_minutes()
    {
        await Add();
        var offline = true;
        _gitHub.Before = _ => offline ? throw new HttpRequestException("x") : null;
        using var stop = new CancellationTokenSource();
        var results = new List<ReportResult>();

        await _sender.KeepSendingAsync(
            result =>
            {
                results.Add(result);
                offline = false;
                if (results.Count == 2)
                {
                    stop.Cancel();
                }
            },
            stop.Token);

        Assert.NotNull(results[0].Error);
        Assert.Equal(1, results[1].Number);
        Assert.Equal([TimeSpan.FromMinutes(5)], _time.Waits);
    }

    [Fact]
    public async Task Restart_does_not_shorten_the_wait_after_a_lost_answer()
    {
        LoseTheAnswerOnce("POST", "/issues");
        await Add();
        Assert.NotNull((await Send()).Error);
        Assert.Equal(new UncertainIssue("ktos/repo", 1, _time.Now), Waiting().Uncertain);
        _gitHub.HideIssues = true; // lista jeszcze nie pokazuje nowego zgłoszenia

        _time.Now += TimeSpan.FromSeconds(5);
        AssertWaits(await Sender().SendAsync("abc123", default), "minut");
        _time.Now += TimeSpan.FromSeconds(56);
        _gitHub.HideIssues = false;

        Assert.Equal(1, (await Sender().SendAsync("abc123", default)).Number);
        Assert.Single(_gitHub.Sent("POST", "/issues"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wait_counts_from_the_end_of_a_long_attempt(bool cancelledByPerson)
    {
        using var stop = new CancellationTokenSource();
        _gitHub.After = request =>
        {
            if (request.Method == "POST")
            {
                _time.Now += TimeSpan.FromSeconds(70);
                if (cancelledByPerson)
                {
                    stop.Cancel();
                }

                throw new OperationCanceledException();
            }
        };
        await Add();
        if (cancelledByPerson)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sender.SendAsync("abc123", stop.Token));
        }
        else
        {
            Assert.NotNull((await Send()).Error);
        }

        _gitHub.HideIssues = true;
        _time.Now += TimeSpan.FromSeconds(5);

        AssertWaits(await Sender().SendAsync("abc123", default), "minut");
        Assert.Single(_gitHub.Writes);
    }

    [Fact]
    public async Task Attempt_from_the_future_waits_one_minute_from_now()
    {
        await Add();
        _queue.MarkUncertain("abc123", new("ktos/repo", 1, _time.Now.AddDays(3)));

        AssertWaits(await Send(), "minut");
        _time.Now += TimeSpan.FromSeconds(59);
        AssertWaits(await Send(), "minut");
        _time.Now += TimeSpan.FromSeconds(1);
        Assert.True(_queue.AllowResend("abc123", Assert.IsType<UncertainIssue>((await Send()).UncertainAttempt)));
        Assert.Equal(1, (await Send()).Number);
    }

    /// <summary>Program przechodzi z „ktos/repo” do „ktos/nowe”, gdy odpowiedź na pierwsze wysłanie zginęła.</summary>
    private async Task ChangeRepositoryAfterALostAnswer(ProgramProfile changed)
    {
        _gitHub.Repositories["ktos/nowe"] = FakeGitHub.Repository(3);
        LoseTheAnswerOnce("POST", "/issues");
        await Add();
        Assert.NotNull((await Send()).Error);
        _config = _config with { Programs = [changed] };
        _gitHub.Requests.Clear();
    }

    [Fact]
    public async Task Changed_repository_finds_the_issue_in_the_old_one()
    {
        await ChangeRepositoryAfterALostAnswer(Same() with { IssuesRepository = "ktos/nowe" });

        var result = await Send();

        Assert.Equal("https://github.com/ktos/repo/issues/1", result.Url);
        Assert.Empty(_gitHub.Writes);
        Assert.Empty(_queue.Waiting());
    }

    [Fact]
    public async Task Old_repository_is_searched_with_the_token_of_its_own_program()
    {
        await ChangeRepositoryAfterALostAnswer(Same() with { IssuesRepository = "ktos/nowe", IssuesToken = "ghp_testnowy" });
        _config = _config with { Programs = [.. _config.Programs, Same("p2") with { Name = "Inny", IssuesRepository = "KTOS/repo", IssuesToken = "ghp_testinny" }] };

        Assert.Equal(1, (await Sender().SendAsync("abc123", default)).Number);

        Assert.All(_gitHub.Requests, request =>
            Assert.Equal(request.Path.StartsWith("/repos/ktos/nowe", StringComparison.Ordinal) ? "ghp_testnowy" : "ghp_testinny", request.Token));
    }

    [Fact]
    public async Task Nothing_in_the_old_repository_still_requires_both_confirmations()
    {
        await ChangeRepositoryAfterALostAnswer(Same() with { IssuesRepository = "ktos/nowe" });
        _gitHub.Issues.Clear();
        AssertWaits(await Send(), "minut");
        _time.Now += TimeSpan.FromMinutes(1);

        Assert.True(_queue.AllowResend("abc123", Assert.IsType<UncertainIssue>((await Send()).UncertainAttempt)));
        await ConfirmDestination(_sender);
        Assert.Equal("https://github.com/ktos/nowe/issues/1", (await Send()).Url);
    }

    private async Task ConfirmDestination(ReportSender sender)
    {
        var change = Assert.IsType<DestinationChange>((await sender.SendAsync("abc123", default)).Change);
        Assert.Empty(_gitHub.Sent("POST", "/issues"));
        Assert.True(_queue.Bind("abc123", change.Previous, change.Next, confirmed: true));
    }
    [Theory]
    [InlineData("inny token")]
    [InlineData("inny właściciel")]
    [InlineData("po restarcie")]
    [InlineData("401")]
    [InlineData("403")]
    [InlineData("404")]
    [InlineData("nowe repozytorium pod starą nazwą")]
    public async Task Unreadable_old_repository_waits_for_the_person(string reason)
    {
        var changed = Same() with { IssuesRepository = "ktos/nowe" };
        await ChangeRepositoryAfterALostAnswer(reason switch
        {
            "inny token" => changed with { IssuesToken = "ghp_testnowy" },
            "inny właściciel" => changed with { IssuesRepository = "firma/nowe" },
            _ => changed,
        });
        _gitHub.Repositories["firma/nowe"] = FakeGitHub.Repository(4);
        _time.Now += TimeSpan.FromHours(1);
        if (int.TryParse(reason, out var status))
        {
            _gitHub.Before = request => request.Path.StartsWith("/repos/ktos/repo", StringComparison.Ordinal) ? FakeGitHub.Reply(status, "x") : null;
        }
        else if (reason.StartsWith("nowe", StringComparison.Ordinal))
        {
            _gitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(9);
        }

        var sender = reason == "po restarcie" ? Sender() : _sender;
        var result = await sender.SendAsync("abc123", default);

        AssertWaits(result, "Nie da się sprawdzić, czy zgłoszenie powstało już w „ktos/repo”.");
        Assert.True(result.NeedsResendConsent);
        Assert.Empty(_gitHub.Writes);
        if (reason.StartsWith("inny", StringComparison.Ordinal) || reason == "po restarcie")
        {
            Assert.Empty(_gitHub.Sent("GET", "/repos/ktos/repo"));
        }

        Assert.False(_queue.AllowResend("brak", result.UncertainAttempt!));
        Assert.True(_queue.AllowResend("abc123", result.UncertainAttempt!));
        await ConfirmDestination(sender);
        Assert.Contains("/nowe/issues/2", (await sender.SendAsync("abc123", default)).Url);
        Assert.Single(_gitHub.Sent("POST", "/issues"));
    }

    /// <summary>Zgoda dotyczy tylko tej próby, którą osoba widziała; nowsza niepewna próba zostaje.</summary>
    [Fact]
    public async Task Consent_for_an_old_attempt_does_not_clear_a_newer_one()
    {
        await ChangeRepositoryAfterALostAnswer(Same() with { IssuesRepository = "ktos/nowe", IssuesToken = "ghp_testnowy" });
        var seen = (await Send()).UncertainAttempt!;
        Assert.Equal("ktos/repo", seen.Repository);
        Assert.True(_queue.AllowResend("abc123", seen));
        await ConfirmDestination(_sender);
        LoseTheAnswerOnce("POST", "/issues");
        Assert.NotNull((await Send()).Error);

        Assert.False(_queue.AllowResend("abc123", seen));

        _time.Now += TimeSpan.FromHours(1);
        Assert.Contains("/nowe/issues/2", (await Send()).Url);
        Assert.Single(_gitHub.Sent("POST", "/repos/ktos/nowe/issues"));
    }

    [Fact]
    public async Task Renamed_repository_is_still_the_same_one()
    {
        await ChangeRepositoryAfterALostAnswer(Same() with { IssuesRepository = "ktos/po-zmianie", IssuesToken = "ghp_testnowy" });
        _gitHub.Repositories["ktos/po-zmianie"] = FakeGitHub.Repository(1);
        _gitHub.Repositories.Remove("ktos/repo");

        Assert.Equal(1, (await Sender().SendAsync("abc123", default)).Number);
        Assert.Empty(_gitHub.Writes);
    }

    [Theory]
    [InlineData(403, false)]
    [InlineData(422, false)]
    [InlineData(429, false)]
    [InlineData(408, true)]
    [InlineData(503, true)]
    public async Task Definite_refusal_neither_searches_nor_waits(int status, bool uncertain)
    {
        await Add();
        _gitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(status, "x") : null;
        Assert.NotNull((await Send()).Error);
        Assert.Equal(uncertain, Waiting().Uncertain is not null);
        _gitHub.Before = null;
        if (uncertain)
        {
            return;
        }

        Assert.Equal(1, (await Sender().SendAsync("abc123", default)).Number);
        Assert.DoesNotContain(_gitHub.Requests, request => request.Method == "GET" && request.Path.EndsWith("/issues", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Publishing_links_requires_checking_the_files_repository()
    {
        _config = _config with { Programs = [Sample.Profile() with { FilesToken = null }] };
        await Add();
        Assert.Equal(1, (await Send()).Number);

        await Add(Sample.Report("nowe"), Sample.File("a.txt", "a"));
        MarkUncertain("nowe");
        _gitHub.AddIssue(ReportText.Marker("nowe"));
        Assert.Equal(2, (await _sender.SendAsync("nowe", default)).Number);

        await Add(Sample.Report("trzecie"), Sample.File("a.txt", "a"));
        _queue.MarkSent("trzecie", new("a.txt", "https://github.com/x", false));
        Assert.Contains("token", (await _sender.SendAsync("trzecie", default)).Error);
        Assert.Equal(2, _gitHub.Issues.Count);
    }

    [Fact]
    public async Task Files_in_the_repository_of_another_program_go_to_the_separate_branch()
    {
        _config = _config with { Programs = [Sample.Profile(), Same("p2") with { Name = "Inny", IssuesRepository = "KTOS/pliki" }] };
        await Add(files: Sample.File("a.txt", "a"));

        Assert.Null((await Send()).Error);

        Assert.Equal([$"ktos/pliki:zgloszenia-pliki:{Folder}a.txt"], _gitHub.Files.Keys);
    }

    [Fact]
    public async Task Longer_and_longer_breaks_end_only_after_a_successful_write()
    {
        await Add();
        _gitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(403, "You have exceeded a secondary rate limit") : null;

        AssertWaits(await Send(), "14:11");
        _time.Now += TimeSpan.FromMinutes(1);
        AssertWaits(await Send(), "14:13");
        _time.Now += TimeSpan.FromMinutes(2);
        _gitHub.Before = null;
        Assert.Equal(1, (await Send()).Number);

        await Add(Sample.Report("nowe"));
        _gitHub.Before = _ => FakeGitHub.Reply(429, "x");
        Assert.Contains("14:14", (await _sender.SendAsync("nowe", default)).Error);
    }

    [Fact]
    public async Task Failing_receiver_does_not_stop_the_retries_and_runs_off_the_callers_thread()
    {
        await Add();
        _gitHub.Before = _ => throw new HttpRequestException("x");
        using var stop = new CancellationTokenSource();
        var rounds = 0;
        var thread = 0;
        using var started = new ManualResetEventSlim();
        var sender = new ReportSender(
            new HttpClient(_gitHub),
            _queue,
            () =>
            {
                Interlocked.CompareExchange(ref thread, Environment.CurrentManagedThreadId, 0);
                started.Set();
                return _config;
            },
            _time);

        var loop = sender.KeepSendingAsync(
            _ =>
            {
                if (++rounds == 2)
                {
                    stop.Cancel();
                }

                throw new InvalidOperationException("okno zamknięte");
            },
            stop.Token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        Assert.NotEqual(Environment.CurrentManagedThreadId, thread);
        await loop;

        Assert.Equal(2, rounds);
    }

    [Fact]
    public async Task Folder_with_a_wrong_name_does_not_stop_the_others()
    {
        await Add();
        var wrong = Path.Combine(_folder.Path, "kolejka", "abc123 kopia");
        Directory.CreateDirectory(wrong);
        File.WriteAllText(
            Path.Combine(wrong, "zgloszenie.json"),
            File.ReadAllText(Path.Combine(_folder.Path, "kolejka", "abc123", "zgloszenie.json")).Replace("\"abc123\"", "\"abc123 kopia\""));
        var empty = Directory.CreateDirectory(Path.Combine(_folder.Path, "kolejka", "moje notatki")).FullName;
        Directory.SetLastWriteTimeUtc(empty, DateTime.UtcNow.AddDays(-5));

        Assert.Equal(1, Assert.Single(await _sender.SendWaitingAsync(default)).Number);

        var queue = new ReportQueue(_folder.Path);
        Assert.Empty(queue.Waiting());
        Assert.Equal([wrong], queue.Unreadable());
        Assert.True(Directory.Exists(empty));
    }

    [Fact]
    public async Task Unknown_report_says_so()
    {
        Assert.Contains("nie ma w kolejce", (await Send()).Error);
    }

    [Fact]
    public void Own_http_client_does_not_follow_redirects_by_itself()
    {
        using var client = GitHubClient.CreateHttpClient();
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        Assert.False(GitHubClient.CreateHandler().AllowAutoRedirect);
    }

    [Fact]
    public async Task Report_removed_while_files_are_sent_sends_nothing_more()
    {
        await Add(null, Sample.File("a.txt", "a"), Sample.File("b.txt", "b"));
        _gitHub.After = request =>
        {
            if (request.Method == "PUT")
            {
                Directory.Delete(Path.Combine(_folder.Path, "kolejka", "abc123"), recursive: true);
            }
        };

        var result = await Send();

        Assert.Contains("nie ma już w kolejce", result.Error);
        Assert.Single(_gitHub.Sent("PUT", "/contents/"));
        Assert.Empty(_gitHub.Issues);
    }
}
