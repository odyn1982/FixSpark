using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Treść Issue rozłożona na to, co napisała osoba, i to, co dopisał FixSpark; odwrotność <see cref="ReportText.Body"/>.</summary>
/// <param name="Description">Część osoby. Gdy treść nie ma budowy FixSparka, jest tu cała.</param>
/// <param name="Rest">Zdjęcia, pliki, linki, dane, stopka i znacznik, razem z odstępem przed nimi. Z opisem daje całą treść.</param>
/// <param name="Person">Imię osoby zgłaszającej ze stopki; null, gdy go nie ma.</param>
internal sealed partial record IssueBody(string Description, string Rest, string? Person)
{
    private const int Timeout = 1000;

    public bool IsOurs => Rest.Length > 0;

    public static IssueBody Read(string body)
    {
        var text = body.Replace("\r\n", "\n", StringComparison.Ordinal);
        try
        {
            if (text.Contains("<!-- zgloszenie:", StringComparison.Ordinal) && Added().Match(text) is { Success: true } added)
            {
                var person = added.Groups["person"] is { Success: true } name ? IssueText.Unescape(name.Value.Replace(ReportText.Joiner, "", StringComparison.Ordinal)).Trim() : "";
                return new IssueBody(text[..added.Index], text[added.Index..], person.Length == 0 ? null : person);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Treść napisana tak, żeby zatrzymać program: nic nie jest nasze.
        }

        return new IssueBody(text, "", null);
    }

    /// <summary>
    /// Treść z nowym opisem. Wiersze, których osoba nie zmieniła, zostają dokładnie takie jak na GitHubie, więc obrazy i wzmianki
    /// wpisane tam ręcznie działają dalej. Nowe wiersze mają te same zabezpieczenia co nowe zgłoszenie.
    /// </summary>
    public string With(string description)
    {
        var known = Description.Split('\n').GroupBy(GitHubIssues.Clean, StringComparer.Ordinal).ToDictionary(group => group.Key, group => new Queue<string>(group), StringComparer.Ordinal);
        var lines = ReportText.Lines(SecretRedactor.Text(ReportText.Lines(description))).TrimEnd('\n').Split('\n').Select(line =>
            known.TryGetValue(line, out var originals) && originals.TryDequeue(out var original) ? original : ReportText.BreakLongRuns(ReportText.Quiet(line)));
        var text = string.Join('\n', lines);
        return Rest.Length == 0 ? text : text + ReportText.ClosingFence(text) + (Rest.StartsWith('\n') ? "" : "\n\n") + Rest;
    }

    /// <summary>Opis był za długi: w zgłoszeniu jest jego początek, a całość w pliku.</summary>
    public bool IsCut => Rest.TrimStart('\n').StartsWith("*Skrócono. Całość jest w pliku „opis.txt”.*", StringComparison.Ordinal);

    // Czytane od końca, bo tylko koniec jest na pewno nasz, a osoba mogła wpisać w opisie cokolwiek. Kolejność części jest w ReportText.Body.
    [GeneratedRegex(
        @"(?:(?:^|\n\n)\*Skrócono\. Całość jest w pliku „opis\.txt”\.\*)?" +
        @"(?:(?:^|\n\n)\*\*Linki\*\*(?:\n- <[^\n]*>)*)?" +
        @"(?:(?:^|\n\n)\*Skrócono\. Całość jest w pliku „linki\.txt”\.\*)?" +
        @"(?:(?:^|\n\n)\*\*Zdjęcia\*\*(?:\n\n!\[[^\n]*\]\([^\n]*\))+)?" +
        @"(?:(?:^|\n\n)\*\*Pliki\*\*(?:\n- \[[^\n]*\]\([^\n]*\))+)?" +
        @"(?:(?:^|\n\n)\*\*Dane z programu\*\*\n\k<fence>text\n[\s\S]*?\n(?<fence>`{3,}))?" +
        @"(?:(?:^|\n\n)\*Skrócono\. Całość jest w pliku „dane\.txt”\.\*)?" +
        @"(?:^|\n\n)---\nRodzaj: [^\n]*(?:\n(?:Osoba: (?<person>[^\n]*)|(?:Program|Dotyczy|Serwis|Komputer|System|Data): [^\n]*))+" +
        @"\n\n<!-- zgloszenie:[A-Za-z0-9-]{1,64} -->\s*$",
        RegexOptions.RightToLeft | RegexOptions.CultureInvariant,
        Timeout)]
    private static partial Regex Added();
}
