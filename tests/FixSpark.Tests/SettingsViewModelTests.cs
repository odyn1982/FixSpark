using System.Reflection;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task New_program_is_saved_with_a_pasted_address()
    {
        using var desk = new Desk();
        await desk.Ui;
        var settings = desk.NewSettings();
        var closed = false;
        settings.CloseRequested += () => closed = true;
        var program = settings.Selected!; // Pierwszy program jest od razu do wypełnienia.
        Assert.False(settings.HasChanges);
        settings.AddCommand.Execute(null); // Pusty jest przy zapisie pomijany.
        program.Name = " Mój program ";
        program.IssuesRepository = "https://github.com/ktos/repo.git";
        program.Areas = "API\r\n\r\n Interfejs \nAPI";
        program.IssuesToken.Enter(" " + Sample.Token + " ");

        await settings.SaveCommand.ExecuteAsync(null);

        Assert.True(closed, settings.Error);
        var saved = Assert.Single(desk.Store.Load().Programs);
        Assert.Equal(("Mój program", "ktos/repo", Sample.Token), (saved.Name, saved.IssuesRepository, saved.IssuesToken));
        Assert.Equal(["API", "Interfejs"], saved.Areas);
        Assert.Same(desk.Settings.Current.Programs[0], desk.Settings.Current.Programs.Single());
    }

    [Fact]
    public async Task Tray_options_are_a_change_and_are_saved()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var settings = desk.NewSettings();
        Assert.False(settings.MinimizeToTray || settings.CloseToTray);

        settings.CloseToTray = true;
        Assert.True(settings.HasChanges);
        await settings.SaveCommand.ExecuteAsync(null);

        Assert.True(desk.Store.Load().CloseToTray);
        Assert.False(desk.Store.Load().MinimizeToTray);
        settings = desk.NewSettings();
        Assert.True(settings.CloseToTray);
        (settings.CloseToTray, settings.MinimizeToTray) = (false, true);
        await settings.SaveCommand.ExecuteAsync(null);
        Assert.True(desk.Store.Load().MinimizeToTray);
        Assert.False(desk.Store.Load().CloseToTray);
    }

    [Fact]
    public async Task Notifications_and_the_interval_are_saved()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var settings = desk.NewSettings();
        Assert.True(settings.Notify);
        Assert.Equal("5 minut", settings.RefreshEvery.ToString());
        Assert.Equal(["1 minutę", "5 minut", "15 minut", "30 minut"], settings.RefreshChoices.Select(choice => choice.ToString()));

        settings.Notify = false;
        settings.RefreshEvery = settings.RefreshChoices[2];
        Assert.True(settings.HasChanges);
        await settings.SaveCommand.ExecuteAsync(null);

        Assert.False(desk.Store.Load().Notify);
        Assert.Equal(15, desk.NewSettings().RefreshEvery.Minutes);
    }

    [Theory]
    [InlineData("", "ktos/repo", "nazwę")]
    [InlineData("Drugi", "repo", "właściciel/nazwa")]
    [InlineData("mój PROGRAM", "ktos/repo", "taką samą nazwę")]
    public async Task Mistakes_are_named_and_nothing_is_saved(string name, string repository, string error)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var settings = desk.NewSettings();
        settings.AddCommand.Execute(null);
        var added = settings.Selected!;
        (added.Name, added.IssuesRepository) = (name, repository);
        settings.Selected = settings.Programs[0];

        await settings.SaveCommand.ExecuteAsync(null);

        Assert.Contains(error, settings.Error);
        Assert.Same(added, settings.Selected);
        Assert.Single(desk.Store.Load().Programs);
    }

    [Fact]
    public async Task Separate_files_need_their_own_repository()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var settings = desk.NewSettings();
        settings.Programs[0].SeparateFiles = true;

        await settings.SaveCommand.ExecuteAsync(null);

        Assert.Contains("zdjęcia i pliki", settings.Error);
    }

    [Fact]
    public async Task Duplicated_program_keeps_the_token()
    {
        using var desk = new Desk(Sample.Profile());
        await desk.Ui;
        var settings = desk.NewSettings();

        settings.DuplicateCommand.Execute(null);
        await settings.SaveCommand.ExecuteAsync(null);

        var programs = desk.Store.Load().Programs;
        Assert.Equal(2, programs.Count);
        Assert.NotEqual(programs[0].Id, programs[1].Id);
        Assert.NotEqual(programs[0].Name, programs[1].Name);
        Assert.Equal(Sample.Token, programs[1].IssuesToken);
        Assert.Equal(programs[0].FilesToken, programs[1].FilesToken);
        Assert.Equal(programs[0].Areas, programs[1].Areas);
    }

    [Fact]
    public async Task Token_is_never_shown_back()
    {
        using var desk = new Desk(Sample.Profile());
        await desk.Ui;
        var settings = desk.NewSettings();
        var token = settings.Programs[0].IssuesToken;
        Assert.True(token.HasToken);
        AssertHidden(Sample.Token);

        token.Enter("ghp_testnowy");
        AssertHidden("ghp_testnowy");
        await settings.SaveCommand.ExecuteAsync(null);
        Assert.Equal("ghp_testnowy", desk.Store.Load().Programs[0].IssuesToken);

        var next = desk.NewSettings();
        next.Programs[0].IssuesToken.ClearCommand.Execute(null);
        Assert.False(next.Programs[0].IssuesToken.HasToken);
        await next.SaveCommand.ExecuteAsync(null);
        Assert.Null(desk.Store.Load().Programs[0].IssuesToken);

        // Żadna publiczna właściwość, z której mogłoby czytać okno, nie zawiera tokenu.
        void AssertHidden(string secret)
        {
            foreach (var source in new object[] { token, settings.Programs[0] })
            {
                foreach (var property in source.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    Assert.DoesNotContain(secret, property.GetValue(source)?.ToString() ?? "");
                }
            }
        }
    }

    [Fact]
    public async Task Token_with_spaces_inside_is_refused()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var settings = desk.NewSettings();
        settings.Programs[0].IssuesToken.Enter("ghp_test ghp_test");

        await settings.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Token", settings.Error);
        Assert.DoesNotContain("ghp_", settings.Error);
    }

    [Fact]
    public void Token_from_another_computer_asks_for_a_new_one()
    {
        using var desk = new Desk(Desk.Program());
        var elsewhere = new AppSettings(new ConfigStore(desk.Folder.Path, new FakeSecretBox("B")));

        var settings = new SettingsViewModel(elsewhere, desk.Queue, new GitHubClient(desk.Http), desk.Dialogs, desk.Backups);

        Assert.False(settings.Programs[0].IssuesToken.HasToken);
        Assert.Contains("innego komputera", settings.Programs[0].IssuesToken.Status);
    }

    [Fact]
    public async Task Deleting_a_program_with_waiting_reports_asks()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi"));
        await desk.Ui;
        await desk.Queue.AddAsync(Sample.Report(), [], default);
        var settings = desk.NewSettings();

        await settings.DeleteCommand.ExecuteAsync(null);
        Assert.Contains("czeka 1 zgłoszenie", Assert.Single(desk.Dialogs.Questions));
        Assert.Equal(2, settings.Programs.Count);

        desk.Dialogs.Answers.Enqueue("Usuń program");
        await settings.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("Drugi", Assert.Single(settings.Programs).Name);

        // Bez czekających zgłoszeń nie ma pytania; i tak nic się nie dzieje do „Zapisz”.
        await settings.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(2, desk.Dialogs.Questions.Count);
        Assert.Equal(2, desk.Store.Load().Programs.Count);
        Assert.Single(desk.Queue.Waiting());
    }

    [Fact]
    public void Same_repository_shows_the_token_warning()
    {
        using var desk = new Desk(Desk.Program());
        var program = desk.NewSettings().Programs[0];
        Assert.True(program.ShowsTokenWarning);

        program.SeparateFiles = true;
        program.FilesRepository = "ktos/pliki";
        Assert.False(program.ShowsTokenWarning);

        program.FilesRepository = "https://github.com/KTOS/repo";
        Assert.True(program.ShowsTokenWarning);
    }

    [Fact]
    public async Task Connection_check_uses_what_is_typed_and_names_what_is_missing()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var settings = desk.NewSettings();
        var program = settings.Selected!;
        await settings.CheckCommand.ExecuteAsync(null);
        Assert.Contains("Połączenie działa", program.CheckResult);
        Assert.Contains("prywatne", program.CheckResult);
        Assert.Null(program.PublicWarning);

        program.IssuesToken.Enter("ghp_testnowy");
        Assert.Null(program.CheckResult);
        desk.GitHub.Requests.Clear();
        desk.GitHub.Repositories["ktos/repo"] = FakeGitHub.Repository(1, isPrivate: false);
        await settings.CheckCommand.ExecuteAsync(null);
        Assert.All(desk.GitHub.Requests, request => Assert.Equal("ghp_testnowy", request.Token));
        Assert.NotNull(program.PublicWarning);

        program.IssuesRepository = "ktos/brak";
        await settings.CheckCommand.ExecuteAsync(null);
        Assert.Contains("ktos/brak", program.CheckResult);
        desk.GitHub.Before = _ => throw new HttpRequestException("brak sieci");
        await settings.CheckCommand.ExecuteAsync(null);
        Assert.NotNull(program.CheckResult);
        Assert.DoesNotContain("Połączenie działa", program.CheckResult);
        Assert.Empty(desk.GitHub.Writes);
    }

    [Fact]
    public async Task Models_and_prompts_can_be_changed_and_the_default_prompt_restored()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var settings = desk.NewSettings();
        Assert.Equal(["Claude", "GPT"], settings.Models.Select(model => model.Name));
        settings.AddModelCommand.Execute(null);
        settings.SelectedModel!.Name = "Trzeci";
        settings.SelectedModel.BugSkills = "jeden\ndwa";
        settings.SelectedModel = settings.Models[0];
        settings.DeleteModelCommand.Execute(null);
        settings.BugPrompt = "Moje polecenie";
        await settings.SaveCommand.ExecuteAsync(null);

        var saved = desk.Store.Load();
        Assert.Equal(["GPT", "Trzeci"], saved.AiModels.Select(model => model.Name));
        Assert.Equal(["jeden", "dwa"], saved.AiModels[1].BugSkills);
        Assert.Equal("Moje polecenie", saved.BugPrompt);
        Assert.Null(saved.IdeaPrompt);

        var next = desk.NewSettings();
        next.RestoreBugPromptCommand.Execute(null);
        Assert.Equal(DefaultPrompts.Bug, next.BugPrompt.ReplaceLineEndings("\n"));
        await next.SaveCommand.ExecuteAsync(null);
        Assert.Null(desk.Store.Load().BugPrompt);
    }

    [Fact]
    public void Cancel_asks_only_after_a_change()
    {
        using var desk = new Desk(Desk.Program());
        var settings = desk.NewSettings();
        var closed = 0;
        settings.CloseRequested += () => closed++;
        settings.CancelCommand.Execute(null);
        Assert.Equal(1, closed);
        Assert.Empty(desk.Dialogs.Questions);

        settings.Programs[0].Areas += "\nNowy";
        Assert.True(settings.HasChanges);
        settings.CancelCommand.Execute(null);
        Assert.Equal(1, closed);
        desk.Dialogs.Answers.Enqueue("Zamknij bez zapisu");
        settings.CancelCommand.Execute(null);
        Assert.Equal(2, closed);
    }

    [Theory]
    [InlineData(nameof(ProgramEditor.AiRules))]
    [InlineData(nameof(ProgramEditor.LogFile))]
    [InlineData(nameof(ProgramEditor.ProgramFile))]
    [InlineData(nameof(ProgramEditor.FilesRepository))]
    [InlineData(nameof(ProgramEditor.FilesToken))]
    [InlineData(nameof(ProgramEditor.Areas))]
    public async Task New_program_with_anything_filled_in_is_not_skipped(string field)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var settings = desk.NewSettings();
        settings.AddCommand.Execute(null);
        var added = settings.Selected!;
        if (field == nameof(ProgramEditor.FilesToken))
        {
            added.FilesToken.Enter(Sample.Token);
        }
        else
        {
            typeof(ProgramEditor).GetProperty(field)!.SetValue(added, "coś");
        }

        var isClosed = false;
        settings.CloseRequested += () => isClosed = true;
        await settings.SaveCommand.ExecuteAsync(null);

        Assert.False(isClosed);
        Assert.Contains("nazwę", settings.Error);
        Assert.Same(added, settings.Selected);
    }

    [Fact]
    public async Task Existing_program_with_everything_cleared_does_not_vanish()
    {
        using var desk = new Desk(Desk.Program() with { IssuesToken = null, Areas = [], Services = [] });
        await desk.Ui;
        var settings = desk.NewSettings();
        settings.Selected!.Name = settings.Selected.IssuesRepository = "";

        await settings.SaveCommand.ExecuteAsync(null);

        Assert.Contains("nazwę", settings.Error);
        Assert.Equal("Mój program", Assert.Single(desk.Store.Load().Programs).Name);
    }
}
