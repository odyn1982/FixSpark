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
/// Najpierw zmiana nazwy, potem kopia, więc nikt nie zmieni danych, które właśnie się kopiują:
/// 1. „dane.nowe” dostaje plik <see cref="Marker"/> z nową nazwą poprzedniego folderu, a poprzedni folder plik <see cref="Claim"/> z miejscem, do którego idzie;
/// 2. poprzedni folder zmienia nazwę; od teraz jest prawdziwy, dopóki ma <see cref="Claim"/>;
/// 3. kopia do „dane.nowe” i zmiana nazwy na „dane”; od teraz prawdziwe są „dane”, a <see cref="Claim"/> znika.
/// Po przerwaniu następne uruchomienie kopiuje od nowa z odłożonego folderu. Kopii, której źródła już nie ma, nie używa nigdy.
/// </remarks>
public static class DataFolder
{
    public const string Name = "dane";

    /// <summary>W „dane.nowe” i potem w „dane”: gdzie jest odłożony poprzedni folder.</summary>
    internal const string Marker = "przeniesione.txt";

    /// <summary>W odłożonym folderze, dopóki nie ma go w nowym miejscu: folder programu, który go przenosi.</summary>
    internal const string Claim = "w-drodze.txt";

    private const string Retired = "-przeniesione-";
    private const string LockName = "fixspark.lock";
    private const string ToldName = "bez-zapisu.txt";
    private const int Tries = 10;

    /// <summary>Pliki, które mówią coś tylko o tym folderze: to nie dane i nie wolno ich przenosić.</summary>
    private static readonly string[] OwnFiles = [LockName, ToldName, Marker, Claim];

    /// <summary>Przerwa przed ponowieniem zmiany nazwy; testy ją skracają.</summary>
    internal static TimeSpan Pause { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <param name="programFolder">Folder, w którym leży FixSpark.exe.</param>
    /// <param name="old">Folder danych wersji 1.0.</param>
    /// <param name="isElevated">Uruchomiony jako administrator: przeniósłby dane tam, gdzie zwykły start nie może pisać, więc nie przenosi.</param>
    /// <exception cref="IOException">Danych nie da się teraz przenieść; nic nie zginęło, a następna próba dokończy.</exception>
    public static DataPlace Choose(string programFolder, string old, bool isElevated = false) => Choose(programFolder, old, _ => { }, isElevated);

    /// <param name="step">Wywoływane przed każdym krokiem; testy przerywają w nim pracę.</param>
    internal static DataPlace Choose(string programFolder, string old, Action<string> step, bool isElevated = false)
    {
        if (IsInside(old, programFolder))
        {
            return new(old, IsNewHere() ? $"FixSpark leży w folderze danych starszej wersji („{old}”), więc używa go dalej. Żeby dane były obok programu, przenieś FixSpark.exe do innego folderu, np. do Dokumentów." : null);
        }

        var (data, next) = (Path.Combine(programFolder, Name), Path.Combine(programFolder, Name + ".nowe"));
        if (isElevated && !HasData(data))
        {
            return !HasData(old) && FindRetired(old) is { } unfinished
                ? new(null, $"Dane FixSparka są w „{unfinished}”, a przenoszenie się nie dokończyło. FixSpark uruchomiony jako administrator ich nie przenosi. Zamknij go i uruchom zwykle.")
                : new(old, $"FixSpark działa jako administrator, więc używa danych z „{old}” i niczego nie przenosi. Lepiej uruchamiaj go zwykle.");
        }

        FileStream guard;
        try
        {
            step("blokada");
            CheckWritable(data);

            // Znikająca właśnie blokada drugiego uruchomienia daje w Windows przez chwilę „brak dostępu”.
            guard = Repeat("plik blokady", () => new FileStream(next + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose), ex => ex is UnauthorizedAccessException);
        }
        catch (Exception ex) when (IsForbidden(ex))
        {
            return !HasData(old) && FindRetired(old) is { } waiting
                ? new(null, $"Dane FixSparka są w „{waiting}”, a przenoszenie się nie dokończyło, bo FixSpark nie może teraz zapisywać w swoim folderze „{programFolder}”. Nic nie zginęło. Przywróć prawo zapisu i spróbuj ponownie.")
                : HasData(data)
                ? new(old, $"Ustawienia FixSparka są w „{data}”{Waiting(data, "")}. FixSpark nie może tam teraz zapisywać, więc na razie zaczyna w „{old}”. Przenieś cały folder „{programFolder}” tam, gdzie możesz zapisywać pliki, np. do Dokumentów, a wszystko wróci.")
                : new(old, !IsNewHere() ? null : $"FixSpark nie może zapisywać w swoim folderze „{programFolder}”, więc dane są w „{old}”."
                    + " Żeby były obok programu, przenieś go do folderu, w którym możesz zapisywać pliki, np. do Dokumentów.");
        }
        catch (IOException ex) when (FolderLock.IsInUse(ex))
        {
            return new(null, null);
        }

        using (guard)
        {
            var retired = Read(Path.Combine(next, Marker));
            var isUnfinished = retired is not null && Read(Path.Combine(retired, Claim)) == programFolder;
            if (HasData(data))
            {
                step("sprzątanie");
                if (isUnfinished)
                {
                    return new(data, Unpublished(retired!));
                }

                SafeFile.TryDeleteFolder(next);
                if (Read(Path.Combine(data, Marker)) is { } moved && Read(Path.Combine(moved, Claim)) == programFolder)
                {
                    TryDeleteClaim(moved); // Program zginął zaraz po ostatniej zmianie nazwy.
                }

                return new(data, HasData(old)
                    ? $"W „{old}” są osobne dane starszej wersji FixSparka albo innej jego kopii{Waiting(old)}. Ten FixSpark ich nie używa. Gdy nie są potrzebne, usuń ten folder."
                    : null);
            }

            if (isUnfinished)
            {
                return Finish(retired!);
            }

            step("usunięcie niepełnej kopii");
            if (Directory.Exists(next))
            {
                Directory.Delete(next, recursive: true); // Jej źródło jest już gdzie indziej, więc mogła wyjść także stamtąd.
            }

            return FindRetired(old) is { } abandoned ? Finish(abandoned)
                : HasData(old) ? Finish(PutAway(old))
                : new(data, null);
        }

        // O braku prawa zapisu wystarczy powiedzieć raz.
        bool IsNewHere()
        {
            var told = Path.Combine(old, ToldName);
            try
            {
                if (File.Exists(told) && File.ReadAllText(told) == programFolder)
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

        // Odłożony folder ma jednego przenoszącego: tego z pliku Claim. Null = folderu używa ktoś inny.
        string? PutAway(string source)
        {
            // Windows nie zmieni nazwy folderu, w którym działający FixSpark trzyma otwartą blokadę, a tu powie to od razu i po ludzku.
            using (var isFree = FolderLock.TryTake(source))
            {
                if (isFree is null)
                {
                    return null;
                }
            }

            var target = $"{source}{Retired}{SafeFile.Stamp()}";
            try
            {
                step("znacznik");
                Directory.CreateDirectory(next);
                SafeFile.WriteText(Path.Combine(next, Marker), target);
                step("znak w poprzednim folderze");
                SafeFile.WriteText(Path.Combine(source, Claim), programFolder);
                RepeatMove("odłożenie poprzedniego folderu", () => Directory.Move(source, target));
                return target;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nic się jeszcze nie zmieniło: prawdziwy jest poprzedni folder.
                TryDeleteClaim(source);
                SafeFile.TryDeleteFolder(next);
                throw new IOException($"Nie da się przenieść danych z „{source}”, bo używa ich inny program. Zamknij starszą wersję FixSparka i okna z tym folderem. Nic nie zginęło.", ex);
            }
        }

        DataPlace Finish(string? source)
        {
            if (source is null)
            {
                return new(null, "Starsza wersja FixSparka jest jeszcze otwarta. Zamknij ją, a potem naciśnij „Spróbuj ponownie”. Nowa wersja przeniesie wtedy Twoje dane do swojego folderu.");
            }

            try
            {
                step("blokada odłożonego folderu");
                using var isMine = FolderLock.TryTake(source);
                if (isMine is null)
                {
                    return new(null, null); // Kończy to właśnie druga kopia programu.
                }

                if (Read(Path.Combine(source, Claim)) is not { } mover)
                {
                    return new(null, null); // Druga kopia skończyła przed chwilą; następna próba zobaczy to od początku.
                }

                step("miejsce na kopię");
                Directory.CreateDirectory(next);
                SafeFile.WriteText(Path.Combine(next, Marker), source);
                if (mover != programFolder)
                {
                    step("przejęcie");
                    SafeFile.WriteText(Path.Combine(source, Claim), programFolder);
                }

                Clear(next);
                Copy(source, next, step);
                if (HasData(data))
                {
                    return new(data, Unpublished(source));
                }

                RepeatMove("usunięcie pustego folderu", () =>
                {
                    if (Directory.Exists(data))
                    {
                        Directory.Delete(data, recursive: true); // Najwyżej plik blokady, zobacz HasData.
                    }
                });
                RepeatMove("nowy folder", () => Directory.Move(next, data));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Dane FixSparka są bezpieczne w „{source}”, ale nie udało się ich jeszcze skopiować obok programu. Spróbuj ponownie, a FixSpark dokończy.\n\n{ex.Message}", ex);
            }

            step("koniec");
            TryDeleteClaim(source);
            return new(data, $"Dane FixSparka są teraz obok programu, w folderze „{data}”. Poprzednie zostały jako zapas w „{source}”.");
        }

        string Unpublished(string source) =>
            $"Poprzednie ustawienia FixSparka są w „{source}”{Waiting(source, "")}. Nie dało się ich przenieść, bo w „{data}” są już inne dane. Żeby do nich wrócić, zamknij FixSpark, zmień nazwę folderu „{Name}” i uruchom program jeszcze raz.";

        void RepeatMove(string name, Action action) => Repeat(name, () => { action(); return true; }, ex => ex is IOException or UnauthorizedAccessException);

        // Skaner antywirusowy trzyma świeże pliki chwilę, a otwarty folder dłużej.
        T Repeat<T>(string name, Func<T> action, Func<Exception, bool> isShort)
        {
            for (var tries = 1; ; tries++)
            {
                try
                {
                    step(name);
                    return action();
                }
                catch (Exception ex) when (tries < Tries && isShort(ex))
                {
                    Thread.Sleep(Pause);
                }
            }
        }
    }

    /// <summary>Folder odłożony przez kopię programu, która nie dokończyła przenoszenia; dopóki ma <see cref="Claim"/>, jest jedynym prawdziwym miejscem.</summary>
    private static string? FindRetired(string source)
    {
        var parent = Path.GetDirectoryName(source)!;
        foreach (var folder in Directory.Exists(parent) ? Directory.GetDirectories(parent, Path.GetFileName(source) + Retired + "*") : [])
        {
            if (Read(Path.Combine(folder, Claim)) is not { } mover)
            {
                continue;
            }

            // Tamta kopia zginęła zaraz po ostatniej zmianie nazwy, więc dane są już u niej.
            var target = Path.Combine(mover, Name);
            if (HasData(target) && Read(Path.Combine(target, Marker)) == folder)
            {
                continue;
            }

            return folder;
        }

        return null;
    }

    private static void TryDeleteClaim(string folder)
    {
        try
        {
            File.Delete(Path.Combine(folder, Claim));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Zniknie przy następnym uruchomieniu.
        }
    }

    /// <summary>Usuwa resztki poprzedniej próby, a znacznik zostawia.</summary>
    private static void Clear(string folder)
    {
        foreach (var left in Directory.GetDirectories(folder))
        {
            Directory.Delete(left, recursive: true);
        }

        foreach (var left in Directory.GetFiles(folder).Where(file => Path.GetFileName(file) != Marker))
        {
            File.Delete(left);
        }
    }

    private static bool IsInside(string folder, string path)
    {
        static string Full(string value) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)) + Path.DirectorySeparatorChar;

        return Full(path).StartsWith(Full(folder), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Czy jest tam coś oprócz blokady, notatek o samym folderze i resztek przerwanego zapisu.</summary>
    internal static bool HasData(string folder)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(path => !OwnFiles.Contains(Path.GetFileName(path)) && !path.EndsWith(".tmp", StringComparison.Ordinal));
        }
        catch (UnauthorizedAccessException)
        {
            return true; // Folder innego konta Windows: nie wiadomo, więc nie wolno go zastąpić.
        }
    }

    private static string Waiting(string folder, string advice = ". Żeby wyszły, uruchom tamtą wersję")
    {
        var queue = Path.Combine(folder, "kolejka");
        var count = Directory.Exists(queue) ? Directory.GetDirectories(queue).Length : 0;
        return count == 0 ? "" : $". Zgłoszenia, które tam czekają na wysłanie: {count}{advice}";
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

    private static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static void Copy(string from, string to, Action<string> step)
    {
        step("kopia folderu " + Path.GetFileName(from));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from).Where(file => !OwnFiles.Contains(Path.GetFileName(file))))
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
