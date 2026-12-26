using System.Diagnostics;
using System.Runtime.InteropServices;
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
    [InlineData("Klucz API: TAJNEabcdef", "Klucz API: ***")]
    [InlineData("klucz_api: TAJNEabcdef", "klucz_api: ***")]
    [InlineData("klucz do API = TAJNEabcdef", "klucz do API = ***")]
    [InlineData("API key: TAJNEabcdef", "API key: ***")]
    [InlineData("klucz=TAJNEabcdef", "klucz=***")]
    [InlineData("klucz: TAJNEabcdef123456", "klucz: ***")]
    [InlineData("Cookie: ASP.NET_SessionId=TAJNEabc; .AUTH=TAJNEdef\nHost: x", "Cookie: ***\nHost: x")]
    [InlineData("Set-Cookie: sessionid=TAJNEabc; Path=/; HttpOnly", "Set-Cookie: ***")]
    [InlineData("{\"Cookie\":\"a=TAJNE; b=TAJNE\",\"x\":1}", "{\"Cookie\":\"***\",\"x\":1}")]
    [InlineData("{\"Set-Cookie\":[\"a=TAJNE; Path=/\"],\"x\":1}", "{\"Set-Cookie\":***,\"x\":1}")]
    [InlineData("AccountName=x;AccountKey=TAJNEabc==;EndpointSuffix=y", "AccountName=x;AccountKey=***;EndpointSuffix=y")]
    [InlineData("https://x.example.com/a?sv=2020&sig=TAJNE%2Fabc&se=1", "https://x.example.com/a?sv=2020&sig=***&se=1")]
    [InlineData("https://x.example.com/a?X-Amz-Signature=TAJNE&a=1", "https://x.example.com/a?X-Amz-Signature=***&a=1")]
    [InlineData("user=jan&pass=TAJNE", "user=jan&pass=***")]
    [InlineData("passphrase=TAJNE", "passphrase=***")]
    [InlineData("credentials: TAJNE", "credentials: ***")]
    [InlineData("PIN: 1234TAJNE", "PIN: ***")]
    [InlineData("pin=123456", "pin=***")]
    [InlineData("{\"pin\":\"1234\",\"pass\":\"TAJNE\"}", "{\"pin\":\"***\",\"pass\":\"***\"}")]
    [InlineData("{\"bearer\": \"TAJNEabcdef\"}", "{\"bearer\": \"***\"}")]
    [InlineData("{\"tokenValue\": \"TAJNE\"}", "{\"tokenValue\": \"***\"}")]
    [InlineData("{\"apiKeyValue\": \"TAJNE\"}", "{\"apiKeyValue\": \"***\"}")]
    [InlineData("{\"passwordHash\": \"TAJNE\"}", "{\"passwordHash\": \"***\"}")]
    [InlineData("program --password TAJNE --user jan", "program --password *** --user jan")]
    [InlineData("program --db-password \"Ala ma TAJNE\" -x", "program --db-password \"***\" -x")]
    [InlineData("program --api-key=TAJNE -x", "program --api-key=*** -x")]
    [InlineData("Connect -Password 'Ala ma TAJNE' -x", "Connect -Password '***' -x")]
    [InlineData("password:\n  TAJNE\ndalej", "password:\n  ***\ndalej")]
    [InlineData("token=\r\nTAJNE", "token=\r\n***")]
    [InlineData("Klucz API:\nTAJNE", "Klucz API:\n***")]
    [InlineData("{\"password\":\n  \"Ala ma TAJNE\"}", "{\"password\":\n  \"***\"}")]
    public void Other_names_of_secrets_are_known(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.Text(text));
        Assert.Equal(expected, SecretRedactor.Text(expected));
    }

    /// <summary>Hasło podane w zdaniu ma co najmniej 6 znaków, w tym literę i cyfrę. Bez tego to zwykłe zdanie o haśle.</summary>
    [Theory]
    [InlineData("hasło użytkownika: TAJNE99x", "hasło użytkownika: ***")]
    [InlineData("Haslo uzytkownika: TAJNE99x", "Haslo uzytkownika: ***")]
    [InlineData("hasło to TAJNE99x, a login to jan", "hasło to ***, a login to jan")]
    [InlineData("hasło do konta jan: TAJNE1!x", "hasło do konta jan: ***")]
    [InlineData("Hasło administratora = 1TAJNE!x", "Hasło administratora = ***")]
    [InlineData("hasło tymczasowe to: TAJNE2026!", "hasło tymczasowe to: ***")]
    [InlineData("hasło do programu to TAJNE2026", "hasło do programu to ***")]
    public void Passwords_in_sentences_are_hidden(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.Text(text));
        Assert.Equal(expected, SecretRedactor.Text(expected));
    }

    [Theory]
    [InlineData("token=[\"a]TAJNE\",\"b\"] x", "token=*** x")]
    [InlineData("token=[\\\"TAJNE\\\"] x", "token=*** x")]
    [InlineData("token=[C:\\TAJNE\\a] x", "token=*** x")]
    [InlineData("x eyJTAJNEabc.eyJTAJNE.TAJNE y", "x *** y")]
    [InlineData("?t=eyJTAJNEabc.eyJTAJNE.TAJNE", "?t=***")]
    [InlineData("Connect -Password TAJNE1 -x", "Connect -Password *** -x")]
    [InlineData("program --password tajne -x", "program --password *** -x")]
    [InlineData("klucz = TAJNEabcdef123456", "klucz = ***")]
    public void Secrets_near_ordinary_words_are_still_hidden(string text, string expected) => Assert.Equal(expected, SecretRedactor.Text(text));

    /// <summary>Wartości są sklejane, bo repozytorium jest publiczne i szukają w nim automaty do prawdziwych kluczy.</summary>
    [Theory]
    [InlineData("AKIA", "TAJNETAJNETAJNE1")]
    [InlineData("AIza", "SyTAJNETAJNETAJNETAJNETAJNETAJNE123")]
    [InlineData("xoxb", "-1234-TAJNE-TAJNE")]
    [InlineData("xoxp", "-1234-TAJNE-TAJNE")]
    [InlineData("sk_live", "_TAJNETAJNETAJNETAJNE")]
    [InlineData("sk_test", "_TAJNETAJNETAJNETAJNE")]
    [InlineData("glpat", "-TAJNETAJNETAJNETAJNE")]
    public void Keys_are_known_by_their_shape(string start, string rest)
    {
        Assert.Equal("ustaw *** i dalej", SecretRedactor.Text($"ustaw {start}{rest} i dalej"));
        Assert.Equal("ustaw *** i dalej", SecretRedactor.Tokens($"ustaw {start}{rest} i dalej"));
    }

    [Fact]
    public void Slack_webhook_address_loses_its_secret_part() => Assert.Equal(
        "https://hooks.slack.com/services/*** dalej",
        SecretRedactor.Text("https://hooks.slack.com/" + "services/T000/B000/TAJNEabcdef dalej"));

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
    [InlineData("Nie mam klucza, bo klucz do szafy leży na stole")]
    [InlineData("Klucz: niebieski, obok drzwi")]
    [InlineData("Klucz API nie działa, a klucz w tabeli się powtarza")]
    [InlineData("Złamany pin wtyczki. Pin: 13 jest krzywy, a pin 1234 nie")]
    [InlineData("Cookie: okno z pytaniem zasłania przycisk")]
    [InlineData("Testy: pass: 12, fail: 3")]
    [InlineData("Hasło nie działa po zmianie, token też")]
    [InlineData("Hasło:\n- pole jest puste\n- przycisk nie działa")]
    [InlineData("Podpis (signature) jest pod spodem: obok ceny")]
    [InlineData("compass=północ, bypass=1")]
    [InlineData("-hasło nie działa po zmianie")]
    [InlineData("Lista:\n-token wygasa za szybko\n-hasło nie działa")]
    [InlineData("Klucz = SKU")]
    [InlineData("Klucz = EAN + kraj")]
    [InlineData("hasło użytkownika: admin")]
    [InlineData("hasło to nie problem")]
    [InlineData("hasło to 8 znaków minimum")]
    [InlineData("hasło to minimum 12 znaków")]
    [InlineData("Hasło nie działa: błąd 500")]
    [InlineData("Hasło nie działa: błąd404")]
    [InlineData("Hasło jest puste, numer AB-12345")]
    [InlineData("hasło w wersji 1.41.0 nie działa")]
    [InlineData("hasło to pole w oknie nr 12345a")]
    [InlineData("Hasło wygasa: 2026-12-26T14:05")]
    [InlineData("hasło zmienione: 26.12.2026")]
    [InlineData("Hasło do sklepu: https://example.com/a1")]
    [InlineData("Okno Hasło ma układ: 640x440px")]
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
    /// Porównanie dwóch długości nie zależy od tego, jak szybki jest komputer, a czas procesora od tego, czym jest zajęty.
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
    [InlineData("Cookie: ")]
    [InlineData("cookie: a")]
    [InlineData("klucz ")]
    [InlineData("klucz: 1a")]
    [InlineData("password:\n")]
    [InlineData("password: \n ")]
    [InlineData("-password ")]
    [InlineData("--")]
    [InlineData("-token\t")]
    [InlineData("pin:1")]
    [InlineData("api ")]
    [InlineData("hooks.slack.com/services/")]
    [InlineData("AKIA")]
    [InlineData("xoxb-")]
    [InlineData("\\", "token=[")]
    [InlineData("\\", "\"token\":[")]
    [InlineData("\\", "token=[\"")]
    [InlineData("eyJaaaa-")]
    [InlineData("hasło ")]
    [InlineData("hasło to ")]
    [InlineData("hasło do a ")]
    [InlineData("hasło nowe konta: ")]
    [InlineData("a", "hasło: ")]
    [InlineData(" ", "hasło to")]
    [InlineData("-hasło ")]
    [InlineData("-hasło A")]
    [InlineData("klucz = a ")]
    public void Long_text_is_checked_quickly(string part, string start = "")
    {
        // Długość rośnie, aż pomiar trwa tyle, że da się go z czymś porównać; zły wzorzec staje na krótkim tekście.
        var count = 1_000 / part.Length;
        while (Enumerable.Range(0, 3).Min(_ => Measure(Repeat(count))) < TimeSpan.FromMilliseconds(10) && count * part.Length < 500_000)
        {
            count *= 2;
        }

        // Najkrótszy z kilku pomiarów, bo pierwsze są wolniejsze, a pamięć bywa akurat porządkowana.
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

        string Repeat(int times) => start + string.Concat(Enumerable.Repeat(part, times));

        static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

        static TimeSpan Measure(string text)
        {
            var started = ThreadTime();
            SecretRedactor.Data(text);
            return ThreadTime() - started;
        }
    }

    /// <summary>Ile procesora zużył ten wątek. Na zajętym komputerze dłuższy pomiar jest częściej przerywany, więc zegar przesadza właśnie w nim.</summary>
    private static TimeSpan ThreadTime()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.True(QueryThreadCycleTime(GetCurrentThread(), out var cycles));
            return TimeSpan.FromMicroseconds(cycles / 3000d); // Około 3 GHz; liczą się tylko proporcje.
        }

        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(0, ClockGetTime(3, out var time)); // CLOCK_THREAD_CPUTIME_ID
            return TimeSpan.FromSeconds(time.Seconds) + TimeSpan.FromMicroseconds(time.Nanoseconds / 1000d);
        }

        return Stopwatch.GetElapsedTime(0);
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryThreadCycleTime(nint thread, out ulong cycles);

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int ClockGetTime(int clock, out TimeSpec time);

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public nint Seconds;
        public nint Nanoseconds;
    }
}
