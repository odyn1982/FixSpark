using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Zgłoszenie czekające na wysłanie.</summary>
/// <param name="Sent">Pliki, które są już w repozytorium; ponowna próba ich nie wysyła.</param>
/// <param name="IssueUncertain">Czy poprzednia próba mogła utworzyć Issue, choć odpowiedź nie dotarła.</param>
/// <param name="LastError">Powód, dla którego zgłoszenie czeka.</param>
public sealed record QueuedReport(Report Report, IReadOnlyList<SentAttachment> Sent, bool IssueUncertain, string? LastError);

/// <summary>Niewysłane zgłoszenie z poprzedniego uruchomienia.</summary>
/// <param name="MissingFiles">Nazwy plików, których nie udało się zachować.</param>
public sealed record ReportDraft(Report Report, IReadOnlyList<AttachmentSource> Files, IReadOnlyList<string> MissingFiles);

/// <summary>
/// Zgłoszenia i szkic na dysku. Każde zgłoszenie ma folder „kolejka/{id}”: najpierw powstają pliki,
/// a na końcu „zgloszenie.json”, więc folder bez niego nigdy nie zostanie wysłany.
/// </summary>
public sealed partial class ReportQueue(string folder)
{
    private const string ReportName = "zgloszenie.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _queue = Path.Combine(folder, "kolejka");
    private readonly string _draft = Path.Combine(folder, "szkic");
    private readonly SemaphoreSlim _adding = new(1);
    private readonly Lock _marking = new();
    private readonly Lock _drafting = new();
    private readonly Dictionary<AttachmentSource, string> _draftFiles = [];

    private string DraftJson => Path.Combine(_draft, "szkic.json");

    private string DraftFilesFolder => Path.Combine(_draft, "pliki");

    /// <summary>Komunikat dla osoby po ostatnim <see cref="LoadDraft"/>; null, gdy wszystko w porządku.</summary>
    public string? DraftProblem { get; private set; }

    /// <summary>
    /// Zapisuje zgłoszenie z plikami. <see cref="Report.Attachments"/> powstaje na nowo z zapisanych plików.
    /// Gdy coś się nie uda, w kolejce nie zostaje nic, a szkic jest nietknięty.
    /// </summary>
    /// <exception cref="AttachmentUnreadableException">Nie da się odczytać załącznika.</exception>
    /// <exception cref="InvalidOperationException">To zgłoszenie już jest w kolejce.</exception>
    public async Task AddAsync(Report report, IReadOnlyList<AttachmentSource> files, CancellationToken cancellationToken)
    {
        var target = ReportFolder(report.Id);
        await _adding.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(Path.Combine(target, ReportName)))
            {
                throw new InvalidOperationException("To zgłoszenie już czeka na wysłanie.");
            }

            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            try
            {
                var attachments = new List<ReportAttachment>();
                Directory.CreateDirectory(Path.Combine(target, "pliki"));
                foreach (var file in AttachmentFiles.Prepare(report, files))
                {
                    await using var stream = new FileStream(
                        Path.Combine(target, "pliki", file.FileName), FileMode.CreateNew, FileAccess.Write);
                    var size = await AttachmentFiles.CopyAsync(file, stream, cancellationToken).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                    attachments.Add(new ReportAttachment(file.FileName, size, file.IsImage));
                }

                cancellationToken.ThrowIfCancellationRequested();
                Write(new QueuedReport(WithoutSecrets(report) with { Attachments = attachments }, [], false, null));
            }
            catch
            {
                SafeFile.TryDeleteFolder(target);
                throw;
            }
        }
        finally
        {
            _adding.Release();
        }
    }

    /// <summary>Czekające zgłoszenia od najstarszego. Uszkodzone są pominięte, zobacz <see cref="Unreadable"/>.</summary>
    public IReadOnlyList<QueuedReport> Waiting() =>
        [.. Ids().Select(TryRead).OfType<QueuedReport>().OrderBy(queued => queued.Report.CreatedAt)];

    /// <summary>Foldery zgłoszeń, których nie da się odczytać. Zostają na dysku.</summary>
    public IReadOnlyList<string> Unreadable() =>
        [.. Ids().Where(id => TryRead(id) is null).Select(id => Path.Combine(_queue, id))];

    /// <exception cref="FileNotFoundException">Takiego pliku nie ma w zgłoszeniu.</exception>
    public Stream OpenAttachment(string id, string fileName)
    {
        var target = ReportFolder(id);
        if (AttachmentFiles.SafeName(fileName) != fileName)
        {
            throw new FileNotFoundException($"W zgłoszeniu nie ma pliku „{fileName}”.");
        }

        return File.OpenRead(Path.Combine(target, "pliki", fileName));
    }

    /// <summary>Zapamiętuje, że plik jest już w repozytorium.</summary>
    public void MarkSent(string id, SentAttachment attachment) =>
        Change(id, queued => queued with
        {
            Sent = [.. queued.Sent.Where(sent => sent.FileName != attachment.FileName), attachment],
        });

    /// <summary>Zapamiętuje, że Issue mogło już powstać. Wywołaj przed wysłaniem Issue.</summary>
    public void MarkUncertain(string id) => Change(id, queued => queued with { IssueUncertain = true });

    /// <summary>Zapamiętuje powód, dla którego zgłoszenie dalej czeka.</summary>
    public void MarkFailed(string id, string error) =>
        Change(id, queued => queued with { LastError = SecretRedactor.Text(error) });

    /// <summary>Usuwa zgłoszenie z kolejki. Najpierw znika „zgloszenie.json”, żeby nie wyszło drugi raz.</summary>
    public void Remove(string id)
    {
        lock (_marking)
        {
            var target = ReportFolder(id);
            if (Directory.Exists(target))
            {
                File.Delete(Path.Combine(target, ReportName));
                SafeFile.TryDeleteFolder(target);
            }
        }
    }

    /// <summary>
    /// Zapisuje szkic. Można wywoływać w trakcie pisania: pliki zapisane wcześniej nie są kopiowane ponownie.
    /// Tekst zapisuje się także wtedy, gdy któregoś pliku nie da się odczytać.
    /// </summary>
    /// <returns>Nazwy plików, których nie udało się odczytać.</returns>
    public IReadOnlyList<string> SaveDraft(Report report, IReadOnlyList<AttachmentSource> files)
    {
        lock (_drafting)
        {
            Directory.CreateDirectory(DraftFilesFolder);
            var entries = files.Select(file => new DraftEntry(file.FileName, file.IsImage, StoreInDraft(file))).ToList();
            SafeFile.WriteText(DraftJson, JsonSerializer.Serialize(new DraftFile(WithoutSecrets(report), entries), Json));

            // Zbędne pliki znikają dopiero po zapisie, więc przerwany zapis zostawia cały poprzedni szkic.
            var needed = entries.Select(entry => entry.StoredName).ToHashSet();
            foreach (var path in Directory.GetFiles(DraftFilesFolder).Where(path => !needed.Contains(Path.GetFileName(path))))
            {
                SafeFile.TryDelete(path);
            }

            return [.. entries.Where(entry => entry.StoredName is null).Select(entry => entry.FileName)];
        }
    }

    /// <summary>
    /// Ostatni szkic albo null, gdy go nie ma lub to zgłoszenie jest już w kolejce.
    /// Uszkodzony szkic zostaje odłożony pod inną nazwą, a <see cref="DraftProblem"/> mówi, pod jaką.
    /// </summary>
    public ReportDraft? LoadDraft()
    {
        lock (_drafting)
        {
            DraftProblem = null;
            if (!File.Exists(DraftJson))
            {
                return null;
            }

            var draft = Parse<DraftFile>(File.ReadAllText(DraftJson));
            if (draft is null)
            {
                var aside = $"szkic-uszkodzony-{SafeFile.Stamp()}";
                Directory.Move(_draft, Path.Combine(folder, aside));
                DraftProblem = $"Szkic zgłoszenia był uszkodzony. Został w folderze ustawień jako „{aside}”.";
                return null;
            }

            if (IdPattern().IsMatch(draft.Report.Id) && File.Exists(Path.Combine(_queue, draft.Report.Id, ReportName)))
            {
                return null;
            }

            var files = new List<AttachmentSource>();
            var attachments = new List<ReportAttachment>();
            var missing = new List<string>();
            foreach (var entry in draft.Files)
            {
                var stored = entry.StoredName is { } name && AttachmentFiles.SafeName(name) == name
                    ? new FileInfo(Path.Combine(DraftFilesFolder, name))
                    : null;
                if (stored is not { Exists: true })
                {
                    missing.Add(entry.FileName);
                    continue;
                }

                var source = new AttachmentSource(entry.FileName, entry.IsImage, () => File.OpenRead(stored.FullName));
                _draftFiles[source] = stored.Name;
                files.Add(source);
                attachments.Add(new ReportAttachment(entry.FileName, stored.Length, entry.IsImage));
            }

            return new ReportDraft(draft.Report with { Attachments = attachments }, files, missing);
        }
    }

    /// <summary>Usuwa szkic, np. gdy zgłoszenie jest już w kolejce.</summary>
    public void ClearDraft()
    {
        lock (_drafting)
        {
            _draftFiles.Clear();
            if (Directory.Exists(_draft))
            {
                File.Delete(DraftJson);
                SafeFile.TryDeleteFolder(_draft);
            }
        }
    }

    /// <summary>Kopiuje plik do szkicu, jeśli jeszcze go tam nie ma. Zwraca nazwę kopii albo null, gdy pliku nie da się odczytać.</summary>
    private string? StoreInDraft(AttachmentSource file)
    {
        if (_draftFiles.TryGetValue(file, out var known) && File.Exists(Path.Combine(DraftFilesFolder, known)))
        {
            return known;
        }

        var name = $"{Guid.NewGuid():N}.dat";
        var path = Path.Combine(DraftFilesFolder, name);
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                AttachmentFiles.Copy(file, stream);
            }

            _draftFiles[file] = name;
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Także pełny dysk: tekst jest ważniejszy niż załącznik.
            SafeFile.TryDelete(path);
            return null;
        }
    }

    private IEnumerable<string> Ids() =>
        Directory.Exists(_queue)
            ? Directory.GetDirectories(_queue).Where(path => File.Exists(Path.Combine(path, ReportName))).Select(path => Path.GetFileName(path))
            : [];

    private QueuedReport? TryRead(string id)
    {
        try
        {
            return Parse<QueuedReport>(File.ReadAllText(Path.Combine(_queue, id, ReportName))) is { } queued && queued.Report.Id == id
                ? queued
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Change(string id, Func<QueuedReport, QueuedReport> change)
    {
        lock (_marking)
        {
            var path = Path.Combine(ReportFolder(id), ReportName);
            if (File.Exists(path) && Parse<QueuedReport>(File.ReadAllText(path)) is { } queued)
            {
                Write(change(queued));
            }
        }
    }

    private void Write(QueuedReport queued) =>
        SafeFile.WriteText(Path.Combine(ReportFolder(queued.Report.Id), ReportName), JsonSerializer.Serialize(queued, Json));

    private static T? Parse<T>(string text)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Dane i dziennik trafiają na dysk już bez haseł. Tekst wpisany przez osobę zostaje bez zmian.</summary>
    private static Report WithoutSecrets(Report report) => report with
    {
        Context = report.Context is null ? null : SecretRedactor.Text(report.Context),
        Log = report.Log is null ? null : SecretRedactor.Text(report.Log),
    };

    private string ReportFolder(string id) =>
        IdPattern().IsMatch(id)
            ? Path.Combine(_queue, id)
            : throw new ArgumentException("Identyfikator zgłoszenia może mieć tylko litery, cyfry i myślniki.", nameof(id));

    [GeneratedRegex(@"^[A-Za-z0-9-]{1,64}\z")]
    private static partial Regex IdPattern();

    private sealed record DraftFile(Report Report, IReadOnlyList<DraftEntry> Files);

    private sealed record DraftEntry(string FileName, bool IsImage, string? StoredName);
}
