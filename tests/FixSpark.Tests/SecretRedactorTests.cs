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

    [Fact]
    public void Long_text_is_checked_quickly()
    {
        var watch = Stopwatch.StartNew();
        SecretRedactor.Text(new string('a', 1_000_000));
        SecretRedactor.Text(string.Concat(Enumerable.Repeat("token", 100_000)));
        SecretRedactor.Text(string.Concat(Enumerable.Repeat("password= ", 50_000)));
        SecretRedactor.Text(string.Concat(Enumerable.Repeat("-----BEGIN PRIVATE KEY-----", 20_000)));
        foreach (var part in new[] { "password=a ", "Password=\"", "token:[\"", "<Password>", "<token ", "a@a.", "Authorization ", "token%3D", ";password" })
        {
            SecretRedactor.Data(string.Concat(Enumerable.Repeat(part, 50_000)));
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }
}
