using System.Text;
using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Odpowiedź pod zgłoszeniem: pliki, nieudane wysłanie i to, żeby napisany tekst nie zginął.</summary>
public sealed class ReplyTests
{
    [Fact]
    public async Task Reply_waits_for_a_file_that_is_still_being_read()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var details = await SelectedAsync(desk);
        details.ReplyText = "Patrz plik";
        using var gate = new ManualResetEventSlim();
        desk.Clipboard.Content = [Slow("dowod.txt", gate)];

        var adding = details.PasteCommand.ExecuteAsync(null);
        var sending = details.SendReplyCommand.ExecuteAsync(null);
        await Task.WhenAny(sending, Task.Delay(300));
        gate.Set();
        await adding;
        await sending;

        Assert.Contains("dowod.txt", Body(desk));
        Assert.Contains(desk.GitHub.Files.Keys, file => file.EndsWith("/dowod.txt", StringComparison.Ordinal));
        Assert.Empty(details.ReplyFiles);
    }

    [Fact]
    public async Task Reply_does_not_go_without_a_file_that_could_not_be_read()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var details = await SelectedAsync(desk);
        details.ReplyText = "Patrz plik";
        using var gate = new ManualResetEventSlim();
        desk.Clipboard.Content = [Sample.Unreadable("brak.txt") with { Open = () => gate.Wait(TimeSpan.FromSeconds(20)) ? throw new IOException("x") : Stream.Null }];

        var adding = details.PasteCommand.ExecuteAsync(null);
        var sending = details.SendReplyCommand.ExecuteAsync(null);
        await Task.WhenAny(sending, Task.Delay(300));
        gate.Set();
        await adding;
        await sending;

        Assert.Empty(desk.GitHub.Writes);
        Assert.Contains("brak.txt", details.ReplyProblem);
        Assert.Equal("Patrz plik", details.ReplyText);
        Assert.True(details.IsReady);
    }

    [Fact]
    public async Task Only_a_file_still_being_read_is_enough_for_a_reply()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var details = await SelectedAsync(desk);
        using var gate = new ManualResetEventSlim();
        desk.Clipboard.Content = [Slow("dowod.txt", gate)];

        var adding = details.PasteCommand.ExecuteAsync(null);
        var sending = details.SendReplyCommand.ExecuteAsync(null);
        await Task.WhenAny(sending, Task.Delay(300));
        gate.Set();
        await adding;
        await sending;

        Assert.Contains("dowod.txt", Body(desk));
    }

    [Fact]
    public async Task File_read_after_the_reply_was_dropped_does_not_come_back()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var details = await SelectedAsync(desk);
        details.ReplyText = "Tekst";
        using var gate = new ManualResetEventSlim();
        desk.Clipboard.Content = [Slow("stary.txt", gate)];
        var adding = details.PasteCommand.ExecuteAsync(null);

        desk.Dialogs.Answers.Enqueue("Usuń odpowiedź");
        details.CancelReplyCommand.Execute(null);
        gate.Set();
        await adding;

        Assert.Empty(details.ReplyFiles);
    }

    [Fact]
    public async Task Every_bad_file_is_named_and_the_good_ones_are_added()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var details = await SelectedAsync(desk);
        desk.Clipboard.Content = [Sample.File("1.txt", "x"), Sample.Unreadable("2.txt"), Sample.File("3.txt", "x"), Sample.Unreadable("4.txt"), Sample.File("5.txt", "x")];

        await details.PasteCommand.ExecuteAsync(null);

        Assert.Equal(["1.txt", "3.txt", "5.txt"], details.ReplyFiles.Select(file => file.FileName));
        Assert.Contains("2.txt", details.ReplyProblem);
        Assert.Contains("4.txt", details.ReplyProblem);
    }

    [Fact]
    public async Task Pictures_in_a_reply_have_different_names()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var details = await SelectedAsync(desk);
        await PasteAsync("A");
        await PasteAsync("B");
        details.RemoveFileCommand.Execute(details.ReplyFiles[0]);
        await PasteAsync("C");

        Assert.Equal(["zrzut-1.png", "zrzut-2.png"], details.ReplyFiles.Select(file => file.FileName).Order());

        Task PasteAsync(string content)
        {
            desk.Clipboard.Content = [Sample.File("", content, isImage: true)];
            return details.PasteCommand.ExecuteAsync(null);
        }
    }

    [Theory]
    [InlineData(403, "nie jest wysłana")]
    [InlineData(502, "Nie wiadomo")]
    public async Task Failed_reply_is_told_also_when_another_issue_is_selected(int status, string expected)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        using var gate = new ManualResetEventSlim();
        desk.GitHub.Add("a");
        desk.GitHub.Add("b");
        var list = desk.NewList(new GateHandler(desk.GitHub, request =>
            request.Method == HttpMethod.Post && gate.Wait(TimeSpan.FromSeconds(20)) ? FakeGitHub.Reply(status, "x") : null));
        await list.StartAsync();
        var (first, second) = (list.Rows[0], list.Rows[1]);
        list.Select([first]);
        list.Details!.ReplyText = "Tekst";

        var sending = list.Details.SendReplyCommand.ExecuteAsync(null);
        list.Select([second]);
        gate.Set();
        await sending;

        Assert.Contains(first.Number, list.Message);
        Assert.Contains(expected, list.Message);
        Assert.True(list.IsError);
        list.Select([first]);
        Assert.Equal("Tekst", list.Details!.ReplyText);
        Assert.Contains(expected, list.Details.ReplyProblem);
    }

    [Fact]
    public async Task Window_that_stays_open_names_the_reason_of_each_failed_reply()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        using var gate = new ManualResetEventSlim();
        desk.GitHub.Add("a");
        desk.GitHub.Add("b");
        var list = desk.NewList(new GateHandler(desk.GitHub, request =>
            request.Method == HttpMethod.Post && gate.Wait(TimeSpan.FromSeconds(20)) ? FakeGitHub.Reply(403, "x") : null));
        await list.StartAsync();
        list.Select([list.Rows[0]]);
        list.Details!.ReplyText = "Tekst";
        var sending = list.Details.SendReplyCommand.ExecuteAsync(null);
        list.Select([list.Rows[1]]);
        desk.Dialogs.Answers.Enqueue("Zamknij");
        var closing = list.CloseAsync();
        gate.Set();

        Assert.False(await closing);
        await sending;
        Assert.Contains("Okno zostaje", list.Message);
        Assert.Contains("nie jest wysłana", list.Message);
    }

    [Fact]
    public async Task Question_about_a_public_reply_names_the_issue()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Repositories["ktos/repo"]["private"] = false;
        var details = await SelectedAsync(desk);
        details.ReplyText = "Tekst";

        await details.SendReplyCommand.ExecuteAsync(null);

        Assert.Contains("#1", Assert.Single(desk.Dialogs.Questions));
        Assert.DoesNotContain("pliki", desk.Dialogs.Questions[0]); // Nie ma żadnych.
    }

    [Fact]
    public async Task Only_public_files_do_not_make_the_reply_public()
    {
        using var desk = new Desk(Desk.Program() with { SeparateFiles = true, FilesRepository = "ktos/pliki", FilesToken = Sample.Token });
        await desk.Ui;
        desk.GitHub.Repositories["ktos/pliki"]["private"] = false;
        var details = await SelectedAsync(desk);
        details.ReplyText = "Tekst";
        desk.Clipboard.Content = [Sample.File("a.txt", "x")];
        await details.PasteCommand.ExecuteAsync(null);

        await details.SendReplyCommand.ExecuteAsync(null);

        var question = Assert.Single(desk.Dialogs.Questions);
        Assert.Contains("Repozytorium na pliki jest publiczne", question);
        Assert.Contains("ktos/pliki", question);
        Assert.Contains("prywatnym", question);
    }

    private static AttachmentSource Slow(string name, ManualResetEventSlim gate) => new(name, false, () =>
    {
        gate.Wait(TimeSpan.FromSeconds(20));
        return new MemoryStream(Encoding.UTF8.GetBytes("x"));
    });

    private static async Task<IssueDetailsViewModel> SelectedAsync(Desk desk)
    {
        desk.GitHub.Add("a");
        var list = desk.NewList();
        await list.StartAsync();
        list.Select([list.Rows[0]]);
        list.ReplyCommand.Execute(null);
        return list.Details!;
    }

    private static string Body(Desk desk) => (string)Assert.Single(desk.GitHub.Comments.GetValueOrDefault("ktos/repo#1") ?? new JsonArray())!["body"]!;
}
