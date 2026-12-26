using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Treść zgłoszenia wraca z GitHuba i trzeba w niej odróżnić to, co napisała osoba, od tego, co dopisał program.</summary>
public sealed class IssueBodyTests
{
    [Theory]
    [InlineData("Kwota jest zła.")]
    [InlineData("Dwa wiersze\n\n**Zdjęcia** są niżej\n\n---\nRodzaj: mój własny")]
    [InlineData("@ktos zobacz #12 i <b>")]
    public void Own_text_is_separated_from_what_the_program_added(string description)
    {
        var report = Sample.Report() with { Description = description, Context = "Kwota: 5\n```\ndalej", Links = ["https://example.com/a", "https://example.com/b"] };
        var body = ReportText.Body(report, [new("a [1].png", "https://github.com/a.png", true), new("b.png", "https://github.com/b.png", true), new("c.txt", "https://github.com/c.txt", false)]);

        var parts = IssueBody.Read(body);

        Assert.True(parts.IsOurs);
        Assert.Equal(description, parts.Description.Replace(ReportText.Joiner, ""));
        Assert.Equal(body, parts.Description + parts.Rest);
        Assert.StartsWith("\n\n**Linki**\n- <https://example.com/a>", parts.Rest);
        Assert.Equal("Jan", parts.Person);
    }

    [Fact]
    public void Shortened_parts_are_not_the_text_of_the_person()
    {
        var report = Sample.Report() with
        {
            Description = new string('a', 30_000), Context = new string('b', 9_000), Links = [.. Enumerable.Range(0, 200).Select(i => $"https://example.com/{i}/{new string('c', 40)}")],
        };
        var body = ReportText.Body(report, []);

        var parts = IssueBody.Read(body);

        Assert.Equal(new string('a', 28_000), parts.Description);
        Assert.StartsWith("\n\n*Skrócono. Całość jest w pliku „opis.txt”.*\n\n**Linki**", parts.Rest);
    }

    [Fact]
    public void Body_edited_on_GitHub_keeps_every_letter()
    {
        var body = ReportText.Body(Sample.Report() with { Links = [] }, []).Replace("\n\n---", "\n\nDopisane na GitHubie.\n\n---").Replace("\n", "\r\n");

        var parts = IssueBody.Read(body);

        Assert.True(parts.IsOurs);
        Assert.EndsWith("Dopisane na GitHubie.", parts.Description);
        Assert.Equal(body.Replace("\r\n", "\n"), parts.Description + parts.Rest);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Zwykła treść\n\n---\nOsoba: Ola")]
    [InlineData("<!-- zgloszenie:abc -->")]
    [InlineData("---\nRodzaj: Błąd\nOsoba: Ola\n\n<!-- zgloszenie:abc -->\n\nCoś po znaczniku")]
    public void Other_body_is_all_editable(string body)
    {
        var parts = IssueBody.Read(body);

        Assert.False(parts.IsOurs);
        Assert.Equal((body, "", null), (parts.Description, parts.Rest, parts.Person));
    }

    [Fact]
    public void Emptied_description_can_be_read_again()
    {
        var parts = IssueBody.Read("\n\n---\nRodzaj: Błąd\nProgram: Mój program\nOsoba: Ola \\[x\\]\nData: 26.12.2026 15:04\n\n<!-- zgloszenie:abc -->");

        Assert.Equal(("", "Ola [x]"), (parts.Description, parts.Person));
    }

    [Theory]
    [InlineData("- [a](b)\n")]
    [InlineData("```\n")]
    [InlineData("\n\n")]
    [InlineData("**Dane z programu**\n```text\n")]
    [InlineData("\n---\nRodzaj: a")]
    public void Long_body_is_read_quickly(string piece)
    {
        var body = string.Concat(Enumerable.Repeat(piece, 65_000 / piece.Length)) + "\n\n<!-- zgloszenie:abc -->";
        var before = Environment.CpuUsage.UserTime;

        IssueBody.Read(body);

        Assert.True(Environment.CpuUsage.UserTime - before < TimeSpan.FromSeconds(5));
    }
}
