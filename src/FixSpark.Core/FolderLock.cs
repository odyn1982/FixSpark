namespace FixSpark.Core;

/// <summary>
/// Pilnuje, żeby folder z ustawieniami i kolejką miał jednego właściciela, bo druga kolejka wysłałaby zgłoszenia drugi raz.
/// To otwarty plik, a nie muteks: działa także między sesjami Windows, a po awarii zwalnia go system.
/// </summary>
public static class FolderLock
{
    /// <returns>Blokada do końca działania programu albo null, gdy folderu używa inny FixSpark.</returns>
    /// <exception cref="UnauthorizedAccessException">Do folderu nie da się pisać.</exception>
    /// <exception cref="IOException">Folderu nie da się utworzyć.</exception>
    public static IDisposable? TryTake(string folder)
    {
        Directory.CreateDirectory(folder);
        try
        {
            return new FileStream(Path.Combine(folder, "fixspark.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
