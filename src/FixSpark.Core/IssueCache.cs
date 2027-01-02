using System.Text.Encodings.Web;
using System.Text.Json;

namespace FixSpark.Core;

/// <summary>Ostatnio wczytane zgłoszenia jednego repozytorium.</summary>
/// <param name="LoadedAt">Stan z tej godziny, według zegara GitHuba.</param>
/// <param name="FullAt">Kiedy ostatnio wczytano wszystko, a nie tylko zmiany.</param>
/// <param name="Labels">Etykiety, które ma repozytorium.</param>
public sealed record CachedRepository(
    string Repository, DateTimeOffset LoadedAt, DateTimeOffset FullAt, IReadOnlyList<string> Labels, IReadOnlyList<IssueData> Issues);

/// <summary>
/// Lista zgłoszeń na dysku, żeby było ją widać bez internetu. Po jednym pliku na repozytorium w folderze „zgloszenia”.
/// Są w niej treści także z prywatnych repozytoriów, a nigdy tokeny. To tylko kopia: uszkodzona wczytuje się od nowa z GitHuba.
/// </summary>
/// <param name="folder">Folder danych FixSparka.</param>
public sealed class IssueCache(string folder)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly string _folder = Path.Combine(folder, "zgloszenia");
    private readonly Lock _writing = new();

    /// <returns>Null, gdy nie ma kopii, jest uszkodzona albo nie da się jej otworzyć.</returns>
    public CachedRepository? Load(string repository)
    {
        try
        {
            var path = FilePath(repository);
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = File.OpenRead(path);
            var cached = JsonSerializer.Deserialize<CachedRepository>(stream, Json);
            return cached is not null && IssueItem.IsSame(cached.Repository, repository)
                && cached.Labels.All(label => label is not null)
                && cached.Issues.All(issue => issue is not null && issue.Labels.All(label => label is not null))
                    ? cached
                    : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <exception cref="IOException">Nie udało się zapisać; zostaje poprzednia kopia.</exception>
    /// <exception cref="UnauthorizedAccessException">Brak dostępu do folderu.</exception>
    public void Save(CachedRepository repository)
    {
        var text = JsonSerializer.Serialize(repository, Json);
        lock (_writing)
        {
            Directory.CreateDirectory(_folder);
            SafeFile.WriteText(FilePath(repository.Repository), text);
        }
    }

    /// <summary>Usuwa kopie repozytoriów, których nie ma już w ustawieniach, i resztki przerwanych zapisów.</summary>
    public void KeepOnly(IReadOnlyCollection<string> repositories)
    {
        lock (_writing)
        {
            if (!Directory.Exists(_folder))
            {
                return;
            }

            var kept = repositories.Select(FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.GetFiles(_folder).Where(path => !kept.Contains(path)))
            {
                SafeFile.TryDelete(path);
            }
        }
    }


    private string PendingReply(IssueItem issue) => Path.Combine(_folder, "odpowiedzi",
        $"{Path.GetFileNameWithoutExtension(FilePath(issue.Repository))}-{issue.Number}.txt");

    internal string? PreviousReply(IssueItem issue)
    {
        var path = PendingReply(issue);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    internal void RememberReply(IssueItem issue, string? id)
    {
        var path = PendingReply(issue);
        if (id is null)
        {
            SafeFile.TryDelete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SafeFile.WriteText(path, id);
    }

    internal void RememberEdit(IssueSource source, string? title, string? description)
    {
        var path = Path.Combine(_folder, "edycje");
        var issue = source.Data;
        var name = Path.GetFileNameWithoutExtension(FilePath(issue.Repository));
        var entry = new
        {
            issue.Repository, issue.Number, issue.UpdatedAt,
            Before = new { Title = SecretRedactor.Text(source.RawTitle), Body = SecretRedactor.Data(source.RawBody) },
            Proposed = new { Title = title is null ? null : SecretRedactor.Text(title),
                Description = description is null ? null : SecretRedactor.Data(description) },
        };
        lock (_writing)
        {
            Directory.CreateDirectory(path);
            SafeFile.WriteText(Path.Combine(path, $"{name}-{issue.Number}.json"), JsonSerializer.Serialize(entry, Json));
        }
    }
    // Nazwa repozytorium ma tylko litery, cyfry, „.”, „_” i „-”, więc nadaje się na nazwę pliku.
    private string FilePath(string repository) => Path.Combine(_folder, repository.ToLowerInvariant().Replace("/", "__") + ".json");
}
