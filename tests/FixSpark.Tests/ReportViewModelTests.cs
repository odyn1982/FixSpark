using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class ReportViewModelTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    private static AttachmentSource Pasted() => new("", true, () => new MemoryStream(Png));

    private static Report Waiting(Desk desk) => Assert.Single(desk.Queue.Waiting()).Report;

    [Fact]
    public async Task First_start_opens_settings()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.Dialogs.OnSettings = () => Task.Run(() => desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program()] })).Wait();

        await desk.Report.StartAsync();

        Assert.Equal(1, desk.Dialogs.SettingsShown);
        Assert.Equal("Mój program", desk.Report.Program?.Name);
    }

    [Fact]
    public async Task Start_with_programs_does_not_open_settings_and_picks_the_last_one()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi"));
        await desk.Ui;
        await desk.Report.StartAsync();
        Assert.Equal("p1", desk.Report.Program?.Id);
        desk.Report.Program = desk.Report.Programs[1];
        await desk.Report.Remembering;

        var next = desk.NewReport();
        await next.StartAsync();

        Assert.Equal(0, desk.Dialogs.SettingsShown);
        Assert.Equal("p2", next.Program?.Id);
        Assert.Equal("p2", desk.Store.Load().LastProgramId);
    }

    [Fact]
    public async Task Changing_the_program_changes_areas_and_services()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi") with { Areas = ["Wykres"], Services = [] });
        await desk.Ui;
        await desk.Report.StartAsync();
        Assert.Equal([ReportViewModel.None, "Interfejs", "API"], desk.Report.Areas);
        Assert.Equal([ReportViewModel.None, "Sklep"], desk.Report.Services);
        Assert.True(desk.Report.HasServices);
        desk.Report.Area = "API";
        desk.Report.Service = "Sklep";

        desk.Report.Program = desk.Report.Programs[1];

        Assert.Equal([ReportViewModel.None, "Wykres"], desk.Report.Areas);
        Assert.Equal(ReportViewModel.None, desk.Report.Area);
        Assert.Equal(ReportViewModel.None, desk.Report.Service);
        Assert.False(desk.Report.HasServices);
    }

    [Fact]
    public async Task Area_kept_when_the_new_program_has_it()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi") with { Areas = ["Wykres", "API"] });
        await desk.Ui;
        await desk.Report.StartAsync();
        desk.Report.Area = "API";

        desk.Report.Program = desk.Report.Programs[1];

        Assert.Equal("API", desk.Report.Area);
    }

    /// <summary>Lista w oknie po podmianie programów wpisuje na chwilę „nic”; wybór ma zostać.</summary>
    [Fact]
    public async Task Changed_settings_keep_the_program_and_what_was_typed()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi"));
        await desk.Ui;
        var report = await desk.TypedAsync();
        report.Program = report.Programs[1];
        report.Area = "API";
        report.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(report.Programs))
            {
                report.Program = null;
            }
        };

        await desk.Settings.UpdateAsync(config => config with { Programs = [config.Programs[1] with { Name = "Drugi po zmianie", Areas = ["API", "Nowy"] }] });

        Assert.Equal("Drugi po zmianie", report.Program?.Name);
        Assert.Equal("API", report.Area);
        Assert.Contains("Nowy", report.Areas);
        Assert.Equal("Zła kwota", report.Title);
    }

    [Fact]
    public async Task Bug_attaches_the_log_and_idea_does_not()
    {
        using var desk = new Desk();
        await desk.Ui;
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: desk.LogFile("wiersz dziennika"))] });
        var report = await desk.TypedAsync();
        Assert.True(report.IsBug);
        Assert.True(report.AttachLog);

        report.IsIdea = true;
        Assert.False(report.IsBug);
        Assert.False(report.AttachLog);

        report.IsBug = true;
        Assert.True(report.AttachLog);
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Contains(desk.GitHub.Files, file => file.Key.EndsWith("/dziennik.txt", StringComparison.Ordinal) && file.Value == "wiersz dziennika");
    }

    [Fact]
    public async Task Choice_about_the_log_survives_a_change_of_kind_and_a_restart()
    {
        using var desk = new Desk();
        await desk.Ui;
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: desk.LogFile("x"))] });
        var report = await desk.TypedAsync();
        report.AttachLog = false;
        report.IsIdea = true;
        report.IsBug = true;
        Assert.False(report.AttachLog);
        await report.CloseAsync();

        var next = desk.NewReport(new ReportQueue(desk.Folder.Path));
        await next.StartAsync();
        await next.Checking;

        Assert.Equal("Zła kwota", next.Title);
        Assert.False(next.AttachLog);
    }

    [Fact]
    public async Task Missing_log_stops_the_report_and_says_so()
    {
        using var desk = new Desk(Desk.Program(log: "/brak/dziennik.log"));
        await desk.Ui;
        var report = await desk.TypedAsync();

        await report.SendCommand.ExecuteAsync(null);

        Assert.True(report.IsError);
        Assert.Contains("dziennik", report.Message);
        Assert.Empty(desk.Queue.Waiting());
        report.AttachLog = false;
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Single(desk.GitHub.Issues);
    }

    [Fact]
    public void Log_is_read_while_the_program_writes_it()
    {
        using var folder = new TempFolder();
        var path = folder.File("program.log");
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        writer.Write(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(1, 1000).Select(i => $"wiersz {i} – ąę\n"))));
        writer.Flush();

        var lines = LogTail.Read(path).Split('\n');

        Assert.Equal(300, lines.Length);
        Assert.Equal("wiersz 701 – ąę", lines[0]);
        Assert.Equal("wiersz 1000 – ąę", lines[^1]);
    }

    [Fact]
    public void Huge_log_gives_only_its_end()
    {
        using var folder = new TempFolder();
        var path = folder.File("program.log");
        File.WriteAllText(path, string.Concat(Enumerable.Repeat(new string('ż', 5000) + "\r\n", 1000)) + "koniec\r\n");

        var text = LogTail.Read(path);

        Assert.EndsWith("koniec", text);
        Assert.InRange(text.Length, 100_000, 2_000_000);
        Assert.DoesNotContain('\uFFFD', text);
        Assert.DoesNotContain('\r', text);
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("windows-1250")]
    public void Log_in_an_older_encoding_is_readable(string encoding)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var folder = new TempFolder();
        var path = folder.File("program.log");
        File.WriteAllText(path, "zażółć\ngęślą", Encoding.GetEncoding(encoding));

        Assert.Equal("zażółć\ngęślą", LogTail.Read(path));
    }

    [Fact]
    public async Task Pasted_image_gets_a_thumbnail_and_can_be_removed()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        desk.Clipboard.Content = [Pasted()];

        await report.PasteCommand.ExecuteAsync(null);
        await report.PasteCommand.ExecuteAsync(null);

        Assert.Equal(["zrzut-1.png", "zrzut-2.png"], report.Attachments.Select(item => item.FileName));
        Assert.Equal("miniatura zrzut-1.png", report.Attachments[0].Thumbnail);
        Assert.Equal(Png.Length, report.Attachments[0].Size);

        report.RemoveCommand.Execute(report.Attachments[0]);
        Assert.Equal("zrzut-2.png", Assert.Single(report.Attachments).FileName);
        await report.PasteCommand.ExecuteAsync(null);
        Assert.Equal(2, report.Attachments.Select(item => item.FileName).Distinct().Count());
    }

    [Fact]
    public async Task Clipboard_with_an_image_and_its_file_gives_one_attachment()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        var path = desk.Folder.File("Zrzut z Greenshota.png");
        File.WriteAllBytes(path, Png);
        desk.Clipboard.Content = ClipboardFiles.From([path], () => new MemoryStream(Png));

        await report.PasteCommand.ExecuteAsync(null);

        var item = Assert.Single(report.Attachments);
        Assert.Equal("Zrzut z Greenshota.png", item.FileName);
        Assert.True(item.Source.IsImage);

        // Plik, którego już nie ma, nie zabiera obrazu ze schowka.
        var image = Assert.Single(ClipboardFiles.From([desk.Folder.File("usuniety.png")], () => new MemoryStream(Png)));
        Assert.Equal("", image.FileName);
        Assert.Empty(ClipboardFiles.From([], null));
    }

    /// <summary>Greenshot i poczta kasują swoje pliki tymczasowe, zanim zgłoszenie wyjdzie.</summary>
    [Fact]
    public async Task Attachment_survives_the_deletion_of_its_file()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        var path = desk.Folder.File("dane.csv");
        File.WriteAllText(path, "a;b");
        await report.AddFilesAsync([path]);
        File.Delete(path);

        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;

        Assert.Contains(desk.GitHub.Files, file => file.Key.EndsWith("/dane.csv", StringComparison.Ordinal) && file.Value == "a;b");
    }

    [Fact]
    public async Task Busy_clipboard_shows_a_message()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Report.StartAsync();
        desk.Clipboard.Busy = true;
        await desk.Report.PasteCommand.ExecuteAsync(null);
        Assert.Contains("Schowek jest zajęty", desk.Report.Message);
        Assert.True(desk.Report.IsError);

        desk.Clipboard.Busy = false;
        await desk.Report.PasteCommand.ExecuteAsync(null);
        Assert.Contains("nie ma obrazu ani pliku", desk.Report.Message);
        Assert.Empty(desk.Report.Attachments);
    }

    [Fact]
    public async Task Eleventh_file_and_a_file_over_25_MB_are_refused_with_a_reason()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        var big = desk.Folder.File("film.mp4");
        using (var stream = File.Create(big))
        {
            stream.SetLength(ReportText.MaxAttachmentBytes + 1);
        }

        var limit = desk.Folder.File("rowno.bin");
        using (var stream = File.Create(limit))
        {
            stream.SetLength(ReportText.MaxAttachmentBytes);
        }

        await report.AddFilesAsync([big, limit, desk.Folder.Path, desk.Folder.File("brak.txt")]);
        Assert.Equal("rowno.bin", Assert.Single(report.Attachments).FileName);
        Assert.Contains("„film.mp4” ma ponad 25 MB", report.Message);
        Assert.Contains("folder", report.Message);
        Assert.Contains("brak.txt", report.Message);

        desk.Clipboard.Content = [.. Enumerable.Repeat(Pasted(), 10)];
        await report.PasteCommand.ExecuteAsync(null);
        Assert.Equal(10, report.Attachments.Count);
        Assert.Contains("najwyżej 10", report.Message);
        Assert.True(report.IsError);
    }

    [Fact]
    public async Task Preview_shows_exactly_what_will_be_sent()
    {
        using var desk = new Desk();
        await desk.Ui;
        var log = desk.LogFile("wpis jan@example.com");
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: log), Desk.Program("p2", "Drugi")] });
        var report = await desk.TypedAsync();
        report.Area = "API";
        report.AiModel = "Claude";
        report.Description = "@ktos: " + new string('x', 30_000);
        report.Links = "https://example.com/a\nhttps://example.com/b";
        report.Prefill(new(null, null, null, null, null, null, null));
        desk.Clipboard.Content = [Pasted()];
        await report.PasteCommand.ExecuteAsync(null);

        await report.PreviewCommand.ExecuteAsync(null);
        var preview = desk.Dialogs.Preview!;
        File.AppendAllText(log, "\nwpis po podglądzie");
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;

        var issue = Assert.Single(desk.GitHub.Sent("POST", "/issues")).Json;
        Assert.Equal((string)issue["title"]!, preview.Title);
        Assert.Equal(string.Join(", ", issue["labels"]!.AsArray().Select(label => (string)label!)), preview.Labels + ", bug");
        var body = System.Text.RegularExpressions.Regex.Replace((string)issue["body"]!, @"\(https://github\.com/[^)]*\)", "(adres-po-wysłaniu)");
        Assert.Equal(body, preview.Body);
        Assert.Equal(["opis.txt", "dziennik.txt"], preview.Texts.Select(text => text.Name));
        Assert.All(preview.Texts, text => Assert.Contains(desk.GitHub.Files, file => file.Key.EndsWith("/" + text.Name, StringComparison.Ordinal) && file.Value == text.Text));
        Assert.DoesNotContain("jan@example.com", preview.Texts[1].Text);
        Assert.Contains("zrzut-1.png", Assert.Single(preview.Attachments));
        Assert.Contains("ktos/repo", preview.Target);
        Assert.Contains(ReportSender.FilesBranch, preview.Files);
    }

    [Fact]
    public async Task Preview_works_before_everything_is_filled_in()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Report.StartAsync();

        await desk.Report.PreviewCommand.ExecuteAsync(null);

        Assert.Equal("", desk.Dialogs.Preview!.Title);
        Assert.Contains("Jan", desk.Dialogs.Preview.Body);
    }

    [Fact]
    public async Task Without_a_token_the_report_can_still_be_saved_to_a_file()
    {
        using var desk = new Desk(Desk.Program() with { IssuesToken = null });
        await desk.Ui;
        var report = await desk.TypedAsync();
        desk.Dialogs.SavePath = desk.Folder.File("zgłoszenie.zip");

        await report.SaveToFileCommand.ExecuteAsync(null);

        using var zip = ZipFile.OpenRead(desk.Dialogs.SavePath);
        Assert.Contains(zip.Entries, entry => entry.FullName == "zgloszenie.html");
        Assert.StartsWith("Mój program - Zła kwota", desk.Dialogs.SuggestedName);
        Assert.Contains("zgłoszenie.zip", report.Message);
        Assert.False(report.IsError);
        Assert.Equal("Zła kwota", report.Title);
        Assert.Empty(desk.GitHub.Requests);
        Assert.Empty(desk.Queue.Waiting());
    }

    [Fact]
    public async Task Without_a_token_the_sent_report_waits_and_says_why()
    {
        using var desk = new Desk(Desk.Program() with { IssuesToken = null });
        await desk.Ui;
        var report = await desk.TypedAsync();

        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;

        Assert.Contains("Brakuje tokenu", Assert.Single(report.Sending.Items).Status);
        Assert.Single(desk.Queue.Waiting());
    }

    [Theory]
    [InlineData("", "opis", "", "Wpisz tytuł")]
    [InlineData("tytuł", " ", "", "Wpisz opis")]
    [InlineData("tytuł", "opis", "ftp://example.com", "ftp://example.com")]
    public async Task Incomplete_report_is_not_sent_or_saved(string title, string description, string links, string message)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        (report.Title, report.Description, report.Links) = (title, description, links);
        desk.Dialogs.SavePath = desk.Folder.File("x.zip");

        await report.SendCommand.ExecuteAsync(null);
        Assert.Contains(message, report.Message);
        await report.SaveToFileCommand.ExecuteAsync(null);

        Assert.True(report.IsError);
        Assert.False(File.Exists(desk.Dialogs.SavePath));
        Assert.Empty(desk.Queue.Waiting());
        Assert.Equal(description, report.Description);
    }

    [Fact]
    public async Task Missing_part_message_goes_away_once_it_is_typed()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        (report.Title, report.Description) = ("", "");
        await report.SendCommand.ExecuteAsync(null);

        report.Description = "opis";
        Assert.DoesNotContain("Wpisz opis", report.Message);
        Assert.Contains("Wpisz tytuł", report.Message);

        report.Title = "tytuł";
        Assert.Null(report.Message);
    }

    [Fact]
    public async Task Sending_puts_the_report_in_the_queue_first()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        var waiting = new List<string>();
        desk.GitHub.Requests.Clear();
        desk.GitHub.Before = request =>
        {
            waiting.AddRange(desk.Queue.Waiting().Select(queued => queued.Report.Title));
            return null;
        };

        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;

        Assert.NotEmpty(waiting);
        Assert.All(waiting, title => Assert.Equal("Zła kwota", title));
        Assert.Null(desk.Queue.LoadDraft());
        Assert.False(report.HasContent);
        var item = Assert.Single(report.Sending.Items);
        Assert.True(item.IsDone);
        Assert.Contains("#1", item.Status);
        report.Sending.OpenCommand.Execute(item);
        Assert.Equal(["https://github.com/ktos/repo/issues/1"], desk.Dialogs.Opened);
    }

    [Fact]
    public async Task Next_report_gets_its_own_id()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        for (var i = 0; i < 2; i++)
        {
            var report = await desk.TypedAsync();
            await report.SendCommand.ExecuteAsync(null);
            await report.LastSend;
        }

        Assert.Equal(2, desk.GitHub.Issues.Count);
        Assert.Equal(2, desk.GitHub.Issues.Select(issue => ((string)issue["body"]!).Split("<!-- ")[1]).Distinct().Count());
    }

    [Fact]
    public async Task Report_that_cannot_be_queued_stays_in_the_window()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        File.WriteAllText(desk.Folder.File("kolejka"), "plik zamiast folderu");

        await report.SendCommand.ExecuteAsync(null);

        Assert.True(report.IsError);
        Assert.Equal("Zła kwota", report.Title);
        await report.CloseAsync();
        Assert.Equal("Zła kwota", desk.Queue.LoadDraft()?.Report.Title);
    }

    [Fact]
    public async Task Draft_is_saved_while_the_person_types()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        report.Area = "API";
        report.Links = "https://example.com/a";
        desk.Clipboard.Content = [Pasted()];
        await report.PasteCommand.ExecuteAsync(null);
        await report.DraftSaving;

        var next = desk.NewReport(new ReportQueue(desk.Folder.Path));
        await next.StartAsync();

        Assert.Equal(("Zła kwota", "Kwota jest zła.", "API", "https://example.com/a"), (next.Title, next.Description, next.Area, next.Links));
        Assert.Equal("miniatura zrzut-1.png", Assert.Single(next.Attachments).Thumbnail);
        Assert.Contains(next.Notices, notice => notice.Contains("szkic"));
        Assert.True(next.HasContent);

        next.Title = next.Description = next.Links = "";
        next.RemoveCommand.Execute(next.Attachments[0]);
        await next.DraftSaving;
        Assert.Null(desk.Queue.LoadDraft());
    }

    /// <summary>Samo otwarcie okna i wybór na listach nie mogą skasować szkicu, którego okno nie pokazuje.</summary>
    [Fact]
    public async Task Empty_window_never_deletes_a_draft_it_did_not_load()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Report.StartAsync();
        desk.Queue.SaveDraft(Sample.Report("inny") with { Title = "Cudzy szkic" }, []);

        desk.Report.Area = "API";
        await desk.Report.DraftSaving;

        Assert.Equal("Cudzy szkic", desk.Queue.LoadDraft()?.Report.Title);
    }

    [Fact]
    public async Task Problems_from_the_disk_are_shown()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        desk.Clipboard.Content = [Pasted()];
        await report.PasteCommand.ExecuteAsync(null);
        await report.CloseAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(desk.Folder.Path, "szkic", "pliki")))
        {
            File.Delete(file);
        }

        Directory.CreateDirectory(Path.Combine(desk.Folder.Path, "kolejka", "zepsute"));
        File.WriteAllText(Path.Combine(desk.Folder.Path, "kolejka", "zepsute", "zgloszenie.json"), "{");

        var next = desk.NewReport(new ReportQueue(desk.Folder.Path));
        await next.StartAsync();
        await desk.Sending.StartAsync(new CancellationToken(true));
        Assert.Contains(next.Notices, notice => notice.Contains("zrzut-1.png"));
        Assert.Contains("zepsute", desk.Sending.Problem);

        File.WriteAllText(Path.Combine(desk.Folder.Path, "szkic", "szkic.json"), "{");
        var third = desk.NewReport(new ReportQueue(desk.Folder.Path));
        await third.StartAsync();
        Assert.Contains(third.Notices, notice => notice.Contains("uszkodzony"));
    }

    [Fact]
    public async Task Damaged_settings_are_reported()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        File.WriteAllText(desk.Folder.File("ustawienia.json"), "{");
        var settings = new AppSettings(new ConfigStore(desk.Folder.Path, new FakeSecretBox()));
        var report = new ReportViewModel(settings, desk.Queue, desk.Sending, new GitHubClient(desk.Http), desk.Clipboard, desk.Dialogs);

        await report.StartAsync();

        Assert.Contains(report.Notices, notice => notice.Contains("ustawienia-uszkodzone"));
    }

    [Fact]
    public async Task Cancel_asks_and_can_keep_or_drop_the_draft()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        var closed = 0;
        report.CloseRequested += () => closed++;

        report.CancelCommand.Execute(null);
        Assert.Equal(0, closed);
        Assert.Equal("Zła kwota", report.Title);

        desk.Dialogs.Answers.Enqueue("Zachowaj szkic i zamknij");
        report.CancelCommand.Execute(null);
        Assert.Equal(1, closed);
        Assert.True(await report.CloseAsync());
        Assert.NotNull(desk.Queue.LoadDraft());

        desk.Dialogs.Answers.Enqueue("Usuń szkic");
        report.CancelCommand.Execute(null);
        Assert.Equal(2, closed);
        Assert.True(await report.CloseAsync());
        Assert.Null(desk.Queue.LoadDraft());
        Assert.Equal(3, desk.Dialogs.Questions.Count);
        report.CancelCommand.Execute(null);
        Assert.Equal(3, desk.Dialogs.Questions.Count);
    }

    [Fact]
    public async Task Ai_model_is_optional_and_comes_from_settings()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        Assert.Equal([ReportViewModel.None, "Claude", "GPT"], report.AiModels);
        Assert.Equal(ReportViewModel.None, report.AiModel);
        await desk.Settings.UpdateAsync(config => config with { AiModels = [config.AiModels[0] with { Name = "Inny" }] });
        Assert.Equal([ReportViewModel.None, "Inny"], report.AiModels);

        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.DoesNotContain("model:", desk.GitHub.Sent("POST", "/issues").Single().Body);

        report.AiModel = "Inny";
        (report.Title, report.Description) = ("a", "b");
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Contains("model: Inny", desk.GitHub.Sent("POST", "/issues").Last().Body);
    }

    [Fact]
    public async Task Public_repository_warns_asks_and_leaves_the_log_off()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1, isPrivate: false);
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: desk.LogFile("tajny wpis"))] });
        var report = await desk.TypedAsync();
        Assert.True(report.IsPublic);
        Assert.False(report.AttachLog);

        await report.SendCommand.ExecuteAsync(null);
        Assert.Contains("każdy w internecie", Assert.Single(desk.Dialogs.Questions));
        Assert.Empty(desk.Queue.Waiting());
        Assert.Empty(desk.GitHub.Writes);
        Assert.Equal("Zła kwota", report.Title);

        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Single(desk.GitHub.Issues);
        Assert.Empty(desk.GitHub.Files);
    }

    /// <summary>Repozytorium stało się publiczne tuż po „Wyślij”: nic nie wychodzi bez zgody.</summary>
    [Fact]
    public async Task Repository_made_public_later_asks_at_the_waiting_report()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        Assert.False(report.IsPublic);
        desk.GitHub.Before = _ =>
        {
            if (desk.Queue.Waiting().Count > 0)
            {
                desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1, isPrivate: false);
            }

            return null;
        };

        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;

        var item = Assert.Single(report.Sending.Items);
        Assert.True(item.NeedsAgreement);
        Assert.Empty(desk.GitHub.Writes);
        await report.Sending.AgreeCommand.ExecuteAsync(item);
        Assert.Empty(desk.GitHub.Writes);

        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await report.Sending.AgreeCommand.ExecuteAsync(item);
        Assert.True(item.IsDone);
        Assert.Single(desk.GitHub.Issues);
    }

    [Fact]
    public async Task Prefill_fills_the_window_and_never_replaces_what_was_typed()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi"));
        await desk.Ui;
        var report = desk.Report;
        await report.StartAsync();
        var data = new ReportPrefill("DRUGI", ReportKind.Idea, "Wyliczenie", "Sklep", "Oferta 12", "cena: 5", "2.0");

        Assert.True(report.Prefill(data));
        Assert.Equal(("p2", true, "Wyliczenie", "Sklep", "Oferta 12", "cena: 5"), (report.Program!.Id, report.IsIdea, report.Area, report.Service, report.Title, report.Context));
        Assert.True(report.HasContent);
        Assert.True(report.Prefill(data with { Title = "Oferta 13" }, replace: true));

        report.Description = "Moje słowa";
        Assert.True(report.HasContent);
        Assert.False(report.Prefill(data));
        Assert.Equal(("Moje słowa", "Oferta 13"), (report.Description, report.Title));

        Assert.True(report.Prefill(data with { Context = null }, replace: true));
        Assert.Equal(("", "Oferta 12", null), (report.Description, report.Title, report.Context));
    }

    [Fact]
    public async Task Prefilled_data_and_version_are_sent_and_can_be_removed()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = desk.Report;
        await report.StartAsync();
        report.Prefill(new("Mój program", null, null, null, "Oferta", "cena: 5", "9.8.7"));
        report.Description = "opis";
        await report.PreviewCommand.ExecuteAsync(null);
        Assert.Contains("cena: 5", desk.Dialogs.Preview!.Body);
        Assert.Contains("9.8.7", desk.Dialogs.Preview.Body);

        report.RemoveContextCommand.Execute(null);
        await report.PreviewCommand.ExecuteAsync(null);
        Assert.DoesNotContain("cena: 5", desk.Dialogs.Preview.Body);
    }

    [Fact]
    public async Task Unknown_program_leaves_the_choice_and_says_so()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Report.StartAsync();

        Assert.True(desk.Report.Prefill(new("Nieznany", null, null, null, "Tytuł", null, "3.0")));

        Assert.Equal("p1", desk.Report.Program?.Id);
        Assert.Contains("Nieznany", desk.Report.Message);
        await desk.Report.PreviewCommand.ExecuteAsync(null);
        Assert.DoesNotContain("3.0", desk.Dialogs.Preview!.Body);
    }

    /// <summary>Pliki z wolnego dysku sieciowego: okno musi na nie poczekać, zanim wyśle albo się zamknie.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Files_dropped_just_before_send_or_close_are_not_lost(bool isSent)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        var path = desk.Folder.File("dane.txt");
        File.WriteAllText(path, "x");
        using var gate = new ManualResetEventSlim();

        var adding = report.AddFilesAsync(new SlowPaths(path, gate));
        var finishing = isSent ? report.SendCommand.ExecuteAsync(null) : report.CloseAsync();
        await Task.WhenAny(finishing, Task.Delay(300));
        gate.Set();
        await adding;
        await finishing;
        await report.LastSend;

        if (isSent)
        {
            Assert.Contains(desk.GitHub.Files.Keys, file => file.EndsWith("/dane.txt", StringComparison.Ordinal));
            Assert.Empty(report.Attachments);
        }
        else
        {
            Assert.Equal("dane.txt", Assert.Single(desk.Queue.LoadDraft()!.Files).FileName);
        }
    }

    [Fact]
    public async Task Window_stays_open_when_a_file_added_just_before_closing_cannot_be_read()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();

        var adding = report.AddFilesAsync([desk.Folder.File("brak.txt")]);
        Assert.False(await report.CloseAsync());
        await adding;

        Assert.Contains("brak.txt", report.Message);
        Assert.True(await report.CloseAsync());
    }

    [Fact]
    public async Task Broken_image_or_thumbnail_does_not_block_the_window()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = new ReportViewModel(
            desk.Settings, desk.Queue, desk.Sending, new GitHubClient(desk.Http, desk.Time), desk.Clipboard, desk.Dialogs,
            _ => throw new OutOfMemoryException(), desk.Time);
        await report.StartAsync();
        (report.Title, report.Description) = ("tytuł", "opis");
        desk.Clipboard.Content = [Pasted(), new("zly.png", true, () => throw new OutOfMemoryException())];

        await report.PasteCommand.ExecuteAsync(null);

        Assert.Null(Assert.Single(report.Attachments).Thumbnail);
        Assert.Contains("zly.png", report.Message);
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Single(desk.GitHub.Issues);
        Assert.True(await report.CloseAsync());
    }

    [Fact]
    public async Task Version_from_another_program_does_not_go_into_the_draft()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi"));
        await desk.Ui;
        await desk.Report.StartAsync();
        desk.Report.Prefill(new("Mój program", null, null, null, null, null, "9.8.7"));
        desk.Report.Program = desk.Report.Programs[1];
        desk.Report.Title = "tytuł";
        await desk.Report.CloseAsync();

        var next = desk.NewReport(new ReportQueue(desk.Folder.Path));
        await next.StartAsync();
        await next.PreviewCommand.ExecuteAsync(null);

        Assert.Equal("p2", next.Program?.Id);
        Assert.DoesNotContain("9.8.7", desk.Dialogs.Preview!.Body);
    }

    [Fact]
    public async Task Repository_made_public_while_the_window_is_open_asks_before_the_queue()
    {
        using var desk = new Desk();
        await desk.Ui;
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: desk.LogFile("tajny wpis"))] });
        var report = await desk.TypedAsync();
        Assert.True(report.AttachLog);
        desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1, isPrivate: false);

        await report.SendCommand.ExecuteAsync(null);

        Assert.True(report.IsPublic);
        Assert.False(report.AttachLog);
        Assert.Contains("każdy w internecie", Assert.Single(desk.Dialogs.Questions));
        Assert.Empty(desk.Queue.Waiting());

        // Znowu prywatne: dziennik, którego osoba nie widzi zaznaczonego, nie dochodzi sam.
        desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1);
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.False(report.IsPublic);
        Assert.Single(desk.GitHub.Issues);
        Assert.Empty(desk.GitHub.Files);
    }

    /// <summary>Odpowiedź sprzed zmiany repozytorium na publiczne nie może decydować o wysłaniu ani zmienić ostrzeżenia.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_answer_from_an_older_check_changes_nothing(bool isAfterSending)
    {
        using var desk = new Desk();
        await desk.Ui;
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: desk.LogFile("tajny wpis"))] });
        using var late = new LateAnswer(desk.GitHub);
        using var report = new ReportViewModel(
            desk.Settings, desk.Queue, desk.Sending, new GitHubClient(new HttpClient(late), desk.Time), desk.Clipboard, desk.Dialogs, null, desk.Time);
        await report.StartAsync();
        (report.Title, report.Description) = ("Zła kwota", "Kwota jest zła.");
        await late.Reached.Task;
        var first = report.Checking;
        desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1, isPrivate: false);
        if (!isAfterSending)
        {
            late.Release.SetResult();
        }

        await report.SendCommand.ExecuteAsync(null);
        Assert.True(report.IsPublic);
        Assert.Contains("każdy w internecie", Assert.Single(desk.Dialogs.Questions));
        Assert.Empty(desk.Queue.Waiting());

        late.Release.TrySetResult();
        await first;
        Assert.True(report.IsPublic);
        Assert.False(report.AttachLog);
    }

    /// <summary>Zaznaczone świadomie przy publicznym repozytorium zostaje mimo ponownego sprawdzenia.</summary>
    [Fact]
    public async Task Log_ticked_for_a_public_repository_stays_ticked()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1, isPrivate: false);
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: desk.LogFile("wpis"))] });
        var report = await desk.TypedAsync();
        report.AttachLog = true;

        await desk.Settings.UpdateAsync(config => config with { Programs = [config.Programs[0] with { AiRules = "nowe" }] });
        await report.Checking;
        Assert.True(report.AttachLog);
        Assert.True(report.IsPublic);

        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Contains("wpis", desk.GitHub.Files.Values);
    }

    [Fact]
    public async Task Repository_is_checked_again_after_each_report()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        desk.GitHub.After = request =>
        {
            if (request is { Method: "POST" })
            {
                desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1, isPrivate: false);
            }
        };
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        await report.Checking;

        // Tylko sprawdzanie pyta o tę gałąź: przy otwarciu, przy wysyłaniu i po zgłoszeniu.
        Assert.Equal(3, desk.GitHub.Requests.Count(request => request.Path.Contains("/git/ref/heads/main")));
        (report.Title, report.Description) = ("drugie", "opis");
        await report.SendCommand.ExecuteAsync(null);
        Assert.True(report.IsPublic);
        Assert.Empty(desk.Queue.Waiting());
    }

    [Fact]
    public async Task Offline_send_does_not_wait_for_the_check()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Before = _ => throw new HttpRequestException("x");
        var report = await desk.TypedAsync();
        using var gate = new ManualResetEventSlim();
        desk.GitHub.Before = _ =>
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            throw new HttpRequestException("x");
        };

        await report.SendCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(desk.Queue.Waiting());
        gate.Set();
        await report.LastSend;
    }

    [Fact]
    public async Task Log_that_was_empty_in_the_preview_is_not_sent_later()
    {
        using var desk = new Desk();
        await desk.Ui;
        var log = desk.LogFile("");
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: log)] });
        var report = await desk.TypedAsync();
        await report.PreviewCommand.ExecuteAsync(null);
        Assert.Empty(desk.Dialogs.Preview!.Texts);
        File.WriteAllText(log, "wpis po podglądzie");

        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;

        Assert.Single(desk.GitHub.Issues);
        Assert.Empty(desk.GitHub.Files);
    }

    [Fact]
    public async Task Log_from_the_preview_shows_its_time_and_can_be_read_again()
    {
        using var desk = new Desk();
        await desk.Ui;
        var log = desk.LogFile("pierwszy");
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: log)] });
        var report = await desk.TypedAsync();
        Assert.Null(report.LogNote);
        desk.Time.Now = new(2026, 12, 26, 17, 5, 0, TimeSpan.Zero);
        await report.PreviewCommand.ExecuteAsync(null);
        Assert.Equal("Dziennik z 17:05", report.LogNote);
        report.AttachLog = false;
        Assert.Null(report.LogNote);
        report.AttachLog = true;

        File.WriteAllText(log, "drugi");
        desk.Time.Now = new(2026, 12, 26, 17, 9, 0, TimeSpan.Zero);
        await report.RefreshLogCommand.ExecuteAsync(null);
        Assert.Equal("Dziennik z 17:09", report.LogNote);

        // Nieudane odczytanie zostawia to, co było.
        File.Move(log, log + ".stary");
        await report.RefreshLogCommand.ExecuteAsync(null);
        Assert.True(report.IsError);
        Assert.Equal("Dziennik z 17:09", report.LogNote);

        File.WriteAllText(log, "trzeci");
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Equal("drugi", Assert.Single(desk.GitHub.Files).Value);
        Assert.Null(report.LogNote);
    }

    /// <summary>Drugie czytanie mogłoby się już udać i pokazać dziennik, którego okno nie zapamiętało.</summary>
    [Fact]
    public async Task Preview_does_not_open_when_the_log_cannot_be_read()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var log = desk.Folder.File("program.log");
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: log)] });
        var report = await desk.TypedAsync();
        report.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(report.Message) && report.Message?.Contains("dziennika") == true)
            {
                File.WriteAllText(log, "wpis, który pojawił się za późno");
            }
        };

        await report.PreviewCommand.ExecuteAsync(null);

        Assert.Null(desk.Dialogs.Preview);
        Assert.True(report.IsError);
        Assert.Null(report.LogNote);
    }

    [Fact]
    public async Task Draft_deleted_while_a_file_is_copied_does_not_come_back()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        using var gate = new ManualResetEventSlim();
        desk.Clipboard.Content = [new("a.png", true, () =>
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            return new MemoryStream(Png);
        })];
        var pasting = report.PasteCommand.ExecuteAsync(null);
        Assert.False(report.Prefill(new(null, null, null, null, "Oferta", null, null)));

        desk.Dialogs.Answers.Enqueue("Usuń szkic");
        report.CancelCommand.Execute(null);
        var closing = report.CloseAsync();
        await Task.WhenAny(closing, Task.Delay(300));
        gate.Set();
        await pasting;
        Assert.True(await closing);
        await report.DraftSaving;

        Assert.Empty(report.Attachments);
        Assert.Null(desk.Queue.LoadDraft());
    }

    /// <summary>Wynik na dole okna dotyczy zawsze ostatniego zgłoszenia, a nie starszego z listy.</summary>
    [Fact]
    public async Task Newest_result_is_kept_apart_from_the_list()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        Assert.Null(report.LastSent);
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Equal("Zła kwota", report.LastSent?.Title);
        Assert.True(report.LastSent!.IsDone);

        desk.GitHub.Before = _ => throw new HttpRequestException("brak");
        (report.Title, report.Description) = ("Drugie", "Opis");
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.Equal("Drugie", report.LastSent?.Title);
        Assert.False(report.LastSent!.IsDone);

        desk.Dialogs.Answers.Enqueue("Usuń");
        await desk.Sending.RemoveCommand.ExecuteAsync(desk.Sending.Items.Single(item => item.Title == "Zła kwota"));
        Assert.Equal("Drugie", report.LastSent?.Title);
        desk.Sending.Items.Remove(report.LastSent!);
        Assert.Null(report.LastSent);
    }

    /// <summary>Wynik poprzedniego zgłoszenia nie stoi obok przycisku „Wyślij” następnego. Czekające widać dalej na liście.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Last_result_disappears_when_the_next_report_is_typed(bool isWaiting)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        desk.GitHub.Before = isWaiting ? _ => throw new HttpRequestException("brak") : null;
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        report.Kind = ReportKind.Idea;
        Assert.NotNull(report.LastSent); // Sam wybór na liście to jeszcze nie pisanie.

        report.Title = "D";

        Assert.Null(report.LastSent);
        Assert.Equal(!isWaiting, Assert.Single(desk.Sending.Items).IsDone);
    }

    /// <summary>Okno, które czeka na plik, mówi o tym, zamiast wyglądać na zawieszone.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_says_that_it_waits_for_a_file(bool isSending)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        using var gate = new ManualResetEventSlim();
        desk.Clipboard.Content = [new("a.png", true, () =>
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            return new MemoryStream(Png);
        })];
        var pasting = report.PasteCommand.ExecuteAsync(null);
        var sending = isSending ? report.SendCommand.ExecuteAsync(null) : Task.CompletedTask;

        var closing = report.CloseAsync();

        Assert.Equal("Czekam na plik…", report.Message);
        Assert.False(report.IsError);
        gate.Set();
        await Task.WhenAll(pasting, sending);
        Assert.True(await closing);
        await report.LastSend;
        Assert.Null(report.Message);
        Assert.Equal(isSending ? 1 : 0, desk.GitHub.Issues.Count);
    }

    /// <summary>Program zapisany od nowa pod tą samą nazwą to dalej ten sam program.</summary>
    [Fact]
    public async Task Program_added_again_under_the_same_name_stays_chosen()
    {
        using var desk = new Desk(Desk.Program(name: "A"), Desk.Program("p2", "B"));
        await desk.Ui;
        var report = await desk.TypedAsync();
        report.Program = report.Programs[1];

        await desk.Settings.UpdateAsync(config => config with { Programs = [config.Programs[0], Desk.Program("p3", "b ")] });

        Assert.Equal("p3", report.Program?.Id);
        Assert.Empty(report.Notices);
    }

    /// <summary>Zgłoszenie do usuniętego programu nie może po cichu pójść do innego.</summary>
    [Fact]
    public async Task Report_for_a_removed_program_does_not_move_to_another()
    {
        using var desk = new Desk(Desk.Program(name: "A"), Desk.Program("p2", "B") with { IssuesRepository = "ktos/pliki" });
        await desk.Ui;
        var report = await desk.TypedAsync();
        report.Program = report.Programs[1];

        await desk.Settings.UpdateAsync(config => config with { Programs = [config.Programs[0]] });

        Assert.Null(report.Program);
        Assert.Contains("„B”", Assert.Single(report.Notices));
        Assert.Equal("Zła kwota", report.Title);
        await report.SendCommand.ExecuteAsync(null);
        Assert.Contains("Wybierz program", report.Message);
        Assert.Empty(desk.Queue.Waiting());

        // Kolejny zapis ustawień dalej niczego nie wybiera, a ponowne otwarcie okna pamięta, czyje to zgłoszenie.
        await desk.Settings.UpdateAsync(config => config with { Programs = [config.Programs[0] with { Areas = ["Nowy"] }] });
        Assert.Null(report.Program);
        Assert.True(await report.CloseAsync());
        using var again = desk.NewReport();
        await again.StartAsync();
        Assert.Null(again.Program);
        Assert.Contains(again.Notices, notice => notice.Contains("„B”"));

        again.Program = again.Programs[0];
        Assert.DoesNotContain(again.Notices, notice => notice.Contains("„B”"));
        await again.SendCommand.ExecuteAsync(null);
        await again.LastSend;
        Assert.Single(desk.GitHub.Issues);
    }

    /// <summary>Okno zamknięte w czasie sprawdzania przed wysłaniem: szkic nie może zostać obok wysłanego zgłoszenia.</summary>
    [Fact]
    public async Task Closing_waits_for_the_check_before_sending()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var report = await desk.TypedAsync();
        using var gate = new ManualResetEventSlim();
        desk.GitHub.Before = _ => gate.Wait(TimeSpan.FromSeconds(20)) ? null : null;

        var sending = report.SendCommand.ExecuteAsync(null);
        var closing = report.CloseAsync();
        await Task.WhenAny(closing, Task.Delay(300));
        Assert.False(closing.IsCompleted);
        gate.Set();

        Assert.True(await closing);
        await sending;
        await report.LastSend;
        Assert.Single(desk.GitHub.Issues);
        using var again = desk.NewReport();
        await again.StartAsync();
        Assert.Equal("", again.Title);
    }

    [Fact]
    public async Task Window_closed_during_a_failed_send_stays_and_says_why()
    {
        using var desk = new Desk(Desk.Program(log: "/nie/ma/dziennika.log"));
        await desk.Ui;
        var report = await desk.TypedAsync();

        var sending = report.SendCommand.ExecuteAsync(null);
        Assert.False(await report.CloseAsync());
        await sending;

        Assert.Contains("dziennika", report.Message);
        Assert.True(await report.CloseAsync());
    }

    [Fact]
    public async Task Saving_settings_keeps_the_choice_about_the_log()
    {
        using var desk = new Desk();
        await desk.Ui;
        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program(log: desk.LogFile("x"))] });
        var report = await desk.TypedAsync();
        report.IsIdea = true;
        report.AttachLog = true;

        await desk.Settings.UpdateAsync(config => config with { Programs = [config.Programs[0] with { Areas = ["Nowy"] }] });
        await report.Checking;
        Assert.True(report.AttachLog);

        // Inne repozytorium, i to publiczne: zgoda nie dotyczyła internetu.
        desk.GitHub.Repositories["ktos/publiczne"] = FakeGitHub.Repository(3, isPrivate: false);
        desk.GitHub.Branches.Add("ktos/publiczne:main");
        await desk.Settings.UpdateAsync(config => config with { Programs = [config.Programs[0] with { IssuesRepository = "ktos/publiczne" }] });
        await report.Checking;
        Assert.True(report.IsPublic);
        Assert.False(report.AttachLog);
    }

    /// <summary>Lista ścieżek, której sprawdzenie trwa, aż test na to pozwoli.</summary>
    private sealed class SlowPaths(string path, ManualResetEventSlim gate) : IReadOnlyList<string>
    {
        private int _reads;

        public int Count => 1;

        public string this[int index] => path;

        public IEnumerator<string> GetEnumerator()
        {
            if (Interlocked.Increment(ref _reads) == 1)
            {
                gate.Wait(TimeSpan.FromSeconds(30));
            }

            yield return path;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Pierwsza odpowiedź o repozytorium czeka na <see cref="Release"/>, choć GitHub już ją przygotował.</summary>
    private sealed class LateAnswer(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private int _isUsed;

        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri!.AbsolutePath == "/repos/ktos/repo" && Interlocked.Exchange(ref _isUsed, 1) == 0)
            {
                Reached.SetResult();
                await Release.Task;
            }

            return response;
        }
    }
}
