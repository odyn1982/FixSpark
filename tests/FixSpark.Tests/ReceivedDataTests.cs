using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Dane, które inny program oddaje do otwartego okna: nic nie znika bez pytania i nikt nie pyta bez potrzeby.</summary>
public sealed class ReceivedDataTests
{
    private static readonly ReportPrefill Offer = new("Mój program", ReportKind.Bug, "Wyliczenie", null, "Oferta 12", "cena: 5\nkoszt: 3", "2.0");

    [Fact]
    public async Task Next_plain_start_leaves_the_passed_data()
    {
        using var desk = await OpenAsync(Desk.Program());
        await ReceiveAsync(desk, Offer);

        await ReceiveAsync(desk, new("mój-program", null, null, null, null, null, "2.0"));
        await ReceiveAsync(desk, new(null, null, null, null, null, null, null));

        AssertOffer(desk.Report);
        Assert.Empty(desk.Dialogs.Questions);
        Assert.Null(desk.Report.Message);
    }

    [Fact]
    public async Task Broken_data_leaves_the_passed_data()
    {
        using var desk = await OpenAsync(Desk.Program(), Desk.Program("p2", "Drugi"));
        await ReceiveAsync(desk, Offer);

        await desk.Report.ReceiveAsync(new(new("Drugi", null, null, null, null, null, null), "Plik jest uszkodzony."));

        AssertOffer(desk.Report);
        Assert.Empty(desk.Dialogs.Questions);
        Assert.Equal("Plik jest uszkodzony.", desk.Report.Message);
    }

    [Fact]
    public async Task Different_data_asks_and_the_same_does_not()
    {
        using var desk = await OpenAsync(Desk.Program());
        await ReceiveAsync(desk, Offer);
        desk.Report.Description = "Moje słowa";

        await ReceiveAsync(desk, Offer);
        Assert.Empty(desk.Dialogs.Questions);
        Assert.Equal("Moje słowa", desk.Report.Description);

        var other = Offer with { Title = "Oferta 13", Context = "cena: 7" };
        await ReceiveAsync(desk, other);
        Assert.Single(desk.Dialogs.Questions);
        AssertOffer(desk.Report);

        // Same dane innej oferty też się różnią, choć tytułu nie ma.
        await ReceiveAsync(desk, other with { Title = null });
        Assert.Equal(2, desk.Dialogs.Questions.Count);

        desk.Dialogs.Answers.Enqueue("Zastąp danymi z programu");
        await ReceiveAsync(desk, other);
        Assert.Equal(("Oferta 13", "cena: 7", ""), (desk.Report.Title, desk.Report.Context, desk.Report.Description));
    }

    [Fact]
    public async Task Passed_data_come_back_from_the_draft()
    {
        using var desk = await OpenAsync(Desk.Program());
        await ReceiveAsync(desk, Offer);
        Assert.True(await desk.Report.CloseAsync());

        using var next = desk.NewReport();
        await next.StartAsync();
        AssertOffer(next);
        Assert.True(await next.ReceiveAsync(new(Offer, null)));
        AssertOffer(next);
        Assert.Empty(desk.Dialogs.Questions);

        // Szkicu już nie ma w oknie, więc napis o nim byłby nieprawdą.
        Assert.Contains(next.Notices, notice => notice.StartsWith("Wrócił"));
        Assert.True(next.Prefill(Offer with { Title = "Oferta 13" }, replace: true));
        Assert.Empty(next.Notices);
    }

    [Theory]
    [InlineData("rodzaj")]
    [InlineData("obszar")]
    [InlineData("serwis")]
    [InlineData("model")]
    public async Task Choices_on_the_lists_are_not_replaced_without_asking(string choice)
    {
        using var desk = await OpenAsync(Desk.Program() with { Areas = ["Wyliczenie", "Inny"], Services = ["Sklep"] });
        var report = desk.Report;
        Assert.False(report.HasContent);
        switch (choice)
        {
            case "rodzaj":
                report.Kind = ReportKind.Idea;
                break;
            case "obszar":
                report.Area = "Inny";
                break;
            case "serwis":
                report.Service = "Sklep";
                break;
            default:
                report.AiModel = report.AiModels[1];
                break;
        }

        await ReceiveAsync(desk, Offer);

        Assert.Single(desk.Dialogs.Questions);
        Assert.Equal("", report.Title);
    }

    [Fact]
    public async Task Unknown_program_alone_only_says_so()
    {
        using var desk = await OpenAsync(Desk.Program());
        await ReceiveAsync(desk, Offer);

        await ReceiveAsync(desk, new("Nieznany", null, null, null, null, null, "1.0"));

        AssertOffer(desk.Report);
        Assert.Empty(desk.Dialogs.Questions);
        Assert.Contains("„Nieznany” nie ma na liście", desk.Report.Message);
    }

    /// <summary>Pytanie przy „Anuluj” przepuszcza zdarzenia, więc dane mogłyby wejść do okna, które się zamyka.</summary>
    [Fact]
    public async Task Data_waits_for_the_answer_in_the_cancel_question()
    {
        using var desk = await OpenAsync(Desk.Program());
        desk.Report.Description = "Moje słowa";
        Task<bool>? receiving = null;
        var asked = 0;
        desk.Dialogs.OnAsk = () =>
        {
            if (asked++ == 0)
            {
                receiving = desk.Report.ReceiveAsync(new(Offer, null));
                Assert.Equal(1, asked);
            }
        };
        desk.Dialogs.Answers.Enqueue("Wróć");
        desk.Dialogs.Answers.Enqueue("Zastąp danymi z programu");

        desk.Report.CancelCommand.Execute(null);
        Assert.True(await receiving!);
        Assert.StartsWith("Zamknąć zgłoszenie?", desk.Dialogs.Questions[0]);
        AssertOffer(desk.Report);
    }

    [Fact]
    public async Task One_failure_does_not_stop_the_next_data()
    {
        using var desk = await OpenAsync(Desk.Program());
        desk.Report.Description = "Moje słowa";
        desk.Dialogs.OnAsk = () => throw new InvalidOperationException("próba");
        await Assert.ThrowsAsync<InvalidOperationException>(() => desk.Report.ReceiveAsync(new(Offer, null)));

        desk.Dialogs.OnAsk = null;
        desk.Dialogs.Answers.Enqueue("Zastąp danymi z programu");
        Assert.True(await desk.Report.ReceiveAsync(new(Offer, null)));
        AssertOffer(desk.Report);
    }

    [Theory]
    [InlineData("MOJ-PROGRAM", "p1")]
    [InlineData("moj program", "p1")] // Bez spacji i kresek.
    [InlineData("Sklep.Wysyłka", "p2")]
    [InlineData("kod_sklepu", "p2")] // Nazwa repozytorium.
    [InlineData("Program A", "p3")] // Dokładna jest ważniejsza od podobnej.
    [InlineData("Program.A", null)] // Pasują dwa.
    [InlineData("wspolne", null)] // Dwa programy z jednego repozytorium.
    [InlineData("--", null)]
    [InlineData("Moj", null)]
    public void Program_is_found_by_a_similar_name(string name, string? id)
    {
        ProgramProfile[] programs =
        [
            Desk.Program("p1", "Moj-Program") with { IssuesRepository = "ktos/a" },
            Desk.Program("p2", "sklep wysyłka") with { IssuesRepository = "ktos/Kod.Sklepu" },
            Desk.Program("p3", "Program A") with { IssuesRepository = "ktos/wspolne" },
            Desk.Program("p4", "Program-A") with { IssuesRepository = "ktos/wspolne" },
        ];
        Assert.Equal(id, ProgramProfile.Find(programs, name)?.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Similar_program_name_works_from_the_command_and_from_the_file(bool isFromFile)
    {
        using var desk = await OpenAsync(Desk.Program(), Desk.Program("p2", "Moj-Sklep"));
        var file = desk.Folder.File("dane.json");
        File.WriteAllText(file, isFromFile ? """{ "program": "Moj Sklep", "title": "Oferta 12" }""" : """{ "title": "Oferta 12" }""");

        await desk.Report.ReceiveAsync(new StartArguments(isFromFile ? null : "Moj Sklep", file).Read(desk.Folder.Path));

        Assert.Equal(("p2", "Oferta 12"), (desk.Report.Program!.Id, desk.Report.Title));
        Assert.Null(desk.Report.Message);
    }

    [Fact]
    public async Task Public_repository_asks_before_prices_from_the_program_leave()
    {
        using var desk = await OpenAsync(Desk.Program());
        desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1, isPrivate: false);
        await ReceiveAsync(desk, Offer);
        desk.Report.Description = "Kwota jest zła.";

        await desk.Report.SendCommand.ExecuteAsync(null);

        var question = Assert.Single(desk.Dialogs.Questions);
        Assert.Contains("każdy w internecie", question);
        Assert.Contains("dane z programu (mogą zawierać ceny i koszty)", question);
        Assert.Empty(desk.GitHub.Writes);
        Assert.Empty(desk.Queue.Waiting());
        AssertOffer(desk.Report);
    }

    /// <summary>Nazwa komputera bywa imieniem i nazwiskiem, więc w publicznym repozytorium nie ma jej nigdy.</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task Computer_name_is_added_only_when_wanted_and_private(bool isWanted, bool isPrivate, bool isAdded)
    {
        using var desk = await OpenAsync(Desk.Program());
        var settings = desk.NewSettings();
        Assert.True(settings.AddComputer);
        settings.AddComputer = isWanted;
        await settings.SaveCommand.ExecuteAsync(null);
        Assert.Equal(isWanted, desk.Store.Load().AddComputer);
        desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1, isPrivate);
        (desk.Report.Title, desk.Report.Description) = ("Zła kwota", "Kwota jest zła.");
        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");

        await desk.Report.SendCommand.ExecuteAsync(null);
        await desk.Report.LastSend;

        var body = Assert.Single(desk.GitHub.Sent("POST", "/issues")).Body;
        Assert.Equal(isAdded, body.Contains("Komputer"));
        Assert.All(desk.Dialogs.Questions, question => Assert.DoesNotContain("komputera", question));
    }

    private static void AssertOffer(ReportViewModel report) => Assert.Equal(
        ("p1", ReportKind.Bug, "Wyliczenie", "Oferta 12", "cena: 5\nkoszt: 3"),
        (report.Program!.Id, report.Kind, report.Area, report.Title, report.Context));

    private static async Task ReceiveAsync(Desk desk, ReportPrefill prefill) => Assert.True(await desk.Report.ReceiveAsync(new(prefill, null)));

    private static async Task<Desk> OpenAsync(params ProgramProfile[] programs)
    {
        var desk = new Desk(programs);
        await desk.Ui;
        await desk.Report.StartAsync();
        return desk;
    }
}
