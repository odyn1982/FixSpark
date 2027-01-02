using FixSpark.Core;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace FixSpark.Tests;

// Testy oczekiwanego zachowania. Czerwone przypadki opisują stan przed naprawą.
// Wszystkie operacje HTTP przechodzą przez FakeGitHub z badanego commitu.
public sealed class AuditRegressionTests
{
    static bool PostIssue(Request r) => r.Method == "POST" && r.Path.EndsWith("/issues", StringComparison.Ordinal);

    [Theory]
    [InlineData(59)]
    [InlineData(60)]
    [InlineData(61)]
    [InlineData(301)]
    public async Task SingleIssueAfterLostResponse(int seconds)
    {
        using var d = new Desk(Desk.Program());
        var g = d.GitHub;
        await d.Queue.AddAsync(Sample.Report("lost"), [], default);
        g.After = x => { if (PostIssue(x)) throw new HttpRequestException("lost"); };
        await d.Sender.SendAsync("lost", default);
        Assert.Single(g.Issues);
        Assert.NotNull(d.Queue.Waiting().Single().Uncertain);
        g.After = null;
        g.HideIssues = true;
        g.Now = d.Time.Now = d.Time.Now.AddSeconds(seconds);
        d.Restart();
        await d.Sender.SendWaitingAsync(default);
        Assert.Single(g.Issues);
        g.HideIssues = false;
        g.Now = d.Time.Now = d.Time.Now.AddMinutes(5);
        await d.Sender.SendWaitingAsync(default);
        Assert.Empty(d.Queue.Waiting());
        Assert.Single(g.Requests, PostIssue);
    }

    [Fact]
    public async Task NoSecondReplyWithStaleComments()
    {
        using var d = new Desk(Desk.Program());
        await d.Ui;
        var g = d.GitHub;
        g.Add("test");
        var l = d.NewList();
        await l.StartAsync();
        l.Select(l.Rows);
        l.ReplyCommand.Execute(null);
        var details = l.Details!;
        details.ReplyText = "message";
        g.After = x => { if (x.Method == "POST" && x.Path.EndsWith("/comments")) throw new HttpRequestException("lost"); };
        await details.SendReplyCommand.ExecuteAsync(null);
        g.After = null;
        g.Now = d.Time.Now = d.Time.Now.AddMinutes(5);
        g.Before = x => x.Method == "GET" && x.Path.EndsWith("/comments") ? FakeGitHub.Json(200, new JsonArray()) : null;
        await details.SendReplyCommand.ExecuteAsync(null);
        await l.CloseAsync();
        Assert.Single(g.Comments["ktos/repo#1"]);
    }

    [Fact]
    public async Task ChangingSettingsDoesNotRetargetAnApprovedReport()
    {
        using var d = new Desk(Desk.Program());
        await d.Queue.AddAsync(Sample.Report("route"), [], default, "ktos/repo");
        await d.Settings.UpdateAsync(c => c with { Programs = [Desk.Program() with { IssuesRepository = "ktos/pliki" }] });
        await d.Sender.SendWaitingAsync(default);
        Assert.DoesNotContain(d.GitHub.Writes, x => x.Path.StartsWith("/repos/ktos/pliki/"));
    }

    [Fact]
    public async Task MissingProgramDoesNotSelectThePreviousTargetForIncomingData()
    {
        using var d = new Desk(Desk.Program());
        await d.Ui;
        var r = d.Report;
        await r.StartAsync();
        await r.Checking;
        await r.ReceiveAsync(new StartData(new("Removed", ReportKind.Bug, null, null, "incoming", "ctx", null), null));
        r.Description = "details";
        await r.SendCommand.ExecuteAsync(null);
        await r.LastSend;
        await r.Checking;
        await r.DraftSaving;
        Assert.Empty(d.GitHub.Issues);
    }

    [Fact]
    public async Task CheckFilesBeforeEachUpload()
    {
        using var d = new Desk(Sample.Profile());
        var g = d.GitHub;
        await d.Queue.AddAsync(Sample.Report("turn"), [Sample.File("a.txt","A"), Sample.File("b.txt","B")], default);
        g.After = x => { if (x.Method == "PUT") g.Repositories["ktos/pliki"]["private"] = false; };
        await d.Sender.SendAsync("turn", default);
        Assert.Single(g.Files);
        Assert.True(d.Queue.Waiting().Single().NeedsConsent);
    }

    [Fact]
    public async Task CheckVisibilityAfterTypeLookup()
    {
        using var d = new Desk(Desk.Program());
        var g = d.GitHub;
        await d.Queue.AddAsync(Sample.Report("type"), [], default);
        g.After = x => { if (x.Path.EndsWith("/issue-types")) g.Repositories["ktos/repo"]["private"] = false; };
        await d.Sender.SendAsync("type", default);
        Assert.Empty(g.Issues);
    }

    [Fact]
    public async Task NoPrivateBodyAssuranceForPublicOverflowFile()
    {
        using var d = new Desk(Desk.Program() with { SeparateFiles=true, FilesRepository="ktos/pliki", FilesToken=Sample.Token });
        await d.Ui;
        d.GitHub.Repositories["ktos/pliki"]["private"] = false;
        var r = await d.TypedAsync();
        r.Description = new string('a',28001);
        await r.SendCommand.ExecuteAsync(null);
        await r.DraftSaving;
        Assert.DoesNotContain(d.Dialogs.Questions, q => q.Contains("Treść zgłoszenia zostaje w prywatnym repozytorium"));
    }

    [Fact]
    public async Task NoRecognizedCredentialInTransportMetadata()
    {
        using var d = new Desk(Sample.Profile());
        await d.Queue.AddAsync(Sample.Report("mask") with { Area=Sample.Token }, [Sample.File(Sample.Token+".txt","A")], default);
        await d.Sender.SendAsync("mask", default);
        Assert.DoesNotContain(d.GitHub.Writes, x => x.Path.Contains(Sample.Token) || x.Body.Contains(Sample.Token));
    }

    [Fact]
    public async Task AConflictingFileIsNotSuccess()
    {
        using var d = new Desk(Sample.Profile());
        var g = d.GitHub;
        await d.Queue.AddAsync(Sample.Report("bytes"), [Sample.File("x.txt","NEW")], default);
        g.After = x => { if (x.Method == "PUT") throw new HttpRequestException("lost"); };
        await d.Sender.SendAsync("bytes", default);
        g.After = null;
        g.Files[g.Files.Keys.Single()] = "OTHER";
        await d.Sender.SendAsync("bytes", default);
        Assert.False(g.Issues.Count > 0 && g.Files.Values.All(value => value!="NEW"));
    }

    [Fact]
    public async Task MetadataFailureCannotSilentlyRemoveAllLabels()
    {
        using var d = new Desk(Desk.Program());
        await d.Queue.AddAsync(Sample.Report("labels"), [], default);
        d.GitHub.Before = x => PostIssue(x) && x.Json["labels"] != null ? FakeGitHub.Reply(422,"validation") : null;
        var result = await d.Sender.SendAsync("labels", default);
        Assert.False(result.Number != null && result.Error == null && d.GitHub.Requests.Last(PostIssue).Json["labels"] == null);
    }

    [Fact]
    public async Task ChangedTextNeedsNewPublicConsent()
    {
        using var d = new Desk(Desk.Program());
        await d.Ui;
        var g = d.GitHub;
        g.Repositories["ktos/repo"]["private"] = false;
        var j = g.Add("A","X");
        var l = d.NewList();
        await l.StartAsync();
        l.Select(l.Rows);
        await l.EditCommand.ExecuteAsync(null);
        var ed = d.Dialogs.Edit!;
        ed.Description = "V1";
        d.Dialogs.Answers.Enqueue("Zapisz publicznie");
        g.Before = x => x.Method == "PATCH" ? FakeGitHub.Reply(403,"refused") : null;
        await ed.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(ed.Problem);
        g.Before = null;
        ed.Description = "V2";
        await ed.SaveCommand.ExecuteAsync(null);
        await l.CloseAsync();
        Assert.False(j["body"]!.ToString()=="V2");
    }

    [Fact]
    public async Task TenDeletedDoNotProveThatAllAreGone()
    {
        using var d = new Desk(Desk.Program());
        await d.Ui;
        for(int i=1;i<=11;i++) d.GitHub.Add("row"+i);
        var l = d.NewList();
        await l.StartAsync();
        d.GitHub.Issues.RemoveRange(1,10);
        d.GitHub.HideIssues = true;
        await l.RefreshCommand.ExecuteAsync(null);
        await l.CacheSaving;
        var cache = new IssueCache(d.Folder.Path).Load("ktos/repo");
        await l.CloseAsync();
        Assert.Single(d.GitHub.Issues);
        Assert.Contains(cache!.Issues, i => i.Number == 1);
    }

    [Fact]
    public async Task DraftDoesNotHoldRemovedBytes()
    {
        using var d=new Desk(Desk.Program());
        var bytes = SaveThenRemove(d.Queue);
        await Task.Yield();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(bytes.IsAlive);
        GC.KeepAlive(d.Queue);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference SaveThenRemove(ReportQueue q)
    {
        byte[] bytes = new byte[1024*1024];
        q.SaveDraft(Sample.Report(),[new AttachmentSource("a.bin",false,()=>new MemoryStream(bytes))]);
        q.SaveDraft(Sample.Report(),[]);
        return new WeakReference(bytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(999)]
    public async Task ShutdownMustHoldUntilTheLatestDraftIsDurable(int milliseconds)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.Time.Endless.Add(TimeSpan.FromSeconds(1));
        var report = await desk.TypedAsync();
        report.Title = "LAST";
        desk.Time.Now += TimeSpan.FromMilliseconds(milliseconds);
        Assert.False(report.CanEndSession);
        Assert.True(await report.FlushDraftAsync());
        Assert.True(report.CanEndSession);
        Assert.Equal("LAST", desk.Queue.LoadDraft()!.Report.Title);
    }

    [Fact]
    public async Task FilesAndProfileArePinnedAndMovingClearsPublicConsent()
    {
        using var desk = new Desk(Sample.Profile());
        var profile = desk.Settings.Current.Programs[0];
        var queue = desk.Queue;
        var report = Sample.Report("move") with { PublicAllowed = PublicPart.All };
        var route = ReportDestination.For(desk.Settings.Current, profile, null);
        await queue.AddAsync(report, [Sample.File("a.txt", "a")], default, route.Issues, route);
        await desk.Settings.UpdateAsync(config => config with { Programs = [profile with { FilesRepository = "ktos/repo" }] });
        var result = await desk.Sender.SendAsync("move", default);
        var change = Assert.IsType<DestinationChange>(result.Change);
        Assert.Empty(desk.GitHub.Writes);
        Assert.True(queue.Bind("move", change.Previous, change.Next, true));
        Assert.False(queue.Bind("move", change.Previous, change.Next, true));
        Assert.Equal(PublicPart.None, Assert.Single(queue.Waiting()).Report.PublicAllowed);
        await desk.Settings.UpdateAsync(config => config with { Programs = [config.Programs[0] with { Id = "recreated" }] });
        Assert.NotNull((await desk.Sender.SendAsync("move", default)).Change);
        Assert.Empty(desk.GitHub.Writes);
    }

    [Fact]
    public async Task ChangedIdDuringUploadStopsTheNextWrite()
    {
        using var desk = new Desk(Sample.Profile());
        await desk.Queue.AddAsync(Sample.Report(), [Sample.File("a", "1"), Sample.File("b", "2")], default);
        desk.GitHub.After = r => { if (r.Method == "PUT") desk.GitHub.Repositories["ktos/pliki"]["id"] = 42; };
        await desk.Sender.SendWaitingAsync(default);
        Assert.Single(desk.GitHub.Files);
        Assert.NotNull(Assert.Single(Assert.Single(desk.Queue.Waiting()).Sent).Sha256);
        Assert.NotNull((await desk.Sender.SendAsync("abc123", default)).Change);
        Assert.Empty(desk.GitHub.Issues);
    }

    [Fact]
    public async Task RetryAfterConflictChecksVisibilityBeforeAnotherPut()
    {
        using var desk = new Desk(Sample.Profile());
        await desk.Queue.AddAsync(Sample.Report(), [Sample.File("a", "1")], default);
        desk.GitHub.Before = r =>
        {
            if (r.Method != "PUT") return null;
            desk.GitHub.Repositories["ktos/pliki"]["private"] = false;
            return FakeGitHub.Reply(409, "conflict");
        };
        Assert.True((await desk.Sender.SendAsync("abc123", default)).NeedsConsent);
        Assert.Single(desk.GitHub.Writes);
        Assert.Empty(desk.GitHub.Issues);
    }

    [Fact]
    public async Task RetryAfterValidationChecksVisibilityBeforeAnotherPost()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        desk.GitHub.Before = r =>
        {
            if (!PostIssue(r)) return null;
            desk.GitHub.Repositories["ktos/repo"]["private"] = false;
            return FakeGitHub.Reply(422, "validation");
        };
        Assert.True((await desk.Sender.SendAsync("abc123", default)).NeedsConsent);
        Assert.Single(desk.GitHub.Writes);
        Assert.Empty(desk.GitHub.Issues);
    }

    [Fact]
    public async Task ApprovedRetryReconcilesOneLastTime()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        desk.GitHub.After = r => { if (PostIssue(r)) throw new HttpRequestException("lost"); };
        await desk.Sender.SendWaitingAsync(default);
        desk.GitHub.After = null;
        desk.GitHub.HideIssues = true;
        desk.Time.Now += TimeSpan.FromMinutes(2);
        var attempt = (await desk.Sender.SendAsync("abc123", default)).UncertainAttempt;
        Assert.True(desk.Queue.AllowResend("abc123", Assert.IsType<UncertainIssue>(attempt)));
        desk.GitHub.HideIssues = false;
        Assert.Equal(1, (await desk.Sender.SendAsync("abc123", default)).Number);
        Assert.Single(desk.GitHub.Writes);
    }

    [Fact]
    public async Task SameMarkerOnTwoIssuesRequiresReview()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        desk.Queue.MarkUncertain("abc123", new("ktos/repo", 1, desk.Time.Now));
        desk.GitHub.AddIssue(ReportText.Marker("abc123"));
        desk.GitHub.AddIssue(ReportText.Marker("abc123"));
        Assert.Null((await desk.Sender.SendAsync("abc123", default)).Number);
        Assert.Single(desk.Queue.Waiting());
        Assert.Empty(desk.GitHub.Writes);
    }

    [Fact]
    public async Task OneHundredFailedReportsNeedOnlyTwoReadsEach()
    {
        using var desk = new Desk(Desk.Program());
        for (int i = 0; i < 100; i++)
            await desk.Queue.AddAsync(Sample.Report("r" + i), [], default);
        desk.GitHub.Before = _ => FakeGitHub.Reply(403, "denied");
        int before = desk.Queue.Reads;
        Assert.Equal(100, (await desk.Sender.SendWaitingAsync(default)).Count);
        Assert.Equal(200, desk.Queue.Reads - before);
        Assert.Empty(desk.GitHub.Writes);
    }

    [Fact]
    public async Task ProposalLeavesThirdPartyContentIntact()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var issue = desk.GitHub.Add("A", "B");
        var list = desk.NewList();
        await list.StartAsync();
        list.Select(list.Rows);
        await list.EditCommand.ExecuteAsync(null);
        var edit = desk.Dialogs.Edit!;
        edit.Description = "V4";
        issue["body"] = "V3 third.txt";
        desk.Dialogs.Proposal = true;
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.True(edit.IsProposal);
        Assert.Equal("V3 third.txt", issue["body"]!.ToString());
        Assert.Contains("V4", Assert.Single(desk.GitHub.Comments["ktos/repo#1"])!["body"]!.ToString());
        Assert.DoesNotContain(desk.GitHub.Writes, r => r.Method == "PATCH");
        await list.CloseAsync();
    }

    [Theory]
    [InlineData("opis.txt", 28000)]
    [InlineData("dane.txt", 8000)]
    [InlineData("linki.txt", 4000)]
    public async Task CopiesAreNamedAndRequireSeparateConsent(string name, int limit)
    {
        using var desk = new Desk(Sample.Profile());
        await desk.Ui;
        desk.GitHub.Repositories["ktos/pliki"]["private"] = false;
        var report = await desk.TypedAsync();
        void Fill(int n)
        {
            string value = string.Concat(Enumerable.Repeat("x ", n / 2)) + (n % 2 == 1 ? "x" : "");
            if (name == "opis.txt") report.Description = value;
            if (name == "dane.txt")
            {
                Assert.True(report.Prefill(new(null, null, null, null, "Tytuł", value, null), replace: true));
                report.Description = "Opis";
            }
            if (name == "linki.txt")
            {
                const string link = "https://example.com/";
                report.Links = string.Join('\n', Enumerable.Repeat(link + new string('x', 975), 3)
                    .Append(link + new string('x', 975 + n - limit)));
            }
        }
        Fill(limit);
        Assert.DoesNotContain(name, report.PublicWarning);
        Fill(limit + 1);
        await report.Checking;
        await report.PreviewCommand.ExecuteAsync(null);
        Assert.Contains(name, report.PublicWarning);
        Assert.Contains(name, desk.Dialogs.Preview!.PublicWarning);
        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await report.SendCommand.ExecuteAsync(null);
        await report.DraftSaving;
        Assert.Contains(name, desk.Dialogs.Questions[^1]);
        Assert.Contains("ktos/pliki", desk.Dialogs.Questions[^1]);
        Assert.Empty(desk.GitHub.Writes);
        Assert.Empty(desk.Queue.Waiting());
    }

    [Fact]
    public async Task PendingCommentIsReconciledAcrossInstances()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var github = desk.GitHub;
        github.Add("Title");
        var list = desk.NewList();
        await list.StartAsync();
        var row = Assert.Single(list.Rows);
        var issue = row.Issue;
        GitHubIssues Open() => new(new GitHubClient(desk.Http, desk.Time), () => desk.Settings.Current,
            desk.Time, new IssueCache(desk.Folder.Path));
        github.After = r => { if (r.Method == "POST") throw new HttpRequestException("lost"); };
        await Assert.ThrowsAsync<UncertainReplyException>(() => Open().AddCommentAsync(issue, "Test", [], default));
        github.After = null;
        await Assert.ThrowsAsync<EarlierReplyException>(() => Open().AddCommentAsync(issue, "Test", [], default));
        Assert.Single(github.Comments["ktos/repo#1"]);
        await list.CloseAsync();
    }

    [Fact]
    public async Task PublicCopiesCanBeApprovedAndSentOnce()
    {
        using var desk = new Desk(Sample.Profile());
        await desk.Ui;
        desk.GitHub.Repositories["ktos/pliki"]["private"] = false;
        var report = await desk.TypedAsync();
        report.Description = new string('a', 28001);
        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        desk.Dialogs.Answers.Enqueue("Opublikuj pełną treść");
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        await report.DraftSaving;
        Assert.Single(desk.GitHub.Files);
        Assert.Single(desk.GitHub.Issues);
    }

    [Fact]
    public async Task ModifiedLocalFileCannotReplaceApprovedContent()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Queue.AddAsync(Sample.Report(), [Sample.File("a.txt", "AAA")], default);
        File.WriteAllText(desk.Folder.File("kolejka/abc123/pliki/a.txt"), "BBB");
        var result = await desk.Sender.SendAsync("abc123", default);
        Assert.Contains("zmienił", result.Error);
        Assert.Empty(desk.GitHub.Files);
        Assert.Empty(desk.GitHub.Issues);
    }

    [Fact]
    public async Task QuotedMarkerIsNotProofOfSuccess()
    {
        using var d = new Desk(Desk.Program());
        var g = d.GitHub;
        var report=Sample.Report("quoted");
        await d.Queue.AddAsync(report,[],default);
        g.After=x=>{if(PostIssue(x))throw new HttpRequestException("lost");};
        await d.Sender.SendAsync(report.Id,default);
        g.After=null;
        g.Add("Related","Quote\n> "+ReportText.Marker(report.Id)+"\nOther text");
        var recovered=await d.Sender.SendAsync(report.Id,default);
        Assert.Equal(1,recovered.Number);
    }
}
