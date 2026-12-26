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

    private const string Names =
        @"[\w-]*(?:token|secret|" + PasswordNames + "|hasło|haslo|authorization|(?:api|app|access|secret|private)[_-]?key)";

    // „=”, „:”, „=>” i to samo zakodowane w adresie („%3D”, „%3A”).
    private const string Separator = @"[ \t]*(?:[:=]>?|%(?:25)*3[DA])";

    /// <summary>Ten sam tekst bez rozpoznanych tajnych wartości. Nazwy pól zostają.</summary>
    public static string Text(string text)
    {
        text = PrivateKey().Replace(text, Hidden);
        text = AuthorizationLine().Replace(text, "${name}" + Hidden);
        text = ConnectionStringPassword().Replace(text, match => HideConnectionPassword(text, match));
        text = NamedValue().Replace(text, "${name}${quote}" + Hidden + "${quote}");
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

    // Po „?” i „&” to parametr adresu, a nie ciąg połączenia.
    [GeneratedRegex(
        @"(?<![\w?&-])(?<name>[\w-]*(?:" + PasswordNames + @")[ \t]*=(?>[ \t]*))" +
        @"(?:(?<quote>"")(?>(?:""""|[^""\r\n])*)""?|(?<quote>')(?>(?:''|[^'\r\n])*)'?|(?<quote>\\+"")[^""\r\n]*""?)?[^;\r\n]*",
        Options)]
    private static partial Regex ConnectionStringPassword();

    // nazwa=wartość, nazwa: wartość, "nazwa":"wartość" i "nazwa":[…], także wewnątrz tekstu z odwrotnymi ukośnikami.
    // Słowo schematu przed wartością („token: Bearer …”) znika razem z nią.
    // Bez cudzysłowu wartość w JSON kończy się przecinkiem lub nawiasem, a poza nim odstępem, „&” albo „;”.
    [GeneratedRegex(
        @"(?<![\w-])(?<name>" + Names + @"(?<json>\\*[""']|%(?:25)*22)?" + Separator + @"[ \t]*)" +
        @"(?:(?<quote>\\+"")[^""\\]*(?:\\+"")?" +
        @"|(?<quote>"")(?>(?:\\.|""""|[^""\\\r\n])*)""?" +
        @"|(?<quote>')(?>(?:''|[^'\r\n])*)'?" +
        @"|\[(?>(?:\\+""[^""\\]*(?:\\+""|\z)|""(?:\\.|[^""\\])*(?:""|\z)|[^\]""])*)\]?" +
        @"|\{[^}]*\}?" +
        @"|(?:(?:Bearer|Basic|Token|ApiKey|OAuth)[ \t]+)?(?(json)[^\s&;,}\]]+|[^\s&;]+))",
        Options)]
    private static partial Regex NamedValue();

    // <Password>wartość</Password>
    [GeneratedRegex(
        @"(?<name><(?:[\w.-]+:)?" + Names + @"(?:\s[^<>]*)?>)(?:<!\[CDATA\[(?>(?:(?!\]\]>)[\s\S])*)(?:\]\]>)?|[^<]+)",
        Options)]
    private static partial Regex Element();

    [GeneratedRegex(@"\b(?<name>Bearer[ \t]+)[\w.~+/=-]{6,}", Options)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"(?<=://)[^\s/?#@:]{0,200}:[^\s/?#@]{1,300}@", Options)]
    private static partial Regex AddressPassword();

    [GeneratedRegex(@"github_pat_\w+|gh[pousr]_\w+|\beyJ[\w-]{5,}\.[\w-]+\.[\w-]*|\bsk-[\w-]{20,}", Options)]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"(?<![\w.%+-])[\w.%+-]+(?:@|%40)[\w-]+(?:\.[\w-]+)*\.\p{L}{2,}", Options)]
    private static partial Regex Mail();

    // Nazwa konta może mieć spacje, więc sięga do następnego ukośnika, cudzysłowu, następnej ścieżki albo końca wiersza.
    // Apostrof należy do nazwy tylko przed literą, np. „O'Brien”.
    [GeneratedRegex(@"(?<folder>[a-z]:[\\/]+Users[\\/]+)(?:(?![a-z]:[\\/])[^\\/:*?""<>|\r\n']|'(?=\p{L}))+(?<!\s)", Options)]
    private static partial Regex UserFolder();
}
