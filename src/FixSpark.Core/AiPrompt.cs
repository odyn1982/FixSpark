using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Wybór osoby w oknie „Prompt AI”.</summary>
/// <param name="Brainstorm">Czy zacząć od burzy mózgów; dotyczy tylko pomysłu i wybiera szablon w <see cref="AiPrompt.Template"/>.</param>
/// <param name="Extra">Dopisek osoby.</param>
public sealed record AiPromptOptions(string? Model, string? Thinking, IReadOnlyList<string> Skills, bool Brainstorm, string? Extra);

/// <summary>Zgłoszenia z już wyczyszczonymi tekstami; z <see cref="AiPrompt.Prepare"/>.</summary>
public sealed class AiPromptIssues
{
    internal AiPromptIssues(
        ProgramProfile program, IReadOnlyList<(IssueItem Issue, IReadOnlyList<string> Comments)> issues, IReadOnlyList<Dictionary<string, string>> data) =>
        (Program, Issues, Data) = (program, issues, data);

    internal ProgramProfile Program { get; }

    internal IReadOnlyList<(IssueItem Issue, IReadOnlyList<string> Comments)> Issues { get; }

    /// <summary>Wartości nazw z {nawiasów} dla każdego zgłoszenia.</summary>
    internal IReadOnlyList<Dictionary<string, string>> Data { get; }
}

/// <summary>
/// Składa prompt AI z szablonu i zgłoszeń. Treść zgłoszenia może napisać każdy, dlatego jest oddzielona
/// losowym znacznikiem, nie może go zamknąć, a nazwy w {nawiasach} wpisane w zgłoszeniu nie są podstawiane.
/// </summary>
public static partial class AiPrompt
{
    private const string BlockStart = "<zgloszenie-{znacznik}>";
    private const string BlockEnd = "</zgloszenie-{znacznik}>";
    private const string Heading = "## ";

    private static readonly HashSet<string> Known =
    [
        "numer", "numery", "repozytorium", "link", "model", "myslenie", "skille", "zasady_programu", "znacznik",
        "tytul", "program", "wersja", "obszar", "serwis", "opis", "odpowiedzi", "pliki",
    ];

    /// <summary>
    /// Czy zacząć od projektu i zgody. Dotyczy pomysłów i zadań; gdy wśród kilku zgłoszeń jest choć jedno takie, dotyczy wszystkich.
    /// </summary>
    public static bool IsIdea(IEnumerable<IssueItem> issues) => issues.Any(issue => issue.Kind is IssueKinds.Idea or IssueKinds.Task);

    /// <summary>Szablon z ustawień albo domyślny.</summary>
    public static string Template(AppConfig config, bool isIdea, bool brainstorm)
    {
        var own = isIdea ? config.IdeaPrompt : config.BugPrompt;
        var standard = !isIdea ? DefaultPrompts.Bug : brainstorm ? DefaultPrompts.Idea : DefaultPrompts.IdeaWithoutBrainstorm;
        if (string.IsNullOrWhiteSpace(own))
        {
            return Lines(standard);
        }

        own = Lines(own);
        if (!isIdea || brainstorm)
        {
            return own;
        }

        // Własny szablon, w którym punkty o burzy mózgów zostały bez zmian.
        var (with, without) = (Steps(DefaultPrompts.Idea), Steps(DefaultPrompts.IdeaWithoutBrainstorm));
        if (own.Contains(with, StringComparison.Ordinal))
        {
            return own.Replace(with, without, StringComparison.Ordinal);
        }

        var lines = own.Split('\n').ToList();
        Insert(lines, BeforeIssue(lines), "Bez burzy mózgów",
            "Pomysł jest już dokładnie opisany, więc nie rób burzy mózgów. Opisz krótko, jak zrobisz tę funkcję. Jeśli zmienia się wygląd, pokaż szkic okna. Zaczekaj na moją zgodę. Przed nią nie zmieniaj kodu.");
        return string.Join('\n', lines);

        // Od drugiego punktu do pustego wiersza przed „Granice”.
        static string Steps(string template)
        {
            template = Lines(template);
            var start = template.IndexOf("\n2. ", StringComparison.Ordinal);
            return template[start..template.IndexOf("\n\n", start, StringComparison.Ordinal)];
        }
    }

    /// <summary>Nazwy w {nawiasach}, których FixSpark nie zna. Zostają w prompcie bez zmian.</summary>
    public static IReadOnlyList<string> UnknownPlaceholders(string template) =>
        [.. Placeholder().Matches(template).Where(match => !Known.Contains(match.Groups["name"].Value)).Select(match => match.Value.Trim()).Distinct()];

    /// <summary>
    /// Czyści teksty zgłoszeń. To trwa najdłużej i nie zależy od wyborów osoby, więc wystarczy raz na całe okno.
    /// </summary>
    /// <param name="program">Program wszystkich zgłoszeń.</param>
    /// <param name="issues">Zgłoszenia z odpowiedziami, każda razem z autorem i datą.</param>
    /// <param name="cancellationToken">Przerywa między tekstami, bo długich może być wiele.</param>
    public static AiPromptIssues Prepare(
        ProgramProfile program, IReadOnlyList<(IssueItem Issue, IReadOnlyList<string> Comments)> issues, CancellationToken cancellationToken = default) =>
        new(program, issues, [.. issues.Select(issue => Data(program, issue.Issue, issue.Comments, cancellationToken))]);

    /// <inheritdoc cref="Text(string, AiPromptIssues, AiPromptOptions)" />
    public static string Text(
        string template, ProgramProfile program, AiPromptOptions options, IReadOnlyList<(IssueItem Issue, IReadOnlyList<string> Comments)> issues) =>
        Text(template, Prepare(program, issues), options);

    /// <param name="template">Z <see cref="Template"/>.</param>
    /// <param name="prepared">Z <see cref="Prepare"/>.</param>
    public static string Text(string template, AiPromptIssues prepared, AiPromptOptions options, CancellationToken cancellationToken = default)
    {
        var (program, issues, data) = (prepared.Program, prepared.Issues, prepared.Data);
        var lines = Lines(template).Split('\n').ToList();
        if (issues.Count > 1)
        {
            StartWithMany(lines, IsIdea(issues.Select(issue => issue.Issue)));
        }

        var common = Common(program, options, issues);
        var output = new Writer(name => common.GetValueOrDefault(name) ?? Outside(name));
        var extraAt = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var end = lines[i].Trim() == BlockStart ? lines.FindIndex(i, line => line.Trim() == BlockEnd) : -1;
            if (end < 0)
            {
                output.Fill(lines[i]);
                continue;
            }

            extraAt = extraAt < 0 ? output.Lines.FindLastIndex(line => line.StartsWith(Heading, StringComparison.Ordinal)) : extraAt;
            foreach (var values in data)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (values != data[0])
                {
                    output.Lines.Add("");
                }

                var marker = Marker(values);
                var block = new Writer(name => name == "znacznik" ? marker : values.GetValueOrDefault(name) ?? common.GetValueOrDefault(name));
                lines[(i + 1)..end].ForEach(block.Fill);
                output.Lines.Add($"<zgloszenie-{marker}>");
                output.Lines.Add(string.Join('\n', block.Lines).Trim('\n'));
                output.Lines.Add($"</zgloszenie-{marker}>");
            }

            i = end;
        }

        if (output.DropEmptySection())
        {
            while (output.Lines is [.., ""])
            {
                output.Lines.RemoveAt(output.Lines.Count - 1);
            }
        }

        if (!string.IsNullOrWhiteSpace(options.Extra))
        {
            Insert(output.Lines, extraAt, "Dodatkowo", SecretRedactor.Text(Lines(options.Extra.Trim())));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return HideTokens(string.Join('\n', output.Lines), program);

        // Dane użyte poza oddzielonym blokiem, np. we własnym szablonie. Długie teksty dostają wtedy własne oddzielenie.
        string? Outside(string name)
        {
            if (name == "znacznik")
            {
                return NewMarker();
            }

            if (!Known.Contains(name))
            {
                return null;
            }

            var found = data.Where(values => values[name].Length > 0);
            return name is "opis" or "odpowiedzi" or "pliki"
                ? string.Join("\n\n", found.Select(values => Marker(values) is var marker ? $"<zgloszenie-{marker}>\n{values[name]}\n</zgloszenie-{marker}>" : ""))
                : string.Join(", ", found.Select(values => values[name]).Distinct());
        }
    }

    /// <summary>Usuwa tokeny programu i inne klucze; ostatnie sprawdzenie przed skopiowaniem.</summary>
    internal static string HideTokens(string text, ProgramProfile program)
    {
        foreach (var token in new[] { program.IssuesToken?.Trim(), program.FilesToken?.Trim() })
        {
            if (!string.IsNullOrEmpty(token))
            {
                text = text.Replace(token, "***", StringComparison.Ordinal);
            }
        }

        return SecretRedactor.Tokens(text);
    }

    private static Dictionary<string, string> Common(
        ProgramProfile program, AiPromptOptions options, IReadOnlyList<(IssueItem Issue, IReadOnlyList<string> Comments)> issues) => new()
        {
            ["numer"] = string.Join(", #", issues.Select(issue => issue.Issue.Number)),
            ["numery"] = string.Join(", ", issues.Select(issue => $"#{issue.Issue.Number}")),
            ["repozytorium"] = string.Join(", ", issues.Select(issue => issue.Issue.Repository).Distinct()),
            ["link"] = string.Join(", ", issues.Select(issue => issue.Issue.Url)),
            ["model"] = ReportText.OneLine(options.Model ?? ""),
            ["myslenie"] = ReportText.OneLine(options.Thinking ?? ""),
            ["skille"] = string.Join(", ", options.Skills.Select(ReportText.OneLine).Where(skill => skill.Length > 0)),
            ["zasady_programu"] = string.Join('\n', Lines(SecretRedactor.Text(program.AiRules ?? ""))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(rule => rule.StartsWith("- ", StringComparison.Ordinal) ? rule : "- " + rule)),
        };

    private static Dictionary<string, string> Data(ProgramProfile program, IssueItem issue, IReadOnlyList<string> comments, CancellationToken cancellationToken)
    {
        var body = Clean(issue.Body);
        return new()
        {
            ["tytul"] = ReportText.OneLine(Clean(issue.Title)),
            ["program"] = ReportText.OneLine(program.Name),
            ["wersja"] = Version(body, program.Name),
            ["obszar"] = ReportText.OneLine(Clean(issue.Area ?? "")),
            ["serwis"] = ReportText.OneLine(Clean(issue.Service ?? "")),
            ["opis"] = body.Trim('\n'),
            ["odpowiedzi"] = string.Join("\n\n", comments.Select(comment => Clean(comment).Trim('\n'))),
            ["pliki"] = string.Join('\n', comments.Prepend(issue.Body).SelectMany(Files).DistinctBy(file => file.Address)
                .Select(file => $"- {ReportText.OneLine(Clean(file.Name))}: {Clean(file.Address)}")),
        };

        string Clean(string text)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return AiPrompt.Clean(text);
        }
    }

    /// <summary>Wersja z danych, które FixSpark dopisuje na końcu zgłoszenia.</summary>
    private static string Version(string body, string program)
    {
        var details = body.LastIndexOf("\n---\n", StringComparison.Ordinal);
        var row = details < 0 ? null : body[details..].Split('\n').FirstOrDefault(line => line.StartsWith($"Program: {program} ", StringComparison.Ordinal));
        return row is null ? "" : ReportText.Cut(ReportText.OneLine(row[$"Program: {program} ".Length..]), 50);
    }

    /// <summary>Zdjęcia oraz linki do plików na GitHubie.</summary>
    private static IEnumerable<(string Name, string Address)> Files(string text) =>
        IssueText.Parse(text).SelectMany(part => part switch
        {
            IssueImage image => [(image.Name, image.Address)],
            IssueParagraph paragraph => paragraph.Runs
                .Where(run => run.Address is { } address
                    && (GitHubIssues.FindFile(address) is not null || (GitHubIssues.IsGitHub(address) && address.Contains("/user-attachments/", StringComparison.Ordinal))))
                .Select(run => (run.Text, run.Address!)),
            _ => Enumerable.Empty<(string, string)>(),
        });

    /// <summary>Tekst ze zgłoszenia bez sekretów, bez znaków, których nie widać, i bez czegokolwiek, co wygląda jak nasze oddzielenie.</summary>
    private static string Clean(string text)
    {
        text = Invisible().Replace(Lines(IssueText.OwnMarker().Replace(text, "")), "");
        return FenceStart().Replace(SecretRedactor.Text(text), "‹");
    }

    private static string Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string NewMarker() => RandomNumberGenerator.GetHexString(12, lowercase: true);

    private static string Marker(Dictionary<string, string> values)
    {
        while (true)
        {
            var marker = NewMarker();
            if (values.Values.All(value => !value.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            {
                return marker;
            }
        }
    }

    /// <summary>Zdanie o jednym zgłoszeniu zamienia na zdanie o kilku, a szablonowi bez bloku danych dopisuje ten domyślny.</summary>
    private static void StartWithMany(List<string> lines, bool isIdea)
    {
        var intro = isIdea
            ? "Zaprojektuj, a po mojej zgodzie zrób zgłoszenia {numery} w repozytorium {repozytorium}. Zacznij od sprawdzenia, które mają wspólną część. Każde rób osobno, z osobnym testem i osobnym zapisem zmiany."
            : "Popraw zgłoszenia {numery} w repozytorium {repozytorium}. Zacznij od sprawdzenia, które mają wspólną przyczynę. Każde poprawiaj osobno, z osobnym testem i osobnym zapisem zmiany.";
        var end = lines.FindIndex(line => line.StartsWith(Heading, StringComparison.Ordinal));
        var at = lines.FindIndex(0, end < 0 ? lines.Count : end, line => line.Contains("{numer}", StringComparison.Ordinal));
        if (at >= 0)
        {
            lines[at] = intro;
        }
        else
        {
            lines.InsertRange(0, [intro, ""]);
        }

        if (!lines.Exists(line => line.Trim() == BlockStart))
        {
            var standard = Lines(DefaultPrompts.Bug).Split('\n').ToList();
            lines.Add("");
            lines.AddRange(standard.Skip(BeforeIssue(standard)));
        }
    }

    /// <summary>Miejsce nagłówka, pod którym jest zgłoszenie; -1, gdy go nie ma.</summary>
    private static int BeforeIssue(List<string> lines)
    {
        var block = lines.FindIndex(line => line.Trim() == BlockStart);
        return block < 0 ? -1 : lines.FindLastIndex(block, line => line.StartsWith(Heading, StringComparison.Ordinal));
    }

    /// <param name="at">Przed którym wierszem; -1 = na końcu.</param>
    private static void Insert(List<string> lines, int at, string heading, string text)
    {
        if (at < 0)
        {
            lines.AddRange(["", Heading + heading, text]);
        }
        else
        {
            lines.InsertRange(at, [Heading + heading, text, ""]);
        }
    }

    /// <summary>
    /// Podstawia wartości, wiersz po wierszu. Wiersz bez żadnych danych znika, a z częściowymi traci zdanie, dla którego ich nie ma.
    /// </summary>
    /// <param name="value">Null = nieznana nazwa, zostaje w nawiasach; pusty tekst = brak danych.</param>
    private sealed class Writer(Func<string, string?> value)
    {
        private bool _skipsBlank;

        // Z tej części coś zniknęło, więc mógł zostać sam nagłówek.
        private bool _hasLost;

        public List<string> Lines { get; } = [];

        public void Fill(string line)
        {
            var (isMissing, hasData) = Look(line);
            if (line.StartsWith(Heading, StringComparison.Ordinal))
            {
                DropEmptySection();
            }

            if (isMissing && !hasData)
            {
                _hasLost = true;

                // Podpis nad pustą wartością, np. „Odpowiedzi:”, też nie ma sensu.
                if (Placeholder().Replace(line, "").Trim().Length == 0 && Lines.Count > 0 && Lines[^1].EndsWith(':'))
                {
                    Lines.RemoveAt(Lines.Count - 1);
                }

                // Wokół tego, co zniknęło, zostaje jeden pusty wiersz, a nie dwa.
                _skipsBlank = Lines.Count == 0 || Lines[^1].Length == 0;
            }
            else if (line.Length > 0 || !_skipsBlank)
            {
                _skipsBlank = false;
                Lines.Add(isMissing ? Substitute(WithoutEmptySentences(line)).TrimEnd() : Substitute(line));
            }
        }

        /// <summary>Usuwa ostatni nagłówek, gdy zniknęło wszystko, co pod nim było.</summary>
        public bool DropEmptySection()
        {
            var heading = Lines.FindLastIndex(line => line.Length > 0);
            var isEmpty = _hasLost && heading >= 0 && Lines[heading].StartsWith(Heading, StringComparison.Ordinal);
            if (isEmpty)
            {
                Lines.RemoveRange(heading, Lines.Count - heading);
            }

            _hasLost = false;
            return isEmpty;
        }

        private string WithoutEmptySentences(string line)
        {
            var bullet = line.StartsWith("- ", StringComparison.Ordinal) ? "- " : "";
            return bullet + string.Join(". ", line[bullet.Length..].Split(". ").Where(sentence => Look(sentence) is not (true, false)));
        }

        /// <summary>Czy w tekście brakuje jakiejś wartości i czy jakaś jest.</summary>
        private (bool IsMissing, bool HasData) Look(string text)
        {
            var values = Placeholder().Matches(text).Select(match => value(match.Groups["name"].Value)).ToList();
            return (values.Contains(""), values.Exists(found => found?.Length > 0));
        }

        private string Substitute(string line) => Placeholder().Replace(line, match => value(match.Groups["name"].Value) switch
        {
            null => match.Value,
            "" => "",
            { } found => match.Groups["space"].Value + found,
        });
    }

    [GeneratedRegex(@"(?<space> ?)\{(?<name>\p{L}[\p{L}\p{N}_]*)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"<(?=\s*/?\s*zgloszenie-)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FenceStart();

    // Znaki sterujące, zerowej szerokości, zmieniające kierunek pisma i niewidoczne kopie liter.
    [GeneratedRegex(@"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F-\u009F\u00AD\u180E\u200B\u200E\u200F\u202A-\u202E\u2060-\u2069\uFEFF]|\uDB40[\uDC00-\uDC7F]")]
    private static partial Regex Invisible();
}
