using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Zamienia zgłoszenie na tytuł, etykiety i treść Issue.</summary>
public static partial class ReportText
{
    /// <summary>Ile zdjęć i plików może dodać osoba.</summary>
    public const int MaxAttachments = 10;

    /// <summary>Największy rozmiar jednego pliku, włącznie.</summary>
    public const long MaxAttachmentBytes = 25L * 1024 * 1024;

    /// <summary>Największa długość treści Issue.</summary>
    public const int MaxBody = 65_000;

    public const string AreaPrefix = "dotyczy";
    public const string ServicePrefix = "serwis";
    public const string ModelPrefix = "model";
    public const string ProgramPrefix = "program";

    internal const int MaxTitle = 256;
    private const int MaxLabel = 50;

    // Razem z 14 plikami i danymi na końcu części mieszczą się w MaxBody.
    private const int MaxDescription = 28_000;
    private const int MaxLinks = 4_000;
    private const int MaxContext = 8_000;
    private const int MaxInline = 100;

    private const string DescriptionFile = "opis.txt";
    private const string LinksFile = "linki.txt";
    private const string ContextFile = "dane.txt";
    internal const string LogFile = "dziennik.txt";

    /// <summary>Znak, którego nie widać, a który przerywa „@osoba” i „#12”.</summary>
    internal const string Joiner = "\u2060";

    /// <summary>Co trzeba poprawić przed wysłaniem. Pusta lista = zgłoszenie jest gotowe.</summary>
    public static IReadOnlyList<string> Problems(Report report)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(report.Title))
        {
            problems.Add("Wpisz tytuł.");
        }

        if (string.IsNullOrWhiteSpace(report.Description))
        {
            problems.Add("Wpisz opis.");
        }

        problems.AddRange(report.Links
            .Where(link => !string.IsNullOrWhiteSpace(link) && !IsLink(link))
            .Select(link => $"Link „{link.Trim()}” musi zaczynać się od http:// albo https://."));
        if (report.Attachments.Count > MaxAttachments)
        {
            problems.Add(TooMany);
        }

        problems.AddRange(report.Attachments
            .Where(file => file.Size > MaxAttachmentBytes)
            .Select(file => TooBig(file.FileName)));
        return problems;
    }

    /// <summary>Czy tekst jest pełnym adresem http albo https.</summary>
    public static bool IsLink(string? text) => Address(text) is not null;

    /// <summary>Adres do otwarcia w przeglądarce, z zakodowanymi odstępami i cudzysłowami; null, gdy to nie http ani https.</summary>
    public static string? Address(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;

    /// <summary>Tytuł Issue: jeden wiersz, najwyżej 256 znaków.</summary>
    public static string Title(Report report) => Cut(OneLine(SecretRedactor.Text(report.Title)), MaxTitle);

    /// <summary>Etykieta „przedrostek: wartość”, skrócona do limitu GitHuba.</summary>
    public static string Label(string prefix, string value) => Cut($"{prefix}: {OneLine(SecretRedactor.Text(value))}", MaxLabel).TrimEnd();

    /// <param name="sharedRepository">Czy to repozytorium ma kilka programów; wtedy dochodzi etykieta z nazwą programu.</param>
    /// <param name="kindAsLabel">Czy rodzaj ma być etykietą, bo repozytorium nie ma typów zgłoszeń.</param>
    public static IReadOnlyList<string> Labels(Report report, bool sharedRepository, bool kindAsLabel)
    {
        var labels = new List<string>();
        Add(AreaPrefix, report.Area);
        Add(ServicePrefix, report.Service);
        Add(ModelPrefix, report.AiModel);
        if (sharedRepository)
        {
            Add(ProgramPrefix, report.ProgramName);
        }

        if (kindAsLabel)
        {
            labels.Add(report.Kind == ReportKind.Bug ? "bug" : "enhancement");
        }

        return labels;

        void Add(string prefix, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                labels.Add(Label(prefix, value));
            }
        }
    }

    /// <summary>
    /// Treść Issue, najwyżej <see cref="MaxBody"/> znaków. To, co się nie mieści, jest w <see cref="TextFiles"/>.
    /// </summary>
    /// <param name="sent">Załączniki z adresami; adres zdjęcia musi prowadzić wprost do obrazu.</param>
    public static string Body(Report report, IReadOnlyList<SentAttachment> sent)
    {
        var body = new StringBuilder();

        var description = Description(report);
        var shown = Cut(description, MaxDescription);
        Section(shown + ClosingFence(shown));
        Note(description.Length > MaxDescription, DescriptionFile);

        var links = Links(report);
        if (links.Count > 0)
        {
            Section("**Linki**\n" + string.Concat(FittingLinks(links).Select(link => $"- <{link}>\n")));
            Note(FittingLinks(links).Count() < links.Count, LinksFile);
        }

        if (sent.Any(file => file.IsImage))
        {
            Section("**Zdjęcia**");
            foreach (var file in sent.Where(file => file.IsImage))
            {
                Section($"![{Inline(file.FileName)}]({MarkdownAddress(file.Url)})");
            }
        }

        if (sent.Any(file => !file.IsImage))
        {
            Section("**Pliki**\n" + string.Concat(sent
                .Where(file => !file.IsImage)
                .Select(file => $"- [{Inline(file.FileName)}]({MarkdownAddress(file.Url)})\n")));
        }

        var context = Context(report);
        if (context.Length > 0)
        {
            var visible = Cut(context, MaxContext);
            var fence = new string('`', Math.Max(3, LongestBacktickRun(visible) + 1));
            Section($"**Dane z programu**\n{fence}text\n{visible}\n{fence}");
            Note(context.Length > MaxContext, ContextFile);
        }

        Section("---\n" + string.Join('\n', Details(report).Select(row => $"{row.Name}: {Inline(row.Value)}")));
        body.Append(Marker(report.Id));
        return body.ToString();

        void Section(string text) => body.Append(text.TrimEnd('\n')).Append("\n\n");

        void Note(bool cut, string file)
        {
            if (cut)
            {
                Section($"*Skrócono. Całość jest w pliku „{file}”.*");
            }
        }
    }

    /// <summary>Treść odpowiedzi pod zgłoszeniem, z niewidocznym znacznikiem, po którym widać, że już jest na GitHubie.</summary>
    internal static string Comment(string text, IReadOnlyList<SentAttachment> sent, string id)
    {
        var shown = BreakLongRuns(Quiet(Lines(SecretRedactor.Text(text)).Trim('\n')));
        var parts = new List<string> { shown + ClosingFence(shown) };
        parts.AddRange(sent.Select(file => $"{(file.IsImage ? "!" : "")}[{Inline(file.FileName)}]({MarkdownAddress(file.Url)})"));
        parts.Add(CommentMarker(id));
        return string.Join("\n\n", parts.Where(part => part.Length > 0));
    }

    internal static string CommentMarker(string id) => $"<!-- odpowiedz:{id} -->";

    /// <summary>
    /// Pliki, które program dodaje sam: dziennik oraz pełny opis, linki i dane, gdy nie mieszczą się w treści.
    /// Kolejka i zapis do pliku dopisują je do załączników zgłoszenia.
    /// </summary>
    public static IReadOnlyList<(string FileName, string Text)> TextFiles(Report report)
    {
        var files = new List<(string FileName, string Text)>();
        if (Description(report).Length > MaxDescription)
        {
            files.Add((DescriptionFile, SecretRedactor.Text(report.Description)));
        }

        var links = Links(report);
        if (FittingLinks(links).Count() < links.Count)
        {
            files.Add((LinksFile, string.Join('\n', links)));
        }

        if (Context(report).Length > MaxContext)
        {
            files.Add((ContextFile, SecretRedactor.Data(report.Context!)));
        }

        if (!string.IsNullOrWhiteSpace(report.Log))
        {
            files.Add((LogFile, SecretRedactor.Data(report.Log)));
        }

        return files;
    }

    /// <summary>Niewidoczny znacznik, po którym FixSpark poznaje, że zgłoszenie już jest na GitHubie.</summary>
    public static string Marker(string id) => $"<!-- zgloszenie:{id} -->";

    internal static bool EndsWithMarker(string? body, string marker)
    {
        if (body is null) return false;
        var text = body.AsSpan().TrimEnd();
        return text[(text.LastIndexOf('\n') + 1)..].SequenceEqual(marker);
    }

    internal static string? Copies(Report report, string? repository)
    {
        var parts = TextFiles(report).Select(file => file.FileName switch
        {
            DescriptionFile => "pełny opis (opis.txt)",
            ContextFile => "pełne dane z programu (dane.txt)",
            LinksFile => "wszystkie linki (linki.txt)",
            _ => null,
        }).OfType<string>().ToList();
        return parts.Count == 0 ? null
            : $"Każdy w internecie zobaczy w repozytorium „{repository}” również {string.Join(", ", parts)}.";
    }

    internal static bool HasCopies(Report report) => Copies(report, null) is not null;

    internal static string TooMany => $"Można dodać najwyżej {MaxAttachments} zdjęć i plików.";

    internal static string TooBig(string fileName) => $"Plik „{fileName}” ma ponad 25 MB.";

    /// <summary>Dane dopisywane przez program: nazwa i wartość, bez pustych.</summary>
    internal static IEnumerable<(string Name, string Value)> Details(Report report) =>
        new (string Name, string? Value)[]
        {
            ("Rodzaj", report.Kind == ReportKind.Bug ? "Błąd" : "Pomysł"),
            ("Program", $"{report.ProgramName} {report.ProgramVersion}"),
            ("Dotyczy", report.Area),
            ("Serwis", report.Service),
            ("Osoba", report.Person),
            ("Komputer", report.Computer),
            ("System", report.Windows),
            ("Data", report.CreatedAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)),
        }
        .Where(row => !string.IsNullOrWhiteSpace(row.Value))
        .Select(row => (row.Name, row.Value!.Trim()));

    /// <summary>Poprawne linki w postaci, którą można bezpiecznie wstawić do treści i strony.</summary>
    internal static IReadOnlyList<string> Links(Report report) =>
        [.. report.Links.Select(Address).OfType<string>().Select(SecretRedactor.Text)];

    /// <summary>Skraca tekst i nie rozcina znaku zapisanego dwoma kodami (np. emoji).</summary>
    internal static string Cut(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }

        return text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }

    internal static string OneLine(string text) => Whitespace().Replace(text, " ").Trim();

    private static IEnumerable<string> FittingLinks(IReadOnlyList<string> links)
    {
        var length = 0;
        return links.TakeWhile(link => (length += link.Length + 5) <= MaxLinks);
    }

    private static string Description(Report report) =>
        BreakLongRuns(Quiet(Lines(SecretRedactor.Text(report.Description)).Trim('\n')));

    private static string Context(Report report) =>
        BreakLongRuns(Lines(SecretRedactor.Data(report.Context ?? "")).Trim('\n'));

    internal static string Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>
    /// Osoby i inne zgłoszenia nie dostają powiadomień, a wpisane „&lt;…&gt;” zostaje widocznym tekstem.
    /// Adresy http zostają bez zmian, żeby dalej działały.
    /// </summary>
    internal static string Quiet(string text) =>
        Special().Replace(text, match => match.Groups["address"].Success ? match.Value : match.Value + Joiner);

    private static string Inline(string text)
    {
        var line = Cut(OneLine(SecretRedactor.Text(text)), MaxInline);
        return Quiet(MarkdownSpecial().Replace(line, @"\$0"));
    }

    private static string MarkdownAddress(string url) =>
        url.Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29").Replace("<", "%3C").Replace(">", "%3E");

    // Bez tego sam blok kodu musiałby mieć ogranicznik dłuższy niż cała treść.
    internal static string BreakLongRuns(string text) => LongFence().Replace(text, "$0" + Joiner);

    private static int LongestBacktickRun(string text)
    {
        var longest = 0;
        foreach (var match in Backticks().EnumerateMatches(text))
        {
            longest = Math.Max(longest, match.Length);
        }

        return longest;
    }

    /// <summary>
    /// Zakończenie bloku kodu, którego osoba nie zamknęła; inaczej wchłonąłby zdjęcia i dane.
    /// W liście ma wcięcie takie jak otwarcie, bo bez wcięcia zakończyłoby listę i zaczęło nowy blok.
    /// </summary>
    internal static string ClosingFence(string text)
    {
        string? open = null;
        var openIndent = 0;
        var openList = 0; // gdzie zaczyna się tekst punktu listy z otwartym blokiem
        var list = 0; // to samo dla bieżącego wiersza; 0 = poza listą
        foreach (var line in text.Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            var indent = line.Length - line.TrimStart(' ').Length;
            if (open is not null && indent < openList)
            {
                open = null; // koniec punktu listy kończy też blok
            }

            if (open is not null)
            {
                var closing = Fence().Match(line[openList..]);
                if (closing.Success && closing.Groups["mark"].Value is var mark && mark[0] == open[0] && mark.Length >= open.Length
                    && string.IsNullOrWhiteSpace(closing.Groups["rest"].Value))
                {
                    open = null;
                }

                continue;
            }

            if (ListItem().Match(line) is { Success: true } item)
            {
                list = indent = item.Length;
            }
            else if (indent < list)
            {
                list = 0;
            }

            var opening = Fence().Match(line[list..]);
            if (opening.Success)
            {
                open = opening.Groups["mark"].Value;
                openIndent = Math.Max(indent, list);
                openList = list;
            }
        }

        return open is null ? "" : "\n" + new string(' ', openIndent) + open;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[\\\[\]`]")]
    private static partial Regex MarkdownSpecial();

    [GeneratedRegex("`+")]
    private static partial Regex Backticks();

    [GeneratedRegex("`{20}|~{20}")]
    private static partial Regex LongFence();

    [GeneratedRegex(@"^ {0,3}(?<mark>`{3,}(?=[^`]*$)|~{3,})(?<rest>.*)$")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^ *(?:(?:[-*+]|[0-9]{1,9}[.)]) +)+")]
    private static partial Regex ListItem();

    [GeneratedRegex(
        @"(?<address>(?<=^|[\s*_~(<])https?://[a-z0-9][a-z0-9.-]*\.[a-z0-9-]+(?:[/?#:][^\s<>()\[\]`]*)?)" +
        @"|@(?=\w)|\#(?=\d)|\bGH-(?=\d)|<(?=[a-z/!?])(?!https?://)|&(?=[\#a-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Special();
}
