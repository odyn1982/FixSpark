using System.Diagnostics;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class SecretRedactorTests
{
    [Theory]
    [InlineData("Authorization: Bearer abcTAJNE123.x-y_z", "Authorization: Bearer ***")]
    [InlineData("Authorization: Basic VEFKTkU6eA==", "Authorization: Basic ***")]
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
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }
}
