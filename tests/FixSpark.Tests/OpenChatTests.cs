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

        File.WriteAllText(path, json.ToJsonString());

        Assert.Equal(["https://claude.ai/code", "https://chatgpt.com/codex", "", ""], store.Load().AiModels.Select(model => model.ChatLink));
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
