using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class ReportQueueTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private ReportQueue Queue() => new(_folder.Path);

    private static readonly UncertainIssue Attempt = new("ktos/repo", 7, new(2026, 12, 26, 14, 10, 5, TimeSpan.Zero));

    private string ReportFolder(string id) => Path.Combine(_folder.Path, "kolejka", id);

    [Fact]
    public async Task Report_with_files_survives_a_restart()
    {
        var report = Sample.Report() with { Kind = ReportKind.Idea, Description = "Zażółć „gęślą”\njaźń" };
        await Queue().AddAsync(report, [Sample.File("zrzut-1.png", "obraz", true), Sample.File("ż.txt", "plik")], default);
        Queue().MarkSent("abc123", new("zrzut-1.png", "https://github.com/x", true));
        Assert.True(Queue().MarkUncertain("abc123", Attempt));
        Queue().MarkFailed("abc123", "Brak internetu");

        var waiting = Assert.Single(Queue().Waiting());

        static string Hash(string value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
        Assert.Equivalent(report with
        {
            Attachments = [new("zrzut-1.png", 5, true) { Sha256 = Hash("obraz") }, new("ż.txt", 4, false) { Sha256 = Hash("plik") }],
        }, waiting.Report, strict: true);
        Assert.Equal([new("zrzut-1.png", "https://github.com/x", true)], waiting.Sent);
        Assert.Equal(Attempt, waiting.Uncertain);
        Assert.Equal("Brak internetu", waiting.LastError);
        Assert.Equal("plik", Sample.Read(Queue().OpenAttachment("abc123", "ż.txt")));

        Assert.True(Queue().ClearUncertain("abc123"));
        Assert.Null(Assert.Single(Queue().Waiting()).Uncertain);

        Queue().Remove("abc123");
        Assert.Empty(Queue().Waiting());
        Assert.False(Directory.Exists(ReportFolder("abc123")));
    }

    [Fact]
    public async Task Reports_wait_from_the_oldest()
    {
        var queue = Queue();
        await queue.AddAsync(Sample.Report("a"), [], default);
        await queue.AddAsync(Sample.Report("b") with { CreatedAt = Sample.Report().CreatedAt.AddDays(-1) }, [], default);

        Assert.Equal(["b", "a"], queue.Waiting().Select(r => r.Report.Id));
    }

    [Fact]
    public async Task Half_written_report_is_not_sent()
    {
        var error = await Assert.ThrowsAsync<AttachmentUnreadableException>(() =>
            Queue().AddAsync(Sample.Report(), [Sample.File("a.txt", "a"), Sample.Unreadable("b.txt")], default));
        Assert.Contains("„b.txt”", error.Message);
        Assert.False(Directory.Exists(ReportFolder("abc123")));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Queue().AddAsync(Sample.Report(), [], cancelled.Token));
        Assert.Empty(Queue().Waiting());

        // Po awarii w trakcie zapisu zostaje folder bez „zgloszenie.json”.
        Directory.CreateDirectory(Path.Combine(ReportFolder("abc123"), "pliki"));
        File.WriteAllText(Path.Combine(ReportFolder("abc123"), "pliki", "stary.txt"), "x");
        Assert.Empty(Queue().Waiting());
        Assert.Empty(Queue().Unreadable());

        await Queue().AddAsync(Sample.Report(), [Sample.File("a.txt", "a")], default);
        Assert.Single(Queue().Waiting());
        Assert.False(File.Exists(Path.Combine(ReportFolder("abc123"), "pliki", "stary.txt")));
    }

    [Fact]
    public async Task Same_report_is_not_added_twice()
    {
        await Queue().AddAsync(Sample.Report(), [Sample.File("a.txt", "a")], default);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Queue().AddAsync(Sample.Report(), [], default));

        Assert.Single(Assert.Single(Queue().Waiting()).Report.Attachments);
    }

    [Fact]
    public async Task Files_with_the_same_name_get_different_names()
    {
        await Queue().AddAsync(Sample.Report(), [Sample.File("a.txt", "1"), Sample.File("A.TXT", "2"), Sample.File("a.txt", "3")], default);

        var names = Assert.Single(Queue().Waiting()).Report.Attachments.Select(a => a.FileName).ToList();

        Assert.Equal(["a.txt", "A-2.TXT", "a-3.txt"], names);
        Assert.Equal(["1", "2", "3"], names.Select(n => Sample.Read(Queue().OpenAttachment("abc123", n))));
    }

    [Fact]
    public async Task Log_and_long_texts_are_added_as_files()
    {
        var report = Sample.Report() with { Log = "wiersz\nPassword=TAJNE", Context = new string('x', 100_000) };
        await Queue().AddAsync(report, [Sample.File("dziennik.txt", "mój")], default);

        Assert.Equal(["dziennik-2.txt", "dane.txt", "dziennik.txt"],
            Assert.Single(Queue().Waiting()).Report.Attachments.Select(a => a.FileName));
        Assert.Equal("wiersz\nPassword=***", Sample.Read(Queue().OpenAttachment("abc123", "dziennik.txt")));
        Assert.DoesNotContain("TAJNE", File.ReadAllText(Path.Combine(ReportFolder("abc123"), "zgloszenie.json")));
    }

    [Theory]
    [InlineData("../../zle.txt", "zle.txt")]
    [InlineData(@"C:\Windows\zle.txt", "zle.txt")]
    [InlineData("..", "plik")]
    [InlineData("", "plik")]
    [InlineData("a:b*?.txt. ", "a_b__.txt")]
    [InlineData("con.txt", "_con.txt")]
    public async Task File_name_cannot_leave_the_folder(string name, string expected)
    {
        await Queue().AddAsync(Sample.Report(), [Sample.File(name, "x")], default);

        Assert.Equal(expected, Assert.Single(Assert.Single(Queue().Waiting()).Report.Attachments).FileName);
        Assert.Equal([Path.Combine(ReportFolder("abc123"), "pliki", expected)],
            Directory.GetFiles(Path.Combine(ReportFolder("abc123"), "pliki")));
        Assert.Throws<FileNotFoundException>(() => Queue().OpenAttachment("abc123", "../zgloszenie.json"));
        Assert.Throws<ArgumentException>(() => Queue().OpenAttachment("..", expected));
        await Assert.ThrowsAsync<ArgumentException>(() => Queue().AddAsync(Sample.Report("../x"), [], default));
    }

    [Fact]
    public async Task Long_names_stay_different_and_keep_the_extension()
    {
        var name = new string('a', 300) + ".png";
        await Queue().AddAsync(Sample.Report(), [Sample.File(name, "1"), Sample.File(name, "2")], default);

        var names = Assert.Single(Queue().Waiting()).Report.Attachments.Select(a => a.FileName).ToList();

        Assert.Equal(2, names.Distinct().Count());
        Assert.All(names, n => Assert.True(n.Length <= 100 && n.EndsWith(".png", StringComparison.Ordinal)));
        Assert.Equal("2", Sample.Read(Queue().OpenAttachment("abc123", names[1])));
    }

    [Fact]
    public async Task Broken_report_does_not_stop_the_others()
    {
        await Queue().AddAsync(Sample.Report("dobre"), [], default);
        var withNull = File.ReadAllText(Path.Combine(ReportFolder("dobre"), "zgloszenie.json"))
            .Replace("\"dobre\"", "\"lista\"").Replace("\"Attachments\": []", "\"Attachments\": [null]");
        Assert.Contains("[null]", withNull);
        foreach (var (id, content) in new[] { ("ucięte", "{ \"Report\":"), ("puste", "{}"), ("nic", "null"), ("lista", withNull) })
        {
            Directory.CreateDirectory(ReportFolder(id));
            File.WriteAllText(Path.Combine(ReportFolder(id), "zgloszenie.json"), content);
        }

        Assert.Equal("dobre", Assert.Single(Queue().Waiting()).Report.Id);
        Assert.Equal(4, Queue().Unreadable().Count);
        Assert.False(Queue().MarkUncertain("puste", Attempt));
        Assert.True(File.Exists(Path.Combine(ReportFolder("puste"), "zgloszenie.json")));
    }

    [Fact]
    public void Marking_a_missing_report_says_so()
    {
        Assert.False(Queue().MarkFailed("abc123", "x"));
        Assert.False(Queue().MarkUncertain("abc123", Attempt));
        Assert.False(Queue().MarkSent("abc123", new("a.txt", "https://github.com/x", false)));
        Queue().Remove("abc123");
        Assert.Empty(Queue().Waiting());
    }

    [Fact]
    public void Draft_comes_back_with_its_files()
    {
        Assert.Null(Queue().LoadDraft());
        var report = Sample.Report() with { Title = "", Description = "w połowie", Context = "Password=TAJNE" };
        Assert.Empty(Queue().SaveDraft(report, [Sample.File("a.txt", "1"), Sample.File("a.txt", "2", true)]));

        var queue = Queue();
        var draft = queue.LoadDraft()!;

        Assert.Equal("w połowie", draft.Report.Description);
        Assert.Equal("Password=***", draft.Report.Context);
        Assert.Empty(draft.MissingFiles);
        Assert.Equal([("a.txt", false, "1"), ("a.txt", true, "2")],
            draft.Files.Select(f => (f.FileName, f.IsImage, Sample.Read(f.Open()))));

        // Dalsze pisanie: pliki szkicu są teraz źródłem samego szkicu.
        queue.SaveDraft(draft.Report with { Description = "dalej" }, [draft.Files[1]]);
        var next = Queue().LoadDraft()!;
        Assert.Equal("dalej", next.Report.Description);
        Assert.Equal("2", Sample.Read(Assert.Single(next.Files).Open()));
        Assert.Single(Directory.GetFiles(Path.Combine(_folder.Path, "szkic", "pliki")));

        Queue().ClearDraft();
        Assert.Null(Queue().LoadDraft());
    }

    [Fact]
    public void Typing_does_not_copy_the_same_file_again()
    {
        var opened = 0;
        var file = new AttachmentSource("a.txt", false, () =>
        {
            opened++;
            return new MemoryStream([1]);
        });
        var queue = Queue();

        queue.SaveDraft(Sample.Report(), [file]);
        queue.SaveDraft(Sample.Report() with { Title = "Zła kwota!" }, [file]);

        Assert.Equal(1, opened);
    }

    [Fact]
    public void Draft_keeps_the_text_when_a_file_cannot_be_read()
    {
        Assert.Equal(["b.txt"], Queue().SaveDraft(Sample.Report(), [Sample.File("a.txt", "1"), Sample.Unreadable("b.txt"), Sample.File("c.txt", "3")]));
        File.Delete(Directory.GetFiles(Path.Combine(_folder.Path, "szkic", "pliki")).Single(f => File.ReadAllText(f) == "3"));

        var draft = Queue().LoadDraft()!;

        Assert.Equal("Kwota jest zła.", draft.Report.Description);
        Assert.Equal("a.txt", Assert.Single(draft.Files).FileName);
        Assert.Equal(["b.txt", "c.txt"], draft.MissingFiles);
    }

    [Theory]
    [InlineData("{ „Kwota")]
    [InlineData(null)]
    public void Broken_draft_is_kept_aside_and_reported(string? content)
    {
        Queue().SaveDraft(Sample.Report(), []);
        var path = Path.Combine(_folder.Path, "szkic", "szkic.json");
        content ??= File.ReadAllText(path).Replace("\"Files\": []", "\"Files\": [null]");
        File.WriteAllText(path, content);
        var queue = Queue();

        Assert.Null(queue.LoadDraft());

        var aside = Assert.Single(Directory.GetDirectories(_folder.Path));
        Assert.Contains(Path.GetFileName(aside), queue.DraftProblem);
        Assert.Equal(content, File.ReadAllText(Path.Combine(aside, "szkic.json")));
    }

    [Fact]
    public async Task Draft_already_in_the_queue_does_not_come_back()
    {
        Queue().SaveDraft(Sample.Report(), []);
        await Queue().AddAsync(Sample.Report(), [], default);

        Assert.Null(Queue().LoadDraft());
    }

    [Fact]
    public async Task Sent_report_does_not_come_back_as_a_draft()
    {
        Queue().SaveDraft(Sample.Report(), []);
        await Queue().AddAsync(Sample.Report(), [], default);

        // Awaria przed ClearDraft, a po ponownym uruchomieniu zgłoszenie wychodzi.
        Queue().Remove("abc123");
        Assert.Null(Queue().LoadDraft());

        Queue().SaveDraft(Sample.Report("inny"), []);
        await Queue().AddAsync(Sample.Report(), [], default);
        Queue().Remove("abc123");
        Assert.Equal("inny", Queue().LoadDraft()?.Report.Id);
    }

    [Fact]
    public async Task Only_files_listed_in_the_report_are_opened()
    {
        await Queue().AddAsync(Sample.Report(), [Sample.File("a.txt", "a")], default);
        var path = Path.Combine(ReportFolder("abc123"), "zgloszenie.json");
        File.WriteAllText(Path.Combine(ReportFolder("abc123"), "pliki", "obcy.txt"), "x");
        File.WriteAllText(Path.Combine(ReportFolder("abc123"), "pliki", " a.txt"), "ze spacją");

        Assert.Throws<FileNotFoundException>(() => Queue().OpenAttachment("abc123", "obcy.txt"));

        var json = File.ReadAllText(path);
        File.WriteAllText(path, json.Replace("\"a.txt\"", "\" a.txt\""));
        Assert.Equal("ze spacją", Sample.Read(Queue().OpenAttachment("abc123", " a.txt")));

        foreach (var name in new[] { "../zgloszenie.json", "..", "C:a.txt" })
        {
            File.WriteAllText(path, json.Replace("\"a.txt\"", $"\"{name}\""));
            Assert.Throws<FileNotFoundException>(() => Queue().OpenAttachment("abc123", name));
        }
    }

    [Fact]
    public async Task Too_many_or_too_big_files_are_refused()
    {
        var file = Sample.File("a.txt", "a");
        var error = await Assert.ThrowsAsync<AttachmentLimitException>(() =>
            Queue().AddAsync(Sample.Report("a"), [.. Enumerable.Repeat(file, 11)], default));
        Assert.Contains("10", error.Message);

        AttachmentSource Big(int size) => new("duży.bin", false, () => new MemoryStream(new byte[size]));
        error = await Assert.ThrowsAsync<AttachmentLimitException>(() =>
            Queue().AddAsync(Sample.Report("b"), [Big(25 * 1024 * 1024 + 1)], default));
        Assert.Contains("„duży.bin”", error.Message);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_folder.Path, "kolejka")));

        await Queue().AddAsync(Sample.Report("c") with { Log = "dziennik" }, [Big(25 * 1024 * 1024), .. Enumerable.Repeat(file, 9)], default);
        Assert.Equal(11, Assert.Single(Queue().Waiting()).Report.Attachments.Count);
    }

    [Fact]
    public async Task Old_half_written_folders_are_removed_at_start()
    {
        await Queue().AddAsync(Sample.Report("cale"), [], default);
        foreach (var id in new[] { "stare", "nowe", "odlozone" })
        {
            Directory.CreateDirectory(Path.Combine(ReportFolder(id), "pliki"));
        }

        File.WriteAllText(Path.Combine(ReportFolder("odlozone"), "zgloszenie-uszkodzone-1.json"), "x");
        File.WriteAllText(Path.Combine(ReportFolder("stare"), "pliki", "a.txt"), "x");
        foreach (var path in Directory.GetFileSystemEntries(Path.Combine(_folder.Path, "kolejka"), "*", SearchOption.AllDirectories)
            .Where(path => !path.Contains("nowe")).OrderDescending(StringComparer.Ordinal))
        {
            Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-25));
        }

        _ = Queue();

        Assert.Equal(["cale", "nowe", "odlozone"],
            Directory.GetDirectories(Path.Combine(_folder.Path, "kolejka")).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal));
    }

    /// <summary>Plik z opisem powstaje ostatni, więc przerwany zapis nigdy nie wygląda na gotowe zgłoszenie bez plików.</summary>
    [Fact]
    public async Task Report_file_is_written_after_all_attachments()
    {
        var seen = new List<bool>();
        AttachmentSource Watched(string name) => Sample.File(name, "x") with
        {
            Open = () =>
            {
                seen.Add(File.Exists(Path.Combine(ReportFolder("abc123"), "zgloszenie.json")));
                return new MemoryStream([1]);
            },
        };

        await Queue().AddAsync(Sample.Report(), [Watched("a.txt"), Watched("b.txt")], default);

        Assert.True(seen.Count >= 2);
        Assert.DoesNotContain(true, seen);
        Assert.Single(Queue().Waiting());
    }

    /// <summary>Dopóki nie da się usunąć opisu, zostają też pliki; inaczej po awarii zgłoszenie wyszłoby drugi raz i bez nich.</summary>
    [Fact]
    public async Task Files_are_removed_only_after_the_report_file()
    {
        await Queue().AddAsync(Sample.Report(), [Sample.File("a.txt", "a")], default);
        var json = Path.Combine(ReportFolder("abc123"), "zgloszenie.json");
        File.Delete(json);
        Directory.CreateDirectory(json); // Takiego „pliku” nie da się usunąć.

        Assert.ThrowsAny<Exception>(() => Queue().Remove("abc123"));

        Assert.True(File.Exists(Path.Combine(ReportFolder("abc123"), "pliki", "a.txt")));
    }

    [Fact]
    public async Task Log_on_disk_has_no_mail_addresses()
    {
        await Queue().AddAsync(Sample.Report() with { Log = "Klient jan.test@example.com" }, [], default);

        Assert.All(
            Directory.GetFiles(ReportFolder("abc123"), "*", SearchOption.AllDirectories),
            file => Assert.DoesNotContain("jan.test", File.ReadAllText(file)));
    }

    /// <summary>
    /// Kto ma otwarty starszy plik, dalej czyta go w całości: nowy powstaje obok i zajmuje miejsce dopiero gotowy.
    /// Windows nie pozwala podmienić otwartego pliku, więc tam sprawdza to tylko brak pozostałości.
    /// </summary>
    [Fact]
    public async Task Saved_file_replaces_the_older_one_only_when_it_is_ready()
    {
        var (text, zip) = (_folder.File("a.json"), _folder.File("a.zip"));
        File.WriteAllText(text, "stary");
        File.WriteAllText(zip, "stary");
        using var oldText = OperatingSystem.IsWindows() ? null : File.OpenRead(text);
        using var oldZip = OperatingSystem.IsWindows() ? null : File.OpenRead(zip);

        SafeFile.WriteText(text, "nowy");
        await ReportFile.WriteAsync(zip, Sample.Report(), [], default);

        Assert.Equal("nowy", File.ReadAllText(text));
        Assert.All(new[] { oldText, oldZip }.OfType<Stream>(), old => Assert.Equal("stary", Sample.Read(old)));
        Assert.Equal(2, Directory.GetFiles(_folder.Path).Length);
    }
}
