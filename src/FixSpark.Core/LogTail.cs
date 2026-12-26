using System.Text;

namespace FixSpark.Core;

/// <summary>Ostatnie wiersze dziennika programu.</summary>
internal static class LogTail
{
    public const int MaxLines = 300;

    // Dziennik z bardzo długimi wierszami nie może zająć całej pamięci.
    private const int MaxBytes = 2 * 1024 * 1024;

    /// <summary>Czyta koniec dziennika, także wtedy, gdy program właśnie go zapisuje.</summary>
    /// <exception cref="IOException">Nie da się odczytać pliku.</exception>
    /// <exception cref="UnauthorizedAccessException">Brak dostępu do pliku.</exception>
    public static string Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> mark = stackalloc byte[2];
        var isUtf16 = stream.ReadAtLeast(mark, 2, throwOnEndOfStream: false) == 2 && mark is [0xFF, 0xFE];

        // Rozmiar ustalony raz: program może dopisywać szybciej, niż czytamy. Parzysty początek nie rozcina znaków UTF-16.
        var start = Math.Max(0, stream.Length - MaxBytes) & ~1L;
        stream.Position = start;
        var bytes = new byte[stream.Length - start];
        bytes = bytes[..stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)];
        if (start > 0 && !isUtf16)
        {
            // Pierwszy wiersz jest niecały i może zaczynać się w środku znaku.
            bytes = bytes[(Array.IndexOf(bytes, (byte)'\n') + 1)..];
        }

        var text = (isUtf16 ? Encoding.Unicode.GetString(bytes) : Decode(bytes))
            .TrimStart('\uFEFF').ReplaceLineEndings("\n").TrimEnd('\n');
        var lines = text.Split('\n');
        return string.Join('\n', lines.Skip(Math.Max(start > 0 && isUtf16 ? 1 : 0, lines.Length - MaxLines)));
    }

    /// <summary>UTF-8, a gdy to nie jest UTF-8, polskie kodowanie starszych programów.</summary>
    private static string Decode(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException) when (!IsCutUtf8(bytes))
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.UTF8.GetString(bytes);
        }
    }

    /// <summary>Program nie dopisał jeszcze ostatniego znaku: wszystko przed nim jest poprawne.</summary>
    private static bool IsCutUtf8(byte[] bytes)
    {
        var last = bytes.Length - 1;
        while (last >= 0 && bytes.Length - last < 4 && (bytes[last] & 0xC0) == 0x80)
        {
            last--;
        }

        return last >= 0 && bytes[last] >= 0xC0 && System.Text.Unicode.Utf8.IsValid(bytes.AsSpan(0, last));
    }
}
