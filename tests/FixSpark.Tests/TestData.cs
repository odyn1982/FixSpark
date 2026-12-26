using System.Text;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Folder na czas jednego testu.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("fixspark-test-").FullName;

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>Atrapa szyfrowania: odwraca tekst i dopisuje nazwę komputera.</summary>
internal sealed class FakeSecretBox(string computer = "A") : ISecretBox
{
    public string Protect(string text) => computer + ":" + new string([.. text.Reverse()]);

    public string? Unprotect(string text) =>
        text.StartsWith(computer + ":", StringComparison.Ordinal) ? new string([.. text[(computer.Length + 1)..].Reverse()]) : null;
}

internal static class Sample
{
    public const string Token = "ghp_testtesttesttesttesttesttesttest1234";

    public static ProgramProfile Profile(string id = "p1") => new(
        id, "Mój program", "ktos/repo", Token, ["Interfejs", "API"], ["Sklep"], true, "ktos/pliki",
        "github_pat_testtesttesttest", @"C:\Program\program.exe", @"C:\Program\dziennik.log", "Baza tylko do odczytu");

    public static Report Report(string id = "abc123") => new(
        id, "p1", "Mój program", ReportKind.Bug, "Interfejs", "Sklep", "Claude", "Zła kwota", "Kwota jest zła.",
        ["https://example.com/a"], "Jan", "KOMPUTER", "1.2.3", "Windows 10 1607",
        new DateTimeOffset(2026, 12, 26, 15, 4, 0, TimeSpan.FromHours(1)), PublicPart.None, null, null, []);

    public static AttachmentSource File(string name, string text, bool isImage = false) =>
        new(name, isImage, () => new MemoryStream(Encoding.UTF8.GetBytes(text)));

    public static AttachmentSource Unreadable(string name) =>
        new(name, false, () => throw new UnauthorizedAccessException("brak dostępu"));

    public static string Read(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
