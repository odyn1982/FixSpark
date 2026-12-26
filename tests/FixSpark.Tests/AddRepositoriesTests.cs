using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class AddRepositoriesTests
{
    private const string Second = "ghp_testdrugidrugidrugidrugidrugi123456";

    [Fact]
    public async Task All_pages_are_read()
    {
        using var desk = new Desk();
        desk.GitHub.Visible[Sample.Token] = [.. Enumerable.Range(1, 250).Select(i => FakeGitHub.Listed($"ktos/repo{i:000}", isPrivate: i != 1))];

        var list = await new RepositoryList(new GitHubClient(desk.Http, desk.Time)).LoadAsync(Sample.Token, default);

        Assert.Equal(250, list.Count);
        Assert.Equal(new RepositoryItem("ktos/repo001", false, new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), null, false), list[0]);
        Assert.Equal(3, desk.GitHub.Requests.Count);
        Assert.All(desk.GitHub.Requests, request => Assert.Equal(("GET", "/user/repos", "api.github.com"), (request.Method, request.Path, request.Host)));
        Assert.Contains("per_page=100", desk.GitHub.Requests[0].Query);
    }

    [Fact]
    public async Task List_loads_by_itself_with_the_saved_tokens()
    {
        using var desk = new Desk(
            Desk.Program(), Desk.Program("p2", "Drugi"),
            Desk.Program("p3", "Trzeci") with { IssuesRepository = "ktos/trzeci", IssuesToken = null, SeparateFiles = true, FilesRepository = "ktos/pliki", FilesToken = Second });
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/b")];
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("ktos/a", isPrivate: false)];

        using var window = Open(desk);
        await window.StartAsync();

        Assert.Equal(["ktos/a", "ktos/b"], Names(window));
        Assert.Equal(["publiczne", "prywatne"], window.Rows.Select(row => row.Visibility));
        Assert.Equal("20.12.2026", window.Rows[0].Date);
        Assert.Equal(2, desk.GitHub.Requests.Count); // Ten sam token w dwóch programach to jedno pytanie.
        Assert.Null(window.Problem);
        Assert.False(window.IsLoading);
    }

    [Fact]
    public async Task List_loads_after_a_token_is_pasted()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/b")];
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("firma/a")];
        using var window = Open(desk);
        await window.StartAsync();
        Assert.Empty(desk.GitHub.Requests);
        Assert.Contains("token", window.EmptyText);

        window.Enter(" " + Sample.Token + "\r\n");
        await window.Loading;
        Assert.Equal(["ktos/b"], Names(window));
        window.Rows[0].IsSelected = true;

        // Drugi token, np. do innej organizacji, dokłada swoje repozytoria.
        window.Enter("");
        window.Enter(Second);
        await window.Loading;
        Assert.Equal(["firma/a", "ktos/b"], Names(window));
        Assert.True(window.Rows[1].IsSelected);
    }

    /// <summary>Wpisywanie znak po znaku nie wysyła kawałków tokenu.</summary>
    [Fact]
    public async Task Token_typed_by_hand_is_sent_only_whole()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/b")];
        using var window = Open(desk);
        await window.StartAsync();

        for (var length = 1; length <= Sample.Token.Length; length++)
        {
            window.Enter(Sample.Token[..length]);
        }

        await window.Loading;
        Assert.Equal(Sample.Token, Assert.Single(desk.GitHub.Requests).Token);
        Assert.Single(window.Rows);
        Assert.Null(window.Problem);
    }

    [Fact]
    public async Task Same_repository_from_two_tokens_is_listed_once()
    {
        using var desk = new Desk(Desk.Program() with { IssuesRepository = "ktos/inne" });
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/wspolne", push: false, triage: false), FakeGitHub.Listed("ktos/oba")];
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("Ktos/Wspolne"), FakeGitHub.Listed("ktos/oba")];
        using var window = Open(desk);
        await window.StartAsync();
        window.Enter(Second);
        await window.Loading;

        Assert.Equal(2, window.Rows.Count);
        window.SelectAllCommand.Execute(null);
        window.AddCommand.Execute(null);

        // Token, który może więcej, a przy równych ten wklejony przed chwilą.
        Assert.Equal([Second, Second], window.Chosen.Select(chosen => chosen.Token));
    }

    [Fact]
    public async Task Added_repository_is_marked_and_not_added_again()
    {
        using var desk = new Desk(Desk.Program() with { IssuesRepository = "https://github.com/KTOS/Repo" });
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/nowe"), FakeGitHub.Listed("ktos/repo", archived: true)];
        using var window = Open(desk);
        await window.StartAsync();

        var added = window.Rows[1];
        Assert.True(added.Item.IsAdded);
        Assert.Equal("dodane", added.Note);
        Assert.False(added.CanSelect);
        window.SelectAllCommand.Execute(null);
        added.IsSelected = true;

        Assert.False(added.IsSelected);
        Assert.Equal("Dodaj (1)", window.AddText);
    }

    [Fact]
    public async Task Archived_without_issues_and_read_only_are_blocked_with_a_reason()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var disabled = FakeGitHub.Listed("ktos/e");
        disabled["disabled"] = true;
        var unknown = FakeGitHub.Listed("ktos/f");
        unknown.Remove("permissions");
        desk.GitHub.Visible[Sample.Token] =
        [
            FakeGitHub.Listed("ktos/a", archived: true), FakeGitHub.Listed("ktos/b", issues: false),
            FakeGitHub.Listed("ktos/c", push: false, triage: false), FakeGitHub.Listed("ktos/d", push: false), disabled, unknown,
        ];
        using var window = Open(desk);
        await window.StartAsync();

        Assert.Equal(
            ["zarchiwizowane", "Issues są wyłączone", "tylko do odczytu", null, "wyłączone przez GitHub", null],
            window.Rows.Select(row => row.Note));
        Assert.Equal([false, false, false, true, false, true], window.Rows.Select(row => row.CanSelect));
        window.SelectAllCommand.Execute(null);
        Assert.Equal("Dodaj (2)", window.AddText);
    }

    [Fact]
    public async Task Select_all_takes_only_what_the_search_shows()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/sklep"), FakeGitHub.Listed("ktos/Sklep-api"), FakeGitHub.Listed("ktos/blog")];
        using var window = Open(desk);
        await window.StartAsync();
        Assert.False(window.AddCommand.CanExecute(null));

        window.Search = " SKLEP ";
        Assert.Equal(2, window.Rows.Count);
        window.SelectAllCommand.Execute(null);
        Assert.Equal("Dodaj (2)", window.AddText);
        Assert.True(window.AddCommand.CanExecute(null));

        window.Search = "blog";
        Assert.False(window.Rows[0].IsSelected);
        Assert.Contains("2 ukryte", window.Summary);
        window.Rows[0].IsSelected = true;
        window.UnselectAllCommand.Execute(null);
        Assert.Equal("Dodaj (2)", window.AddText);

        window.Search = "nic takiego";
        Assert.Contains("nic takiego", window.EmptyText);
        window.Search = "";
        Assert.Null(window.EmptyText);
        window.UnselectAllCommand.Execute(null);
        Assert.False(window.AddCommand.CanExecute(null));
    }

    [Fact]
    public async Task Selected_repositories_become_programs_with_the_same_token()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("ktos/blog"), FakeGitHub.Listed("ktos/sklep_api"), FakeGitHub.Listed("ktos/zbedne")];
        var settings = desk.NewSettings();
        desk.Dialogs.OnRepositories = window => Choose(desk, window, Second, "ktos/blog", "ktos/sklep_api");

        settings.AddFromGitHubCommand.Execute(null);

        Assert.Equal(["blog", "sklep_api"], settings.Programs.Select(program => program.Name)); // Pusty wpis na start znika.
        Assert.Same(settings.Programs[0], settings.Selected);
        Assert.Contains("po „Zapisz”", settings.Selected!.IssuesToken.Status);
        settings.AddCommand.Execute(null);
        var manual = settings.Selected!;
        Assert.Equal((manual.Services, manual.SeparateFiles), (settings.Programs[0].Services, settings.Programs[0].SeparateFiles));
        Assert.Equal("", manual.Areas);
        Assert.All(settings.Programs.Take(2), program => Assert.Contains("Interfejs", program.Areas));

        await settings.SaveCommand.ExecuteAsync(null);
        Assert.Equal(
            [("blog", "ktos/blog", Second), ("sklep_api", "ktos/sklep_api", Second)],
            desk.Store.Load().Programs.Select(program => (program.Name, program.IssuesRepository, program.IssuesToken!)));
    }

    [Fact]
    public async Task Two_repositories_with_one_name_get_different_program_names()
    {
        using var desk = new Desk(Desk.Program(name: "BLOG"), Desk.Program("p2", "sklep (firma)"));
        await desk.Ui;
        string[] names = ["firma/blog", "firma/sklep", "inni/sklep"];
        desk.GitHub.Visible[Second] = [.. names.Select(name => FakeGitHub.Listed(name))];
        desk.GitHub.Visible[Sample.Token] = [];
        var settings = desk.NewSettings();
        desk.Dialogs.OnRepositories = window => Choose(desk, window, Second, names);

        settings.AddFromGitHubCommand.Execute(null);

        Assert.Equal(["BLOG", "sklep (firma)", "blog (firma)", "sklep", "sklep (inni)"], settings.Programs.Select(program => program.Name));
        await settings.SaveCommand.ExecuteAsync(null);
        Assert.Null(settings.Error);
        Assert.Equal(5, desk.Store.Load().Programs.Count);
    }

    [Fact]
    public async Task Nothing_is_saved_before_save()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/blog"), FakeGitHub.Listed("ktos/repo")];
        var settings = desk.NewSettings();

        // Zamknięcie okna bez „Dodaj” niczego nie dodaje.
        desk.Dialogs.OnRepositories = window =>
        {
            _ = window.StartAsync();
            desk.Ui.PumpUntil(() => window.Rows.Count == 2);
            window.SelectAllCommand.Execute(null);
        };
        settings.AddFromGitHubCommand.Execute(null);
        Assert.Single(settings.Programs);
        Assert.False(settings.HasChanges);

        desk.Dialogs.OnRepositories = window => Choose(desk, window, "", "ktos/blog");
        settings.AddFromGitHubCommand.Execute(null);

        Assert.Equal(2, settings.Programs.Count);
        Assert.True(settings.HasChanges);
        Assert.Single(desk.Settings.Current.Programs);
        Assert.Single(desk.Store.Load().Programs);

        // Dodane, choć jeszcze niezapisane, też jest „dodane”.
        desk.Dialogs.OnRepositories = window =>
        {
            _ = window.StartAsync();
            desk.Ui.PumpUntil(() => window.Rows.Count == 2);
            Assert.All(window.Rows, row => Assert.Equal("dodane", row.Note));
        };
        settings.AddFromGitHubCommand.Execute(null);
        Assert.Equal(3, desk.Dialogs.RepositoriesShown);
    }

    [Fact]
    public async Task Wrong_token_says_so_and_keeps_the_other_lists()
    {
        using var desk = new Desk(Desk.Program(name: "Dobry"), Desk.Program("p2", "Stary") with { IssuesToken = Second });
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/blog")];
        using var window = Open(desk);
        await window.StartAsync();

        Assert.Equal(["ktos/blog"], Names(window));
        Assert.Contains("„Stary”", window.Problem);
        Assert.Contains("nie przyjął", window.Problem);
        Assert.DoesNotContain("„Dobry”", window.Problem);

        window.Enter("ghp_test ze spacją");
        await window.Loading;
        Assert.Contains("niedozwolone znaki", window.Problem);
        Assert.Equal(["ktos/blog"], Names(window));
        Assert.DoesNotContain(desk.GitHub.Requests, request => request.Token?.Contains("spacj") == true);

        // Poprawiony token zastępuje błędny, a „Wczytaj ponownie” próbuje jeszcze raz.
        window.Enter("");
        Assert.DoesNotContain("niedozwolone znaki", window.Problem);
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("firma/a")];
        await window.ReloadCommand.ExecuteAsync(null);
        Assert.Null(window.Problem);
        Assert.Equal(["firma/a", "ktos/blog"], Names(window));
    }

    [Theory]
    [InlineData(403)]
    [InlineData(422)]
    [InlineData(500)]
    [InlineData(200)]
    [InlineData(0)]
    public async Task Token_never_appears_in_an_error(int status)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Before = _ => status switch
        {
            0 => throw new HttpRequestException("proxy " + Sample.Token),
            200 => FakeGitHub.Json(200, new JsonObject { ["message"] = Sample.Token }),
            _ => FakeGitHub.Reply(status, $"Token {Sample.Token} jest zły"),
        };
        using var window = Open(desk);

        await window.StartAsync();

        Assert.NotNull(window.Problem);
        Assert.DoesNotContain(Sample.Token, window.Problem);
        Assert.DoesNotContain("repozytorium „lista", window.Problem);
        Assert.Empty(window.Rows);
    }

    [Theory]
    [InlineData("https://zly.example/user/repos?page=2")]
    [InlineData("http://api.github.com/user/repos?page=2")]
    public async Task Next_page_outside_the_api_gets_no_token(string address)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Before = _ =>
        {
            var response = FakeGitHub.Json(200, new JsonArray(FakeGitHub.Listed("ktos/a")));
            response.Headers.TryAddWithoutValidation("Link", $"<{address}>; rel=\"next\"");
            return response;
        };
        using var window = Open(desk);

        await window.StartAsync();

        Assert.Single(desk.GitHub.Requests);
        Assert.NotNull(window.Problem);
    }

    [Fact]
    public async Task Closing_the_window_stops_the_loading()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        using var handler = new Stuck();
        var window = Open(desk, handler);

        var loading = window.StartAsync();
        await Desk.UntilAsync(() => handler.Started);
        Assert.True(window.IsLoading);
        window.Dispose();
        await loading.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(handler.Cancelled);
        Assert.Null(window.Problem);
    }

    [Fact]
    public async Task First_start_opens_the_repository_list()
    {
        using var desk = new Desk();
        await desk.Ui;
        var settings = desk.NewSettings();
        Assert.Equal(0, desk.Dialogs.RepositoriesShown);

        settings.Open();
        Assert.Equal(1, desk.Dialogs.RepositoriesShown);
        Assert.True(Assert.Single(settings.Programs).IsBlank); // Po rezygnacji zostają pola do wpisania ręcznie.
        Assert.False(settings.HasChanges);

        using var used = new Desk(Desk.Program());
        used.NewSettings().Open();
        Assert.Equal(0, used.Dialogs.RepositoriesShown);
    }

    [Fact]
    public async Task Link_opens_a_page_with_the_permissions_filled_in()
    {
        using var desk = new Desk();
        await desk.Ui;
        using var window = Open(desk);

        window.CreateTokenCommand.Execute(null);

        var address = Assert.Single(desk.Dialogs.Opened);
        Assert.StartsWith("https://github.com/settings/personal-access-tokens/new?", address);
        Assert.Contains("issues=write", address);
        Assert.Contains("contents=write", address);
    }

    /// <summary>Bez tego „Zaznacz wszystkie” wzięłoby tylko część repozytoriów, a wyglądałoby na całość.</summary>
    [Fact]
    public async Task Partly_loaded_list_says_so_and_cannot_be_selected_whole()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Wolny") with { IssuesToken = Second });
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/a")];
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("ktos/b")];
        using var gate = new Gate(desk.GitHub, Second);
        using var window = Open(desk, gate);

        var loading = window.StartAsync();
        desk.Ui.PumpUntil(() => window.Rows.Count == 1);

        Assert.True(window.IsLoading);
        Assert.Equal("Pobieram dalsze repozytoria…", window.ListNote);
        Assert.False(window.SelectAllCommand.CanExecute(null));
        window.Rows[0].IsSelected = true;
        Assert.True(window.AddCommand.CanExecute(null));

        gate.Open();
        await loading;
        Assert.Null(window.ListNote);
        Assert.True(window.SelectAllCommand.CanExecute(null));
        Assert.Equal(["ktos/a", "ktos/b"], Names(window));
    }

    [Fact]
    public async Task Pause_after_pasting_counts_as_loading()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.Time.Endless.Add(TimeSpan.FromMilliseconds(600));
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/a")];
        using var window = Open(desk);
        await window.StartAsync();

        window.Enter(Second);
        Assert.True(window.IsLoading);
        Assert.Equal("Pobieram dalsze repozytoria…", window.ListNote);
        Assert.False(window.SelectAllCommand.CanExecute(null));

        // „Wczytaj ponownie” w czasie pauzy nie wysyła niedokończonego tokenu.
        await window.ReloadCommand.ExecuteAsync(null);
        Assert.DoesNotContain(desk.GitHub.Requests, request => request.Token == Second);

        window.Enter("");
        Assert.False(window.IsLoading);
        Assert.True(window.SelectAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task Pasted_token_that_is_already_known_goes_first()
    {
        using var desk = new Desk(Desk.Program(name: "Pierwszy"), Desk.Program("p2", "Drugi") with { IssuesToken = Second });
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/oba"), FakeGitHub.Listed("ktos/sam")];
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("ktos/oba")];
        using var window = Open(desk);
        await window.StartAsync();

        // Program dostanie jeden z dwóch tokenów, więc widać, z którego programu.
        Assert.Contains("Token programu „Pierwszy”", window.Rows[0].Tip);
        Assert.Contains("Token programu „Pierwszy”", window.Rows[0].Description);
        Assert.Equal("ktos/sam", window.Rows[1].Tip);
        Assert.DoesNotContain("Token", window.Rows[1].Description);

        window.Enter(Second);
        await window.Loading;

        Assert.Contains("Token programu „Drugi”", window.Rows[0].Tip);
        Assert.DoesNotContain(Second, window.Rows[0].Tip + window.Rows[0].Description);
        window.Rows[0].IsSelected = true;
        window.AddCommand.Execute(null);
        Assert.Equal(Second, Assert.Single(window.Chosen).Token);
        Assert.Equal(2, desk.GitHub.Requests.Count);
    }

    [Fact]
    public async Task Pasted_token_without_new_repositories_says_so()
    {
        const string message = "Wklejony token nie pokazuje żadnych nowych repozytoriów.";
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/a"), FakeGitHub.Listed("ktos/b")];
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("KTOS/B")];
        using var window = Open(desk);
        await window.StartAsync();
        Assert.Null(window.ListNote);

        window.Enter(Second);
        await window.Loading;
        Assert.Equal(message, window.ListNote);

        window.Enter(Sample.Token);
        await window.Loading;
        Assert.Equal(message, window.ListNote);

        window.Enter("");
        Assert.Null(window.ListNote);
    }

    [Fact]
    public async Task New_entry_with_only_a_token_disappears_after_adding()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("ktos/blog")];
        var settings = desk.NewSettings();
        settings.Selected!.IssuesToken.Enter(Second);

        settings.AddFromGitHubCommand.Execute(null); // Zamknięte bez dodania: wpis z tokenem zostaje.
        Assert.True(Assert.Single(settings.Programs).IssuesToken.HasToken);

        string? label = null;
        desk.Dialogs.OnRepositories = window =>
        {
            desk.GitHub.Visible.Remove(Second);
            _ = window.StartAsync();
            desk.Ui.PumpUntil(() => window.Problem is not null);
            label = window.Problem;
            desk.GitHub.Visible[Second] = [FakeGitHub.Listed("ktos/blog")];
            _ = window.ReloadCommand.ExecuteAsync(null);
            desk.Ui.PumpUntil(() => window.Rows.Count == 1);
            window.SelectAllCommand.Execute(null);
            window.AddCommand.Execute(null);
        };
        settings.AddFromGitHubCommand.Execute(null);

        Assert.Contains("„(bez nazwy)”", label);
        Assert.Equal("blog", Assert.Single(settings.Programs).Name);
    }

    [Fact]
    public async Task Files_repository_is_named_and_left_out_of_select_all()
    {
        using var desk = new Desk(Desk.Program() with { SeparateFiles = true, FilesRepository = "ktos/Pliki", FilesToken = Second });
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/blog")];
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("ktos/pliki")];
        using var window = Open(desk);
        await window.StartAsync();

        var files = window.Rows[1];
        Assert.Equal("repozytorium na pliki", files.Note);
        Assert.True(files.CanSelect);
        window.SelectAllCommand.Execute(null);
        Assert.False(files.IsSelected);
        Assert.Equal("Dodaj (1)", window.AddText);

        files.IsSelected = true;
        Assert.Equal("Dodaj (2)", window.AddText);
        window.UnselectAllCommand.Execute(null);
        Assert.Equal("Dodaj", window.AddText);
    }

    [Fact]
    public async Task Description_tells_whether_a_row_is_selected()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/a"), FakeGitHub.Listed("ktos/b", archived: true)];
        using var window = Open(desk);
        await window.StartAsync();
        var row = window.Rows[0];
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Contains("niezaznaczone", row.Description);

        row.IsSelected = true;

        Assert.Contains(nameof(row.Description), changed);
        Assert.DoesNotContain("niezaznaczone", row.Description);
        Assert.Contains("zaznaczone", row.Description);
        Assert.DoesNotContain("zaznaczone", window.Rows[1].Description);
    }

    /// <summary>Nowe obiekty zabrałyby fokus i bieżący wiersz osobie, która właśnie zaznacza.</summary>
    [Fact]
    public async Task Rows_stay_the_same_when_another_list_arrives()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Wolny") with { IssuesToken = Second });
        await desk.Ui;
        desk.GitHub.Visible[Sample.Token] = [FakeGitHub.Listed("ktos/b", push: false, triage: false), FakeGitHub.Listed("ktos/d")];
        desk.GitHub.Visible[Second] = [FakeGitHub.Listed("ktos/a"), FakeGitHub.Listed("ktos/b"), FakeGitHub.Listed("ktos/c")];
        using var gate = new Gate(desk.GitHub, Second);
        using var window = Open(desk, gate);
        var loading = window.StartAsync();
        desk.Ui.PumpUntil(() => window.Rows.Count == 2);
        var (rows, first, second) = (window.Rows, window.Rows[0], window.Rows[1]);
        var removed = 0;
        ((System.Collections.Specialized.INotifyCollectionChanged)rows).CollectionChanged +=
            (_, e) => removed += e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add ? 0 : 1;
        second.IsSelected = true;

        gate.Open();
        await loading;

        Assert.Same(rows, window.Rows);
        Assert.Equal(["ktos/a", "ktos/b", "ktos/c", "ktos/d"], Names(window));
        Assert.Same(first, window.Rows[1]);
        Assert.Same(second, window.Rows[3]);
        Assert.Equal(0, removed);
        Assert.True(first.CanSelect); // Drugi token może do niego zapisywać.
        Assert.True(second.IsSelected);
    }

    private static IEnumerable<string> Names(AddRepositoriesViewModel window) => window.Rows.Select(row => row.Item.FullName);

    private static AddRepositoriesViewModel Open(Desk desk, HttpMessageHandler? handler = null) =>
        new(new RepositoryList(new GitHubClient(handler is null ? desk.Http : new HttpClient(handler), desk.Time)), desk.Settings.Current.Programs, desk.Dialogs, desk.Time);

    /// <summary>Osoba w oknie: wkleja token, czeka na listę, zaznacza i dodaje.</summary>
    private static void Choose(Desk desk, AddRepositoriesViewModel window, string token, params string[] names)
    {
        var isClosed = false;
        window.CloseRequested += () => isClosed = true;
        _ = window.StartAsync();
        window.Enter(token);
        desk.Ui.PumpUntil(() => names.All(Names(window).Contains));
        foreach (var row in window.Rows.Where(row => names.Contains(row.Item.FullName)))
        {
            row.IsSelected = true;
        }

        window.AddCommand.Execute(null);
        Assert.True(isClosed);
    }

    /// <summary>Odpowiedź dla jednego tokenu czeka na <see cref="Open"/>.</summary>
    private sealed class Gate(HttpMessageHandler inner, string token) : DelegatingHandler(inner)
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _open.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter == token)
            {
                await _open.Task.WaitAsync(cancellationToken);
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class Stuck : HttpMessageHandler
    {
        public bool Started { get; private set; }

        public bool Cancelled { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started = true;
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                Cancelled = cancellationToken.IsCancellationRequested;
            }

            return new HttpResponseMessage();
        }
    }
}
