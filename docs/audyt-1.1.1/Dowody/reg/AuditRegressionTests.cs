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
        Assert.Equal(1, g.Issues.Count);
        g.HideIssues = false;
        g.Now = d.Time.Now = d.Time.Now.AddMinutes(5);
        await d.Sender.SendWaitingAsync(default);
        Assert.Empty(d.Queue.Waiting());
        Assert.Single(g.Requests.Where(PostIssue));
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
        Assert.Equal(1, g.Comments["ktos/repo#1"].Count);
    }

    [Fact]
    public async Task ChangingSettingsDoesNotRetargetAnApprovedReport()
    {
        using var d = new Desk(Desk.Program());
        await d.Queue.AddAsync(Sample.Report("route"), [], default, "ktos/repo");
        await d.Settings.UpdateAsync(c => c with { Programs = [Desk.Program() with { IssuesRepository = "ktos/pliki" }] });
        await d.Sender.SendWaitingAsync(default);
        Assert.False(d.GitHub.Writes.Any(x => x.Path.StartsWith("/repos/ktos/pliki/")));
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
        Assert.Equal(1, g.Files.Count);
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
        Assert.False(d.Dialogs.Questions.Any(q => q.Contains("Treść zgłoszenia zostaje w prywatnym repozytorium")));
    }

    [Fact]
    public async Task NoRecognizedCredentialInTransportMetadata()
    {
        using var d = new Desk(Sample.Profile());
        await d.Queue.AddAsync(Sample.Report("mask") with { Area=Sample.Token }, [Sample.File(Sample.Token+".txt","A")], default);
        await d.Sender.SendAsync("mask", default);
        Assert.False(d.GitHub.Writes.Any(x => x.Path.Contains(Sample.Token) || x.Body.Contains(Sample.Token)));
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
        Assert.Equal(1,d.GitHub.Issues.Count);
        Assert.True(cache!.Issues.Any(i=>i.Number==1));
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
