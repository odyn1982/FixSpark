namespace FixSpark.Core;

/// <summary>Folder danych na to uruchomienie.</summary>
/// <param name="Path">Null = na razie żaden: starszy FixSpark jeszcze działa albo drugi właśnie przenosi dane.</param>
/// <param name="Notice">Co osoba powinna wiedzieć o miejscu danych; null, gdy nic nowego.</param>
public sealed record DataPlace(string? Path, string? Notice);

/// <summary>
/// Ustala, gdzie są dane: w podfolderze „dane” obok FixSpark.exe. Dane starszej wersji z %APPDATA%\FixSpark przenosi tam raz.
/// W każdej chwili dokładnie jedno miejsce jest prawdziwe, bo z dwóch kolejek te same zgłoszenia wyszłyby dwa razy.
/// </summary>
/// <remarks>
/// Kolejność: pełna kopia w „dane.nowe”, zapisany plik <see cref="Marker"/>, zmiana nazwy starego folderu (od teraz prawdziwa jest kopia),
/// zmiana nazwy „dane.nowe” na „dane”. Po przerwaniu następne uruchomienie kończy albo zaczyna od nowa.
/// </remarks>
public static class DataFolder
{
    public const string Name = "dane";

    /// <summary>Jest w kopii, gdy jest cała; w środku jest nowa nazwa starego folderu.</summary>
    internal const string Marker = "przeniesione.txt";

    private const string LockName = "fixspark.lock";
    private const string ToldName = "bez-zapisu.txt";
    private const int MoveTries = 10;

    /// <param name="programFolder">Folder, w którym leży FixSpark.exe.</param>
    /// <param name="old">Folder danych wersji 1.0.</param>
    /// <exception cref="IOException">Danych nie da się przenieść; nic nie zginęło.</exception>
    public static DataPlace Choose(string programFolder, string old) => Choose(programFolder, old, _ => { });

    /// <param name="step">Wywoływane przed każdym krokiem; testy przerywają w nim pracę.</param>
    internal static DataPlace Choose(string programFolder, string old, Action<string> step)
    {
        var (data, next) = (Path.Combine(programFolder, Name), Path.Combine(programFolder, Name + ".nowe"));
        FileStream guard;
        try
        {
            step("blokada");
            CheckWritable(data);
            guard = new FileStream(next + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (IsForbidden(ex))
        {
            return new(old, !IsNewHere() ? null : $"FixSpark nie może zapisywać w swoim folderze „{programFolder}”, więc dane są w „{old}”."
                + (HasData(data) ? $" Obok programu jest już folder z innymi danymi („{data}”), do którego też nie może pisać." : " Żeby były obok programu, przenieś go do folderu, w którym możesz zapisywać pliki, np. do Dokumentów."));
        }
        catch (IOException ex) when (FolderLock.IsInUse(ex))
        {
            return new(null, null);
        }

        using (guard)
        {
            if (HasData(data))
            {
                step("sprzątanie");
                SafeFile.TryDeleteFolder(next);
                return new(data, HasData(old)
                    ? $"W „{old}” są osobne dane starszej wersji FixSparka albo innej jego kopii{Waiting(old)}. Ten FixSpark ich nie używa. Gdy nie są potrzebne, usuń ten folder."
                    : null);
            }

            if (ReadMarker(next) is { } finished && (Directory.Exists(finished) || !HasData(old)))
            {
                return Publish(finished); // Stary folder był już odłożony, więc prawdziwa jest kopia.
            }

            step("usunięcie niepełnej kopii");
            if (Directory.Exists(next))
            {
                Directory.Delete(next, recursive: true);
            }

            if (!HasData(old))
            {
                return new(data, null);
            }

            return Move();
        }

        // O braku prawa zapisu wystarczy powiedzieć raz. Inaczej jest, gdy obok programu są dane, których teraz nie widać.
        bool IsNewHere()
        {
            var told = Path.Combine(old, ToldName);
            try
            {
                if (!HasData(data) && File.Exists(told) && File.ReadAllText(told) == programFolder)
                {
                    return false;
                }

                Directory.CreateDirectory(old);
                File.WriteAllText(told, programFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Najwyżej powie to drugi raz.
            }

            return true;
        }

        DataPlace Move()
        {
            var retired = $"{old}-przeniesione-{SafeFile.Stamp()}";
            using (var isFree = FolderLock.TryTake(old))
            {
                if (isFree is null)
                {
                    return new(null, "Starsza wersja FixSparka jest jeszcze otwarta. Zamknij ją, a potem naciśnij „Spróbuj ponownie”. Nowa wersja przeniesie wtedy Twoje dane do swojego folderu.");
                }

                Copy(old, next, step);
                step("znacznik");
                SafeFile.WriteText(Path.Combine(next, Marker), retired);
            }

            for (var tries = 1; ; tries++)
            {
                step("odłożenie starego folderu");
                try
                {
                    Directory.Move(old, retired);
                    return Publish(retired);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skaner antywirusowy trzyma plik chwilę, a otwarty folder albo starszy FixSpark dłużej.
                    if (tries == MoveTries)
                    {
                        SafeFile.TryDeleteFolder(next);
                        throw new IOException($"Nie da się przenieść danych z „{old}”, bo używa ich inny program. Zamknij starszą wersję FixSparka i okna z tym folderem. Nic nie zginęło.", ex);
                    }

                    Thread.Sleep(200);
                }
            }
        }

        DataPlace Publish(string retired)
        {
            step("usunięcie pustego folderu");
            if (Directory.Exists(data))
            {
                Directory.Delete(data, recursive: true); // Najwyżej plik blokady, zobacz HasData.
            }

            step("nowy folder");
            Directory.Move(next, data);
            step("koniec");
            return new(data, $"Dane FixSparka są teraz obok programu, w folderze „{data}”. Poprzednie zostały jako zapas w „{retired}”.");
        }
    }

    /// <summary>Czy jest tam coś oprócz blokady, notatki o braku prawa zapisu i resztek przerwanego zapisu.</summary>
    internal static bool HasData(string folder)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(path => Path.GetFileName(path) is not (LockName or ToldName) && !path.EndsWith(".tmp", StringComparison.Ordinal));
        }
        catch (UnauthorizedAccessException)
        {
            return true; // Folder innego konta Windows: nie wiadomo, więc nie wolno go zastąpić.
        }
    }

    private static string Waiting(string folder)
    {
        var queue = Path.Combine(folder, "kolejka");
        var count = Directory.Exists(queue) ? Directory.GetDirectories(queue).Length : 0;
        return count == 0 ? "" : $". Zgłoszenia, które tam czekają na wysłanie: {count}. Żeby wyszły, uruchom tamtą wersję";
    }

    /// <summary>Folder może nie istnieć, a wtedy wystarczy, że da się go utworzyć.</summary>
    private static void CheckWritable(string data)
    {
        Directory.CreateDirectory(data);
        var probe = SafeFile.TemporaryPath(Path.Combine(data, "proba"));
        File.WriteAllBytes(probe, []);
        File.Delete(probe);
    }

    // Brak prawa albo nośnik tylko do odczytu (19); inne kłopoty z dyskiem to nie powód, żeby szukać innego miejsca.
    private static bool IsForbidden(Exception ex) => ex is UnauthorizedAccessException || (OperatingSystem.IsWindows() && ex is IOException && (ex.HResult & 0xFFFF) == 19);

    private static string? ReadMarker(string folder)
    {
        var path = Path.Combine(folder, Marker);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static void Copy(string from, string to, Action<string> step)
    {
        step("kopia folderu " + Path.GetFileName(from));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from).Where(file => Path.GetFileName(file) is not (LockName or ToldName or Marker)))
        {
            step("kopia pliku " + Path.GetFileName(file));
            using var source = File.OpenRead(file);
            using var target = new FileStream(Path.Combine(to, Path.GetFileName(file)), FileMode.CreateNew, FileAccess.Write);
            source.CopyTo(target);
            target.Flush(flushToDisk: true);
        }

        foreach (var folder in Directory.GetDirectories(from))
        {
            Copy(folder, Path.Combine(to, Path.GetFileName(folder)), step);
        }
    }
}
