using System.Diagnostics;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class SecretRedactorTests
{
    [Theory]
    [InlineData("Authorization: Bearer abcTAJNE123.x-y_z", "Authorization: ***")]
    [InlineData("Authorization: Basic VEFKTkU6eA==", "Authorization: ***")]
    [InlineData("wysłano Bearer abcTAJNE123 dalej", "wysłano Bearer *** dalej")]
    [InlineData("GET /x?access_token=TAJNE&strona=2", "GET /x?access_token=***&strona=2")]
    [InlineData("""{"client_secret":"TAJ\"NE","a":1}""", """{"client_secret":"***","a":1}""")]
    [InlineData("""{\"client_secret\": \"TAJNE\",\"a\":1}""", """{\"client_secret\": \"***\",\"a\":1}""")]
    [InlineData("""{"refresh_token" : "TAJNE"}""", """{"refresh_token" : "***"}""")]
    [InlineData("klucz ghp_testTAJNE1234567890 koniec", "klucz *** koniec")]
    [InlineData("klucz github_pat_testTAJNE_1234567890 koniec", "klucz *** koniec")]
    [InlineData("Server=x;Password=TAJNE haslo&1;Database=y", "Server=x;Password=***;Database=y")]
    [InlineData("Server=x;Pwd='TAJNE;a';Database=y", "Server=x;Pwd='***';Database=y")]
    [InlineData("Password=TAJNE", "Password=***")]
    [InlineData("hasło: TAJNE", "hasło: ***")]
    [InlineData("X-Api-Key: TAJNE", "X-Api-Key: ***")]
    [InlineData("https://jan:TAJNE@example.com/a", "https://***@example.com/a")]
    public void Redactor_hides_known_secrets(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.Text(text));
        Assert.Equal(expected, SecretRedactor.Text(expected));
    }

    [Theory]
    [InlineData("Server=x;User Id=sa;Password=Ala ma TAJNE", "Server=x;User Id=sa;Password=***")]
    [InlineData("Server=x;Password=ab&TAJNE", "Server=x;Password=***")]
    [InlineData("Server=x;Password=ab<TAJNE", "Server=x;Password=***")]
    [InlineData("Server=x;Password=ab'TAJNE;Database=y", "Server=x;Password=***;Database=y")]
    [InlineData("Server=x;Password=ab\"TAJNE;Database=y", "Server=x;Password=***;Database=y")]
    [InlineData("Password=\"ab\"\"TAJNE\";X=1", "Password=\"***\";X=1")]
    [InlineData("Password='ab;''TAJNE';X=1", "Password='***';X=1")]
    [InlineData("Password=Ala ma TAJNE;Server=x", "Password=***;Server=x")]
    [InlineData("Data Source=x;Jet OLEDB:Database Password=Ala TAJNE", "Data Source=x;Jet OLEDB:Database Password=***")]
    [InlineData("Password=ab\"TAJNE", "Password=***")]
    [InlineData("Authorization: ApiKey TAJNE123", "Authorization: ***")]
    [InlineData("Authorization: OAuth oauth_token=\"TAJNE\", b=\"TAJNE\"", "Authorization: ***")]
    [InlineData("Authorization: Digest username=\"jan\", response=\"TAJNE\"\nHost: x", "Authorization: ***\nHost: x")]
    [InlineData("Authorization: [Bearer TAJNE123]", "Authorization: ***")]
    [InlineData("\"Authorization\": Digest a=\"b\", c=\"TAJNE\"", "\"Authorization\": ***")]
    [InlineData("{\"Authorization\": \"ApiKey TAJNE\",\"a\":1}", "{\"Authorization\": \"***\",\"a\":1}")]
    [InlineData("{\"X-Api-Key\":[\"TAJNE123\"],\"a\":1}", "{\"X-Api-Key\":***,\"a\":1}")]
    [InlineData("{\"X-Api-Key\":[\"a]b\", \"TAJNE\"],\"a\":1}", "{\"X-Api-Key\":***,\"a\":1}")]
    [InlineData("{\\\"X-Api-Key\\\":[\\\"TAJNE\\\"],\\\"a\\\":1}", "{\\\"X-Api-Key\\\":***,\\\"a\\\":1}")]
    [InlineData("{\"X-Api-Key\":[\"TAJNE", "{\"X-Api-Key\":***")]
    [InlineData("{\"token\":null,\"blad\":\"x\"}", "{\"token\":***,\"blad\":\"x\"}")]
    [InlineData("<Password>TAJNE</Password>", "<Password>***</Password>")]
    [InlineData("<a:Password x=\"1\"><![CDATA[TAJ<NE TAJNE]]></a:Password>", "<a:Password x=\"1\">***</a:Password>")]
    [InlineData("access_token%3DTAJNE", "access_token%3D***")]
    [InlineData("token: Bearer TAJNE12345", "token: ***")]
    [InlineData("X-Auth-Token: Bearer TAJNE12345", "X-Auth-Token: ***")]
    [InlineData("access_token=Bearer TAJNE12345", "access_token=***")]
    [InlineData("api_key: Basic TAJNE12345", "api_key: ***")]
    [InlineData("token: ApiKey TAJNE12345", "token: ***")]
    [InlineData("password: OAuth TAJNE12345", "password: ***")]
    [InlineData("token: token TAJNE12345", "token: ***")]
    [InlineData("\"token\": bearer TAJNE12345", "\"token\": ***")]
    [InlineData("https://example.com/?u=a%26access_token%3DTAJNE&strona=2", "https://example.com/?u=a%26access_token%3D***&strona=2")]
    [InlineData("https://example.com/?password=TAJNE&strona=2;", "https://example.com/?password=***&strona=2;")]
    public void Redactor_hides_the_whole_value(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.Text(text));
        Assert.Equal(expected, SecretRedactor.Text(expected));
    }

    [Theory]
    [InlineData("Klient jan.test+a@example.com kupił", "Klient ***@*** kupił")]
    [InlineData("?mail=jan%40sklep.example.com&a=1", "?mail=***@***&a=1")]
    [InlineData("Cena 5 @ 10,00", "Cena 5 @ 10,00")]
    public void Mail_addresses_are_hidden_in_data(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.Data(text));
        Assert.Equal(expected, SecretRedactor.Data(expected));
    }

    [Theory]
    [InlineData("Kwota 12,50 zł jest zła; https://example.com/a?b=c")]
    [InlineData("Oferta 123456789, SKU AB-1")]
    [InlineData("")]
    public void Other_text_stays(string text) => Assert.Equal(text, SecretRedactor.Text(text));

    [Theory]
    [InlineData(@"C:\Users\Jan Kowalski\AppData\log.txt", @"C:\Users\***\AppData\log.txt")]
    [InlineData(@"plik ""d:\\users\\Jan\\a.txt""", @"plik ""d:\\users\\***\\a.txt""")]
    [InlineData("file:///C:/Users/jan.k/Desktop", "file:///C:/Users/***/Desktop")]
    [InlineData("w 'C:\\Users\\Jan'\nnastępny wiersz", "w 'C:\\Users\\***'\nnastępny wiersz")]
    [InlineData(@"C:\Users\***\x", @"C:\Users\***\x")]
    [InlineData(@"kopia C:\Users\Jan do D:\Users\Ewa", @"kopia C:\Users\*** D:\Users\***")]
    [InlineData(@"C:\Users\Jan;D:/Users/Ewa/x", @"C:\Users\***D:/Users/***/x")]
    [InlineData(@"C:\Users\O'Brien\x", @"C:\Users\***\x")]
    [InlineData(@"w 'C:\Users\O'Brien' i dalej", @"w 'C:\Users\***' i dalej")]
    [InlineData(@"C:\Programy\Users.txt", @"C:\Programy\Users.txt")]
    public void Windows_user_name_disappears_from_data(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.Data(text));
        Assert.Equal(text, SecretRedactor.Text(text)); // Własny opis osoby zostaje, jaki jest.
    }

    /// <summary>
    /// Cztery razy dłuższy tekst zajmuje około cztery razy więcej czasu, a przy źle napisanym wzorcu szesnaście.
    /// Porównanie dwóch długości nie zależy od tego, jak szybki i czym zajęty jest komputer.
    /// </summary>
    [Theory]
    [InlineData("a")]
    [InlineData("token")]
    [InlineData("password= ")]
    [InlineData("-----BEGIN PRIVATE KEY-----")]
    [InlineData("password=a ")]
    [InlineData("Password=\"")]
    [InlineData("token:[\"")]
    [InlineData("<Password>")]
    [InlineData("<token ")]
    [InlineData("a@a.")]
    [InlineData("Authorization ")]
    [InlineData("token%3D")]
    [InlineData(";password")]
    [InlineData("c:/Users/")]
    [InlineData("c:/Users/ ")]
    [InlineData("c:/Users/a'")]
    public void Long_text_is_checked_quickly(string part)
    {
        // Długość rośnie, aż pomiar trwa tyle, że da się go z czymś porównać; zły wzorzec staje na krótkim tekście.
        var count = 1_000 / part.Length;
        while (Enumerable.Range(0, 3).Min(_ => Measure(Repeat(count))) < TimeSpan.FromMilliseconds(10) && count * part.Length < 500_000)
        {
            count *= 2;
        }

        // Najkrótszy z kilku pomiarów, bo inny program mógł akurat zabrać procesor.
        var (quarter, whole) = (Repeat(count), Repeat(count * 4));
        var (shorter, longer) = (TimeSpan.MaxValue, TimeSpan.MaxValue);
        for (var i = 0; i < 10; i++)
        {
            (shorter, longer) = (Min(shorter, Measure(quarter)), Min(longer, Measure(whole)));
            if (longer < (shorter * 8) + TimeSpan.FromMilliseconds(5))
            {
                return;
            }
        }

        Assert.Fail($"{quarter.Length} znaków: {shorter.TotalMilliseconds:0} ms, {whole.Length} znaków: {longer.TotalMilliseconds:0} ms");

        string Repeat(int times) => string.Concat(Enumerable.Repeat(part, times));

        static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

        static TimeSpan Measure(string text)
        {
            var watch = Stopwatch.StartNew();
            SecretRedactor.Data(text);
            return watch.Elapsed;
        }
    }
}
