using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Kopii nie da się zrobić albo przywrócić. Tekst jest dla osoby, a dane zostały bez zmian.</summary>
public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);

public enum BackupReason
{
    Daily,
    BeforeRestore,
    BeforeUpdate,
}

/// <summary>Plik kopii w folderze.</summary>
/// <param name="CreatedAt">Czas z nazwy pliku, według zegara tego komputera w chwili zapisu.</param>
/// <param name="Computer">Nazwa komputera w postaci z nazwy pliku.</param>
/// <param name="Id">Znak folderu danych, z którego jest kopia.</param>
public sealed record BackupFile(string Path, DateTime CreatedAt, BackupReason Reason, long Size, string Computer, string Id);

/// <summary>Co jest w sprawdzonej kopii.</summary>
/// <param name="Settings">Null, gdy kopia nie ma ustawień albo nie da się ich odczytać.</param>
/// <param name="LostTokens">Ile tokenów zaszyfrowało inne konto Windows albo inny komputer.</param>
/// <param name="Waiting">Identyfikatory zgłoszeń, które czekały na wysłanie.</param>
/// <param name="Computer">Komputer, na którym powstała.</param>
/// <param name="IsFromHere">Czy z tego komputera.</param>
/// <param name="IsOwn">Czy z tego samego folderu danych.</param>
public sealed record BackupContent(DateTime CreatedAt, AppConfig? Settings, int LostTokens, IReadOnlyList<string> Waiting, bool HasDraft, string Computer, bool IsFromHere, bool IsOwn);

/// <summary>Co osoba chce przywrócić.</summary>
public sealed record RestoreChoice(bool Settings, bool Waiting = false, bool Draft = false);

/// <param name="Copy">Kopia stanu sprzed przywrócenia.</param>
/// <param name="Waiting">Ile zgłoszeń wróciło do kolejki.</param>
/// <param name="AlreadyWaiting">Ile było w niej już wcześniej.</param>
/// <param name="Damaged">Ilu nie da się odczytać.</param>
/// <param name="Draft">Null, gdy osoba o szkic nie prosiła; fałsz, gdy jest już nowszy.</param>
public sealed record RestoreResult(string Copy, int Waiting, int AlreadyWaiting, int Damaged, bool? Draft);

/// <summary>
/// Kopie zapasowe: pliki zip z ustawieniami, kolejką, szkicem i zapisaną listą zgłoszeń.
/// Spis z sumami SHA-256 w środku pozwala poznać plik uszkodzony i obcy.
/// </summary>
/// <param name="data">Folder danych FixSparka.</param>
/// <param name="computer">Nazwa tego komputera; null = z systemu.</param>
public sealed partial class Backups(string data, AppSettings settings, ReportQueue queue, TimeProvider? time = null, string? computer = null)
{
    internal const string ListName = "kopia.json";
    private const string Program = "FixSpark";
    private const int Format = 1;
    private const string SettingsName = "ustawienia.json";
    private const string DraftName = "szkic/szkic.json";
    private const string ReportName = "/zgloszenie.json";
    private const long MaxTextBytes = 50 * 1024 * 1024;

    /// <summary>Znak folderu danych. Przechodzi z danymi do nowego miejsca, a w kopii go nie ma.</summary>
    private const string IdName = "identyfikator.txt";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _making = new();
    private readonly string _computer = computer ?? Environment.MachineName;

    public string DefaultFolder { get; } = Path.Combine(data, "kopie");

    /// <summary>Czy to folder danych albo miejsce w nim.</summary>
    internal bool IsInData(string folder) =>
        (Path.GetFullPath(folder) + Path.DirectorySeparatorChar).StartsWith(Path.GetFullPath(data) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Folder z ustawień.</summary>
    public string Folder => settings.Current.BackupFolder ?? DefaultFolder;

    /// <summary>Do kolejki wróciły zgłoszenia. Wywoływane tam, gdzie skończyło się przywracanie.</summary>
    public event Action? WaitingRestored;

    /// <summary>Czy jest już co kopiować.</summary>
    public bool HasData => File.Exists(Path.Combine(data, SettingsName));

    /// <summary>Kopie od najnowszej, także cudze: jeden folder może służyć kilku komputerom. Inne pliki w folderze są pominięte.</summary>
    /// <exception cref="IOException">Folderu nie da się odczytać.</exception>
    /// <exception cref="UnauthorizedAccessException">Brak dostępu.</exception>
    public static IReadOnlyList<BackupFile> List(string folder) =>
        Directory.Exists(folder)
            ? [.. new DirectoryInfo(folder).GetFiles("FixSpark-kopia-*.zip").Select(Read).OfType<BackupFile>().OrderByDescending(file => file.CreatedAt).ThenByDescending(file => file.Path, StringComparer.Ordinal)]
            : [];

    /// <summary>Kopie tego folderu danych z tego komputera, od najnowszej.</summary>
    /// <inheritdoc cref="List"/>
    public IReadOnlyList<BackupFile> ListOwn(string folder) =>
        ReadId() is { } id ? [.. List(folder).Where(file => IsOwn(file.Computer, file.Id, id))] : [];

    private bool IsOwn(string computer, string id, string? own) => id == own && IsFromHere(computer);

    private bool IsFromHere(string computer) => string.Equals(FileText(computer), FileText(_computer), StringComparison.OrdinalIgnoreCase);

    /// <summary>Nazwa komputera, która może być częścią nazwy pliku.</summary>
    private static string FileText(string computer) => computer.Length == 0 ? "komputer" : ForbiddenInName().Replace(computer, "_");

    private string? ReadId()
    {
        var path = Path.Combine(data, IdName);
        return File.Exists(path) && File.ReadAllText(path) is var id && IdPattern().IsMatch(id) ? id : null;
    }

    private string NewId()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        SafeFile.WriteText(Path.Combine(data, IdName), id);
        return id;
    }

    private static BackupFile? Read(FileInfo file) =>
        NamePattern().Match(file.Name) is { Success: true } name
        && DateTime.TryParseExact(name.Groups["at"].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? new BackupFile(file.FullName, at, name.Groups["why"].Value switch
            {
                "-przed-przywroceniem" => BackupReason.BeforeRestore,
                "-przed-aktualizacja" => BackupReason.BeforeUpdate,
                _ => BackupReason.Daily,
            }, file.Length, name.Groups["computer"].Value, name.Groups["id"].Value)
            : null;

    /// <summary>Zapisuje kopię obecnego stanu, sprawdza ją i dopiero wtedy usuwa najstarsze ponad limit z ustawień.</summary>
    /// <param name="folder">Null = folder z ustawień.</param>
    /// <returns>Ścieżka pliku.</returns>
    /// <exception cref="BackupException">Nie udało się; wcześniejsze kopie zostały.</exception>
    public string Make(BackupReason reason, string? folder = null) => Make(reason, folder ?? Folder, null, _ => { });

    /// <summary>Kopia stanu przed zmianą. Gdy w folderze z ustawień nie da się zapisać, np. dysk jest odłączony, trafia do <see cref="DefaultFolder"/>.</summary>
    /// <returns>Ścieżka pliku; o innym miejscu powiedz osobie, zobacz <see cref="Elsewhere"/>.</returns>
    /// <inheritdoc cref="Make(BackupReason, string?)"/>
    public string MakeAnywhere(BackupReason reason, string? needed = null)
    {
        var folder = Folder;
        try
        {
            return Make(reason, folder, needed, _ => { });
        }
        catch (BackupException) when (!IsDefault(folder))
        {
            try
            {
                return Make(reason, DefaultFolder, needed, _ => { });
            }
            catch (BackupException)
            {
                // Osoba zna folder z ustawień, więc powód jest z niego.
            }

            throw;
        }
    }

    /// <summary>Folder z ustawień, w którym nie dało się zapisać tej kopii; null, gdy jest tam, gdzie powinna.</summary>
    public string? Elsewhere(string copy) => !IsDefault(Folder) && IsInData(copy) ? Folder : null;

    private bool IsDefault(string folder) => string.Equals(folder, DefaultFolder, StringComparison.OrdinalIgnoreCase);

    /// <param name="needed">Kopia, której nie wolno teraz usunąć.</param>
    /// <param name="step">Wywoływane po każdym kroku; testy przerywają tu zapis.</param>
    internal string Make(BackupReason reason, string folder, string? needed, Action<string> step)
    {
        lock (_making)
        {
            string? temporary = null;
            try
            {
                Directory.CreateDirectory(folder);
                foreach (var rest in Directory.GetFiles(folder, "FixSpark-kopia-*.tmp").Where(rest => File.GetLastWriteTimeUtc(rest) < DateTime.UtcNow.AddDays(-1)))
                {
                    SafeFile.TryDelete(rest);
                }

                var now = _time.GetLocalNow();
                var id = ReadId() ?? NewId();
                var path = FreePath(folder, now, FileText(_computer), id, reason);
                temporary = SafeFile.TemporaryPath(path);
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite))
                {
                    using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        Write(zip, now, id);
                    }

                    file.Flush(flushToDisk: true);
                }

                step("zapisana");
                using (var file = File.OpenRead(temporary))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                {
                    Verify(zip);
                }

                step("sprawdzona");
                File.Move(temporary, path);
                step("nazwana");
                RemoveOldest(folder, path, needed);
                step("usunięte najstarsze");
                return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or BackupException)
            {
                if (temporary is not null)
                {
                    SafeFile.TryDelete(temporary);
                }

                var advice = IsDefault(folder) ? "" : " Podłącz dysk albo zmień folder w Ustawienia → Kopie zapasowe.";
                throw new BackupException($"Nie udało się zrobić kopii zapasowej w „{folder}”: {DiskError.Text(ex)}{advice}", ex);
            }
        }
    }

    private static string FreePath(string folder, DateTimeOffset now, string computer, string id, BackupReason reason)
    {
        var why = reason switch
        {
            BackupReason.BeforeRestore => "-przed-przywroceniem",
            BackupReason.BeforeUpdate => "-przed-aktualizacja",
            _ => "",
        };
        var name = $"FixSpark-kopia-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{computer}-{id}{why}";
        var path = Path.Combine(folder, name + ".zip");
        for (var number = 2; File.Exists(path); number++)
        {
            path = Path.Combine(folder, $"{name}-{number}.zip");
        }

        return path;
    }

    private void RemoveOldest(string folder, string made, string? needed)
    {
        foreach (var file in ListOwn(folder).Where(file => file.Path != made).Skip(settings.Current.BackupsKept - 1))
        {
            if (needed is null || !string.Equals(Path.GetFullPath(file.Path), Path.GetFullPath(needed), StringComparison.OrdinalIgnoreCase))
            {
                SafeFile.TryDelete(file.Path);
            }
        }
    }

    private void Write(ZipArchive zip, DateTimeOffset now, string id)
    {
        var files = new List<Entry>();
        AddFile(SettingsName);
        AddFile("powiadomienia.json");
        foreach (var list in Files("zgloszenia", "*.json"))
        {
            AddFile("zgloszenia/" + Path.GetFileName(list));
        }

        AddWhole("szkic", DraftName);
        var waiting = Path.Combine(data, "kolejka");
        foreach (var report in Directory.Exists(waiting) ? Directory.GetDirectories(waiting) : [])
        {
            var name = "kolejka/" + Path.GetFileName(report);
            AddWhole(name, name + ReportName);
        }

        var contents = new Contents(Program, Format, typeof(Backups).Assembly.GetName().Version?.ToString(3) ?? "", now, _computer, id, files);
        Add(ListName, JsonSerializer.SerializeToUtf8Bytes(contents, Json));

        IEnumerable<string> Files(string folder, string pattern) =>
            Directory.Exists(Path.Combine(data, folder)) ? Directory.GetFiles(Path.Combine(data, folder), pattern) : [];

        // Najpierw pliki, na końcu treść: zgłoszenie wysłane i usunięte w trakcie nie trafia do kopii w połowie.
        void AddWhole(string folder, string main)
        {
            if (IsAllowed(main) && Read(main) is { } text && Files(folder + "/pliki", "*").All(file => AddFile($"{folder}/pliki/{Path.GetFileName(file)}")) && Has(text))
            {
                Add(main, text);
            }

            bool Has(byte[] text) => ReportQueue.FilesOf(Encoding.UTF8.GetString(text), main == DraftName)?.All(file => files.Any(entry => entry.Name == $"{folder}/pliki/{file}")) != false;
        }

        bool AddFile(string name)
        {
            if (!IsAllowed(name))
            {
                return true; // Tego FixSpark nie zapisał.
            }

            if (name.Contains("/pliki/", StringComparison.Ordinal))
            {
                try
                {
                    using var source = Open(name);
                    using var target = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                    files.Add(new(name, source.Length, Copy(source, target, source.Length)));
                    return true;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    return false;
                }
            }

            if (Read(name) is { } bytes)
            {
                Add(name, bytes);
            }

            return true;
        }

        void Add(string name, byte[] bytes)
        {
            using (var target = zip.CreateEntry(name, CompressionLevel.Optimal).Open())
            {
                target.Write(bytes);
            }

            files.Add(new(name, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }

        // Cały plik od razu do pamięci, żeby nie przeszkadzać w jego zapisie.
        byte[]? Read(string name)
        {
            try
            {
                using var source = Open(name);
                using var bytes = new MemoryStream();
                source.CopyTo(bytes);
                return bytes.ToArray();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
        }

        FileStream Open(string name) => new(Path.Combine(data, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    /// <summary>Kopiuje najwyżej tyle bajtów, ile zapowiada spis, i liczy sumę.</summary>
    private static string Copy(Stream source, Stream? target, long size)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long done = 0;
        for (int read; (read = source.Read(buffer)) > 0;)
        {
            done += read;
            if (done > size)
            {
                throw Damaged();
            }

            hash.AppendData(buffer, 0, read);
            target?.Write(buffer, 0, read);
        }

        return done == size ? Convert.ToHexStringLower(hash.GetHashAndReset()) : throw Damaged();
    }

    /// <summary>Sprawdza całą kopię i mówi, co w niej jest.</summary>
    /// <exception cref="BackupException">Plik jest uszkodzony, obcy albo z nowszej wersji.</exception>
    public BackupContent Check(string path)
    {
        using var zip = Open(path);
        return Describe(zip);
    }

    private static ZipArchive Open(string path)
    {
        FileStream? file = null;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return new ZipArchive(file, ZipArchiveMode.Read);
        }
        catch (InvalidDataException ex)
        {
            file?.Dispose();
            throw new BackupException("Ten plik jest uszkodzony albo nie jest kopią zapasową FixSparka, więc nic nie zostało zmienione.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            file?.Dispose();
            throw new BackupException($"Nie da się otworzyć kopii: {DiskError.Text(ex)}", ex);
        }
    }

    private BackupContent Describe(ZipArchive zip)
    {
        try
        {
            var list = Verify(zip);
            var (config, lost) = zip.GetEntry(SettingsName) is null ? (null, 0) : settings.Read(Text(zip, SettingsName)) ?? throw Damaged();
            var waiting = Reports(zip).Where(id => ReportQueue.FilesOf(Text(zip, $"kolejka/{id}{ReportName}"), isDraft: false) is not null).ToList();
            var hasDraft = zip.GetEntry(DraftName) is not null && ReportQueue.DraftId(Text(zip, DraftName)) is { } draft && !waiting.Contains(draft);
            return new BackupContent(list.CreatedAt.DateTime, config, lost, waiting, hasDraft, list.Computer, IsFromHere(list.Computer), IsOwn(list.Computer, list.Id, ReadId()));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            throw Damaged(ex);
        }
    }

    private static List<string> Reports(ZipArchive zip) =>
        [.. zip.Entries.Select(entry => entry.FullName).Where(name => name.StartsWith("kolejka/", StringComparison.Ordinal) && name.EndsWith(ReportName, StringComparison.Ordinal) && name.Count(letter => letter == '/') == 2)
            .Select(name => name.Split('/')[1])];

    /// <summary>Porównuje pliki ze spisem: nazwy, rozmiary i sumy.</summary>
    private static Contents Verify(ZipArchive zip)
    {
        if (zip.GetEntry(ListName) is null)
        {
            throw new BackupException("Ten plik nie jest kopią zapasową FixSparka, więc nic nie zostało zmienione.");
        }

        Contents? list;
        try
        {
            list = JsonSerializer.Deserialize<Contents>(Text(zip, ListName), Json);
        }
        catch (JsonException ex)
        {
            throw Damaged(ex);
        }

        if (list?.Program != Program)
        {
            throw new BackupException("Ten plik nie jest kopią zapasową FixSparka, więc nic nie zostało zmienione.");
        }

        if (list.Format > Format)
        {
            throw new BackupException("Ta kopia jest z nowszej wersji FixSparka. Najpierw zaktualizuj program. Nic nie zostało zmienione.");
        }

        var expected = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in list.Files)
        {
            if (file is null || file.Size < 0 || !IsAllowed(file.Name) || !expected.TryAdd(file.Name, file))
            {
                throw Damaged();
            }
        }

        foreach (var entry in zip.Entries.Where(entry => entry.FullName != ListName))
        {
            if (!expected.Remove(entry.FullName, out var file) || file.Name != entry.FullName || entry.Length != file.Size)
            {
                throw Damaged();
            }

            using var source = entry.Open();
            if (!string.Equals(Copy(source, null, file.Size), file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw Damaged();
            }
        }

        return expected.Count == 0 ? list : throw Damaged();
    }

    private static string Text(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name)!;
        if (entry.Length > MaxTextBytes)
        {
            throw Damaged();
        }

        using var source = entry.Open();
        using var text = new MemoryStream();
        Copy(source, text, entry.Length);
        return Encoding.UTF8.GetString(text.ToArray());
    }

    /// <summary>Tylko te miejsca, w których FixSpark sam zapisuje dane. Dzięki temu nic nie wyjdzie poza jego folder.</summary>
    private static bool IsAllowed(string name) =>
        AllowedPattern().IsMatch(name) && name.Split('/')[^1] is var file && AttachmentFiles.SafeName(file) == file;

    private static BackupException Damaged(Exception? inner = null) => new("Ta kopia jest uszkodzona, więc nic nie zostało zmienione.", inner);

    /// <summary>Przywraca wybrane części, a przedtem robi kopię obecnego stanu.</summary>
    /// <exception cref="BackupException">Nie udało się. Tekst mówi, co zostało zmienione.</exception>
    public Task<RestoreResult> RestoreAsync(string path, RestoreChoice choice) => RestoreAsync(path, choice, _ => { });

    internal async Task<RestoreResult> RestoreAsync(string path, RestoreChoice choice, Action<string> step)
    {
        // Otwarty przez cały czas, więc nikt nie zmieni pliku po sprawdzeniu.
        using var zip = await Task.Run(() => Open(path));
        var content = await Task.Run(() => Describe(zip));
        step("sprawdzona");
        var copy = await Task.Run(() =>
        {
            try
            {
                return MakeAnywhere(BackupReason.BeforeRestore, path);
            }
            catch (BackupException ex)
            {
                throw new BackupException($"{ex.Message}\n\nBez kopii obecnego stanu nic nie zostało zmienione.", ex);
            }
        });
        step("kopia obecnego stanu");
        var isChanged = false;
        try
        {
            if (choice.Settings && content.Settings is not null)
            {
                await settings.RestoreAsync(await Task.Run(() => Text(zip, SettingsName)));
                isChanged = true;
                step("ustawienia");
            }

            var (added, known, damaged) = (0, 0, 0);
            bool? draft = null;
            await Task.Run(() =>
            {
                foreach (var id in choice.Waiting ? Reports(zip) : [])
                {
                    switch (queue.Restore(id, Text(zip, $"kolejka/{id}{ReportName}"), file => Attachment($"kolejka/{id}", file), step))
                    {
                        case true:
                            (added, isChanged) = (added + 1, true);
                            break;
                        case false:
                            known++;
                            break;
                        default:
                            damaged++;
                            break;
                    }
                }

                if (choice.Draft && content.HasDraft)
                {
                    draft = queue.RestoreDraft(Text(zip, DraftName), file => Attachment("szkic", file), step);
                }
            });
            return new RestoreResult(copy, added, known, damaged, draft);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
        {
            throw new BackupException(
                $"Nie udało się przywrócić {(isChanged ? "wszystkiego" : "kopii")}: {DiskError.Text(ex)} {(isChanged ? "Część danych już wróciła. Spróbuj jeszcze raz, to dokończy." : "Nic nie zostało zmienione.")}", ex);
        }
        finally
        {
            if (choice.Waiting)
            {
                WaitingRestored?.Invoke();
            }
        }

        Stream? Attachment(string folder, string file) => zip.GetEntry($"{folder}/pliki/{file}")?.Open();
    }

    [GeneratedRegex(@"^FixSpark-kopia-(?<at>[0-9]{8}-[0-9]{6})-(?<computer>.+)-(?<id>[0-9a-f]{8})(?<why>-przed-przywroceniem|-przed-aktualizacja)?(-[0-9]{1,3})?\.zip\z")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"[^\p{L}\p{Nd}-]")]
    private static partial Regex ForbiddenInName();

    [GeneratedRegex(@"^[0-9a-f]{8}\z")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^(ustawienia\.json|powiadomienia\.json|zgloszenia/[^/\\:]+\.json|szkic/szkic\.json|szkic/pliki/[0-9a-f]{32}\.dat|kolejka/[A-Za-z0-9-]{1,64}/(zgloszenie\.json|pliki/[^/\\:]+))\z")]
    private static partial Regex AllowedPattern();

    /// <summary>Spis treści kopii.</summary>
    /// <param name="Id">Znak folderu danych, zobacz <see cref="IdName"/>.</param>
    internal sealed record Contents(string Program, int Format, string Version, DateTimeOffset CreatedAt, string Computer, string Id, IReadOnlyList<Entry> Files);

    internal sealed record Entry(string Name, long Size, string Sha256);
}
