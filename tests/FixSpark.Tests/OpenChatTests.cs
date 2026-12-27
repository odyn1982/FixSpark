using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>„Otwórz chat” w oknie promptu AI i link do chatu w ustawieniach modelu.</summary>
public sealed class OpenChatTests
{
    [Fact]
    public async Task Open_chat_copies_the_prompt_and_opens_the_link_of_the_model()
    {
        using var desk = new Desk(Desk.Program());
        var prompt = await PromptAsync(desk, "model: GPT");

        await prompt.OpenChatCommand.ExecuteAsync(null);

        Assert.Equal(prompt.Preview, desk.Clipboard.Text);
        Assert.Equal(["https://chatgpt.com/codex"], desk.Dialogs.Opened);
        Assert.False(prompt.IsError);
        Assert.Contains("Ctrl+V", prompt.Message);
        Assert.Equal("GPT", desk.Settings.Current.LastAiModel);
        Assert.True(prompt.CanClose());
    }

    [Fact]
    public async Task Chat_does_not_open_without_the_prompt_in_the_clipboard()
    {
        using var desk = new Desk(Desk.Program());
        var prompt = await PromptAsync(desk, "model: Claude");
        desk.Clipboard.Busy = true;

        await prompt.OpenChatCommand.ExecuteAsync(null);

        Assert.Empty(desk.Dialogs.Opened);
        Assert.True(prompt.IsError);
        Assert.Contains("Schowek jest zajęty", prompt.Message);
        Assert.Contains("chat", prompt.Message);
    }

    [Fact]
    public async Task Model_without_a_link_says_where_to_type_it()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Settings.UpdateAsync(config => config with { AiModels = [config.AiModels[0] with { ChatLink = "" }, config.AiModels[1], config.AiModels[1] with { Name = "X", ChatLink = "http://example.com" }] });
        var prompt = await PromptAsync(desk, "model: Claude");
        var changes = 0;
        prompt.OpenChatCommand.CanExecuteChanged += (_, _) => changes++;

        Assert.False(prompt.OpenChatCommand.CanExecute(null));
        Assert.Contains("Ustawieniach", prompt.ChatTip);
        prompt.Model = "GPT";
        Assert.True(prompt.OpenChatCommand.CanExecute(null));
        Assert.Contains("chatgpt.com", prompt.ChatTip);
        Assert.Equal(1, changes);
        prompt.Model = "X";
        Assert.False(prompt.OpenChatCommand.CanExecute(null));
        prompt.Model = ReportViewModel.None;
        Assert.False(prompt.OpenChatCommand.CanExecute(null));
        Assert.Contains("Wybierz model", prompt.ChatTip);
    }

    /// <summary>Plik z wersji 1.0 nie ma pola na link; puste pole zapisane przez osobę ma zostać puste.</summary>
    [Fact]
    public void Old_settings_get_the_default_link_by_the_name()
    {
        using var folder = new TempFolder();
        var store = new ConfigStore(folder.Path, new FakeSecretBox());
        AiModel Model(string name) => new(name, "high", [], []);
        store.Save(AppConfig.Default with { AiModels = [Model("claude opus"), Model("GPT"), Model("Inny"), Model("Claude")] });
        var path = folder.File("ustawienia.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        foreach (var model in json["AiModels"]!.AsArray().Take(3))
        {
            model!.AsObject().Remove("ChatLink");
        }

        json.AsObject().Remove("SaveAiModel");

        File.WriteAllText(path, json.ToJsonString());

        Assert.Equal(["https://claude.ai/code", "https://chatgpt.com/codex", "", ""], store.Load().AiModels.Select(model => model.ChatLink));
        Assert.True(store.Load().SaveAiModel);
        Assert.Equal(["https://claude.ai/code", "https://chatgpt.com/codex"], AppConfig.DefaultAiModels.Select(model => model.ChatLink));
    }

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("example.com")]
    [InlineData("file:///c:/x.exe")]
    [InlineData("https://ktos:haslo@example.com")]
    public async Task Only_https_links_can_be_saved(string link)
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var settings = desk.NewSettings();
        settings.Models[1].ChatLink = link;

        await settings.SaveCommand.ExecuteAsync(null);

        Assert.Contains("https://", settings.Error);
        Assert.Equal((1, settings.Models[1]), (settings.Tab, settings.SelectedModel));

        settings.Models[1].ChatLink = " https://example.com/chat ";
        settings.Models[0].ChatLink = "";
        await settings.SaveCommand.ExecuteAsync(null);
        Assert.Null(settings.Error);
        Assert.Equal(["", "https://example.com/chat"], desk.Store.Load().AiModels.Select(model => model.ChatLink));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Another_model_is_saved_with_the_issue_when_the_prompt_is_taken(bool chat)
    {
        using var desk = new Desk(Desk.Program());
        var prompt = await PromptAsync(desk, "model: Claude");
        Assert.True(prompt.SaveModel);
        prompt.Model = "GPT";

        await (chat ? prompt.OpenChatCommand : prompt.CopyCommand).ExecuteAsync(null);

        Assert.Equal(["model: GPT"], FakeGitHub.LabelsOf(desk.GitHub.Issues[0]));
        Assert.Contains("#1", prompt.Message);
        Assert.Contains("GPT", prompt.Message);
        Assert.False(prompt.IsError);

        Assert.Equal(chat, desk.Dialogs.Opened.Count == 1);

        // Ten sam model drugi raz nie wysyła niczego.
        var writes = desk.GitHub.Writes.Count();
        await prompt.CopyCommand.ExecuteAsync(null);
        Assert.Equal(writes, desk.GitHub.Writes.Count());
    }

    [Fact]
    public async Task Model_is_not_saved_when_unticked_and_the_choice_is_remembered()
    {
        using var desk = new Desk(Desk.Program());
        var prompt = await PromptAsync(desk, "model: Claude");
        (prompt.Model, prompt.SaveModel) = ("GPT", false);

        await prompt.CopyCommand.ExecuteAsync(null);

        Assert.Empty(desk.GitHub.Writes);
        Assert.False(desk.Store.Load().SaveAiModel);
        Assert.False((await PromptAsync(desk, "model: Claude")).SaveModel);
        Assert.True(AppConfig.Default.SaveAiModel);
    }

    [Fact]
    public async Task Failed_saving_of_the_model_blocks_nothing_and_is_named()
    {
        using var desk = new Desk(Desk.Program());
        var prompt = await PromptAsync(desk, "model: Claude");
        prompt.Model = "GPT";
        desk.GitHub.Before = request => request.Method == "GET" ? null : FakeGitHub.Reply(403, "Resource not accessible");

        await prompt.OpenChatCommand.ExecuteAsync(null);

        Assert.Single(desk.Dialogs.Opened);
        Assert.Equal(prompt.Preview, desk.Clipboard.Text);
        Assert.True(prompt.IsError);
        Assert.StartsWith("Skopiowane.", prompt.Message);
        Assert.Contains("Nie udało się zapisać modelu", prompt.Message);
        Assert.Contains("#1", prompt.Message);
    }

    [Fact]
    public async Task Grey_button_says_why_in_the_window()
    {
        using var desk = new Desk(Desk.Program());
        var prompt = await PromptAsync(desk, "model: Claude");
        Assert.Null(prompt.ChatProblem);
        var changed = new List<string?>();
        prompt.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        prompt.Model = ReportViewModel.None;

        Assert.Contains("Wybierz model", prompt.ChatProblem);
        Assert.Contains(nameof(prompt.ChatProblem), changed);
        Assert.EndsWith("przy zgłoszeniu", prompt.SaveModelText);
    }

    [Fact]
    public async Task Saving_the_model_names_many_issues()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.GitHub.Add("b");
        var list = desk.NewList();
        await list.StartAsync();
        list.Select(list.Rows);
        await list.PromptCommand.ExecuteAsync(null);
        Assert.EndsWith("przy tych zgłoszeniach (2)", desk.Dialogs.Prompt!.SaveModelText);
    }

    /// <summary>Okno promptu jest już zamknięte, więc nieudany zapis musi być widać na liście.</summary>
    [Fact]
    public async Task Saving_that_outlives_the_window_ends_in_the_list()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a", labels: ["model: Claude"]);
        var list = desk.NewList();
        await list.StartAsync();
        list.Select(list.Rows);
        var answer = new TaskCompletionSource();
        Task copying = Task.CompletedTask;
        desk.Dialogs.OnPrompt = prompt =>
        {
            prompt.Model = "GPT";
            desk.GitHub.Before = request =>
            {
                if (request.Method != "GET")
                {
                    answer.Task.Wait();
                    return FakeGitHub.Reply(403, "Resource not accessible");
                }

                return null;
            };
            copying = prompt.CopyCommand.ExecuteAsync(null);
        };

        await list.PromptCommand.ExecuteAsync(null);
        desk.Time.Endless.Add(TimeSpan.FromSeconds(10));
        var closing = list.CloseAsync();
        await Task.Delay(50);
        Assert.False(closing.IsCompleted);
        answer.SetResult();

        Assert.False(await closing);
        await copying;
        Assert.True(list.IsError);
        Assert.Contains("Nie udało się zapisać modelu", list.Message);
        Assert.Contains("#1", list.Message);
        Assert.True(await list.CloseAsync());
    }

    private static async Task<AiPromptViewModel> PromptAsync(Desk desk, string label)
    {
        await desk.Ui;
        desk.GitHub.Add("a", labels: [label]);
        var list = desk.NewList();
        await list.StartAsync();
        list.Select(list.Rows);
        await list.PromptCommand.ExecuteAsync(null);
        return desk.Dialogs.Prompt!;
    }
}
