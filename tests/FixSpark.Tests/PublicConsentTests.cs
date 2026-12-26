using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Zgoda na publiczne repozytorium: pytanie mówi dokładnie, co zobaczy każdy, a nazwa komputera nie trafia tam nigdy.</summary>
public sealed class PublicConsentTests
{
    /// <summary>Bez internetu nie wiadomo, że repozytorium jest publiczne, więc zgłoszenie w kolejce ma jeszcze nazwę komputera.</summary>
    [Fact]
    public async Task Computer_name_queued_offline_never_reaches_a_public_repository()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        MakePublic(desk, "ktos/repo");
        desk.GitHub.Before = _ => throw new HttpRequestException("brak");
        var report = await desk.TypedAsync();
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        Assert.NotEqual("", Assert.Single(desk.Queue.Waiting()).Report.Computer);
        desk.GitHub.Before = null;
        var item = Assert.Single(desk.Sending.Items);
        await desk.Sending.RetryCommand.ExecuteAsync(item);
        Assert.True(item.NeedsAgreement);

        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await desk.Sending.AgreeCommand.ExecuteAsync(item);

        Assert.DoesNotContain("komputera", desk.Dialogs.Questions[^1]);
        Assert.DoesNotContain("Komputer:", Body(desk));
    }

    /// <summary>Zgoda zapisana, zanim ktoś zmienił repozytorium na publiczne, nie obejmuje nazwy komputera.</summary>
    [Theory]
    [InlineData("ktos/repo")]
    [InlineData("ktos/pliki")]
    public async Task Sender_removes_the_computer_name_by_itself(string repository)
    {
        using var desk = new Desk(Sample.Profile());
        MakePublic(desk, repository);
        await desk.Queue.AddAsync(Sample.Report() with { PublicAllowed = PublicPart.All }, [Sample.File("a.txt", "x")], default);

        await desk.Sender.SendAsync("abc123", default);

        Assert.DoesNotContain("KOMPUTER", Body(desk));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Repository_made_public_while_files_are_sent_needs_consent(bool separate)
    {
        using var desk = new Desk(separate ? Sample.Profile() : Desk.Program());
        await desk.Queue.AddAsync(Sample.Report(), [Sample.File("a.txt", "x")], default);
        desk.GitHub.After = request =>
        {
            if (request.Method == "PUT")
            {
                MakePublic(desk, "ktos/repo");
            }
        };

        var result = await desk.Sender.SendAsync("abc123", default);

        Assert.True(result.NeedsConsent);
        Assert.Equal(separate ? PublicPart.Issues : PublicPart.All, result.Public);
        Assert.Empty(desk.GitHub.Issues);

        Assert.True(desk.Queue.AllowPublic("abc123", result.Public));
        Assert.NotNull((await desk.Sender.SendAsync("abc123", default)).Number);
        Assert.DoesNotContain("KOMPUTER", Body(desk));
    }

    /// <summary>Zgoda była już wcześniej, więc wysyłka idzie dalej, ale bez nazwy komputera.</summary>
    [Fact]
    public async Task Computer_name_disappears_when_the_repository_becomes_public_while_files_are_sent()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Queue.AddAsync(Sample.Report() with { PublicAllowed = PublicPart.All }, [Sample.File("a.txt", "x")], default);
        desk.GitHub.After = request =>
        {
            if (request.Method == "PUT")
            {
                MakePublic(desk, "ktos/repo");
            }
        };

        await desk.Sender.SendAsync("abc123", default);

        Assert.DoesNotContain("KOMPUTER", Body(desk));
    }

    /// <summary>Gdy GitHub nie mówi, czy repozytorium jest prywatne, bezpieczniej uznać je za publiczne.</summary>
    [Fact]
    public async Task Repository_of_unknown_visibility_counts_as_public()
    {
        using var desk = new Desk(Desk.Program());
        desk.GitHub.Repositories["ktos/repo"].Remove("private");
        await desk.Queue.AddAsync(Sample.Report(), [], default);

        var result = await desk.Sender.SendAsync("abc123", default);

        Assert.True(result.NeedsConsent);
        Assert.Empty(desk.GitHub.Writes);
    }

    [Fact]
    public async Task Private_repository_keeps_the_computer_name()
    {
        using var desk = new Desk(Sample.Profile());
        await desk.Queue.AddAsync(Sample.Report(), [], default);

        await desk.Sender.SendAsync("abc123", default);

        Assert.Contains("Komputer: KOMPUTER", Body(desk));
    }

    [Fact]
    public async Task Question_lists_everything_that_goes_out()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        MakePublic(desk, "ktos/repo");
        var report = await desk.TypedAsync();
        report.Prefill(new(null, ReportKind.Bug, null, null, "Oferta 12", "cena: 5", "2.0"), replace: true);
        report.Description = "Opis";
        report.Links = "https://example.com/a";

        await report.SendCommand.ExecuteAsync(null);

        var question = Assert.Single(desk.Dialogs.Questions);
        Assert.All(["treść", "linki", "dane z programu", "imię „Jan”", "wersję Windows", "wersję programu"], part => Assert.Contains(part, question));
        Assert.DoesNotContain("pliki", question);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_public_files_are_called_public(bool isQueued)
    {
        using var desk = new Desk(Desk.Program() with { SeparateFiles = true, FilesRepository = "ktos/pliki", FilesToken = Sample.Token });
        await desk.Ui;
        MakePublic(desk, "ktos/pliki");
        desk.Clipboard.Content = [Sample.File("a.txt", "x")];

        var question = await AskedAsync(desk, isQueued);

        Assert.Contains("Repozytorium na pliki jest publiczne", question);
        Assert.Contains("prywatnym", question);
        Assert.DoesNotContain("imię", question);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Private_files_are_not_called_public(bool isQueued)
    {
        using var desk = new Desk(Desk.Program() with { SeparateFiles = true, FilesRepository = "ktos/pliki", FilesToken = Sample.Token });
        await desk.Ui;
        MakePublic(desk, "ktos/repo");
        desk.Clipboard.Content = [Sample.File("a.txt", "x")];

        var question = await AskedAsync(desk, isQueued);

        Assert.Contains("Repozytorium na zgłoszenia jest publiczne", question);
        Assert.Contains("imię „Jan”", question);
        Assert.Contains("idą do osobnego, prywatnego repozytorium", question);
    }

    /// <summary>Podgląd i Ustawienia mówią to samo co pytanie.</summary>
    [Fact]
    public async Task Warnings_name_the_public_repository()
    {
        using var desk = new Desk(Desk.Program() with { SeparateFiles = true, FilesRepository = "ktos/pliki", FilesToken = Sample.Token });
        await desk.Ui;
        MakePublic(desk, "ktos/pliki");
        var report = await desk.TypedAsync();
        Assert.StartsWith("Repozytorium na pliki jest publiczne", report.PublicWarning);
        Assert.Equal("Repozytorium na pliki publiczne: zdjęcia i pliki zobaczy każdy.", report.PublicNote);
        await report.PreviewCommand.ExecuteAsync(null);
        Assert.Null(desk.Dialogs.Preview!.PublicWarning);
        desk.Clipboard.Content = [Sample.File("a.txt", "x")];
        await report.PasteCommand.ExecuteAsync(null);
        await report.PreviewCommand.ExecuteAsync(null);
        Assert.StartsWith("Repozytorium na pliki jest publiczne", desk.Dialogs.Preview!.PublicWarning);

        var settings = desk.NewSettings();
        await settings.CheckCommand.ExecuteAsync(null);
        Assert.StartsWith("Repozytorium na pliki jest publiczne", settings.Selected!.PublicWarning);
        Assert.DoesNotContain("Repozytorium jest prywatne", settings.Selected.CheckResult);
    }

    /// <summary>Bez plików nic nie trafia do publicznego repozytorium, więc nie ma o co pytać.</summary>
    [Fact]
    public async Task Public_files_repository_does_not_matter_without_files()
    {
        using var desk = new Desk(Desk.Program() with { SeparateFiles = true, FilesRepository = "ktos/pliki", FilesToken = Sample.Token });
        await desk.Ui;
        MakePublic(desk, "ktos/pliki");
        var report = await desk.TypedAsync();

        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;

        Assert.Empty(desk.Dialogs.Questions);
        Assert.Single(desk.GitHub.Issues);
    }

    [Fact]
    public async Task Waiting_report_says_that_it_goes_out_by_itself()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Before = _ => FakeGitHub.Reply(503, "x");
        var report = await desk.TypedAsync();
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;

        var item = Assert.Single(desk.Sending.Items);
        Assert.Contains("czeka", item.Status);
        Assert.Contains("sam", item.Status);
    }

    /// <summary>Repozytorium na pliki było nie do sprawdzenia, a potem okazuje się publiczne: zgoda na samą treść go nie obejmuje.</summary>
    [Fact]
    public async Task Consent_for_the_text_does_not_cover_files_that_turn_out_public()
    {
        using var desk = Separate();
        await desk.Ui;
        MakePublic(desk, "ktos/repo");
        MakePublic(desk, "ktos/pliki");
        desk.GitHub.Before = Expired("ktos/pliki");
        desk.Clipboard.Content = [Sample.File("a.txt", "x")];
        var report = await desk.TypedAsync();
        await report.PasteCommand.ExecuteAsync(null);
        AssertDoesNotSayPrivate(report.PublicWarning!);
        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        AssertDoesNotSayPrivate(Assert.Single(desk.Dialogs.Questions));

        desk.GitHub.Before = null;
        var item = Assert.Single(desk.Sending.Items);
        await desk.Sending.RetryCommand.ExecuteAsync(item);
        Assert.True(item.NeedsAgreement);
        Assert.Empty(desk.GitHub.Writes);

        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await desk.Sending.AgreeCommand.ExecuteAsync(item);
        Assert.Equal(2, desk.Dialogs.Questions.Count);
        Assert.Contains("zdjęcia i pliki", desk.Dialogs.Questions[^1]);
        Assert.True(item.IsDone);
    }

    /// <summary>Osoba zgodziła się na publiczne pliki, a w czasie ich wysyłania publiczne stają się też zgłoszenia.</summary>
    [Fact]
    public async Task Consent_for_files_does_not_cover_the_text()
    {
        using var desk = Separate();
        await desk.Ui;
        MakePublic(desk, "ktos/pliki");
        MakePublicDuringUpload(desk);
        desk.Clipboard.Content = [Sample.File("a.txt", "x")];
        var report = await desk.TypedAsync();
        await report.PasteCommand.ExecuteAsync(null);
        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;

        var item = Assert.Single(desk.Sending.Items);
        Assert.True(item.NeedsAgreement);
        Assert.Empty(desk.GitHub.Issues);

        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await desk.Sending.AgreeCommand.ExecuteAsync(item);
        Assert.Contains("imię „Jan”", desk.Dialogs.Questions[^1]);
        Assert.True(item.IsDone);
        Assert.DoesNotContain("Komputer:", Body(desk));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Consent_to_a_reply_with_public_files_does_not_cover_its_text(bool agrees)
    {
        using var desk = Separate();
        await desk.Ui;
        MakePublic(desk, "ktos/pliki");
        MakePublicDuringUpload(desk);
        desk.GitHub.Add("a");
        var list = desk.NewList();
        await list.StartAsync();
        list.Select([list.Rows[0]]);
        var details = list.Details!;
        details.ReplyText = "Tekst";
        desk.Clipboard.Content = [Sample.File("a.txt", "x")];
        await details.PasteCommand.ExecuteAsync(null);
        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        desk.Dialogs.Answers.Enqueue(agrees ? "Wyślij publicznie" : "Nie wysyłaj");

        await details.SendReplyCommand.ExecuteAsync(null);

        Assert.Equal(2, desk.Dialogs.Questions.Count);
        AssertDoesNotSayPrivate(desk.Dialogs.Questions[1]);
        Assert.Equal(agrees ? 1 : 0, desk.GitHub.Comments.GetValueOrDefault("ktos/repo#1")?.Count ?? 0);
        Assert.Equal(agrees ? "" : "Tekst", details.ReplyText);
    }

    /// <summary>Pliki są już wysłane, więc ta próba nie pyta o ich repozytorium i nie wie, jakie jest teraz.</summary>
    [Fact]
    public async Task Question_after_the_files_are_sent_does_not_call_their_repository_private()
    {
        using var desk = Separate();
        await desk.Ui;
        await desk.Queue.AddAsync(Sample.Report(), [Sample.File("a.txt", "x")], default);
        MakePublicDuringUpload(desk);
        await desk.Sending.SendAsync(desk.Queue.Waiting()[0].Report);
        var item = Assert.Single(desk.Sending.Items);
        await desk.Sending.AgreeCommand.ExecuteAsync(item);
        Assert.Contains("prywatnego", desk.Dialogs.Questions[^1]); // Ta próba je sprawdziła.

        MakePublic(desk, "ktos/pliki");
        await desk.Sending.SendAsync(item.Report);
        await desk.Sending.AgreeCommand.ExecuteAsync(item);

        AssertDoesNotSayPrivate(desk.Dialogs.Questions[^1]);
        Assert.Contains("Repozytorium na zgłoszenia jest publiczne", desk.Dialogs.Questions[^1]);
    }

    /// <summary>Znak „czeka na zgodę” przetrwa ponowne uruchomienie, a znika razem ze zgodą. Kolejne zgody się dodają.</summary>
    [Fact]
    public async Task Queue_remembers_what_was_agreed_to()
    {
        using var desk = new Desk(Desk.Program());
        var queue = desk.Queue;
        await queue.AddAsync(Sample.Report(), [], default);
        queue.MarkFailed("abc123", "Publiczne", needsConsent: true);
        queue.MarkFailed("abc123", "Brak internetu");
        Assert.True(Saved().NeedsConsent);

        queue.AllowPublic("abc123", PublicPart.Files);
        Assert.False(Saved().NeedsConsent);
        Assert.Equal(PublicPart.Files, Saved().Report.PublicAllowed);
        queue.AllowPublic("abc123", PublicPart.Issues);
        Assert.Equal(PublicPart.All, Saved().Report.PublicAllowed);

        QueuedReport Saved() => Assert.Single(new ReportQueue(desk.Folder.Path).Waiting());
    }

    /// <summary>„Nie wiadomo” to nie „prywatne”, ani w oknie zgłoszenia, ani w Ustawieniach.</summary>
    [Theory]
    [InlineData("ktos/repo", "ktos/pliki")]
    [InlineData("ktos/pliki", "ktos/repo")]
    public async Task Repository_that_cannot_be_checked_is_not_called_private(string known, string unknown)
    {
        using var desk = Separate();
        await desk.Ui;
        MakePublic(desk, known);
        desk.GitHub.Before = Expired(unknown);
        var report = await desk.TypedAsync();
        desk.Clipboard.Content = [Sample.File("a.txt", "x")];
        await report.PasteCommand.ExecuteAsync(null);
        await report.PreviewCommand.ExecuteAsync(null);
        var settings = desk.NewSettings();
        await settings.CheckCommand.ExecuteAsync(null);

        Assert.All([report.PublicWarning, desk.Dialogs.Preview!.PublicWarning, settings.Selected!.PublicWarning], warning =>
        {
            AssertDoesNotSayPrivate(warning!);
            Assert.Contains("nie wiadomo", warning, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>To, co było publiczne, nie przestaje takie być, gdy nie da się tego sprawdzić jeszcze raz.</summary>
    [Fact]
    public async Task Known_public_repository_stays_public_when_it_cannot_be_checked_again()
    {
        using var desk = Separate();
        await desk.Ui;
        MakePublic(desk, "ktos/repo");
        MakePublic(desk, "ktos/pliki");
        var report = await desk.TypedAsync();
        var warning = report.PublicWarning;
        desk.GitHub.Before = Expired("ktos/pliki");

        await report.SendCommand.ExecuteAsync(null);

        Assert.Equal(warning, report.PublicWarning);
        Assert.Contains("Repozytorium jest publiczne", Assert.Single(desk.Dialogs.Questions));
    }

    /// <summary>Zgłoszenie, które czekało przy aktualizacji programu, miało zgodę na wszystko.</summary>
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task Consent_saved_by_an_older_version_is_read(string saved, bool isSent)
    {
        using var desk = new Desk(Desk.Program());
        MakePublic(desk, "ktos/repo");
        await desk.Queue.AddAsync(Sample.Report(), [Sample.File("a.txt", "x")], default);
        var path = Directory.GetFiles(desk.Folder.Path, "zgloszenie.json", SearchOption.AllDirectories).Single();
        var text = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(path), "\"PublicAllowed\": [^,]+", $"\"PublicAllowed\": {saved}");
        Assert.Contains($"\"PublicAllowed\": {saved}", text);
        File.WriteAllText(path, text);

        var result = await desk.Sender.SendAsync("abc123", default);

        Assert.Equal(isSent, result.Number is not null);
        Assert.Equal(!isSent, result.NeedsConsent);
    }

    /// <summary>Bez zgody nie wyjdzie samo, także gdy następna próba w tle nie ma internetu albo program był uruchomiony od nowa.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Report_waiting_for_consent_never_says_that_it_goes_out_by_itself(bool isRestarted)
    {
        using var desk = new Desk(Desk.Program());
        MakePublic(desk, "ktos/repo");
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        var sending = isRestarted ? new SendingViewModel(desk.Queue, desk.Sender, desk.Dialogs) : desk.Sending;
        if (isRestarted)
        {
            await desk.Sender.SendAsync("abc123", default);
        }
        else
        {
            await sending.SendAsync(Sample.Report());
        }

        var statuses = new List<string>();
        var asked = 0;
        desk.GitHub.Before = _ => ++asked > 0 ? throw new HttpRequestException("brak") : null;
        using var stop = new CancellationTokenSource();
        sending.Items.CollectionChanged += (_, _) => Watch();
        Watch();
        var running = sending.StartAsync(stop.Token);
        await Desk.UntilAsync(() => asked > 0 && sending.Items.Single() is { IsWorking: false } item && item.Status.Contains("internet"));
        var item = sending.Items.Single();
        statuses.Add(item.Status);
        Assert.All(statuses, status => Assert.DoesNotMatch("(?i)wyjdzie samo|sam spróbuje", status));
        Assert.Contains("Czeka na Twoją zgodę", item.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(!isRestarted, item.CanAgree);

        desk.GitHub.Before = null;
        if (isRestarted)
        {
            await sending.RetryCommand.ExecuteAsync(item);
        }

        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await sending.AgreeCommand.ExecuteAsync(item);
        Assert.True(item.IsDone, item.Status);
        await stop.CancelAsync();
        await running;

        void Watch()
        {
            foreach (var item in sending.Items)
            {
                item.PropertyChanged += (_, _) => statuses.Add(item.Status);
            }
        }
    }

    /// <summary>Po zgodzie brak internetu to już zwykłe czekanie.</summary>
    [Fact]
    public async Task Report_with_consent_goes_out_by_itself_again()
    {
        using var desk = new Desk(Desk.Program());
        MakePublic(desk, "ktos/repo");
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        await desk.Sending.SendAsync(Sample.Report());
        desk.GitHub.Before = _ => throw new HttpRequestException("brak");
        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");

        var item = Assert.Single(desk.Sending.Items);
        await desk.Sending.AgreeCommand.ExecuteAsync(item);

        Assert.False(item.NeedsAgreement);
        Assert.Contains("sam spróbuje", item.Status);
    }

    private static Desk Separate() => new(Desk.Program() with { SeparateFiles = true, FilesRepository = "ktos/pliki", FilesToken = Sample.Token });

    private static Func<Request, HttpResponseMessage?> Expired(string repository) =>
        request => request.Path.StartsWith("/repos/" + repository, StringComparison.Ordinal) ? FakeGitHub.Reply(401, "Bad credentials") : null;

    private static void MakePublicDuringUpload(Desk desk) => desk.GitHub.After = request =>
    {
        if (request.Method == "PUT")
        {
            MakePublic(desk, "ktos/repo");
        }
    };

    /// <summary>Żadnego zdania, w którym repozytorium jest prywatne.</summary>
    private static void AssertDoesNotSayPrivate(string text) => Assert.DoesNotMatch("prywatn(ym|ego)", text);

    /// <summary>Pytanie zadane od razu przy wysyłaniu albo dopiero przy zgłoszeniu, które czeka.</summary>
    private static async Task<string> AskedAsync(Desk desk, bool isQueued)
    {
        desk.GitHub.Before = isQueued ? _ => throw new HttpRequestException("brak") : null;
        var report = await desk.TypedAsync();
        await report.PasteCommand.ExecuteAsync(null);
        await report.SendCommand.ExecuteAsync(null);
        await report.LastSend;
        if (isQueued)
        {
            desk.GitHub.Before = null;
            var item = Assert.Single(desk.Sending.Items);
            await desk.Sending.RetryCommand.ExecuteAsync(item);
            await desk.Sending.AgreeCommand.ExecuteAsync(item);
        }

        return Assert.Single(desk.Dialogs.Questions);
    }

    private static void MakePublic(Desk desk, string repository) => desk.GitHub.Repositories[repository]["private"] = false;

    private static string Body(Desk desk) => (string)Assert.Single(desk.GitHub.Issues)["body"]!;
}
