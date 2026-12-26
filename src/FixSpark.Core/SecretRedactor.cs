using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>
/// Zastępuje gwiazdkami klucze, tokeny i hasła, które rozpoznaje po nazwie albo wyglądzie.
/// Gdy nie wiadomo, gdzie kończy się tajna wartość, ukrywa raczej za dużo niż za mało.
/// </summary>
public static partial class SecretRedactor
{
    private const string Hidden = "***";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private const string PasswordNames = "password|passwd|pwd";

    // Także z dopiskiem: „tokenValue”, „passwordHash”. Początek nazwy („client_secret”) nie ma znaczenia, więc wzorce zaczynają się
    // od szukanego słowa; to kilka razy szybsze niż sprawdzanie każdego słowa tekstu.
    private const string Names =
        "(?:(?:token|secret|" + PasswordNames + "|passphrase|credentials?|hasło|haslo|authorization|(?:api|app|access|account|secret|private)[ _-]?key)" +
        "(?:[_-]?(?:value|hash|key|text|string|salt))?|(?<![^\\W_])klucz[ _-]?(?:do )?api)";

    // Te słowa bywają zwykłe („klucz do szafy”, „pass: 12”, „klucz = SKU”), więc liczą się tylko z „=” bez odstępów
    // albo w cudzysłowie, jak w JSON.
    private const string UsualNames = @"(?:(?<![^\W_])(?:klucz|pass|sig)|signature)";

    // Cudzysłów po nazwie pola w JSON, także zakodowany w adresie.
    private const string JsonQuote = @"(?<json>\\*[""']|%(?:25)*22)";

    // „=”, „:”, „=>” i to samo zakodowane w adresie („%3D”, „%3A”).
    private const string Separator = @"[ \t]*(?:[:=]>?|%(?:25)*3[DA])";

    /// <summary>Ten sam tekst bez rozpoznanych tajnych wartości. Nazwy pól zostają.</summary>
    public static string Text(string text)
    {
        text = PrivateKey().Replace(text, Hidden);
        text = AuthorizationLine().Replace(text, "${name}" + Hidden);
        text = CookieLine().Replace(text, "${name}" + Hidden);
        text = ConnectionStringPassword().Replace(text, match => HideConnectionPassword(text, match));
        text = NamedValue().Replace(text, "${name}${line}${quote}" + Hidden + "${quote}");
        text = OptionValue().Replace(text, "${name}${quote}" + Hidden + "${quote}");
        text = PasswordInSentence().Replace(text, "${name}" + Hidden);
        text = KeyOrPin().Replace(text, "${name}" + Hidden);
        text = Element().Replace(text, "${name}" + Hidden);
        text = Bearer().Replace(text, "${name}" + Hidden);
        text = AddressPassword().Replace(text, Hidden + "@");
        return KnownToken().Replace(text, Hidden);
    }

    /// <summary>
    /// Jak <see cref="Text"/>, a do tego bez adresów e-mail i nazwy konta Windows w ścieżkach. Dla dziennika i danych z innego programu,
    /// bo zgłoszenie może trafić do publicznego repozytorium.
    /// </summary>
    public static string Data(string text) =>
        UserFolder().Replace(Mail().Replace(Text(text), Hidden + "@" + Hidden), "${folder}" + Hidden);

    /// <summary>Ukrywa tylko klucze rozpoznane po wyglądzie. Dla tekstu, w którym słowa „hasło” i „token” są zwykłymi słowami.</summary>
    internal static string Tokens(string text) => KnownToken().Replace(text, Hidden);

    /// <summary>
    /// „Password=” obok średnika to ciąg połączenia z bazą: hasło sięga do średnika albo końca wiersza.
    /// W innym miejscu tekst zostaje dla <see cref="NamedValue"/>.
    /// </summary>
    private static string HideConnectionPassword(string text, Match match)
    {
        var end = match.Index + match.Length;
        var inConnectionString = end < text.Length && text[end] == ';';
        for (var i = match.Index - 1; !inConnectionString && i >= 0 && match.Index - i <= 60 && text[i] is not ('=' or '\r' or '\n'); i--)
        {
            inConnectionString = text[i] == ';';
        }

        var quote = match.Groups["quote"].Value;
        return inConnectionString ? match.Groups["name"].Value + quote + Hidden + quote : match.Value;
    }

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|\z)", Options)]
    private static partial Regex PrivateKey();

    // Nagłówek może mieć dowolny schemat i kilka części, więc znika do końca wiersza.
    // "Authorization":"…" i "Authorization":[…] w JSON kończą się same, zobacz NamedValue.
    [GeneratedRegex(
        @"(?<![\w-])(?<name>[\w-]*authorization(?:" + Separator + @"(?>[ \t]*)|\\*[""']" + Separator + @"(?>[ \t]*)(?!\\*[""']|[\[{])))[^\r\n]+",
        Options)]
    private static partial Regex AuthorizationLine();

    // Nagłówek z ciasteczkami ma zawsze „nazwa=wartość”; bez tego to zwykłe zdanie o ciasteczkach.
    [GeneratedRegex(@"(?<![\w-])(?<name>(?:set-)?cookie[ \t]*:[ \t]*)(?=[^\s=;]{1,200}=)[^\r\n]+", Options)]
    private static partial Regex CookieLine();

    // Po „?” i „&” to parametr adresu, a nie ciąg połączenia.
    [GeneratedRegex(
        @"(?<![\w?&-])(?<name>[\w-]*(?:" + PasswordNames + @")[ \t]*=(?>[ \t]*))" +
        @"(?:(?<quote>"")(?>(?:""""|[^""\r\n])*)""?|(?<quote>')(?>(?:''|[^'\r\n])*)'?|(?<quote>\\+"")[^""\r\n]*""?)?[^;\r\n]*",
        Options)]
    private static partial Regex ConnectionStringPassword();

    // nazwa=wartość, nazwa: wartość, "nazwa":"wartość" i "nazwa":[…], także wewnątrz tekstu z odwrotnymi ukośnikami.
    // Słowo schematu przed wartością („token: Bearer …”) znika razem z nią.
    // Wartość w następnym wierszu musi być tam sama: kilka słów albo dwukropek na końcu to dalszy ciąg tekstu.
    // Bez cudzysłowu wartość w JSON kończy się przecinkiem lub nawiasem, a poza nim odstępem, „&” albo „;”.
    [GeneratedRegex(
        "(?<name>(?:" + Names + JsonQuote + "?" + Separator +
        "|" + UsualNames + @"(?:=|%(?:25)*3D)(?![ \t>])" +
        "|(?:" + UsualNames + @"|(?<![\w-])(?:set-)?cookies?|(?<!\w)bearer)" + JsonQuote + Separator + @")(?(json)\s*|[ \t]*))" +
        @"(?:(?<line>\r?\n[ \t]*)(?<quote>[""']?)(?>[^\s""']{4,})\k<quote>(?<!:)(?=[ \t]*(?:[\r\n]|\z))" +
        @"|(?<quote>\\+"")[^""\\]*(?:\\+"")?" +
        @"|(?<quote>"")(?>(?:\\.|""""|[^""\\\r\n])*)""?" +
        @"|(?<quote>')(?>(?:''|[^'\r\n])*)'?" +
        @"|\[(?>(?:\\+""[^""\\]*(?:\\+""|\z)|""(?:\\.|[^""\\])*(?:""|\z)|\\+|[^\]""\\])*)\]?" +
        @"|\{[^}]*\}?" +
        @"|(?:(?:Bearer|Basic|Token|ApiKey|OAuth)[ \t]+)?(?(json)[^\s&;,}\]]+|[^\s&;]+))",
        Options)]
    private static partial Regex NamedValue();

    // Opcja w wierszu poleceń: „--password wartość”, „-Token "wartość"”. Po jednym myślniku zwykłe słowo małymi literami
    // to dalszy ciąg zdania na liście: „-hasło nie działa”.
    [GeneratedRegex(
        @"(?<![\w-])(?:(?<name>--[\w-]*(?:" + Names + @"|-pass)[ \t]+)|(?<name>-(?!-)[\w-]*(?:" + Names + @"|-pass)[ \t]+)(?!(?-i:\p{Ll}+)(?:[\s.,;!?]|\z)))(?:(?<quote>"")[^""\r\n]*""?|(?<quote>')[^'\r\n]*'?|(?![-""'=:])\S+)",
        Options)]
    private static partial Regex OptionValue();

    // „hasło użytkownika: X”, „hasło do programu to X”. Tylko 6 znaków lub więcej z literą i cyfrą, bo inaczej to zwykłe zdanie o haśle.
    [GeneratedRegex(
        @"(?<!\w)(?<name>(?:hasło|haslo)(?:[ \t]+(?:użytkownika|uzytkownika|konta|klienta|admina|administratora|tymczasowe|startowe|nowe|stare|główne|do[ \t]+[\w.@-]{1,40}(?:[ \t]+(?!to[ \t])[\w.@-]{1,40})?)){0,2}(?:[ \t]*[:=][ \t]*|[ \t]+to(?:[ \t]*:)?[ \t]+))(?!\w+://)(?=[^\s\d]{0,60}\d)(?=[^\s\p{L}]{0,60}\p{L})[^\s,;]{6,}",
        Options)]
    private static partial Regex PasswordInSentence();

    // „klucz: ” z długim ciągiem, w którym jest cyfra, i „PIN: ” z co najmniej czterema cyframi. Krótsze to zwykły tekst („pin: 13”).
    [GeneratedRegex(
        @"(?<![\w-])(?<name>klucz[ \t]*[:=][ \t]*)(?=[\w+/=.-]*\d)[\w+/=.-]{16,}|(?<![\w-])(?<name>pin(?:\\*[""'])?[ \t]*[:=][ \t]*(?:\\*[""'])?)\d{4,}\w*",
        Options)]
    private static partial Regex KeyOrPin();

    // <Password>wartość</Password>
    [GeneratedRegex(
        @"(?<name><[\w.:-]*" + Names + @"(?:\s[^<>]*)?>)(?:<!\[CDATA\[(?>(?:(?!\]\]>)[\s\S])*)(?:\]\]>)?|[^<]+)",
        Options)]
    private static partial Regex Element();

    [GeneratedRegex(@"\b(?<name>Bearer[ \t]+)[\w.~+/=-]{6,}", Options)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"(?<=://)[^\s/?#@:]{0,200}:[^\s/?#@]{1,300}@", Options)]
    private static partial Regex AddressPassword();

    // GitHub, JWT, sztuczna inteligencja (sk-), AWS, Google, Slack, Stripe, GitLab.
    [GeneratedRegex(
        @"github_pat_\w+|gh[pousr]_\w+|(?<![\w-])eyJ[\w-]{5,}\.[\w-]+\.[\w-]*|\bsk-[\w-]{20,}|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\bAIza[\w-]{30,}" +
        @"|\bxox[a-z]-[\w-]{10,}|(?<=hooks\.slack\.com\\?/(?:services|workflows|triggers)\\?/)[\w/\\-]+|\b[sr]k_(?:live|test)_\w{10,}|\bglpat-[\w-]{15,}",
        Options)]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"(?<![\w.%+-])[\w.%+-]+(?:@|%40)[\w-]+(?:\.[\w-]+)*\.\p{L}{2,}", Options)]
    private static partial Regex Mail();

    // Nazwa konta może mieć spacje, więc sięga do następnego ukośnika, cudzysłowu, następnej ścieżki albo końca wiersza.
    // Apostrof należy do nazwy tylko przed literą, np. „O'Brien”.
    [GeneratedRegex(@"(?<folder>[a-z]:[\\/]+Users[\\/]+)(?:(?![a-z]:[\\/])[^\\/:*?""<>|\r\n']|'(?=\p{L}))+(?<!\s)", Options)]
    private static partial Regex UserFolder();
}
