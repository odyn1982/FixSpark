using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Kawałek treści zgłoszenia: tekst albo zdjęcie.</summary>
public abstract record IssuePart;

/// <param name="Address">Adres http albo https, gdy to link.</param>
public sealed record IssueRun(string Text, string? Address = null, bool IsBold = false);

public sealed record IssueParagraph(IReadOnlyList<IssueRun> Runs) : IssuePart;

public sealed record IssueImage(string Name, string Address) : IssuePart;

/// <summary>
/// Dzieli treść z GitHuba na tekst, linki i zdjęcia. Niczego nie wykonuje: HTML i reszta zapisu Markdown zostają zwykłym tekstem.
/// </summary>
public static partial class IssueText
{
    // Zabezpieczenie na wypadek treści napisanej tak, żeby zatrzymać program.
    private const int Timeout = 1000;

    public static IReadOnlyList<IssuePart> Parse(string body)
    {
        var text = body.Replace("\r\n", "\n").Replace(ReportText.Joiner, "", StringComparison.Ordinal);
        try
        {
            return Split(OwnMarker().Replace(text, "").Trim('\n'));
        }
        catch (RegexMatchTimeoutException)
        {
            return [new IssueParagraph([new IssueRun(text)])];
        }
    }

    private static List<IssuePart> Split(string text)
    {
        var parts = new List<IssuePart>();
        var runs = new List<IssueRun>();
        var from = 0;
        foreach (Match match in Token().Matches(text))
        {
            var (name, address) = (match.Groups["name"], match.Groups["address"].Value);
            if (match.Groups["address"].Success && !ReportText.IsLink(address))
            {
                continue; // Zostaje tekstem, tak jak jest.
            }

            AddText(text[from..match.Index]);
            from = match.Index + match.Length;
            if (match.Groups["code"].Success)
            {
                runs.Add(new IssueRun(match.Value));
            }
            else if (match.Groups["image"].Success)
            {
                AddParagraph();
                parts.Add(new IssueImage(name.Length > 0 ? Unescape(name.Value) : "Zdjęcie", address));
            }
            else if (match.Groups["bold"].Success)
            {
                runs.Add(new IssueRun(Unescape(match.Groups["bold"].Value), IsBold: true));
            }
            else
            {
                runs.Add(new IssueRun(name.Success && name.Length > 0 ? Unescape(name.Value) : address, address));
            }
        }

        AddText(text[from..]);
        AddParagraph();
        return parts;

        void AddText(string piece)
        {
            if (piece.Length > 0)
            {
                runs.Add(new IssueRun(Unescape(piece)));
            }
        }

        // Puste wiersze wokół zdjęć robiłyby w oknie duże dziury.
        void AddParagraph()
        {
            if (runs.Count > 0)
            {
                runs[0] = runs[0] with { Text = runs[0].Text.TrimStart('\n') };
                runs[^1] = runs[^1] with { Text = runs[^1].Text.TrimEnd() };
            }

            if (runs.Exists(run => !string.IsNullOrWhiteSpace(run.Text)))
            {
                parts.Add(new IssueParagraph([.. runs.Where(run => run.Text.Length > 0)]));
            }

            runs.Clear();
        }
    }

    internal static string Unescape(string text) => Escaped().Replace(text, "$1");

    [GeneratedRegex(@"<!-- (?:zgloszenie|odpowiedz):[A-Za-z0-9-]{1,64} -->")]
    internal static partial Regex OwnMarker();

    [GeneratedRegex(@"\\([\\\[\]`])")]
    private static partial Regex Escaped();

    // Kolejność ma znaczenie: w kodzie nic nie jest linkiem, a zdjęcie wygląda jak link z wykrzyknikiem.
    [GeneratedRegex(
        @"(?<code>^ {0,3}(?<mark>`{3,}|~{3,})[\s\S]*?(?:\n {0,3}\k<mark>|\z)|`[^`\n]{1,2000}`)" +
        @"|(?<image>!)\[(?<name>(?:\\.|[^\[\]\\\n]){0,300})\]\((?<address>[^()\s]{1,2000})\)" +
        @"|(?<image><img )[^<>]{0,1000}?src=""(?<address>[^""<>\s]{1,2000})""[^<>]{0,1000}>" +
        @"|\[(?<name>(?:\\.|[^\[\]\\\n]){1,300})\]\((?<address>[^()\s]{1,2000})\)" +
        @"|<(?<address>https?://[^<>\s]{1,2000})>" +
        @"|(?<address>\bhttps?://[^\s<>()\[\]""]{1,2000}(?<![.,;:!?'*]))" +
        @"|\*\*(?<bold>[^*\n]{1,300})\*\*",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        Timeout)]
    private static partial Regex Token();
}
