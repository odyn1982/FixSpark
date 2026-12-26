using System.IO.Compression;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class ReportFileTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string Target => _folder.File("zgłoszenie.zip");

    private Dictionary<string, string> Read()
    {
        using var zip = ZipFile.OpenRead(Target);
        return zip.Entries.ToDictionary(e => e.FullName, e => Sample.Read(e.Open()));
    }

    [Fact]
    public async Task Saved_zip_holds_the_page_the_text_and_the_files()
    {
        await ReportFile.WriteAsync(Target, Sample.Report() with { Context = "SKU: AB-1 ola@example.com", Log = "Password=TAJNE" },
            [Sample.File("zrzut 1.png", "obraz", true), Sample.File("dane.xlsx", "arkusz")], default);

        var entries = Read();

        Assert.Equal(["pliki/dane.xlsx", "pliki/dziennik.txt", "pliki/zrzut 1.png", "zgloszenie.html", "zgloszenie.md"],
            entries.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("arkusz", entries["pliki/dane.xlsx"]);
        Assert.Equal("Password=***", entries["pliki/dziennik.txt"]);
        Assert.StartsWith("# Zła kwota\n\nKwota jest zła.", entries["zgloszenie.md"]);
        Assert.Contains("![zrzut 1.png](pliki/zrzut%201.png)", entries["zgloszenie.md"]);
        var page = entries["zgloszenie.html"];
        Assert.Contains("data:image/png;base64," + Convert.ToBase64String("obraz"u8), page);
        Assert.Contains("href=\"pliki/dane.xlsx\"", page);
        Assert.Contains("Kwota jest zła.", page);
        Assert.Contains("SKU: AB-1 ***@***", page);
        Assert.Contains("Mój program 1.2.3", page);
        Assert.Single(Directory.GetFiles(_folder.Path));
    }

    [Fact]
    public async Task Saved_page_escapes_what_the_person_typed()
    {
        const string Bad = "<script>alert('x')</script>\"&";
        await ReportFile.WriteAsync(Target, Sample.Report() with
        {
            Title = Bad,
            Description = Bad,
            Context = Bad,
            Person = Bad,
            ProgramName = Bad,
            Links = ["https://example.com/\"><script>", "javascript:alert(1)"],
        }, [Sample.File("a\"'&.png", "x", true), Sample.File("b'&.txt", "x")], default);

        var page = Read()["zgloszenie.html"];

        Assert.DoesNotContain("<script", page);
        Assert.DoesNotContain("javascript:", page);
        Assert.Contains("&lt;script&gt;", page);
    }

    [Fact]
    public async Task Failed_or_cancelled_save_leaves_the_older_file_untouched()
    {
        File.WriteAllText(Target, "stary");

        await Assert.ThrowsAsync<AttachmentUnreadableException>(() =>
            ReportFile.WriteAsync(Target, Sample.Report(), [Sample.File("a.txt", "a"), Sample.Unreadable("b.txt")], default));
        using var cancel = new CancellationTokenSource();
        var cancelling = new AttachmentSource("a.txt", false, () =>
        {
            cancel.Cancel();
            return new MemoryStream([1]);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReportFile.WriteAsync(Target, Sample.Report(), [cancelling], cancel.Token));

        Assert.Equal("stary", File.ReadAllText(Assert.Single(Directory.GetFiles(_folder.Path))));

        await ReportFile.WriteAsync(Target, Sample.Report(), [], default);
        Assert.Contains("zgloszenie.md", Read().Keys);
    }

    [Theory]
    [InlineData("Zła kwota", "Mój program - Zła kwota - 2026-12-26 1504.zip")]
    [InlineData("a/b\\c: \"d\" <e>|f?*\r\ng", "Mój program - a_b_c_ _d_ _e__f__ g - 2026-12-26 1504.zip")]
    [InlineData("  ", "Mój program - zgłoszenie - 2026-12-26 1504.zip")]
    [InlineData("koniec...", "Mój program - koniec - 2026-12-26 1504.zip")]
    public void Title_with_forbidden_characters_gives_a_valid_file_name(string title, string expected) =>
        Assert.Equal(expected, ReportFile.DefaultName(Sample.Report() with { Title = title }));

    [Fact]
    public void Long_title_gives_a_short_file_name() =>
        Assert.True(ReportFile.DefaultName(Sample.Report() with { Title = new string('ż', 256) }).Length <= 120);
}
