using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class SendingViewModelTests
{
    [Fact]
    public async Task Waiting_reports_are_shown_and_sent_once_after_a_start()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        desk.Queue.MarkFailed("abc123", "Brak internetu.");
        using var stop = new CancellationTokenSource();
        var sent = new TaskCompletionSource();
        desk.GitHub.After = request =>
        {
            if (request.Method == "POST")
            {
                stop.CancelAfter(500);
                sent.TrySetResult();
            }
        };

        var running = desk.Sending.StartAsync(stop.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => desk.Sending.StartAsync(stop.Token));
        await sent.Task;
        await running;

        Assert.True(Assert.Single(desk.Sending.Items).IsDone);
        Assert.Single(desk.GitHub.Issues);
    }

    [Fact]
    public async Task Report_waiting_its_turn_says_so()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var first = Sample.Report("a1") with { Title = "Pierwsze" };
        var second = Sample.Report("a2") with { Title = "Drugie" };
        await desk.Queue.AddAsync(first, [], default);
        await desk.Queue.AddAsync(second, [], default);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        desk.GitHub.Before = _ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return null;
        };

        var sendingFirst = desk.Sending.SendAsync(first);
        started.Wait(TimeSpan.FromSeconds(30));
        var sendingSecond = desk.Sending.SendAsync(second);

        Assert.Equal("Wysyłam…", desk.Sending.Items.Single(item => item.Id == "a1").Status);
        var waiting = desk.Sending.Items.Single(item => item.Id == "a2");
        Assert.Contains("swoją kolej", waiting.Status);
        Assert.Contains("Pierwsze", waiting.Status);
        Assert.True(waiting.IsWorking);

        release.Set();
        await Task.WhenAll(sendingFirst, sendingSecond);
        Assert.All(desk.Sending.Items, item => Assert.True(item.IsDone));
    }

    /// <summary>„Wyślij mimo to” po zmianie repozytorium, gdy starego nie da się sprawdzić.</summary>
    [Theory]
    [InlineData(7, "Poprzednia próba poszła do repozytorium")]
    [InlineData(0, "To zgłoszenie wróciło z kopii zapasowej")]
    public async Task Unverifiable_attempt_offers_send_anyway(int repositoryId, string text)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        desk.Queue.MarkUncertain("abc123", new("ktos/dawne", repositoryId, desk.Time.Now.AddHours(-1)));

        await desk.Sending.SendAsync(Sample.Report());

        var item = Assert.Single(desk.Sending.Items);
        Assert.True(item.NeedsAgreement);
        Assert.Contains("ktos/dawne", item.Status);
        await desk.Sending.AgreeCommand.ExecuteAsync(item);
        Assert.Empty(desk.GitHub.Writes);

        desk.Dialogs.Answers.Enqueue("Wyślij mimo to");
        await desk.Sending.AgreeCommand.ExecuteAsync(item);
        Assert.True(item.IsDone);
        Assert.Contains("ktos/dawne", desk.Dialogs.Questions[^1]);
        Assert.Contains(text, desk.Dialogs.Questions[^1]);
    }

    [Fact]
    public async Task Waiting_report_can_be_retried_and_removed_after_a_question()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Before = _ => FakeGitHub.Reply(503, "x");
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        await desk.Sending.SendAsync(Sample.Report());
        var item = Assert.Single(desk.Sending.Items);
        Assert.False(item.IsDone);
        Assert.False(item.NeedsAgreement);
        Assert.NotEqual("", item.Status);

        await desk.Sending.RemoveCommand.ExecuteAsync(item);
        Assert.Single(desk.Queue.Waiting());

        desk.GitHub.Before = null;
        desk.Time.Now += TimeSpan.FromHours(1);
        await desk.Sending.RetryCommand.ExecuteAsync(item);
        Assert.True(item.IsDone);

        // Wysłane znika z okna bez pytania.
        var questions = desk.Dialogs.Questions.Count;
        await desk.Sending.RemoveCommand.ExecuteAsync(item);
        Assert.Empty(desk.Sending.Items);
        Assert.Equal(questions, desk.Dialogs.Questions.Count);
    }

    [Fact]
    public async Task Removed_waiting_report_is_gone_from_the_disk()
    {
        using var desk = new Desk(Desk.Program() with { IssuesToken = null });
        await desk.Ui;
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        await desk.Sending.SendAsync(Sample.Report());

        desk.Dialogs.Answers.Enqueue("Usuń zgłoszenie");
        await desk.Sending.RemoveCommand.ExecuteAsync(desk.Sending.Items[0]);

        Assert.Empty(desk.Sending.Items);
        Assert.Empty(desk.Queue.Waiting());
    }

    /// <summary>Wyniki z tła przychodzą od razu, a nie po całej partii, w której zdążyły się zestarzeć.</summary>
    [Fact]
    public async Task Report_sent_again_during_a_batch_stays_sent()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.Time.Endless.Add(TimeSpan.FromMinutes(5));
        foreach (var (id, minute) in new[] { ("a1", 0), ("a2", 1), ("a3", 2) })
        {
            await desk.Queue.AddAsync(Sample.Report(id) with { Title = id, CreatedAt = desk.Time.Now.AddMinutes(minute) }, [], default);
        }

        using var secondStarted = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var isFirst = true;
        desk.GitHub.Before = _ =>
        {
            if (isFirst)
            {
                isFirst = false;
                return FakeGitHub.Reply(503, "x");
            }

            if (desk.Sender.CurrentId == "a2" && !secondStarted.IsSet)
            {
                secondStarted.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            }

            return null;
        };
        using var stop = new CancellationTokenSource();
        var running = desk.Sending.StartAsync(stop.Token);
        await Desk.UntilAsync(() => secondStarted.IsSet);
        var item = desk.Sending.Items.Single(item => item.Id == "a1");
        await Desk.UntilAsync(() => item.IsProblem);

        var retrying = desk.Sending.RetryCommand.ExecuteAsync(item);
        release.Set();
        await retrying;
        await Desk.UntilAsync(() => desk.Sending.Items.All(item => item.IsDone));

        Assert.Contains("#", item.Status);
        Assert.False(item.CanRetry);
        Assert.Equal(3, desk.GitHub.Issues.Count);
        stop.Cancel();
        await running;
    }

    /// <summary>Wynik z tła dotarł do okna dopiero po kliknięciu „Spróbuj teraz”.</summary>
    [Fact]
    public async Task Late_background_result_does_not_change_a_newer_attempt()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.Time.Endless.Add(TimeSpan.FromMinutes(5));
        var late = new List<Action>();
        var sending = new SendingViewModel(desk.Queue, desk.Sender, desk.Dialogs, action =>
        {
            lock (late)
            {
                late.Add(action);
            }
        });
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        desk.GitHub.Before = _ => FakeGitHub.Reply(503, "x");
        using var stop = new CancellationTokenSource();
        var running = sending.StartAsync(stop.Token);
        await Desk.UntilAsync(() => Late().Count == 3);
        var background = Late();
        using var release = new ManualResetEventSlim();
        desk.GitHub.Before = _ =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return null;
        };

        var item = Assert.Single(sending.Items);
        var again = sending.SendAsync(item.Report);
        background.ForEach(action => action());
        Assert.True(item.IsWorking);
        Assert.False(item.IsProblem);

        release.Set();
        await again;
        background.ForEach(action => action());
        Assert.True(item.IsDone);
        Assert.Contains("#1", item.Status);
        stop.Cancel();
        await running;

        List<Action> Late()
        {
            lock (late)
            {
                return [.. late];
            }
        }
    }
}
