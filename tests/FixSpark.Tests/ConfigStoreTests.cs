using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static AppConfig Config(params ProgramProfile[] programs) =>
        new("Jan", programs, AppConfig.DefaultAiModels, "własne {numer}", null, "p1");

    [Fact]
    public void Settings_come_back_after_a_restart()
    {
        new ConfigStore(_folder.Path, new FakeSecretBox()).Save(Config(Sample.Profile()));

        var store = new ConfigStore(_folder.Path, new FakeSecretBox());
        var config = store.Load();

        Assert.Null(store.Problem);
        Assert.Equivalent(Config(Sample.Profile()), config, strict: true);
    }

    [Fact]
    public void First_start_gives_the_default_models_and_no_programs()
    {
        var store = new ConfigStore(Path.Combine(_folder.Path, "nowy"), new FakeSecretBox());
        var config = store.Load();

        Assert.Null(store.Problem);
        Assert.Empty(config.Programs);
        Assert.Null(config.BugPrompt);
        Assert.Null(config.IdeaPrompt);
        Assert.Equal(["Claude", "GPT"], config.AiModels.Select(m => m.Name));
        Assert.All(config.AiModels, m => Assert.Equal("high", m.Thinking));
        Assert.Equal(["systematic-debugging", "test-driven-development", "verification-before-completion", "requesting-code-review"],
            config.AiModels[0].BugSkills);
        Assert.Equal(["brainstorming", "writing-plans", "test-driven-development", "verification-before-completion", "requesting-code-review"],
            config.AiModels[0].IdeaSkills);
    }

    [Fact]
    public void Tokens_are_encrypted_on_disk()
    {
        new ConfigStore(_folder.Path, new FakeSecretBox()).Save(Config(Sample.Profile()));

        var files = Directory.GetFiles(_folder.Path);
        var text = File.ReadAllText(Assert.Single(files));
        Assert.DoesNotContain("ghp_test", text);
        Assert.DoesNotContain("github_pat_", text);
        Assert.Contains("ktos/repo", text);
    }

    [Fact]
    public void Token_that_cannot_be_decrypted_is_missing_not_an_error()
    {
        new ConfigStore(_folder.Path, new FakeSecretBox("A")).Save(Config(Sample.Profile()));

        var store = new ConfigStore(_folder.Path, new FakeSecretBox("B"));
        var program = Assert.Single(store.Load().Programs);

        Assert.Null(store.Problem);
        Assert.Null(program.IssuesToken);
        Assert.Null(program.FilesToken);
        Assert.Equal("ktos/repo", program.IssuesRepository);
    }

    [Fact]
    public void Token_from_another_computer_stays_until_a_new_one_is_typed()
    {
        new ConfigStore(_folder.Path, new FakeSecretBox("A")).Save(Config(Sample.Profile()));
        var store = new ConfigStore(_folder.Path, new FakeSecretBox("B"));
        var config = store.Load();
        store.Save(config with { Person = "Ola" });

        var back = new ConfigStore(_folder.Path, new FakeSecretBox("A")).Load();
        Assert.Equal("Ola", back.Person);
        Assert.Equal(Sample.Token, back.Programs[0].IssuesToken);

        store.Save(config with { Programs = [config.Programs[0] with { IssuesToken = "ghp_testnowy" }] });
        store.Save(config);
        Assert.Null(new ConfigStore(_folder.Path, new FakeSecretBox("A")).Load().Programs[0].IssuesToken);
        Assert.Null(new ConfigStore(_folder.Path, new FakeSecretBox("B")).Load().Programs[0].IssuesToken);
        Assert.Equal("github_pat_testtesttesttest", new ConfigStore(_folder.Path, new FakeSecretBox("A")).Load().Programs[0].FilesToken);
    }

    [Theory]
    [InlineData("{ \"Person\": \"Jan\", ")]
    [InlineData("null")]
    [InlineData("")]
    public void Broken_config_is_kept_aside_and_reported(string content)
    {
        File.WriteAllText(_folder.File("ustawienia.json"), content);
        var store = new ConfigStore(_folder.Path, new FakeSecretBox());

        var config = store.Load();

        Assert.Empty(config.Programs);
        var aside = Assert.Single(Directory.GetFiles(_folder.Path));
        Assert.StartsWith("ustawienia-uszkodzone-", Path.GetFileName(aside));
        Assert.Equal(content, File.ReadAllText(aside));
        Assert.Contains(Path.GetFileName(aside), store.Problem);
        store.Load();
        Assert.Null(store.Problem);
    }

    [Fact]
    public void Settings_with_missing_fields_are_still_read()
    {
        File.WriteAllText(_folder.File("ustawienia.json"),
            """{ "Programs": [ { "Name": "Mój program", "IssuesRepository": "ktos/repo", "Areas": [null, "API"] }, null ] }""");
        var store = new ConfigStore(_folder.Path, new FakeSecretBox());

        var program = Assert.Single(store.Load().Programs);

        Assert.Null(store.Problem);
        Assert.NotEmpty(program.Id);
        Assert.Equal(["API"], program.Areas);
        Assert.Empty(program.Services);
    }

    [Fact]
    public void Failed_save_leaves_the_older_settings()
    {
        var store = new ConfigStore(_folder.Path, new FakeSecretBox());
        store.Save(Config(Sample.Profile()));

        Assert.Throws<InvalidOperationException>(() =>
            new ConfigStore(_folder.Path, new BrokenBox()).Save(Config(Sample.Profile("inny"))));

        Assert.Equal("p1", Assert.Single(store.Load().Programs).Id);
        Assert.Single(Directory.GetFiles(_folder.Path));
    }

    private sealed class BrokenBox : ISecretBox
    {
        public string Protect(string text) => throw new InvalidOperationException();

        public string? Unprotect(string text) => null;
    }

    [Theory]
    [InlineData("ktos/repo", "ktos/repo")]
    [InlineData("  ktos/moje.repo_1-a  ", "ktos/moje.repo_1-a")]
    [InlineData("https://github.com/a/b", "a/b")]
    [InlineData("https://github.com/a/b/", "a/b")]
    [InlineData("https://github.com/a/b.git", "a/b")]
    [InlineData("http://www.github.com/a/b/issues?q=x#y", "a/b")]
    [InlineData("github.com/a/b", "a/b")]
    [InlineData("a/b/c", null)]
    [InlineData("repo", null)]
    [InlineData("/repo", null)]
    [InlineData("ktos/", null)]
    [InlineData("ktos/..", null)]
    [InlineData("kto ś/repo", null)]
    [InlineData("-ktos/repo", null)]
    [InlineData("https://example.com/a/b", null)]
    [InlineData("https://github.com/a", null)]
    [InlineData("https://github.com.example.com/a/b", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Repository_must_be_owner_slash_name(string? text, string? expected) =>
        Assert.Equal(expected, ProgramProfile.ParseRepository(text));

    [Fact]
    public void Profile_as_text_has_no_tokens() => Assert.DoesNotContain("test", Sample.Profile().ToString());

    [Fact]
    public void Default_prompts_have_both_ways_of_starting_an_idea()
    {
        Assert.StartsWith("# Zadanie\nPopraw błąd ze zgłoszenia #{numer}", DefaultPrompts.Bug);
        Assert.Contains("Zacznij od burzy mózgów", DefaultPrompts.Idea);
        Assert.DoesNotContain("brainstorming", DefaultPrompts.IdeaWithoutBrainstorm);
        Assert.Contains("2. Opisz krótko, jak zrobisz tę funkcję.", DefaultPrompts.IdeaWithoutBrainstorm);
        Assert.Contains("3. Zaczekaj na moją zgodę.", DefaultPrompts.IdeaWithoutBrainstorm);
        foreach (var prompt in new[] { DefaultPrompts.Idea, DefaultPrompts.IdeaWithoutBrainstorm })
        {
            Assert.Contains("- Zmień tylko to, czego wymaga ten pomysł. Inne zauważone", prompt);
            Assert.Contains("\n1. Co powstało i jak działa.\n", prompt);
            Assert.DoesNotContain("ten błąd", prompt);
            Assert.DoesNotContain("przyczyną", prompt);
        }

        foreach (var prompt in new[] { DefaultPrompts.Bug, DefaultPrompts.Idea, DefaultPrompts.IdeaWithoutBrainstorm })
        {
            Assert.DoesNotContain('\r', prompt);
            Assert.Contains("{zasady_programu}", prompt);
            Assert.Contains("\nLink: {link}\n", prompt);
            Assert.EndsWith("</zgloszenie-{znacznik}>", prompt);
        }
    }
}
