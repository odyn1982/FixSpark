using System.Globalization;

namespace FixSpark.Core;

/// <summary>Rozmiar pliku po polsku, niezależnie od ustawień Windows.</summary>
internal static class FileSize
{
    public static string Text(long bytes) => bytes switch
    {
        < 1024 => $"{bytes.ToString(CultureInfo.InvariantCulture)} B",
        < 1024 * 1024 => $"{(bytes / 1024).ToString(CultureInfo.InvariantCulture)} KB",
        _ => $"{(bytes / 1024.0 / 1024).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',')} MB",
    };
}
