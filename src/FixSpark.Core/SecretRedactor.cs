using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Zastępuje gwiazdkami klucze, tokeny i hasła, które rozpoznaje po nazwie albo wyglądzie.</summary>
public static partial class SecretRedactor
{
    private const string Hidden = "***";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Ten sam tekst bez rozpoznanych tajnych wartości. Nazwy pól zostają.</summary>
    public static string Text(string text)
    {
        text = PrivateKey().Replace(text, Hidden);
        text = ConnectionStringPassword().Replace(text, "${name}" + Hidden);
        text = NamedValue().Replace(text, "${name}${scheme}${quote}" + Hidden + "${quote}");
        text = Bearer().Replace(text, "${name}" + Hidden);
        text = AddressPassword().Replace(text, Hidden + "@");
        return KnownToken().Replace(text, Hidden);
    }

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|\z)", Options)]
    private static partial Regex PrivateKey();

    // W ciągu połączenia z bazą hasło bez cudzysłowu może mieć spacje i kończy się średnikiem.
    [GeneratedRegex(@"(?<![\w-])(?<name>[\w-]*(?:password|passwd|pwd)[ \t]*=[ \t]*)(?![""'\\ \t])[^;\r\n""']{1,200}(?=;)", Options)]
    private static partial Regex ConnectionStringPassword();

    // nazwa=wartość, nazwa: wartość i "nazwa":"wartość", także wewnątrz tekstu z odwrotnymi ukośnikami.
    [GeneratedRegex(
        @"(?<![\w-])(?<name>[\w-]*(?:token|secret|password|passwd|pwd|hasło|haslo|authorization|(?:api|app|access|secret|private)[_-]?key)\\*[""']?[ \t]*[:=][ \t]*)" +
        @"(?:(?<quote>\\+"")[^""\\]*(?:\\+"")?|(?<quote>"")(?:\\.|[^""\\\r\n])*""?|(?<quote>')[^'\r\n]*'?|(?<scheme>(?:Bearer|Basic|token)[ \t]+)?[^\s&;""'<>]+)",
        Options)]
    private static partial Regex NamedValue();

    [GeneratedRegex(@"\b(?<name>Bearer[ \t]+)[\w.~+/=-]{6,}", Options)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"(?<=://)[^\s/?#@:]{0,200}:[^\s/?#@]{1,300}@", Options)]
    private static partial Regex AddressPassword();

    [GeneratedRegex(@"github_pat_\w+|gh[pousr]_\w+|\beyJ[\w-]{5,}\.[\w-]+\.[\w-]*|\bsk-[\w-]{20,}", Options)]
    private static partial Regex KnownToken();
}
