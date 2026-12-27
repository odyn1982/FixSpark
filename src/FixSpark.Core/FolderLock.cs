namespace FixSpark.Core;

/// <summary>
/// Pilnuje, żeby folder z ustawieniami i kolejką miał jednego właściciela, bo druga kolejka wysłałaby zgłoszenia drugi raz.
/// To otwarty plik, a nie muteks: działa także między sesjami Windows, a po awarii zwalnia go system.
/// </summary>
public static class FolderLock
{
    internal const string LockName = "fixspark.lock";
    internal const string OwnerName = "fixspark.id";

    /// <returns>Blokada do końca działania programu albo null, gdy folderu używa inny FixSpark.</returns>
    /// <exception cref="UnauthorizedAccessException">Do folderu nie da się pisać.</exception>
    /// <exception cref="IOException">Folderu nie da się utworzyć albo dysk zgłasza błąd.</exception>
    public static IDisposable? TryTake(string folder)
    {
        Directory.CreateDirectory(folder);
        FileStream taken;
        try
        {
            taken = new FileStream(Path.Combine(folder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when (IsInUse(ex))
        {
            return null;
        }

        try
        {
            SafeFile.WriteText(Path.Combine(folder, OwnerName), Guid.NewGuid().ToString("N"));
            return taken;
        }
        catch
        {
            taken.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Znak bieżącego właściciela folderu, nowy przy każdym zajęciu. Po nim drugie uruchomienie znajduje pierwsze,
    /// bo do tego samego folderu mogą prowadzić różne ścieżki: skrót, litera dysku i ścieżka sieciowa.
    /// </summary>
    /// <returns>Null, gdy folder zajęła wersja, która go nie zapisuje.</returns>
    public static string? Owner(string folder)
    {
        var path = Path.Combine(folder, OwnerName);
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null; // Właśnie się zapisuje.
        }
    }

    // Windows: naruszenie udostępniania (32) albo blokady (33) pliku. Na Linuksie, gdzie działają testy: EWOULDBLOCK.
    internal static bool IsInUse(IOException ex) =>
        OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 32 or 33 : ex.HResult == 11;
}
