namespace FixSpark.Core;

/// <summary>Błąd dysku słowami dla osoby. .NET opisuje je po angielsku także w polskim Windows.</summary>
internal static class DiskError
{
    private const string Gone = "Dysk jest odłączony albo niedostępny.";

    public static string Text(Exception ex) => ex switch
    {
        BackupException or InvalidDataException => ex.Message, // Nasze teksty.
        // Przy odłączonym dysku błąd potrafi mówić o pliku, a nie o folderze.
        DirectoryNotFoundException or DriveNotFoundException or FileNotFoundException => "Nie ma takiego folderu albo pliku. Może dysk jest odłączony?",
        PathTooLongException => "Ta ścieżka jest za długa.",
        UnauthorizedAccessException => "Brak prawa dostępu.",
        ArgumentException or NotSupportedException => "Ta ścieżka jest nieprawidłowa.",
        _ => (ex.HResult & 0xFFFF0000) == 0x80070000 ? OfWindows(ex) : Other(ex),
    };

    private static string OfWindows(Exception ex) => (ex.HResult & 0xFFFF) switch
    {
        39 or 112 => "Na dysku brakuje miejsca.",
        32 or 33 => "Plik jest używany przez inny program.",
        19 => "Dysk jest tylko do odczytu.",

        // Dysk nie jest gotowy, a potem ścieżki sieciowe i wyjęte nośniki.
        21 or 51 or 53 or 55 or 59 or 64 or 65 or 67 or 121 or 433 or 1006 or 1167 or 1222 or 1231 => Gone,
        _ => Other(ex),
    };

    private static string Other(Exception ex) => $"Windows zgłosił błąd: {ex.Message}";
}
