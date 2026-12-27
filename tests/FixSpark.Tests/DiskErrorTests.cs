using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class DiskErrorTests
{
    /// <summary>.NET opisuje błędy po angielsku, więc osoba najpierw czyta wyjaśnienie po polsku.</summary>
    [Fact]
    public void Known_errors_are_explained_in_Polish()
    {
        Assert.Equal("Nie ma takiego folderu albo pliku. Może dysk jest odłączony?", DiskError.Text(new DirectoryNotFoundException("Could not find a part of the path.")));
        Assert.Equal("Nie ma takiego folderu albo pliku. Może dysk jest odłączony?", DiskError.Text(new DriveNotFoundException("Could not find the drive.")));
        Assert.Equal("Nie ma takiego folderu albo pliku. Może dysk jest odłączony?", DiskError.Text(new FileNotFoundException("Could not find file.")));
        Assert.Equal("Brak prawa dostępu.", DiskError.Text(new UnauthorizedAccessException("Access to the path is denied.")));
        Assert.Equal("Ta ścieżka jest za długa.", DiskError.Text(new PathTooLongException("The path is too long.")));
        Assert.Equal("Ta ścieżka jest nieprawidłowa.", DiskError.Text(new ArgumentException("Illegal characters in path.")));
    }

    [Theory]
    [InlineData(112, "Na dysku brakuje miejsca.")]
    [InlineData(39, "Na dysku brakuje miejsca.")]
    [InlineData(32, "Plik jest używany przez inny program.")]
    [InlineData(19, "Dysk jest tylko do odczytu.")]
    [InlineData(21, "Dysk jest odłączony albo niedostępny.")]
    [InlineData(53, "Dysk jest odłączony albo niedostępny.")]
    [InlineData(1167, "Dysk jest odłączony albo niedostępny.")]
    [InlineData(5000, "Windows zgłosił błąd: angielski tekst")]
    public void Windows_codes_are_explained(int code, string text) =>
        Assert.Equal(text, DiskError.Text(new IOException("angielski tekst", unchecked((int)0x80070000) | code)));

    [Fact]
    public void Own_text_stays()
    {
        Assert.Equal("Ta kopia jest uszkodzona.", DiskError.Text(new BackupException("Ta kopia jest uszkodzona.")));
        Assert.Equal("Ustawienia w kopii są uszkodzone.", DiskError.Text(new InvalidDataException("Ustawienia w kopii są uszkodzone.")));
    }
}
