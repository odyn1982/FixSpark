using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Okno „Edytuj zgłoszenie”.</summary>
public sealed class EditIssueTests
{
    private static readonly string Added = ReportText.Body(
        Sample.Report() with { Description = "", Context = "Oferta 12" }, [new SentAttachment("a.png", "https://github.com/ktos/repo/raw/x/a.png", true)]);

    [Fact]
    public async Task Description_is_the_part_of_the_person_and_the_rest_is_untouched()
    {
        using var desk = new Desk(Desk.Program());
        var body = ReportText.Body(
            Sample.Report() with { Description = "Pierwszy @ktos\nDrugi", Context = "Oferta 12" }, [new SentAttachment("a.png", "https://github.com/ktos/repo/raw/x/a.png", true)]);
        var (list, issue, edit) = await OpenAsync(desk, body, "typ: x", "model: Claude");
        Assert.Equal("Pierwszy @ktos\nDrugi", edit.Description);
        Assert.False(edit.HasChanges);
        Assert.False(edit.SaveCommand.CanExecute(null));

        edit.Description = "Pierwszy @ktos\r\nZmieniony #7";
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.True(edit.IsSaved);
        Assert.Equal(body.Replace("Drugi", "Zmieniony #" + ReportText.Joiner + "7"), (string)issue["body"]!);
        var patch = Assert.Single(desk.GitHub.Writes);
        Assert.Equal(["body"], patch.Json.AsObject().Select(field => field.Key));
        Assert.Contains("Zmieniony #7", list.Rows[0].Issue.Body);
        Assert.Contains("#1", list.Message);
    }

    /// <summary>Zgłoszenie napisane wprost na GitHubie: obrazy z edytora i wzmianki w wierszach, których osoba nie ruszyła, mają działać dalej.</summary>
    [Fact]
    public async Task Foreign_issue_is_edited_whole_and_untouched_lines_stay_exactly_the_same()
    {
        using var desk = new Desk(Desk.Program());
        var (_, issue, edit) = await OpenAsync(desk, "Dzięki @ola\r\n<img src=\"https://github.com/x.png\">\r\nstare");

        edit.Description = edit.Description.Replace("stare", "nowe @jan");
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Dzięki @ola\n<img src=\"https://github.com/x.png\">\nnowe @" + ReportText.Joiner + "jan", (string)issue["body"]!);
    }

    [Fact]
    public async Task Only_changed_fields_are_sent()
    {
        using var desk = new Desk(Desk.Program());
        var (list, issue, edit) = await OpenAsync(desk, "Opis", "model: Claude", "pilne");
        Assert.Equal(("Tytuł", "Claude", "Nowe", "(brak)"), (edit.Title, edit.AiModel, edit.Status, edit.Area));
        Assert.Contains("GPT", edit.AiModels);

        (edit.AiModel, edit.Status, edit.Area) = ("GPT", "W trakcie", "API");
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.True(edit.IsSaved);
        Assert.Equal(["dotyczy: API", "model: GPT", "pilne", "status: w trakcie"], FakeGitHub.LabelsOf(issue).Order());
        Assert.Empty(desk.GitHub.Sent("PATCH", ""));
        Assert.Equal(("GPT", "W trakcie"), (list.Rows[0].AiModel, list.Rows[0].Status));
    }

    [Fact]
    public async Task Text_changed_meanwhile_by_somebody_else_is_not_overwritten_without_asking()
    {
        using var desk = new Desk(Desk.Program());
        var (_, issue, edit) = await OpenAsync(desk, "Opis");
        issue["body"] = "Cudza zmiana";
        (edit.Description, edit.Status) = ("Moja zmiana", "W trakcie");

        desk.Dialogs.Answers.Enqueue("Wróć do edycji");
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Cudza zmiana", Assert.Single(desk.Dialogs.Questions));
        Assert.Empty(desk.GitHub.Writes);
        Assert.Equal("Moja zmiana", edit.Description);
        Assert.False(edit.IsSaved);

        desk.Dialogs.Answers.Enqueue("Zapisz moją wersję");
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Moja zmiana", (string)issue["body"]!);
        Assert.True(edit.IsSaved);
    }

    /// <summary>Okno pokazuje pola z chwili otwarcia. Czego osoba nie ruszyła, tego nie wolno cofnąć drugiej.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fields_changed_only_by_somebody_else_stay(bool titleOnly)
    {
        using var desk = new Desk(Desk.Program());
        var (list, issue, edit) = await OpenAsync(desk, "Opis", "model: Claude");
        issue["labels"] = new JsonArray(new JsonObject { ["name"] = "model: GPT" }, new JsonObject { ["name"] = "dotyczy: API" });
        if (titleOnly)
        {
            (issue["state"], issue["state_reason"]) = ("closed", "completed");
            edit.Title = "Nowy tytuł";
        }
        else
        {
            edit.Status = "W trakcie";
        }

        await edit.SaveCommand.ExecuteAsync(null);

        Assert.True(edit.IsSaved);
        Assert.Empty(desk.Dialogs.Questions);
        Assert.Equal(titleOnly ? "closed" : "open", (string)issue["state"]!);
        Assert.Equal(titleOnly ? ["dotyczy: API", "model: GPT"] : ["dotyczy: API", "model: GPT", "status: w trakcie"], FakeGitHub.LabelsOf(issue).Order());
        Assert.Equal("GPT", list.Rows.FirstOrDefault()?.AiModel ?? "GPT");
    }

    [Fact]
    public async Task Field_and_text_changed_by_both_are_in_one_question()
    {
        using var desk = new Desk(Desk.Program());
        var (_, issue, edit) = await OpenAsync(desk, "Opis", "model: Claude");
        issue["labels"] = new JsonArray(new JsonObject { ["name"] = "dotyczy: API" });
        (issue["title"], issue["state"], issue["state_reason"]) = ("Cudzy tytuł", "closed", "completed");
        (edit.Title, edit.Status, edit.AiModel) = ("Mój tytuł", "W trakcie", "GPT");

        desk.Dialogs.Answers.Enqueue("Wróć do edycji");
        await edit.SaveCommand.ExecuteAsync(null);

        var question = Assert.Single(desk.Dialogs.Questions);
        Assert.Contains("Tytuł: Cudzy tytuł", question);
        Assert.Contains("Status: Zrobione", question);
        Assert.Contains("Model AI: (brak)", question);
        Assert.DoesNotContain("Dotyczy", question);
        Assert.Empty(desk.GitHub.Writes);

        desk.Dialogs.Answers.Enqueue("Zapisz moją wersję");
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Equal(2, desk.Dialogs.Questions.Count);
        Assert.Equal(("Mój tytuł", "open"), ((string)issue["title"]!, (string)issue["state"]!));
        Assert.Equal(["dotyczy: API", "model: GPT", "status: w trakcie"], FakeGitHub.LabelsOf(issue).Order());
    }

    /// <summary>Zgoda dotyczy tylko tego, co osoba zobaczyła w pytaniu.</summary>
    [Fact]
    public async Task Field_changed_again_during_the_question_asks_again()
    {
        using var desk = new Desk(Desk.Program());
        var (_, issue, edit) = await OpenAsync(desk, "Opis", "model: Claude");
        await desk.Settings.UpdateAsync(config => config);
        issue["labels"] = new JsonArray(new JsonObject { ["name"] = "model: Inny" });
        edit.AiModel = "GPT";
        desk.Dialogs.OnAsk = () => issue["labels"] = new JsonArray(new JsonObject { ["name"] = "model: Jeszcze inny" });
        desk.Dialogs.Answers.Enqueue("Zapisz moją wersję");

        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Equal(2, desk.Dialogs.Questions.Count);
        Assert.Contains("Jeszcze inny", desk.Dialogs.Questions[1]);
        Assert.Empty(desk.GitHub.Writes);
    }

    /// <summary>Po częściowym zapisie to, co się udało, jest już zwykłym stanem, a nie moją zmianą.</summary>
    [Fact]
    public async Task Saved_field_is_not_sent_again_after_somebody_changes_it()
    {
        using var desk = new Desk(Desk.Program());
        var (_, issue, edit) = await OpenAsync(desk, "Opis");
        (edit.Status, edit.AiModel) = ("W trakcie", "GPT");
        desk.GitHub.Before = request => request.Method == "POST" && request.Body.Contains("GPT") ? FakeGitHub.Reply(403, "Resource not accessible") : null;
        await edit.SaveCommand.ExecuteAsync(null);
        desk.GitHub.Before = null;
        (issue["state"], issue["state_reason"]) = ("closed", "completed");

        await edit.SaveCommand.ExecuteAsync(null);

        Assert.True(edit.IsSaved);
        Assert.Equal("closed", (string)issue["state"]!);
        Assert.Contains("model: GPT", FakeGitHub.LabelsOf(issue));
    }

    /// <summary>Ktoś zmienił opis, a osoba tylko tytuł: nie ma czego nadpisać.</summary>
    [Fact]
    public async Task Change_of_the_other_field_is_no_conflict()
    {
        using var desk = new Desk(Desk.Program());
        var (_, issue, edit) = await OpenAsync(desk, "Opis");
        issue["body"] = "Cudza zmiana";
        edit.Title = "Nowy  tytuł";

        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Empty(desk.Dialogs.Questions);
        Assert.Equal(("Nowy tytuł", "Cudza zmiana"), ((string)issue["title"]!, (string)issue["body"]!));
    }

    [Fact]
    public async Task Partial_failure_names_what_is_saved_and_the_next_try_sends_only_the_rest()
    {
        using var desk = new Desk(Desk.Program());
        var (_, issue, edit) = await OpenAsync(desk, "Opis");
        (edit.Title, edit.Status, edit.AiModel) = ("Nowy", "W trakcie", "GPT");
        desk.GitHub.Before = request => request.Method == "POST" && request.Body.Contains("GPT") ? FakeGitHub.Reply(403, "Resource not accessible") : null;

        await edit.SaveCommand.ExecuteAsync(null);

        Assert.False(edit.IsSaved);
        Assert.True(edit.HasChanges);
        Assert.Matches(@"Zapisane: tytuł, status\.[\s\S]*Nie udało się[\s\S]*Model AI", edit.Problem);
        Assert.Equal("GPT", edit.AiModel);

        desk.GitHub.Before = null;
        var before = desk.GitHub.Writes.Count();
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.True(edit.IsSaved);
        Assert.Single(desk.GitHub.Writes.Skip(before));
        Assert.Equal("Nowy", (string)issue["title"]!);
    }

    /// <summary>Odpowiedź się zgubiła, a zmiana jest na GitHubie: to nie jest cudza zmiana.</summary>
    [Fact]
    public async Task Own_text_saved_without_an_answer_is_not_a_conflict()
    {
        using var desk = new Desk(Desk.Program());
        var (_, issue, edit) = await OpenAsync(desk, "Opis");
        edit.Description = "Nowy opis";
        desk.GitHub.After = request =>
        {
            if (request.Method == "PATCH")
            {
                throw new HttpRequestException("zerwane");
            }
        };
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Contains("Nie wiadomo", edit.Problem);
        Assert.Equal("Nowy opis", edit.Description);

        desk.GitHub.After = null;
        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Empty(desk.Dialogs.Questions);
        Assert.True(edit.IsSaved);
        Assert.Equal("Nowy opis", (string)issue["body"]!);
    }

    [Fact]
    public async Task Public_repository_needs_consent_for_the_text_and_secrets_are_hidden()
    {
        using var desk = new Desk(Desk.Program());
        var (_, issue, edit) = await OpenAsync(desk, "Opis");
        desk.GitHub.Repositories["ktos/repo"]["private"] = false;
        edit.Description = "Token " + Sample.Token;

        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Contains("każdy w internecie", Assert.Single(desk.Dialogs.Questions));
        Assert.Empty(desk.GitHub.Writes);

        desk.Dialogs.Answers.Enqueue("Zapisz publicznie");
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.DoesNotContain(Sample.Token, (string)issue["body"]!);
        Assert.StartsWith("Token ", (string)issue["body"]!);
        Assert.True(edit.IsSaved);
    }

    [Theory]
    [InlineData("", "Opis", "tytuł")]
    [InlineData("Tytuł", " ", "opis")]
    public async Task Empty_text_is_not_sent(string title, string description, string named)
    {
        using var desk = new Desk(Desk.Program());
        var (_, _, edit) = await OpenAsync(desk, "Coś\n\n" + Added);
        (edit.Title, edit.Description) = (title, description);
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Contains(named, edit.Problem);
        Assert.Empty(desk.GitHub.Writes);
    }

    [Fact]
    public async Task Too_long_text_is_refused_instead_of_cut()
    {
        using var desk = new Desk(Desk.Program());
        var (_, _, edit) = await OpenAsync(desk, "Opis");
        edit.Description = string.Concat(Enumerable.Repeat("dwa słowa ", 7000));
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Contains("za długi", edit.Problem);
        edit.Description = "Opis";
        edit.Title = new string('x', 257);
        await edit.SaveCommand.ExecuteAsync(null);
        Assert.Contains("za długi", edit.Problem);
        Assert.Empty(desk.GitHub.Writes);
    }

    [Fact]
    public async Task Closing_with_unsaved_changes_asks_and_windows_is_held()
    {
        using var desk = new Desk(Desk.Program());
        var held = false;
        desk.Dialogs.OnEdit = (list, edit) =>
        {
            Assert.True(edit.CanClose());
            Assert.False(list.HoldsWindows());
            edit.Title = "Nowy";
            held = list.HoldsWindows();
        };
        var (list, _, edit) = await OpenAsync(desk, "Opis");

        Assert.True(held);
        Assert.False(list.HoldsWindows()); // Okno jest już zamknięte.
        Assert.False(edit.CanClose());
        Assert.Contains("Zamknij bez zapisania", desk.Dialogs.Questions[^1]);
        desk.Dialogs.Answers.Enqueue("Zamknij bez zapisania");
        Assert.True(edit.CanClose());
    }

    [Fact]
    public async Task Deleted_issue_cannot_be_edited()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var list = desk.NewList();
        await list.StartAsync();
        list.Select(list.Rows);
        desk.GitHub.Issues.Clear();

        await list.EditCommand.ExecuteAsync(null);

        Assert.Null(desk.Dialogs.Edit);
        Assert.Contains("usunięte na GitHubie", list.Message);
        await Desk.UntilAsync(() => list.Rows.Count == 0);
    }

    [Fact]
    public async Task Deleted_while_editing_keeps_the_text()
    {
        using var desk = new Desk(Desk.Program());
        var (list, _, edit) = await OpenAsync(desk, "Opis");
        desk.GitHub.Issues.Clear();
        (edit.Description, edit.Status) = ("Długo pisany", "W trakcie");

        await edit.SaveCommand.ExecuteAsync(null);

        Assert.Contains("usunięte na GitHubie", edit.Problem);
        Assert.Equal("Długo pisany", edit.Description);
        await Desk.UntilAsync(() => list.Rows.Count == 0);
    }

    private static async Task<(IssueListViewModel List, JsonObject Issue, EditIssueViewModel Edit)> OpenAsync(Desk desk, string body, params string[] labels)
    {
        await desk.Ui;
        var issue = desk.GitHub.Add("Tytuł", body, labels);
        var list = desk.NewList();
        desk.Dialogs.EditedList = list;
        await list.StartAsync();
        list.Select(list.Rows);
        await list.EditCommand.ExecuteAsync(null);
        return (list, issue, desk.Dialogs.Edit!);
    }
}
