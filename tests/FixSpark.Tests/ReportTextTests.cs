using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class ReportTextTests
{
    private const char Joiner = '\u2060';

    [Fact]
    public void Area_and_service_get_their_labels()
    {
        Assert.Equal(["dotyczy: Interfejs", "serwis: Sklep", "model: Claude"], ReportText.Labels(Sample.Report(), false, false));
        Assert.Empty(ReportText.Labels(Sample.Report() with { Area = " ", Service = null, AiModel = "" }, false, false));
    }

    [Fact]
    public void Shared_repository_adds_the_program_label() =>
        Assert.Contains("program: Mój program", ReportText.Labels(Sample.Report(), true, false));

    [Theory]
    [InlineData(ReportKind.Bug, "bug")]
    [InlineData(ReportKind.Idea, "enhancement")]
    public void Kind_is_a_label_only_when_asked(ReportKind kind, string label)
    {
        var report = Sample.Report() with { Kind = kind };
        Assert.Contains(label, ReportText.Labels(report, false, true));
        Assert.DoesNotContain(label, ReportText.Labels(report, false, false));
    }

    [Fact]
    public void Label_fits_the_github_limit() =>
        Assert.Equal(50, ReportText.Label("dotyczy", new string('a', 80)).Length);

    [Fact]
    public void Body_shows_images_inline_and_other_files_as_links()
    {
        var body = ReportText.Body(Sample.Report(),
        [
            new("zrzut-1.png", "https://github.com/a/b/blob/x/zrzut-1.png?raw=true", true),
            new("dane (1).xlsx", "https://github.com/a/b/blob/x/dane(1).xlsx", false),
        ]);

        Assert.Contains("\n![zrzut-1.png](https://github.com/a/b/blob/x/zrzut-1.png?raw=true)\n", body);
        Assert.Contains("\n- [dane (1).xlsx](https://github.com/a/b/blob/x/dane%281%29.xlsx)\n", body);
        Assert.DoesNotContain("![dane", body);
    }

    [Fact]
    public void Body_holds_what_the_person_and_the_program_wrote()
    {
        var body = ReportText.Body(Sample.Report() with { Context = "SKU: AB-1" }, []);

        Assert.StartsWith("Kwota jest zła.\n", body);
        Assert.Contains("- <https://example.com/a>\n", body);
        Assert.Contains("```text\nSKU: AB-1\n```", body);
        Assert.Contains("Program: Mój program 1.2.3", body);
        Assert.Contains("Dotyczy: Interfejs", body);
        Assert.Contains("Serwis: Sklep", body);
        Assert.Contains("Osoba: Jan", body);
        Assert.Contains("Komputer: KOMPUTER", body);
        Assert.Contains("System: Windows 10 1607", body);
        Assert.Contains("Data: 26.12.2026 15:04", body);
        Assert.EndsWith(ReportText.Marker("abc123"), body);
        Assert.DoesNotContain('\r', body);
        Assert.Equal("<!-- zgloszenie:abc123 -->", ReportText.Marker("abc123"));
    }

    [Fact]
    public void Mentions_and_issue_numbers_do_not_notify_anyone()
    {
        var body = ReportText.Body(Sample.Report() with
        {
            Description = "@jan zobacz #12, ktos/repo#13 i https://example.com/@ola/#4)@bob oraz https://x.com@adam",
            Person = "@szef",
            Area = "#7",
        }, [new("@ala#1.txt", "https://github.com/x", false)]);

        Assert.Contains($"@{Joiner}jan zobacz #{Joiner}12, ktos/repo#{Joiner}13", body);
        Assert.Contains($"https://example.com/@ola/#4)@{Joiner}bob", body);
        Assert.Contains($"https://x.com@{Joiner}adam", body);
        Assert.Contains($"@{Joiner}szef", body);
        Assert.Contains($"#{Joiner}7", body);
        Assert.Contains($"[@{Joiner}ala#{Joiner}1.txt]", body);
    }

    [Fact]
    public void Typed_html_stays_visible_and_cannot_hide_the_rest()
    {
        var body = ReportText.Body(Sample.Report() with { Description = "List<int> <!-- &#64;jan a < b & c" }, []);

        Assert.Contains($"List<{Joiner}int> <{Joiner}!-- &{Joiner}#{Joiner}64;jan a < b & c", body);
    }

    [Fact]
    public void Open_code_block_is_closed_before_the_rest()
    {
        var body = ReportText.Body(Sample.Report() with { Description = "Tak:\n````\nkod\n```" }, []);

        Assert.Contains("````\nkod\n```\n````\n\n", body);
    }

    [Theory]
    [InlineData("- a\n  ```\n  kod", "\n  kod\n  ```\n\n")]
    [InlineData("- ```\n  kod", "\n  kod\n  ```\n\n")]
    [InlineData("10. a\n    ~~~\n    kod", "\n    kod\n    ~~~\n\n")]
    [InlineData("- a\n  ```\n  kod\n```\nb", "\n```\nb\n```\n\n")]
    [InlineData("- a\n  ```\n  kod\n  ```", "\n  kod\n  ```\n\n")]
    [InlineData("- a\n  ```\n  kod\ndalej", "\n  kod\ndalej\n\n")]
    public void Open_code_block_in_a_list_is_closed_with_its_indent(string description, string end)
    {
        var body = ReportText.Body(Sample.Report() with { Description = description, Links = [] }, []);

        Assert.EndsWith(end, body[..body.IndexOf("---", StringComparison.Ordinal)]);
        Assert.StartsWith(description, body);
    }

    [Fact]
    public void Mail_addresses_are_hidden_in_context_and_log_only()
    {
        var report = Sample.Report() with { Description = "pisz na jan@example.com", Context = "ola@example.com", Log = "ela@example.com" };

        Assert.Contains($"jan@{Joiner}example.com", ReportText.Body(report, []));
        Assert.Contains("```text\n***@***\n```", ReportText.Body(report, []));
        Assert.Equal("***@***", Assert.Single(ReportText.TextFiles(report)).Text);
    }

    [Fact]
    public void Context_cannot_leave_its_block()
    {
        var body = ReportText.Body(Sample.Report() with { Context = "a\n```\n@jan" }, []);

        Assert.Contains("````text\na\n```\n@jan\n````", body);
    }

    /// <summary>Adres trafia do przeglądarki jako parametr programu.</summary>
    [Theory]
    [InlineData("https://example.com/a b\" --x", "https://example.com/a%20b%22%20--x")]
    [InlineData(" HTTPS://Example.com ", "https://example.com/")]
    [InlineData("file:///C:/a.exe", null)]
    public void Address_to_open_has_no_spaces_or_quotes(string link, string? address) => Assert.Equal(address, ReportText.Address(link));

    [Theory]
    [InlineData("http://example.com", true)]
    [InlineData(" https://example.com/a?b=c#d ", true)]
    [InlineData("ftp://example.com", false)]
    [InlineData("file:///C:/a.txt", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("example.com", false)]
    [InlineData("", false)]
    public void Only_http_links_are_accepted(string link, bool accepted)
    {
        var report = Sample.Report() with { Links = [link] };

        Assert.Equal(accepted, ReportText.IsLink(link));
        if (accepted)
        {
            Assert.Empty(ReportText.Problems(report));
            Assert.Contains("- <http", ReportText.Body(report, []));
        }
        else
        {
            Assert.DoesNotContain("- <", ReportText.Body(report, []));
        }

        if (!accepted && link.Length > 0)
        {
            Assert.Contains(link, Assert.Single(ReportText.Problems(report)));
        }
    }

    [Fact]
    public void Missing_title_or_description_is_named()
    {
        Assert.Empty(ReportText.Problems(Sample.Report()));
        Assert.Equal(["Wpisz tytuł."], ReportText.Problems(Sample.Report() with { Title = " " }));
        Assert.Equal(["Wpisz opis."], ReportText.Problems(Sample.Report() with { Description = "\n" }));
        Assert.Equal(2, ReportText.Problems(Sample.Report() with { Title = "", Description = "" }).Count);
    }

    [Fact]
    public void Too_many_or_too_big_files_are_named()
    {
        ReportAttachment[] Files(int count, long size) =>
            [.. Enumerable.Range(1, count).Select(i => new ReportAttachment($"{i}.txt", size, false))];

        Assert.Empty(ReportText.Problems(Sample.Report() with { Attachments = Files(10, 25 * 1024 * 1024) }));
        Assert.Contains("10", Assert.Single(ReportText.Problems(Sample.Report() with { Attachments = Files(11, 1) })));
        Assert.Contains("1.txt", Assert.Single(ReportText.Problems(Sample.Report() with { Attachments = Files(1, 25 * 1024 * 1024 + 1) })));
    }

    [Fact]
    public void Too_long_context_is_cut_with_a_note()
    {
        var context = "początek " + new string('x', 100_000) + " koniec";
        var report = Sample.Report() with { Context = context };
        var body = ReportText.Body(report, []);

        Assert.Contains("początek", body);
        Assert.DoesNotContain("koniec", body);
        Assert.Contains("Skrócono. Całość jest w pliku „dane.txt”.", body);
        Assert.Equal(("dane.txt", context), Assert.Single(ReportText.TextFiles(report)));
        Assert.EndsWith(ReportText.Marker("abc123"), body);
    }

    [Fact]
    public void Log_goes_as_a_file_and_short_texts_do_not()
    {
        var files = ReportText.TextFiles(Sample.Report() with { Context = "krótkie", Log = "wiersz\nPassword=TAJNE" });

        Assert.Equal(("dziennik.txt", "wiersz\nPassword=***"), Assert.Single(files));
    }

    [Fact]
    public void Longest_report_fits_in_an_issue_and_nothing_is_lost()
    {
        var name = new string('ż', 95) + ".png";
        var report = Sample.Report() with
        {
            Description = string.Concat(Enumerable.Repeat("@a#1", 50_000)),
            Context = new string('`', 50_000),
            Links = [.. Enumerable.Range(0, 500).Select(i => $"https://example.com/{i}/" + new string('a', 200))],
            Person = new string('*', 5_000),
            ProgramName = new string('@', 5_000),
        };
        var url = "https://github.com/" + new string('a', 200) + Uri.EscapeDataString(name);
        var sent = Enumerable.Repeat(new SentAttachment(name, url, true), ReportText.MaxAttachments + 4).ToList();

        Assert.True(ReportText.Body(report, sent).Length <= ReportText.MaxBody);
        Assert.Equal(["opis.txt", "linki.txt", "dane.txt"], ReportText.TextFiles(report).Select(f => f.FileName));
        Assert.Equal(report.Description, ReportText.TextFiles(report)[0].Text);
    }

    [Fact]
    public void Secrets_do_not_reach_the_issue()
    {
        var report = Sample.Report() with
        {
            Title = $"Zły {Sample.Token}",
            Description = $"token {Sample.Token}",
            Links = ["https://example.com/?access_token=TAJNE"],
            Context = "Password=TAJNE",
        };
        var all = ReportText.Title(report) + ReportText.Body(report, []);

        Assert.DoesNotContain("ghp_", all);
        Assert.DoesNotContain("TAJNE", all);
    }

    [Fact]
    public void Title_is_one_line_within_the_github_limit()
    {
        Assert.Equal("Zła kwota #12", ReportText.Title(Sample.Report() with { Title = " Zła\r\nkwota  #12 " }));
        var title = ReportText.Title(Sample.Report() with { Title = new string('a', 255) + "😀" });
        Assert.True(title.Length <= 256);
        Assert.False(char.IsHighSurrogate(title[^2]));
    }
}
