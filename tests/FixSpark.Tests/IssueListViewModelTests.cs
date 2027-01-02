using System.Globalization;
using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class IssueListViewModelTests
{
    [Fact]
    public async Task Closing_the_notice_is_remembered()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var hidden = 0;
        var list = desk.NewList(noticeHidden: () => hidden++);
        list.Notice = "Stare dane";
        list.HideNoticeCommand.Execute(null);
        Assert.Null(list.Notice);
        Assert.Equal(1, hidden);
    }

    [Fact]
    public async Task Filters_combine_and_survive_a_restart()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi") with { IssuesRepository = "ktos/pliki" });
        await desk.Ui;
        desk.GitHub.Add("Pasuje", labels: ["status: w trakcie", "dotyczy: API", "pilne"], type: "Bug", author: "ola");
        desk.GitHub.Add("Inny autor", labels: ["status: w trakcie", "dotyczy: API", "pilne"], type: "Bug");
        desk.GitHub.Add("Inny program", labels: ["status: w trakcie", "dotyczy: API", "pilne"], type: "Bug", author: "ola", repository: "ktos/pliki");
        var list = await Started(desk);
        Assert.Equal(3, list.Rows.Count);

        Check(list.ProgramFilter, "Mój program");
        Check(list.StatusFilter, "W trakcie");
        Check(list.StatusFilter, "Do sprawdzenia");
        Check(list.KindFilter, "Błąd");
        Check(list.AreaFilter, "API");
        Check(list.AuthorFilter, "ola");
        Check(list.LabelFilter, "pilne");
        list.IsActiveTab = true;
        list.SelectedSort = list.SortChoices.Single(choice => choice.Sort == IssueSort.MostComments);
        list.Search = "pas";
        Assert.Equal(["Pasuje"], Titles(list));
        Assert.Equal("Status (2)", list.StatusFilter.Header);
        await list.FilterSaving;

        var restarted = new AppSettings(desk.Store);
        Assert.Equal(["W trakcie", "Do sprawdzenia"], restarted.Current.Filter!.Statuses.Select(IssueStatuses.Name));
        var again = await Started(desk);
        Assert.Equal(["Pasuje"], Titles(again));
        Assert.True(again.IsActiveTab);
        Assert.Equal("pas", again.Search);
        Assert.Equal(IssueSort.MostComments, again.SelectedSort.Sort);
        Assert.Equal("Program: Mój program", again.ProgramFilter.Header);

        again.ClearFiltersCommand.Execute(null);
        Assert.Equal(3, again.Rows.Count);
        Assert.False(again.ClearFiltersCommand.CanExecute(null));
    }

    [Fact]
    public async Task Height_of_the_details_survives_a_restart()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var list = await Started(desk);
        Assert.Equal(AppConfig.DefaultDetailsShare, list.DetailsShare);

        list.DetailsShare = 0.7;
        Assert.True(await list.CloseAsync());

        Assert.Equal(0.7, new AppSettings(desk.Store).Current.DetailsShare);
        Assert.Equal(0.7, (await Started(desk)).DetailsShare);
    }

    /// <summary>Plik mógł zmienić ktoś ręcznie; lista ani szczegóły nie mogą przez to zniknąć.</summary>
    [Theory]
    [InlineData(-3.0, 0.1)]
    [InlineData(1.0, 0.9)]
    [InlineData(null, AppConfig.DefaultDetailsShare)]
    public void Height_of_the_details_from_the_file_is_always_usable(double? saved, double expected)
    {
        using var folder = new TempFolder();
        var store = new ConfigStore(folder.Path, new FakeSecretBox());
        store.Save(AppConfig.Default);
        var path = folder.File("ustawienia.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["DetailsShare"] = saved;
        File.WriteAllText(path, json.ToJsonString());

        Assert.Equal(expected, store.Load().DetailsShare);
    }

    [Fact]
    public void Damaged_filter_does_not_spoil_the_settings()
    {
        using var folder = new TempFolder();
        var store = new ConfigStore(folder.Path, new FakeSecretBox());
        store.Save(AppConfig.Default with { Person = "Jan", Filter = new IssueFilter { Search = "x" }, AiChoices = [new("a", true, "b", [], true, "c", [])] });
        var path = folder.File("ustawienia.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["Filter"] = new JsonObject { ["Tab"] = "Nieznana", ["Authors"] = new JsonArray(1) };
        json["AiChoices"] = 5;
        File.WriteAllText(path, json.ToJsonString());

        var config = store.Load();

        Assert.Null(store.Problem);
        Assert.Equal(("Jan", null, null), (config.Person, config.Filter, config.AiChoices));
    }

    [Fact]
    public async Task Tabs_count_what_the_other_filters_leave()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a", type: "Bug");
        desk.GitHub.Add("b", type: "Bug", labels: ["status: w trakcie"]);
        desk.GitHub.Add("c", labels: ["status: do sprawdzenia"]);
        desk.GitHub.Add("d", type: "Bug")["state"] = "closed";
        desk.GitHub.Add("e")["state"] = "closed";
        var list = await Started(desk);
        Assert.Equal((3, 2, 2), (list.OpenCount, list.ActiveCount, list.ClosedCount));

        Check(list.KindFilter, "Błąd");
        Assert.Equal((2, 1, 1), (list.OpenCount, list.ActiveCount, list.ClosedCount));
        list.IsClosedTab = true;
        Assert.Equal((2, 1, 1), (list.OpenCount, list.ActiveCount, list.ClosedCount));
        Assert.Equal(["d"], Titles(list));
    }

    [Fact]
    public async Task Author_and_label_lists_hold_only_loaded_values()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Labels.Add(new JsonObject { ["name"] = "nieużywana" });
        desk.GitHub.Labels.Add(new JsonObject { ["name"] = "model: Claude" });
        desk.GitHub.Add("a", labels: ["pilne", "dotyczy: API"], author: "ola");
        desk.GitHub.Add("b", labels: ["bug"], author: "jan");

        var list = await Started(desk);

        Assert.Equal(["(brak)", "jan", "ola"], Names(list.AuthorFilter));
        Assert.Equal(["(brak)", "pilne"], Names(list.LabelFilter));

        // W menu zmiany etykiet są też te, których nie ma jeszcze żadne zgłoszenie, ale bez naszych.
        list.Select([list.Rows[0]]);
        Assert.Equal(["nieużywana", "pilne"], list.LabelMenu.Choices.Select(choice => choice.Name));
    }

    [Fact]
    public async Task Refresh_asks_for_changes_since_the_last_one_by_githubs_clock()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.Time.Now = desk.Time.Now.AddYears(3); // Zły zegar komputera.
        for (var i = 0; i < 301; i++)
        {
            desk.GitHub.Add("a"); // Krótsza lista zawsze wczytuje się cała.
        }

        var list = await Started(desk);
        var first = desk.GitHub.Now;
        desk.GitHub.Now = first.AddMinutes(30);
        desk.GitHub.Add("b");

        await list.RefreshAsync();

        Assert.Equal(302, list.Rows.Count);
        Assert.Contains("since=" + first.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), Loads(desk).Last().Query);

        // Co godzinę wszystko od nowa.
        desk.GitHub.Now = first.AddMinutes(91);
        await list.RefreshAsync();
        await list.RefreshAsync();
        Assert.DoesNotContain("since", Loads(desk).Last().Query);
    }

    /// <summary>Po zmianie nazwy repozytorium każde zgłoszenie ma nowy adres, a nie zmienia się data zmiany, więc samo odświeżenie go nie poda.</summary>
    [Fact]
    public async Task Renamed_repository_is_loaded_again_by_itself()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        foreach (var title in new[] { "a", "b" })
        {
            desk.GitHub.Add(title);
        }

        desk.GitHub.Now = desk.GitHub.Now.AddHours(1);
        var list = await Started(desk);
        foreach (var issue in desk.GitHub.Issues)
        {
            issue["html_url"] = $"https://github.com/ktos/nowa-nazwa/issues/{issue["number"]}";
        }

        list.Select([.. list.Rows]);
        desk.Dialogs.Answers.Enqueue("Zmień 2 zgłoszenia");
        await Choose(list.StatusMenu, "W trakcie");
        Assert.Contains("wczytuje listę od nowa", list.Message);
        await list.RefreshAsync();

        Assert.All(list.Rows, row => Assert.Contains("nowa-nazwa", row.Issue.Url));
        list.Select([list.Rows[0]]);
        await Choose(list.StatusMenu, "W trakcie");
        Assert.Single(desk.GitHub.Sent("POST", "/labels"));
    }

    [Fact]
    public async Task Reply_after_a_rename_loads_the_list_again_and_can_be_sent()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var issue = desk.GitHub.Add("a");
        desk.GitHub.Now = desk.GitHub.Now.AddHours(1);
        var list = await Started(desk);
        issue["html_url"] = "https://github.com/ktos/nowa-nazwa/issues/1";
        list.Select([list.Rows[0]]);
        list.Details!.ReplyText = "Tekst";

        await list.Details.SendReplyCommand.ExecuteAsync(null);
        Assert.Equal("Tekst", list.Details.ReplyText);
        await list.RefreshAsync();
        await list.Details.SendReplyCommand.ExecuteAsync(null);

        Assert.Single(desk.GitHub.Sent("POST", "/comments"));
        Assert.Null(list.Details.ReplyProblem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Older_refresh_does_not_overwrite_a_newer_change(bool whole)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");

        // GitHub odczytał listę przed zmianą, ale odpowiedź dociera dopiero po niej.
        using var release = new ManualResetEventSlim();
        var old = new JsonArray(desk.GitHub.Issues[0].DeepClone());
        var (holds, isHeld) = (false, false);
        var list = desk.NewList(new GateHandler(desk.GitHub, request =>
        {
            if (!holds || !request.RequestUri!.AbsolutePath.EndsWith("/issues", StringComparison.Ordinal))
            {
                return null;
            }

            isHeld = true;
            release.Wait(TimeSpan.FromSeconds(30));
            return FakeGitHub.Json(200, old);
        }));
        await list.StartAsync();
        list.Select([list.Rows[0]]);
        holds = true;
        var refresh = list.RefreshAsync(whole);
        await Desk.UntilAsync(() => isHeld);
        await Choose(list.StatusMenu, "W trakcie");
        Assert.Equal("W trakcie", list.Rows[0].Status);

        release.Set();
        await refresh;

        Assert.Equal("W trakcie", list.Rows[0].Status);
    }

    [Fact]
    public async Task Late_copy_of_the_list_does_not_bring_an_old_status_back()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var list = await Started(desk);
        var old = new JsonArray(desk.GitHub.Issues[0].DeepClone());
        desk.GitHub.Now = desk.GitHub.Now.AddMinutes(1);
        list.Select([list.Rows[0]]);
        await Choose(list.StatusMenu, "Do sprawdzenia");

        desk.GitHub.Before = request => request.Path.EndsWith("/issues", StringComparison.Ordinal) ? FakeGitHub.Json(200, old.DeepClone()) : null;
        await list.RefreshAsync();

        Assert.Equal("Do sprawdzenia", list.Rows[0].Status);
    }

    [Fact]
    public async Task Ai_model_can_be_set_changed_and_removed_for_one_and_many()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var issues = new[] { desk.GitHub.Add("a"), desk.GitHub.Add("b", labels: ["model: GPT", "pilne"]) };
        var list = await Started(desk);

        list.Select([list.Rows.Single(row => row.Title == "a")]);
        await Choose(list.ModelMenu, "Claude");
        Assert.Equal(["model: Claude"], FakeGitHub.LabelsOf(issues[0]));
        Assert.Equal("Model AI: Claude", list.ModelMenu.Header);

        list.Select(list.Rows);
        Assert.Equal("Model AI: różne", list.ModelMenu.Header);
        desk.Dialogs.Answers.Enqueue("Zmień 2 zgłoszenia");
        await Choose(list.ModelMenu, "GPT");
        Assert.Equal(["model: GPT"], FakeGitHub.LabelsOf(issues[0]));
        Assert.All(list.Rows, row => Assert.Equal("GPT", row.AiModel));

        desk.Dialogs.Answers.Enqueue("Zmień 2 zgłoszenia");
        await Choose(list.ModelMenu, "(brak)");
        Assert.Empty(FakeGitHub.LabelsOf(issues[0]));
        Assert.Equal(["pilne"], FakeGitHub.LabelsOf(issues[1]));
    }

    [Fact]
    public async Task Model_removed_from_settings_stays_on_its_issues_and_in_the_filter()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a", labels: ["model: GPT"]);
        var list = await Started(desk);

        await desk.Settings.UpdateAsync(config => config with { AiModels = [AppConfig.DefaultAiModels[0]] });

        Assert.Equal("GPT", list.Rows[0].AiModel);
        Assert.Equal(["(brak)", "Claude", "GPT"], Names(list.ModelFilter));
        list.Select([list.Rows[0]]);
        Assert.Equal(["(brak)", "Claude", "GPT"], list.ModelMenu.Choices.Select(choice => choice.Name));
    }

    [Fact]
    public async Task One_unreachable_repository_does_not_hide_the_others()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi") with { IssuesRepository = "ktos/nie-ma" });
        await desk.Ui;
        desk.GitHub.Add("a");

        var list = await Started(desk);

        Assert.Equal(["a"], Titles(list));
        Assert.Contains("ktos/nie-ma", Assert.Single(list.Problems));
    }

    [Fact]
    public async Task Another_program_with_the_same_repository_can_lend_its_token()
    {
        using var desk = new Desk(Desk.Program() with { IssuesToken = "ghp_testzly" }, Desk.Program("p2", "Drugi"));
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.GitHub.Before = request => request.Token == "ghp_testzly" ? FakeGitHub.Reply(401, "Bad credentials") : null;

        var list = await Started(desk);

        Assert.Empty(list.Problems);
        var row = Assert.Single(list.Rows);
        Assert.Equal("(brak programu)", row.Program);
        Check(list.ProgramFilter, "(brak programu)");
        Assert.Single(list.Rows);
    }

    [Fact]
    public async Task No_internet_shows_the_last_list_with_its_date()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi") with { IssuesRepository = "ktos/pliki" });
        await desk.Ui;
        desk.GitHub.Add("a");
        await (await Started(desk)).CacheSaving;
        desk.GitHub.Before = _ => throw new HttpRequestException("x");

        var list = await Started(desk);

        Assert.Equal(["a"], Titles(list));
        var problem = Assert.Single(list.Problems);
        Assert.Contains("Sprawdź internet", problem);
        Assert.Contains("26.12.2026 14:10", problem);
        Assert.Contains("26.12.2026 14:10", list.Note);
    }

    [Fact]
    public async Task Damaged_cache_is_loaded_again()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        await (await Started(desk)).CacheSaving;
        File.WriteAllText(Directory.GetFiles(desk.Folder.File("zgloszenia"))[0], "{");

        Assert.Equal(["a"], Titles(await Started(desk)));
        Assert.DoesNotContain("since", Loads(desk).Last().Query);
    }

    [Fact]
    public async Task Opening_the_list_changes_no_settings_and_loads_once()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var before = desk.Settings.Current;

        var list = await Started(desk);
        await list.FilterSaving;
        await list.CacheSaving;

        Assert.Same(before, desk.Settings.Current);
        Assert.Single(Loads(desk));
    }

    [Fact]
    public async Task Changing_many_asks_first_and_reports_each_failure()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        for (var i = 1; i <= 4; i++)
        {
            desk.GitHub.Add("z" + i);
        }

        var list = await Started(desk);
        list.Select(list.Rows);
        await Choose(list.StatusMenu, "W trakcie");
        Assert.Empty(desk.GitHub.Writes);
        Assert.Contains("#1", Assert.Single(desk.Dialogs.Questions));
        Assert.Contains("W trakcie", desk.Dialogs.Questions[0]);

        desk.GitHub.Before = request =>
            request.Method == "POST" && request.Path.Contains("/issues/2/") ? FakeGitHub.Reply(403, "Resource not accessible")
            : request.Path.EndsWith("/issues/3", StringComparison.Ordinal) ? FakeGitHub.Reply(404, "Not Found") : null;
        desk.Dialogs.Answers.Enqueue("Zmień 4 zgłoszenia");
        await Choose(list.StatusMenu, "W trakcie");

        Assert.True(list.IsError);
        Assert.Contains("Zmienione: 2 z 4", list.Message);
        Assert.Contains("#2: ", list.Message);
        Assert.Contains("#3: ", list.Message);
        Assert.Equal(["Nowe", "Nowe", "W trakcie", "W trakcie"], list.Rows.Select(row => row.Status).Order(StringComparer.Ordinal));
        Assert.Equal(4, list.SelectedRows.Count);
    }

    [Fact]
    public async Task Same_numbers_of_two_programs_are_told_apart()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi") with { IssuesRepository = "ktos/pliki" });
        await desk.Ui;
        desk.GitHub.Add("a")["number"] = 7;
        desk.GitHub.Add("b", repository: "ktos/pliki")["number"] = 7;
        var list = await Started(desk);
        list.Select(list.Rows);
        desk.GitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(403, "Resource not accessible") : null;
        desk.Dialogs.Answers.Enqueue("Zmień 2 zgłoszenia");
        await Choose(list.StatusMenu, "W trakcie");

        Assert.Contains("Mój program: #7", desk.Dialogs.Questions[0]);
        Assert.Contains("Drugi: #7", desk.Dialogs.Questions[0]);
        Assert.Contains("#7 (Mój program): ", list.Message);
        Assert.Contains("#7 (Drugi): ", list.Message);
    }

    [Fact]
    public async Task Changing_many_can_be_stopped_and_says_what_is_left()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        for (var i = 1; i <= 3; i++)
        {
            desk.GitHub.Add("z" + i);
        }

        var list = await Started(desk);
        list.Select(list.Rows);
        desk.Dialogs.Answers.Enqueue("Zmień 3 zgłoszenia");
        desk.GitHub.After = request =>
        {
            if (request.Method == "PATCH")
            {
                desk.Ui.Post(_ => list.StopCommand.Execute(null), null);
                Thread.Sleep(50);
            }
        };

        await Choose(list.StatusMenu, "Zrobione");

        // Zaczęta zmiana kończy się cała, a następne nie ruszają.
        Assert.Equal(1, desk.GitHub.Issues.Count(issue => (string?)issue["state"] == "closed"));
        Assert.Contains("Zmienione: 1 z 3", list.Message);
        Assert.Contains("Bez zmian: #2, #1", list.Message);
        Assert.False(list.IsChanging);
    }

    [Fact]
    public async Task Issue_that_leaves_the_tab_says_where_it_is()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var list = await Started(desk);
        list.Select([list.Rows[0]]);

        await Choose(list.StatusMenu, "Odrzucone");

        Assert.Empty(list.Rows);
        Assert.Empty(list.SelectedRows);
        Assert.Contains("#1", list.Message);
        Assert.Contains("Zamknięte", list.Message);
        Assert.Empty(desk.Dialogs.Questions);
    }

    /// <summary>Jeden model w ustawieniach, a etykiety drugiego nie ma jeszcze w repozytorium.</summary>
    [Fact]
    public async Task Ai_model_can_be_changed_with_one_model_in_the_settings()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Settings.UpdateAsync(config => config with { AiModels = [config.AiModels[0]] });
        await desk.Ui;
        var first = desk.GitHub.Add("a", labels: ["model: GPT"]);
        var second = desk.GitHub.Add("b", labels: ["model: GPT"]);
        var list = await Started(desk);

        // Menu wygląda tak samo przy obu zgłoszeniach, a ma zmienić to, które jest zaznaczone.
        list.Select([list.Rows.Single(row => row.Title == "a")]);
        list.Select([list.Rows.Single(row => row.Title == "b")]);
        Assert.Equal(["(brak)", "Claude", "GPT"], list.ModelMenu.Choices.Select(choice => choice.Name));
        await Choose(list.ModelMenu, "Claude");

        Assert.Equal(["model: GPT"], FakeGitHub.LabelsOf(first));
        Assert.Equal(["model: Claude"], FakeGitHub.LabelsOf(second));
        Assert.Equal("Claude", list.SelectedRows[0].AiModel);
        Assert.Equal("Model AI: Claude", list.ModelMenu.Header);

        await Choose(list.ModelMenu, "(brak)");
        Assert.Empty(FakeGitHub.LabelsOf(second));
    }

    /// <summary>Zgłoszenia kilku osób idą często jednym tokenem, więc login GitHuba nie mówi, kto zgłosił.</summary>
    [Fact]
    public async Task Author_is_the_person_who_reported()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("od Oli", ReportText.Body(Sample.Report() with { Person = "Ola [biuro]" }, []), author: "konto");
        desk.GitHub.Add("od Jana", ReportText.Body(Sample.Report() with { Description = "x\n\nOsoba: Ktoś inny" }, []), author: "konto");
        desk.GitHub.Add("z GitHuba", "Osoba: Ktoś inny", author: "konto");
        var list = await Started(desk);

        Assert.Equal(["(brak)", "Jan", "konto", "Ola [biuro]"], Names(list.AuthorFilter));
        list.SortByCommand.Execute("Author");
        Assert.Equal(["Jan", "konto", "Ola [biuro]"], list.Rows.Select(row => row.Author));
        Assert.Equal("Autor ▲", list.Headers.Author);

        list.Select([list.Rows[2]]);
        Assert.Contains("Ola [biuro] 26.12.2026", list.Details!.About);
        Assert.DoesNotContain("konto", list.Details.About);
    }

    /// <summary>Poprzednia wersja zapamiętywała w filtrze login. Ma dalej wybierać te same zgłoszenia.</summary>
    [Fact]
    public async Task Saved_author_filter_with_a_login_still_works()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Settings.UpdateAsync(config => config with { Filter = new IssueFilter { Authors = ["konto", "Nieznany"] } });
        await desk.Ui;
        desk.GitHub.Add("od Oli", ReportText.Body(Sample.Report() with { Person = "Ola" }, []), author: "Konto");
        desk.GitHub.Add("inne", author: "ktos");

        var list = await Started(desk);

        Assert.Equal(["od Oli"], Titles(list));
        Assert.Equal(["Nieznany", "Ola"], list.AuthorFilter.Choices.Where(choice => choice.IsChecked).Select(choice => choice.Name).Order());
        Assert.True(list.ClearFiltersCommand.CanExecute(null));
    }

    [Fact]
    public async Task Waiting_reports_are_on_top_with_the_reason()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Queue.AddAsync(Sample.Report() with { ProgramName = "Mój program" }, [], default);
        desk.GitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(403, "Resource not accessible") : null;
        var list = await Started(desk);
        using var stop = new CancellationTokenSource();
        var sending = desk.Sending.StartAsync(stop.Token);
        await Desk.UntilAsync(() => desk.Sending.Items.Count == 1 && desk.Sending.Items[0].IsProblem);

        Assert.Same(desk.Sending, list.Sending);
        Assert.Contains("Issues – Read and write", list.Sending.Items[0].Status);

        // Wysłane pojawia się na liście bez czekania na następne odświeżenie.
        desk.GitHub.Before = null;
        await list.Sending.RetryCommand.ExecuteAsync(list.Sending.Items[0]);
        await Desk.UntilAsync(() => list.Rows.Count == 1);
        await stop.CancelAsync();
        await sending;
    }

    [Fact]
    public async Task Selection_survives_a_refresh()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.GitHub.Add("b");
        var list = await Started(desk);
        var selected = list.Rows.Single(row => row.Title == "a");
        list.Select([selected]);
        var changes = new List<string?>();
        list.PropertyChanged += (_, e) =>
        {
            changes.Add(e.PropertyName);
            if (e.PropertyName == nameof(list.Rows))
            {
                list.Select([]); // Tak robi lista w oknie, gdy dostaje nowe wiersze.
            }
        };

        await list.RefreshAsync();
        Assert.DoesNotContain(nameof(list.Rows), changes);
        desk.GitHub.Add("c");
        desk.GitHub.Issues[0]["title"] = "a po zmianie";
        await list.RefreshAsync();

        Assert.Equal(3, list.Rows.Count);
        Assert.Same(selected, Assert.Single(list.SelectedRows));
        Assert.Equal("a po zmianie", selected.Title);
        Assert.Contains("a po zmianie", list.Details!.Heading);
        Assert.True(changes.LastIndexOf(nameof(list.SelectedRows)) > changes.LastIndexOf(nameof(list.Rows)));
    }

    [Fact]
    public async Task Columns_sort_both_ways_until_another_order_is_chosen()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        foreach (var title in new[] { "b", "a", "c" })
        {
            desk.GitHub.Add(title);
            desk.GitHub.Now = desk.GitHub.Now.AddMinutes(1);
        }

        var list = await Started(desk);

        list.SortByCommand.Execute("Title");
        Assert.Equal(["a", "b", "c"], Titles(list));
        Assert.Equal("Tytuł ▲", list.Headers.Title);
        Assert.Null(list.SelectedSort.Sort);
        list.SortByCommand.Execute("Title");
        Assert.Equal(["c", "b", "a"], Titles(list));
        list.SelectedSort = list.SortChoices[1];
        Assert.Equal(["b", "a", "c"], Titles(list));
        Assert.Equal("Tytuł", list.Headers.Title);
    }

    [Fact]
    public async Task First_start_without_programs_leads_to_settings()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.Dialogs.OnSettings = () => _ = desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program()] });

        var list = await Started(desk);

        Assert.Equal(1, desk.Dialogs.SettingsShown);
        await Desk.UntilAsync(() => list.Rows.Count == 1);
    }

    [Fact]
    public async Task Removed_program_takes_its_issues_and_its_cache_away()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi") with { IssuesRepository = "ktos/pliki" });
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.GitHub.Add("b", repository: "ktos/pliki");
        var list = await Started(desk);
        Check(list.ProgramFilter, "Drugi");
        await list.FilterSaving;

        await desk.Settings.UpdateAsync(config => config with { Programs = [config.Programs[0]] });
        await list.RefreshAsync();
        await list.CacheSaving;

        Assert.Equal(["a"], Titles(list));
        Assert.Single(Directory.GetFiles(desk.Folder.File("zgloszenia")));
    }

    [Fact]
    public async Task Links_of_the_program_open_only_github()
    {
        using var desk = new Desk(Desk.Program() with { SeparateFiles = true, FilesRepository = "ktos/pliki", FilesToken = Sample.Token });
        await desk.Ui;
        desk.GitHub.Add("a")["html_url"] = "https://example.com/zle";
        var list = await Started(desk);

        foreach (var link in list.ProgramLinks)
        {
            link.Command.Execute(null);
        }

        list.Select([list.Rows[0]]);
        Assert.Equal(["Repozytorium", "Issues", "Wydania", "Pliki zgłoszeń"], list.RowLinks.Select(link => link.Name));
        list.OpenCommand.Execute(null);

        Assert.Equal(
            ["https://github.com/ktos/repo", "https://github.com/ktos/repo/issues", "https://github.com/ktos/repo/releases", "https://github.com/ktos/pliki"],
            desk.Dialogs.Opened);
    }

    [Fact]
    public async Task Details_show_text_pictures_and_replies()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Files["ktos/repo:zgloszenia-pliki:a.png"] = "PNG";
        desk.GitHub.Add("a", "Opis\n![moje](https://github.com/ktos/repo/blob/zgloszenia-pliki/a.png?raw=true)\n![obce](https://example.com/b.png)")["comments"] = 1;
        desk.GitHub.Comments["ktos/repo#1"] = [FakeGitHub.Comment("U mnie też", "ola", desk.GitHub.Now)];
        var list = await Started(desk);
        list.Select([list.Rows[0]]);
        var details = list.Details!;
        await details.Loading;

        var pictures = details.Blocks.OfType<PictureBlock>().ToList();
        Assert.Equal("obraz PNG", pictures[0].Image);
        Assert.Null(pictures[1].Image);
        Assert.NotNull(pictures[1].Note);
        Assert.StartsWith("ola", Assert.Single(details.Comments).Heading);
        Assert.DoesNotContain(desk.GitHub.Requests, request => request.Host != "api.github.com");
        details.OpenLinkCommand.Execute("https://example.com/b.png");
        details.OpenLinkCommand.Execute("javascript:alert(1)");
        Assert.Equal(["https://example.com/b.png"], desk.Dialogs.Opened);
    }

    [Fact]
    public async Task Reply_is_sent_once_and_shown()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var list = await Started(desk);
        list.Select([list.Rows[0]]);
        list.ReplyCommand.Execute(null);
        var details = list.Details!;
        Assert.True(details.IsReplying);
        await details.SendReplyCommand.ExecuteAsync(null);
        Assert.NotNull(details.ReplyProblem);

        details.ReplyText = "Gotowe";
        desk.GitHub.After = request => _ = request.Method == "POST" ? throw new HttpRequestException("x") : 0;
        await details.SendReplyCommand.ExecuteAsync(null);
        Assert.Contains("internet", details.ReplyProblem);
        Assert.Equal("Gotowe", details.ReplyText);
        Assert.Contains("Nie wiadomo, czy odpowiedź dotarła", details.ReplyProblem);
        desk.GitHub.After = null;

        // GitHub mógł jeszcze nie pokazać pierwszej, więc od razu druga nie powstaje.
        desk.GitHub.Before = request => request is { Method: "GET" } && request.Path.EndsWith("/comments", StringComparison.Ordinal) ? FakeGitHub.Json(200, new JsonArray()) : null;
        await details.SendReplyCommand.ExecuteAsync(null);
        Assert.Contains("za minutę", details.ReplyProblem);
        Assert.Single(desk.GitHub.Comments["ktos/repo#1"]);
        desk.GitHub.Before = null;
        desk.Time.Now += TimeSpan.FromMinutes(1);
        await details.SendReplyCommand.ExecuteAsync(null);

        Assert.Single(desk.GitHub.Comments["ktos/repo#1"]);
        Assert.Single(details.Comments);
        Assert.False(details.IsReplying);
        Assert.Equal("", details.ReplyText);
        Assert.Equal(1, list.Rows[0].Issue.Comments);
    }

    [Fact]
    public async Task Reply_edited_after_a_lost_answer_is_kept_and_sent_as_a_new_one()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var list = await Started(desk);
        list.Select([list.Rows[0]]);
        list.ReplyCommand.Execute(null);
        var details = list.Details!;
        details.ReplyText = "Pierwsza wersja";
        desk.GitHub.After = request => _ = request.Method == "POST" ? throw new HttpRequestException("x") : 0;
        await details.SendReplyCommand.ExecuteAsync(null);
        desk.GitHub.After = null;
        details.ReplyText = "Druga wersja";
        desk.Clipboard.Content = [Sample.File("nowy.txt", "x")];
        await details.PasteCommand.ExecuteAsync(null);
        desk.Time.Now += TimeSpan.FromMinutes(1);

        await details.SendReplyCommand.ExecuteAsync(null);

        Assert.Contains("Wcześniejsza wersja", details.ReplyProblem);
        Assert.Equal(("Druga wersja", 1, true), (details.ReplyText, details.ReplyFiles.Count, details.IsReplying));
        Assert.DoesNotContain("jest wysłana", list.Message ?? "");
        Assert.Single(desk.GitHub.Comments["ktos/repo#1"]);
        Assert.Empty(desk.GitHub.Files);

        await details.SendReplyCommand.ExecuteAsync(null);

        var comments = desk.GitHub.Comments["ktos/repo#1"].Select(comment => (string)comment!["body"]!).ToList();
        Assert.Equal(2, comments.Count);
        Assert.StartsWith("Druga wersja", comments[1]);
        Assert.Contains("nowy.txt", comments[1]);
        Assert.Equal("", details.ReplyText);
    }

    /// <summary>Pierwsza próba jednak nie dotarła: idzie tylko aktualny tekst.</summary>
    [Fact]
    public async Task Reply_edited_after_a_failure_is_sent_when_the_first_did_not_arrive()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var list = await Started(desk);
        list.Select([list.Rows[0]]);
        list.ReplyCommand.Execute(null);
        var details = list.Details!;
        details.ReplyText = "Pierwsza wersja";
        desk.GitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(502, "x") : null;
        await details.SendReplyCommand.ExecuteAsync(null);
        Assert.Contains("Nie wiadomo", details.ReplyProblem);
        desk.GitHub.Before = null;
        details.ReplyText = "Druga wersja";
        desk.Time.Now += TimeSpan.FromMinutes(1);
        desk.Dialogs.Answers.Enqueue("Wyślij mimo to");
        await details.SendReplyCommand.ExecuteAsync(null);

        Assert.StartsWith("Druga wersja", (string)Assert.Single(desk.GitHub.Comments["ktos/repo#1"])!["body"]!);
    }

    [Fact]
    public async Task Refused_reply_says_that_it_is_not_sent()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var list = await Started(desk);
        list.Select([list.Rows[0]]);
        list.Details!.ReplyText = "Tekst";
        desk.GitHub.Before = request => request.Method == "POST" ? FakeGitHub.Reply(403, "x") : null;
        await list.Details.SendReplyCommand.ExecuteAsync(null);
        Assert.Contains("nie jest wysłana", list.Details.ReplyProblem);

        // Na pewno jej nie ma, więc następna próba nie czeka.
        desk.GitHub.Before = null;
        await list.Details.SendReplyCommand.ExecuteAsync(null);
        Assert.Single(desk.GitHub.Comments["ktos/repo#1"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_waits_for_the_change_or_reply_in_progress(bool isReply)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.GitHub.Add("b");
        using var release = new ManualResetEventSlim();
        var isHeld = false;
        var list = desk.NewList(new GateHandler(desk.GitHub, request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                isHeld = true;
                release.Wait(TimeSpan.FromSeconds(30));
            }

            return null;
        }));
        await list.StartAsync();
        Task work;
        if (isReply)
        {
            list.Select([list.Rows[0]]);
            list.Details!.ReplyText = "Tekst";
            work = list.Details.SendReplyCommand.ExecuteAsync(null);
        }
        else
        {
            list.Select(list.Rows);
            desk.Dialogs.Answers.Enqueue("Zmień 2 zgłoszenia");
            work = Choose(list.StatusMenu, "W trakcie");
        }

        await Desk.UntilAsync(() => isHeld);
        desk.Dialogs.Answers.Enqueue(isReply ? "Zamknij" : "Przerwij i zamknij");
        var closing = list.CloseAsync();
        Assert.Contains(isReply ? "właśnie się wysyła" : "Trwa zmiana", desk.Dialogs.Questions[^1]);
        await Task.Delay(50);
        Assert.False(closing.IsCompleted);

        release.Set();
        Assert.True(await closing);
        Assert.True(work.IsCompleted);
        Assert.Single(desk.GitHub.Writes);
    }

    [Fact]
    public async Task Failed_reply_keeps_the_window_open()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        using var release = new ManualResetEventSlim();
        var isHeld = false;
        var list = desk.NewList(new GateHandler(desk.GitHub, request =>
        {
            isHeld |= request.Method == HttpMethod.Post;
            return request.Method == HttpMethod.Post && release.Wait(TimeSpan.FromSeconds(30)) ? FakeGitHub.Reply(502, "x") : null;
        }));
        await list.StartAsync();
        list.Select([list.Rows[0]]);
        list.Details!.ReplyText = "Tekst";
        var work = list.Details.SendReplyCommand.ExecuteAsync(null);
        await Desk.UntilAsync(() => isHeld);
        desk.Dialogs.Answers.Enqueue("Zamknij");
        var closing = list.CloseAsync();
        release.Set();

        Assert.False(await closing);
        await work;
        Assert.Contains("Okno zostaje", list.Message);
        Assert.Equal("Tekst", list.Details.ReplyText);
        await Choose(list.StatusMenu, "Nowe");
        Assert.DoesNotContain("Okno zostaje", list.Message);
    }

    [Fact]
    public async Task Unexpected_error_does_not_block_the_next_change()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var list = await Started(desk);
        list.Select([list.Rows[0]]);
        desk.GitHub.Before = _ => throw new InvalidOperationException("x");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Choose(list.StatusMenu, "W trakcie"));

        Assert.True(list.CanChange);
        desk.GitHub.Before = null;
        await Choose(list.StatusMenu, "W trakcie");
        Assert.Equal("W trakcie", list.Rows[0].Status);
    }

    [Fact]
    public async Task Status_label_made_by_hand_is_in_the_filter_and_the_menu()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Labels.Add(new JsonObject { ["name"] = "status: czeka na klienta" });
        desk.GitHub.Labels.Add(new JsonObject { ["name"] = "Status: w trakcie" });
        var issue = desk.GitHub.Add("a", labels: ["status: blocked"]);
        var list = await Started(desk);
        Assert.Equal(["(brak)", "status: blocked"], Names(list.LabelFilter));
        list.Select([list.Rows[0]]);
        Assert.Contains("status: blocked", list.Details!.About);
        Assert.Equal(["status: blocked", "status: czeka na klienta"], list.LabelMenu.Choices.Select(choice => choice.Name));

        await Choose(list.StatusMenu, "W trakcie");
        Assert.Equal(["status: blocked", "status: w trakcie"], FakeGitHub.LabelsOf(issue));
    }

    [Fact]
    public async Task Issue_without_an_author_can_be_filtered()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.GitHub.Add("b")["user"] = null;
        var list = await Started(desk);

        Assert.Equal(["(brak)", "jan"], Names(list.AuthorFilter));
        Check(list.AuthorFilter, "(brak)");

        Assert.Equal(["b"], Titles(list));
    }

    [Fact]
    public async Task Typing_does_not_build_the_prompt_at_each_key_and_copy_has_the_last_text()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var prompt = Prompt(desk, "Błąd", "Claude");
        var before = prompt.Preview;
        prompt.Extra = "Ważn";
        prompt.Extra = "Ważne";
        prompt.Thinking = "extr";
        Assert.Same(before, prompt.Preview);
        await Desk.UntilAsync(() => prompt.Preview.Contains("Ważne") && prompt.Preview.Contains("extr"));

        prompt.Extra = "Ostatnie";
        await prompt.CopyCommand.ExecuteAsync(null);

        Assert.Contains("Ostatnie", desk.Clipboard.Text);
    }

    /// <summary>Pomiar jest w raporcie; tu tylko granica. Najszybsza z wielu prób, bo inny program mógł akurat zabrać procesor.</summary>
    [Fact]
    public async Task Prompt_for_two_hundred_issues_is_rebuilt_without_a_pause()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var text = string.Concat(Enumerable.Repeat("Zwykły opis błędu w programie, z linkiem https://example.com/a i kwotą 12,30.\n", 40));
        var issues = Enumerable.Range(1, 200).Select(number => (new IssueItem(
            "p1", "ktos/repo", number, "Tytuł", text, "Błąd", null, null, null, IssueStatus.New, "jan", desk.Time.Now, desk.Time.Now, 1,
            $"https://github.com/ktos/repo/issues/{number}", []), (IReadOnlyList<string>)[text])).ToList();
        var prompt = new AiPromptViewModel(desk.Settings, AiPrompt.Prepare(desk.Settings.Current.Programs[0], issues), desk.Clipboard, desk.Dialogs);

        var started = System.Diagnostics.Stopwatch.StartNew();
        var skill = prompt.Skills[0];
        skill.IsChecked = !skill.IsChecked;
        var elapsed = started.Elapsed;
        await prompt.Building;
        Assert.True(prompt.Preview.Length > 500_000);
        Assert.True(elapsed < TimeSpan.FromMilliseconds(400), $"{elapsed}");

        skill.IsChecked = !skill.IsChecked;
        prompt.Preview = "Moja poprawka";
        await prompt.Building;
        Assert.Equal("Moja poprawka", prompt.Preview);
        prompt.RebuildCommand.Execute(null);
        await prompt.CopyCommand.ExecuteAsync(null);
        Assert.True(prompt.Preview.Length > 500_000);
    }

    [Fact]
    public async Task Public_reply_needs_consent_and_unsent_text_is_not_lost()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Repositories["ktos/repo"]["private"] = false;
        desk.GitHub.Add("a");
        desk.GitHub.Add("b");
        var list = await Started(desk);
        var (first, second) = (list.Rows[0], list.Rows[1]);
        list.Select([first]);
        list.ReplyCommand.Execute(null);
        list.Details!.ReplyText = "Tekst";
        await list.Details.SendReplyCommand.ExecuteAsync(null);
        Assert.Contains("publiczne", desk.Dialogs.Questions[0]);
        Assert.Empty(desk.GitHub.Writes);
        Assert.False(await list.CloseAsync());
        Assert.Contains("odpowiedź", desk.Dialogs.Questions[^1]);

        list.Select([second]);
        Assert.False(list.Details!.IsReplying);
        list.Select([first]);
        Assert.Equal("Tekst", list.Details!.ReplyText);

        // Odświeżenie, po którym zgłoszenie znika z widoku, nie zamyka pisanej odpowiedzi.
        desk.GitHub.Issues.ForEach(issue => issue["state"] = "closed");
        await list.RefreshAsync();
        Assert.Empty(list.Rows);
        Assert.Equal("Tekst", list.Details!.ReplyText);

        Assert.False(await list.CloseAsync());
        desk.Dialogs.Answers.Enqueue("Wyślij publicznie");
        await list.Details.SendReplyCommand.ExecuteAsync(null);
        Assert.Single(desk.GitHub.Writes);
        Assert.True(await list.CloseAsync());
    }

    [Fact]
    public async Task Prompt_for_many_needs_one_program()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi") with { IssuesRepository = "ktos/pliki" });
        await desk.Ui;
        desk.GitHub.Add("a", type: "Bug")["comments"] = 1;
        desk.GitHub.Comments["ktos/repo#1"] = [FakeGitHub.Comment("U mnie też", "ola", desk.GitHub.Now)];
        desk.GitHub.Add("b", type: "Bug");
        desk.GitHub.Add("c", repository: "ktos/pliki");
        var list = await Started(desk);

        list.Select(list.Rows);
        await list.PromptCommand.ExecuteAsync(null);
        Assert.Null(desk.Dialogs.Prompt);
        Assert.Contains("jednego programu", list.Message);

        list.Select([.. list.Rows.Where(row => row.Program == "Mój program")]);
        await list.PromptCommand.ExecuteAsync(null);
        var prompt = desk.Dialogs.Prompt!;
        Assert.Contains("Popraw zgłoszenia #2, #1", prompt.Preview);
        Assert.Contains("ola (26.12.2026 14:10):\nU mnie też", prompt.Preview);
        Assert.Null(prompt.Warning);
    }

    [Fact]
    public async Task Prompt_without_replies_says_so()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a")["comments"] = 3;
        var list = await Started(desk);
        desk.GitHub.Before = _ => throw new HttpRequestException("x");
        list.Select([list.Rows[0]]);

        await list.PromptCommand.ExecuteAsync(null);

        Assert.Contains("odpowiedzi", desk.Dialogs.Prompt!.Warning);
    }

    [Fact]
    public async Task Copying_changes_nothing_on_github()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var list = await Started(desk);
        list.Select([list.Rows[0]]);
        await list.PromptCommand.ExecuteAsync(null);

        await desk.Dialogs.Prompt!.CopyCommand.ExecuteAsync(null);

        Assert.Equal(desk.Dialogs.Prompt.Preview, desk.Clipboard.Text);
        Assert.Empty(desk.GitHub.Writes);
    }

    [Fact]
    public async Task Model_thinking_and_skills_come_from_the_assigned_model()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Settings.UpdateAsync(config => config with { AiModels = [config.AiModels[0], new AiModel("GPT", "medium", ["a", "b"], ["brainstorming", "c"])] });

        var bug = Prompt(desk, "Błąd", "GPT");
        Assert.Equal(("GPT", "medium"), (bug.Model, bug.Thinking));
        Assert.Equal(["a", "b"], bug.Skills.Where(skill => skill.IsChecked).Select(skill => skill.Name));
        Assert.Contains("Skille: a, b.", bug.Preview);
        Assert.Equal(["brainstorming", "c"], Prompt(desk, "Pomysł", "GPT").Skills.Where(skill => skill.IsChecked).Select(skill => skill.Name));

        var removed = Prompt(desk, "Błąd", "Usunięty");
        Assert.Equal("Usunięty", removed.Model);
        var none = Prompt(desk, "Błąd", null);
        Assert.Equal("(brak)", none.Model);
        Assert.DoesNotContain("Model:", none.Preview);
    }

    [Fact]
    public async Task Choice_in_the_window_wins_over_settings_and_is_remembered()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var prompt = Prompt(desk, "Błąd", null);
        prompt.Model = "GPT";
        prompt.Thinking = "extra";
        prompt.Skills.Single(skill => skill.Name == "test-driven-development").IsChecked = false;
        prompt.NewSkill = "moj-skill";
        prompt.AddSkillCommand.Execute(null);
        await Desk.UntilAsync(() => prompt.Preview.Contains("Stopień myślenia: extra"));
        Assert.Contains("Stopień myślenia: extra", prompt.Preview);
        Assert.Contains("systematic-debugging, verification-before-completion, requesting-code-review, moj-skill.", prompt.Preview);
        await prompt.CopyCommand.ExecuteAsync(null);

        // Po ponownym uruchomieniu, przy innym zgłoszeniu z tym modelem i przy zgłoszeniu bez modelu.
        Assert.Equal(2, new AppSettings(desk.Store).Current.AiModels.Count);
        foreach (var again in new[] { Prompt(desk, "Błąd", "GPT", new AppSettings(desk.Store)), Prompt(desk, "Błąd", null, new AppSettings(desk.Store)) })
        {
            Assert.Equal(("GPT", "extra"), (again.Model, again.Thinking));
            Assert.Equal(prompt.Preview.Split('\n')[6], again.Preview.Split('\n')[6]);
        }

        Assert.Equal("high", Prompt(desk, "Błąd", "Claude").Thinking);
        Assert.Equal("high", Prompt(desk, "Pomysł", "GPT").Thinking);

        // Zmiana ustawień tego modelu jest nowsza niż zapamiętany wybór.
        await desk.Settings.UpdateAsync(config => config with { AiModels = [config.AiModels[0], config.AiModels[1] with { Thinking = "low" }] });
        Assert.Equal("low", Prompt(desk, "Błąd", "GPT").Thinking);
    }

    [Fact]
    public async Task Brainstorm_is_on_for_an_idea_and_absent_for_a_bug()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;

        Assert.False(Prompt(desk, "Błąd", "Claude").IsIdea);
        var idea = Prompt(desk, "Pomysł", "Claude");
        Assert.True(idea.IsIdea && idea.Brainstorm);
        Assert.Contains("Zacznij od burzy mózgów", idea.Preview);

        idea.Brainstorm = false;
        Assert.DoesNotContain("brainstorming", idea.Preview);
        Assert.Contains("Zaczekaj na moją zgodę.", idea.Preview);
        idea.Brainstorm = true;
        Assert.Contains("Skille: brainstorming,", idea.Preview);
    }

    [Fact]
    public async Task Edited_preview_is_what_gets_copied()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var prompt = Prompt(desk, "Błąd", "Claude");
        prompt.Preview += "\r\nMój dopisek";
        prompt.Thinking = "low";

        Assert.True(prompt.IsEdited);
        await prompt.CopyCommand.ExecuteAsync(null);
        Assert.Equal(prompt.Preview, desk.Clipboard.Text);
        Assert.EndsWith("Mój dopisek", desk.Clipboard.Text);

        prompt.RebuildCommand.Execute(null);
        Assert.False(prompt.IsEdited);
        Assert.Contains("Stopień myślenia: low", prompt.Preview);

        prompt.Preview = "Klucz " + Sample.Token;
        await prompt.CopyCommand.ExecuteAsync(null);
        Assert.Equal("Klucz ***", desk.Clipboard.Text);

        desk.Clipboard.Busy = true;
        await prompt.CopyCommand.ExecuteAsync(null);
        Assert.Contains("Schowek jest zajęty", prompt.Message);
    }

    [Fact]
    public async Task Unknown_placeholder_is_shown_in_the_window()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Settings.UpdateAsync(config => config with { BugPrompt = "Popraw #{numer} {klient}" });

        Assert.Contains("{klient}", Prompt(desk, "Błąd", null).Warning);
    }

    /// <summary>Pomiar jest w raporcie; tu tylko granica, której przekroczenie widać gołym okiem.</summary>
    [Fact]
    public async Task Five_thousand_issues_filter_without_a_pause()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var text = string.Concat(Enumerable.Repeat("Długi opis zgłoszenia. ", 90));
        var issues = Enumerable.Range(1, 5000).Select(number => new IssueData(
            "ktos/repo", number, "Zgłoszenie " + number, text + number, number % 3 == 0, null, number % 2 == 0 ? "Bug" : null,
            [$"dotyczy: Obszar {number % 7}", "etykieta " + (number % 40)], "autor" + (number % 9), desk.Time.Now.AddMinutes(-number), desk.Time.Now, 0,
            $"https://github.com/ktos/repo/issues/{number}")).ToList();
        new IssueCache(desk.Folder.Path).Save(new CachedRepository("ktos/repo", desk.Time.Now, desk.Time.Now, [], issues));
        desk.GitHub.Before = _ => throw new HttpRequestException("x");
        var list = await Started(desk);
        Assert.Equal(3334, list.Rows.Count);

        var best = TimeSpan.MaxValue;
        for (var i = 0; i < 30 && best >= TimeSpan.FromMilliseconds(250); i++)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            list.Search = $"zgłoszenia. {i}1";
            Check(list.AreaFilter, "Obszar 1");
            var elapsed = started.Elapsed / 2;
            best = elapsed < best ? elapsed : best;
        }

        Console.WriteLine($"5000 zgłoszeń, jedna zmiana filtra: {best.TotalMilliseconds:0.0} ms");
        Assert.True(best < TimeSpan.FromMilliseconds(250), $"{best}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Windows_shutdown_is_held_only_by_an_unsent_reply(bool isHidden)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.GitHub.Add("b");
        var list = await Started(desk);
        var (first, second) = (list.Rows[0], list.Rows[1]);
        list.Select([first]);
        Assert.False(list.HoldsWindows());
        Assert.False(list.AsksBeforeClosing);

        list.Details!.ReplyText = "Tekst";
        if (isHidden)
        {
            list.Select([second]);
        }

        Assert.True(list.HoldsWindows());
        Assert.True(list.AsksBeforeClosing);
        Assert.Contains(first.Number, list.Message);
        Assert.Contains("nie jest wysłana", list.Message);
        Assert.True(list.IsError);

        list.Select([first]);
        desk.Dialogs.Answers.Enqueue("Usuń odpowiedź");
        list.Details!.CancelReplyCommand.Execute(null);
        Assert.Null(list.Message);
        Assert.False(list.HoldsWindows());
    }

    [Fact]
    public async Task Message_about_closing_Windows_names_only_the_replies_that_are_left()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.GitHub.Add("b");
        var list = await Started(desk);
        var (first, second) = (list.Rows[0], list.Rows[1]);
        list.Select([first]);
        list.Details!.ReplyText = "Tekst";
        list.Select([second]);
        list.Details!.ReplyText = "Drugi";
        Assert.True(list.HoldsWindows());
        Assert.Contains(first.Number, list.Message);

        list.Select([first]);
        desk.Dialogs.Answers.Enqueue("Usuń odpowiedź");
        list.Details!.CancelReplyCommand.Execute(null);
        Assert.StartsWith("Windows chce się zamknąć.", list.Message);
        Assert.DoesNotContain(first.Number, list.Message);
        Assert.Contains(second.Number, list.Message);
    }

    /// <summary>Wysyłanej odpowiedzi nie da się już anulować, więc okno prosi tylko o chwilę.</summary>
    [Fact]
    public async Task Windows_shutdown_during_sending_asks_only_to_wait()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.GitHub.Add("b");
        using var release = new ManualResetEventSlim();
        var isHeld = false;
        var list = desk.NewList(new GateHandler(desk.GitHub, request =>
        {
            isHeld |= request.Method == HttpMethod.Post;
            return request.Method == HttpMethod.Post && !release.Wait(TimeSpan.FromSeconds(30)) ? FakeGitHub.Reply(502, "x") : null;
        }));
        await list.StartAsync();
        var (first, second) = (list.Rows[0], list.Rows[1]);
        list.Select([first]);
        list.Details!.ReplyText = "Tekst";
        var work = list.Details.SendReplyCommand.ExecuteAsync(null);
        await Desk.UntilAsync(() => isHeld);

        Assert.True(list.HoldsWindows());
        Assert.Contains(first.Number, list.Message);
        Assert.Contains("właśnie się wysyła", list.Message);
        Assert.DoesNotContain("Anuluj", list.Message);

        list.Select([second]);
        list.Details!.ReplyText = "Drugi";
        Assert.True(list.HoldsWindows());
        Assert.Contains(first.Number + " właśnie się wysyła", list.Message);
        Assert.Contains(second.Number + " nie jest wysłana", list.Message);
        Assert.Contains("Anuluj", list.Message);

        release.Set();
        await work;
    }

    [Fact]
    public async Task Loading_replies_for_many_shows_a_count_and_can_be_stopped()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        for (var i = 1; i <= 3; i++)
        {
            desk.GitHub.Add("z" + i)["comments"] = 1;
        }

        using var gate = new ManualResetEventSlim();
        var asked = 0;
        var list = desk.NewList(new GateHandler(desk.GitHub, request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/comments", StringComparison.Ordinal) && Interlocked.Increment(ref asked) == 2)
            {
                gate.Wait(TimeSpan.FromSeconds(20));
            }

            return null;
        }));
        await list.StartAsync();
        list.Select(list.Rows);

        var preparing = list.PromptCommand.ExecuteAsync(null);
        await Desk.UntilAsync(() => list.Message?.Contains("2 z 3") == true && Volatile.Read(ref asked) == 2);
        Assert.True(list.CanStop);
        Assert.False(list.CanChange);
        list.StopCommand.Execute(null);
        gate.Set();
        await preparing;

        Assert.Null(desk.Dialogs.Prompt);
        Assert.Equal(2, asked);
        Assert.Contains("Przerwane", list.Message);
        Assert.False(list.CanStop);

        // Następnym razem idzie od początku do końca.
        await list.PromptCommand.ExecuteAsync(null);
        Assert.NotNull(desk.Dialogs.Prompt);
        Assert.Null(list.Message);
    }

    [Fact]
    public async Task Edited_prompt_is_not_dropped_without_asking()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var prompt = Prompt(desk, "Błąd", null);
        Assert.True(prompt.CanClose());
        Assert.Empty(desk.Dialogs.Questions);

        prompt.Preview += "\nMoja poprawka";
        Assert.False(prompt.CanClose());
        Assert.Single(desk.Dialogs.Questions);
        desk.Dialogs.Answers.Enqueue("Zamknij bez kopiowania");
        Assert.True(prompt.CanClose());

        await prompt.CopyCommand.ExecuteAsync(null);
        Assert.True(prompt.CanClose());
        Assert.Equal(2, desk.Dialogs.Questions.Count);
        prompt.Preview += "\nJeszcze jedna";
        Assert.False(prompt.CanClose());
    }

    [Fact]
    public async Task Rows_and_choices_have_names_for_a_screen_reader()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("Zła kwota", type: "Bug");
        var list = await Started(desk);

        Assert.Equal("#1, Zła kwota, Nowe, Błąd, Mój program", list.Rows[0].ToString());
        Assert.Equal("Najnowsze", list.SortChoices[0].ToString());
        var settings = desk.NewSettings();
        Assert.Equal("Mój program", settings.Programs[0].ToString());
        Assert.Equal(settings.Models[0].Name, settings.Models[0].ToString());
        settings.Programs[0].Name = "";
        Assert.Equal("(bez nazwy)", settings.Programs[0].ToString());
    }

    /// <summary>Oba okna podpowiadają to samo, a własny wpis zostaje.</summary>
    [Fact]
    public async Task Thinking_levels_are_the_same_everywhere()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Settings.UpdateAsync(config => config with { AiModels = [new AiModel("A", "high", [], []), new AiModel("B", "xhigh", [], [])] });

        string[] levels = ["low", "medium", "high", "extra"];
        var models = desk.NewSettings().Models;
        Assert.Equal(levels, Prompt(desk, "Błąd", null).ThinkingLevels);
        Assert.Equal(levels, models[0].ThinkingLevels);
        Assert.Equal([.. levels, "xhigh"], models[1].ThinkingLevels);
    }

    private static async Task<IssueListViewModel> Started(Desk desk)
    {
        var list = desk.NewList();
        await list.StartAsync();
        return list;
    }

    private static AiPromptViewModel Prompt(Desk desk, string kind, string? model, AppSettings? settings = null)
    {
        var issue = new IssueItem(
            "p1", "ktos/repo", 12, "Zła kwota", "Opis", kind, null, null, model, IssueStatus.New, "jan", desk.Time.Now, desk.Time.Now, 0, "https://github.com/ktos/repo/issues/12", []);
        settings ??= desk.Settings;
        return new AiPromptViewModel(settings, AiPrompt.Prepare(settings.Current.Programs[0], [(issue, [])]), desk.Clipboard, desk.Dialogs);
    }

    private static IEnumerable<Request> Loads(Desk desk) => desk.GitHub.Sent("GET", "/issues").Where(request => request.Query.Contains("state=all"));

    private static string[] Titles(IssueListViewModel list) => [.. list.Rows.Select(row => row.Title)];

    private static string[] Names(FilterMenu menu) => [.. menu.Choices.Select(choice => choice.Name)];

    private static void Check(FilterMenu menu, string name)
    {
        var choice = menu.Choices.Single(choice => choice.Name == name);
        choice.IsChecked = !choice.IsChecked;
    }

    private static Task Choose(ActionMenu menu, string name) =>
        ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)menu.Choices.Single(choice => choice.Name == name).Command).ExecuteAsync(null);
}

/// <summary>Pozwala przytrzymać jedną odpowiedź, gdy inne idą dalej.</summary>
internal sealed class GateHandler(HttpMessageHandler inner, Func<HttpRequestMessage, HttpResponseMessage?> hold) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        await Task.Run(() => hold(request), cancellationToken) ?? await base.SendAsync(request, cancellationToken);
}
