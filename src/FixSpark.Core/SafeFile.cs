using System.Text;

namespace FixSpark.Core;

/// <summary>Zapis przez plik obok: przerwany zapis nie niszczy starszego pliku.</summary>
internal static class SafeFile
{
    public static void WriteText(string path, string text)
    {
        var temporary = TemporaryPath(path);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }

            // Antywirus albo kopia zapasowa mogą trzymać stary plik przez ułamek sekundy.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temporary, path, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException && File.Exists(path))
                {
                    Thread.Sleep(20);
                }
            }
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    public static string TemporaryPath(string path) => $"{path}.{Guid.NewGuid():N}.tmp";

    /// <summary>Dopisek do nazwy odłożonego pliku.</summary>
    public static string Stamp() =>
        DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Sprzątanie: gdy plik jest zajęty, zostaje i nie przeszkadza.</summary>
    public static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Sprzątanie całego folderu, tak samo jak <see cref="TryDelete"/>.</summary>
    public static void TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
