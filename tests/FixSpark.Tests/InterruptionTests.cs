using System.Net;
using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Zamknięcie programu w dowolnej chwili i losowe awarie: zgłoszenie dociera zawsze i zawsze raz.</summary>
public sealed class InterruptionTests
{
    private static ProgramProfile Program(bool separate) =>
        separate ? Sample.Profile() : Sample.Profile() with { SeparateFiles = false, FilesRepository = null, FilesToken = null };

    /// <summary>Stan dysku z chwili zapytania zostaje, a wszystko późniejsze ginie, tak jak po zabiciu procesu.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Program_killed_at_any_request_sends_the_report_once(bool separate)
    {
        var points = 0;
        for (var stopAt = 0; ; stopAt++)
        {
            var isReached = false;
            foreach (var isAfter in new[] { false, true })
            {
                using var folder = new TempFolder();
                var (live, copy) = (folder.File("a"), folder.File("b"));
                var (gitHub, time) = (new FakeGitHub(), new ManualTime());
                var config = AppConfig.Default with { Programs = [Program(separate)] };
                var queue = new ReportQueue(live);
                await queue.AddAsync(Sample.Report() with { Log = "wpis" }, [Sample.File("a.png", "a", true), Sample.File("b.txt", "b")], default);
                queue.SaveDraft(Sample.Report(), []);
                var (number, isDead) = (-1, false);
                gitHub.Before = _ =>
                {
                    number += isDead ? 0 : 1;
                    if (!isDead && number == stopAt && !isAfter)
                    {
                        Kill();
                    }

                    return isDead ? throw new HttpRequestException("koniec") : null;
                };
                gitHub.After = _ =>
                {
                    if (number == stopAt && isAfter)
                    {
                        Kill();
                        throw new HttpRequestException("koniec");
                    }
                };
                await new ReportSender(new HttpClient(gitHub), queue, () => config, time).SendAsync("abc123", default);
                if (!isDead)
                {
                    continue;
                }

                (isReached, points) = (true, points + 1);
                (gitHub.Before, gitHub.After) = (null, null);
                gitHub.Now = time.Now = time.Now.AddMinutes(3);
                var next = new ReportQueue(copy);
                Assert.Null(next.LoadDraft());

                var sender = new ReportSender(new HttpClient(gitHub), next, () => config, time);
                var result = await sender.SendAsync("abc123", default);
                if (result.UncertainAttempt is { } uncertain)
                {
                    Assert.Empty(gitHub.Issues);
                    Assert.True(next.AllowResend("abc123", uncertain));
                    result = await sender.SendAsync("abc123", default);
                }

                Assert.True(result.Number is not null, $"{stopAt}, {isAfter}: {result.Error}");
                Assert.Single(gitHub.Issues);
                Assert.Equal(3, gitHub.Files.Count);
                Assert.Empty(next.Waiting());

                void Kill()
                {
                    CopyFolder(live, copy);
                    isDead = true;
                }
            }

            if (!isReached)
            {
                break;
            }
        }

        Assert.True(points > 10, $"Sprawdzone miejsca: {points}");
    }

    /// <summary>Ten sam ciąg losowych awarii za każdym razem, z zamykaniem programu pomiędzy próbami.</summary>
    [Fact]
    public async Task Random_failures_never_make_a_second_issue()
    {
        var random = new Random(20261226);
        for (var run = 0; run < 200; run++)
        {
            using var folder = new TempFolder();
            var (gitHub, time) = (new FakeGitHub(), new ManualTime());
            gitHub.Types = random.Next(2) == 0 ? new JsonArray(new JsonObject { ["name"] = "Bug", ["is_enabled"] = true }) : null;
            var config = AppConfig.Default with { Programs = [Program(random.Next(2) == 0)] };
            var queue = new ReportQueue(folder.Path);
            await queue.AddAsync(Sample.Report() with { Log = random.Next(2) == 0 ? "wpis" : null }, [Sample.File("a.png", "a", true)], default);
            var sender = Sender();
            var (hiddenUntil, isCalm) = (DateTimeOffset.MinValue, false);
            gitHub.Before = _ =>
            {
                gitHub.Now = time.Now += TimeSpan.FromSeconds(random.Next(3));
                gitHub.HideIssues = hiddenUntil > time.Now;
                return isCalm ? null : random.Next(14) switch
                {
                    0 => throw new HttpRequestException("x"),
                    1 => FakeGitHub.Reply(500, "x"),
                    2 => FakeGitHub.Reply(502, "x"),
                    3 => FakeGitHub.Reply(403, "You have exceeded a secondary rate limit"),
                    4 => FakeGitHub.Reply(429, "x", ("Retry-After", "30")),
                    5 when random.Next(3) == 0 => FakeGitHub.Reply(401, "x"),
                    6 when random.Next(3) == 0 => FakeGitHub.Reply(422, "x"),
                    7 when random.Next(3) == 0 => FakeGitHub.Reply(409, "x"),
                    8 when random.Next(3) == 0 => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") },
                    _ => null,
                };
            };
            gitHub.After = request =>
            {
                if (request.Method == "POST" && request.Path.EndsWith("/issues", StringComparison.Ordinal))
                {
                    hiddenUntil = time.Now.AddSeconds(random.Next(50)); // Lista nie pokazuje nowego zgłoszenia od razu.
                }

                if (!isCalm && random.Next(5) == 0)
                {
                    throw random.Next(2) == 0 ? new HttpRequestException("x") : new TaskCanceledException("x");
                }
            };

            for (var attempt = 0; attempt < 60 && queue.Waiting().Count > 0; attempt++)
            {
                isCalm = attempt > 40;
                var result = await sender.SendAsync("abc123", default);
                if (result.UncertainAttempt is { } uncertain && gitHub.Issues.Count == 0)
                    Assert.True(queue.AllowResend("abc123", uncertain));
                time.Now = time.Now.AddMinutes(random.Next(3) == 0 ? 0.2 : 5);
                if (random.Next(4) == 0)
                {
                    queue = new ReportQueue(folder.Path);
                    sender = Sender();
                }
            }

            Assert.True(gitHub.Issues.Count == 1, $"Przebieg {run}: zgłoszeń {gitHub.Issues.Count}");
            Assert.Empty(queue.Waiting());

            ReportSender Sender() => new(new HttpClient(gitHub), queue, () => config, time);
        }
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (var folder in Directory.GetDirectories(from))
        {
            CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
        }
    }
}
