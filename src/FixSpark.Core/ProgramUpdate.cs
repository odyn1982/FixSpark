using System.ComponentModel;
using System.Diagnostics;

namespace FixSpark.Core;

/// <summary>Uruchomiony program.</summary>
public interface IRunningProgram
{
    /// <summary>Null, dopóki działa.</summary>
    int? ExitCode { get; }
}

/// <summary>Podmiana pliku EXE, który właśnie działa, pod jego obecną nazwą, i powrót do poprzedniego.</summary>
/// <param name="program">Pełna ścieżka działającego pliku EXE.</param>
/// <param name="folder">Folder „aktualizacja” w danych.</param>
/// <param name="read">Wersja z pliku EXE FixSparka; null, gdy to coś innego.</param>
/// <param name="start">Uruchamia plik z argumentem.</param>
/// <param name="step">Wywoływane po każdym kroku; testy przerywają tu podmianę.</param>
public sealed class ProgramUpdate(
    string program, string folder, Func<string, Version?>? read = null, Func<string, string, IRunningProgram>? start = null, TimeProvider? time = null, Action<string>? step = null)
{
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    /// <summary>Argument nowej wersji przy pierwszym uruchomieniu.</summary>
    public const string UpdatedArgument = "--po-aktualizacji";

    /// <summary>Argument poprzedniej wersji, gdy nowa się nie uruchomiła.</summary>
    public const string FailedArgument = "--aktualizacja-nieudana";

    public string Folder { get; } = folder;

    internal string New => program + ".nowy";

    internal string Old => program + ".stary";

    internal string Bad => program + ".nieudany";

    private string Marker => Path.Combine(Folder, "uruchomiona.txt");

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Func<string, Version?> _read = read ?? ReadVersion;
    private readonly Func<string, string, IRunningProgram> _start = start ?? ((path, argument) => new Running(Process.Start(new ProcessStartInfo(path, argument) { UseShellExecute = false })!));

    private string Name => Path.GetFileName(program);

    /// <summary>Sprawdza, zanim cokolwiek się pobierze, czy obok programu da się zapisać.</summary>
    /// <exception cref="UpdateException">Nie da się.</exception>
    public void CheckPlace()
    {
        try
        {
            using var probe = new FileStream(SafeFile.TemporaryPath(program), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException($"W folderze „{Path.GetDirectoryName(program)}” nie da się zapisać, więc FixSpark nie podmieni się sam. Pobierz nową wersję ze strony wydania i wypakuj ją do zwykłego folderu, np. na pulpicie.", ex);
        }
    }

    /// <summary>Kładzie sprawdzoną nową wersję obok programu.</summary>
    /// <exception cref="UpdateException">Plik ma inną wersję albo nie da się go skopiować.</exception>
    public void Prepare(string file, Version version)
    {
        try
        {
            using (var source = File.OpenRead(file))
            using (var target = new FileStream(New, FileMode.Create, FileAccess.Write))
            {
                source.CopyTo(target);
                target.Flush(flushToDisk: true);
            }

            step?.Invoke("skopiowany");
            var found = _read(New);
            if (found is null || found != version)
            {
                SafeFile.TryDelete(New);
                throw new UpdateException(found is null
                    ? "Pobrany plik nie jest FixSparkiem."
                    : $"Pobrany plik ma wersję {found.ToString(3)}, a wydanie {version.ToString(3)}. Nie wiadomo, która jest prawdziwa.");
            }

            step?.Invoke("sprawdzony");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SafeFile.TryDelete(New);
            throw new UpdateException($"Nie da się zapisać nowej wersji obok programu: {DiskError.Text(ex)}", ex);
        }
    }

    /// <summary>
    /// Zamienia pliki przez dwie zmiany nazwy, bo działającego EXE nie da się nadpisać. Gdy druga się nie uda, cofa pierwszą.
    /// </summary>
    /// <exception cref="UpdateException">Nie udało się.</exception>
    public void Swap()
    {
        var isAside = false;
        try
        {
            if (!File.Exists(New))
            {
                throw new FileNotFoundException("Nie ma pliku z nową wersją.");
            }

            File.Delete(Old);
            step?.Invoke("usunięty dawny");
            Move(program, Old);
            isAside = true;
            step?.Invoke("odłożony stary");
            Move(New, program);
            step?.Invoke("podmieniony");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (isAside)
            {
                try
                {
                    Move(Old, program);
                }
                catch (Exception second) when (second is IOException or UnauthorizedAccessException)
                {
                    throw new UpdateException($"{DiskError.Text(ex)}\n\n{ByHand}", second);
                }
            }

            throw new UpdateException($"Nie udało się podmienić pliku „{Name}”: {DiskError.Text(ex)}", ex);
        }
    }

    private string ByHand => $"Zmień w folderze „{Path.GetDirectoryName(program)}” nazwę pliku „{Name}.stary” na „{Name}”. To działający FixSpark.";

    /// <summary>Antywirus przez chwilę trzyma świeżo zapisany program.</summary>
    private static void Move(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(from, to);
                return;
            }
            catch (Exception ex) when (attempt < 25 && ex is IOException or UnauthorizedAccessException && File.Exists(from) && !File.Exists(to))
            {
                Thread.Sleep(200);
            }
        }
    }

    /// <summary>Uruchamia nową wersję i czeka, aż pokaże okno. Gdy się nie uruchomi, wraca poprzednia. Folder danych musi być już zwolniony.</summary>
    /// <returns>Null, gdy wszystko w porządku albo działa poprzednia wersja; inaczej tekst dla osoby.</returns>
    public async Task<string?> StartAsync(Version version)
    {
        SafeFile.TryDelete(Marker);
        if (await WorksAsync().ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            File.Delete(Bad);
            Move(program, Bad);
            step?.Invoke("odłożony nieudany");
            Move(Old, program);
            step?.Invoke("przywrócony stary");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Nowa wersja się nie uruchomiła, a poprzedniej nie udało się przywrócić: {DiskError.Text(ex)}\n\n{ByHand}";
        }

        SafeFile.TryDelete(Bad);
        try
        {
            _start(program, $"{FailedArgument}={version.ToString(3)}");
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return $"Nowa wersja się nie uruchomiła, więc wróciła poprzednia. Uruchom sam „{Name}”.\n\n{ex.Message}";
        }
    }

    /// <summary>Kod 0 to zamknięcie przez osobę, a długie uruchamianie to jeszcze nie awaria.</summary>
    private async Task<bool> WorksAsync()
    {
        IRunningProgram running;
        try
        {
            running = _start(program, UpdatedArgument);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }

        var start = _time.GetTimestamp();
        while (_time.GetElapsedTime(start) < Patience)
        {
            var code = running.ExitCode;
            if (File.Exists(Marker) || code == 0)
            {
                return true;
            }

            if (code is not null)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), _time).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Nowa wersja mówi czekającej poprzedniej, że już działa.</summary>
    public void Confirm()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            SafeFile.WriteText(Marker, "ok");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Poprzednia wersja poczeka minutę i sama się skończy.
        }
    }

    /// <summary>Usuwa pliki po dawnej aktualizacji. Dopiero gdy program uruchomił się zwyczajnie.</summary>
    public void CleanUp()
    {
        SafeFile.TryDelete(Old);
        SafeFile.TryDelete(New);
        SafeFile.TryDelete(Bad);
        SafeFile.TryDeleteFolder(Folder);
    }

    /// <summary>Wersja z pliku EXE; null, gdy to nie jest FixSpark.</summary>
    public static Version? ReadVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.ProductName == "FixSpark" && Version.TryParse(info.FileVersion, out var version) && version.Build >= 0
                ? new Version(version.Major, version.Minor, version.Build)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private sealed class Running(Process process) : IRunningProgram
    {
        public int? ExitCode => process.HasExited ? process.ExitCode : null;
    }
}
