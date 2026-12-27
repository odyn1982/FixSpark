using System.Text.Json;
using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Dane z innego programu po odczytaniu.</summary>
/// <param name="Prefill">Null, gdy nie ma czym wypełnić okna.</param>
/// <param name="Problem">Dlaczego danych nie ma; null, gdy wszystko się udało.</param>
/// <param name="File">Przeczytany plik; null, gdy nie ma czego usuwać.</param>
public sealed record StartData(ReportPrefill? Prefill, string? Problem, string? File = null)
{
    /// <summary>Usuwa plik, także niepoprawny, bo mogą w nim być dane klientów. Dopiero gdy dane są w oknie.</summary>
    public void DeleteFile()
    {
        if (File is not null)
        {
            SafeFile.TryDelete(File);
        }
    }
}

/// <summary>Z czym uruchomiono program: <c>--program "Mój program" --dane "…\dane.json"</c>.</summary>
/// <param name="DataFile">Pełna ścieżka pliku JSON z polami <see cref="ReportPrefill"/>.</param>
public sealed partial record StartArguments(string? Program, string? DataFile)
{
    private const int MaxBytes = 1024 * 1024;

    /// <summary>Pierwsze uruchomienie po aktualizacji.</summary>
    public bool IsUpdated { get; init; }

    /// <summary>Wersja, która się nie uruchomiła, więc wróciła poprzednia.</summary>
    public string? FailedUpdate { get; init; }

    public bool IsEmpty => Program is null && DataFile is null;

    /// <summary>Nieznane argumenty pomija, żeby nowszy program mógł podać coś, czego ta wersja nie zna.</summary>
    public static StartArguments Parse(IReadOnlyList<string> arguments)
    {
        string? program = null, file = null, failed = null;
        var isUpdated = false;
        for (var i = 0; i < arguments.Count; i++)
        {
            var parts = arguments[i].Split('=', 2);
            if (parts[0] == ProgramUpdate.UpdatedArgument)
            {
                isUpdated = true;
            }
            else if (parts[0] == ProgramUpdate.FailedArgument && parts.Length == 2)
            {
                failed = parts[1];
            }

            var isProgram = parts[0].Equals("--program", StringComparison.OrdinalIgnoreCase);
            if (!isProgram && !parts[0].Equals("--dane", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = parts.Length == 2 ? parts[1]
                : i + 1 < arguments.Count && !arguments[i + 1].StartsWith("--", StringComparison.Ordinal) ? arguments[++i]
                : "";
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (isProgram)
            {
                program = value.Trim();
            }
            else
            {
                file = FullPath(value) ?? value; // Pierwszy FixSpark ma inny bieżący folder.
            }
        }

        return new(program, file) { IsUpdated = isUpdated, FailedUpdate = failed };
    }

    /// <summary>Czyta plik z danymi. Każdy kłopot jest w wyniku, bo okno i tak ma się otworzyć.</summary>
    /// <param name="temporaryFolder">Plik spoza tego folderu nie jest ani czytany, ani usuwany.</param>
    public StartData Read(string temporaryFolder)
    {
        var data = new ReportPrefill(Program, null, null, null, null, null, null);
        if (DataFile is null)
        {
            return new(IsEmpty ? null : data, null);
        }

        string? problem = null, read = null;
        if (FullPath(DataFile) is not { } path || !IsInside(temporaryFolder, path) || HasLink(temporaryFolder, path)
            || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            problem = "Nie wczytano danych z innego programu: plik .json z danymi musi leżeć w folderze tymczasowym Windows.";
        }
        else
        {
            try
            {
                if (ReadBytes(path) is not { } bytes)
                {
                    problem = "Nie wczytano danych z innego programu: mają więcej niż 1 MB.";
                }
                else
                {
                    read = path;
                    data = Parse(bytes, Program);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = "Nie udało się odczytać danych z innego programu. Przekaż je jeszcze raz.";
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                problem = "Nie udało się odczytać danych z innego programu, bo plik jest uszkodzony.";
            }
        }

        return new(problem is null || Program is not null ? data : null, problem, read);
    }

    /// <summary>
    /// Gotowy plik FixSpark.exe, który zostanie na swoim miejscu, więc inne programy mogą go uruchamiać.
    /// </summary>
    public static bool IsPublished(string? path, string temporaryFolder) =>
        IsInPlace(path, Path.GetDirectoryName(path) ?? "", temporaryFolder)
        && Path.GetFileName(path)!.Equals("FixSpark.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gotowy program w zwykłym folderze, obok którego mogą leżeć dane. Nazwa pliku jest dowolna, bo przeglądarka zapisuje też „FixSpark (1).exe”.
    /// Po budowaniu dla programisty obok leży FixSpark.dll, a program otwarty wprost z archiwum zip jest w folderze tymczasowym.
    /// </summary>
    /// <param name="baseFolder">Folder z bibliotekami programu.</param>
    public static bool IsInPlace(string? path, string baseFolder, string temporaryFolder) =>
        path is not null && !File.Exists(Path.Combine(baseFolder, "FixSpark.dll")) && !IsInside(temporaryFolder, path);

    private static ReportPrefill Parse(ReadOnlyMemory<byte> bytes, string? program)
    {
        using var json = JsonDocument.Parse(bytes);
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in json.RootElement.EnumerateObject())
        {
            // Wersja bywa liczbą. Czego nie znamy, to pomijamy.
            if (field.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                fields[field.Name] = field.Value.ToString();
            }
        }

        ReportKind? kind = fields.GetValueOrDefault("kind")?.Trim().ToUpperInvariant() switch
        {
            "BUG" or "BŁĄD" => ReportKind.Bug,
            "IDEA" or "POMYSŁ" => ReportKind.Idea,
            _ => null,
        };
        var context = fields.GetValueOrDefault("context");
        return new(
            program ?? Line("program"), kind, Line("area"), Line("service"), Line("title"),
            string.IsNullOrWhiteSpace(context) ? null : SecretRedactor.Data(context), Line("programVersion"));

        string? Line(string name) => fields.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? SecretRedactor.Data(Spaces().Replace(value, " ").Trim())
            : null;
    }

    /// <returns>Null, gdy plik jest za duży.</returns>
    private static ReadOnlyMemory<byte>? ReadBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[Math.Min(stream.Length, MaxBytes) + 1];
        var length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (length > MaxBytes)
        {
            return null;
        }

        var start = bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
        return bytes.AsMemory(start, length - start);
    }

    private static string? FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    public static bool IsInside(string folder, string path) =>
        Path.GetFullPath(path).StartsWith(Root(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Skrót do pliku albo folderu prowadziłby poza folder tymczasowy.</summary>
    private static bool HasLink(string folder, string path)
    {
        var root = Root(folder);
        for (var part = path; part is not null && part.Length > root.Length; part = Path.GetDirectoryName(part))
        {
            try
            {
                if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Powie o tym próba odczytu.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        return false;
    }

    private static string Root(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
