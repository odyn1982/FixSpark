using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Zgłoszenie czekające na wysłanie.</summary>
/// <param name="Sent">Pliki, które są już w repozytorium; ponowna próba ich nie wysyła.</param>
/// <param name="Uncertain">Próba, która mogła utworzyć Issue, choć odpowiedź nie dotarła; null, gdy takiej nie było.</param>
/// <param name="LastError">Powód, dla którego zgłoszenie czeka.</param>
/// <param name="NeedsConsent">Czeka na zgodę osoby, więc samo nie wyjdzie.</param>
/// <param name="IsRestored">Wróciło z kopii zapasowej, więc mogło już kiedyś wyjść. Wysyłka najpierw szuka go na GitHubie.</param>
/// <param name="Repository">Dokąd miało iść w chwili wysłania; program może mieć potem inne. Null, gdy nie wiadomo.</param>
public sealed record QueuedReport(Report Report, IReadOnlyList<SentAttachment> Sent, UncertainIssue? Uncertain, string? LastError, bool NeedsConsent = false, bool IsRestored = false, string? Repository = null)
{
    public ReportDestination? Destination { get; init; }
    public UncertainIssue? ApprovedAttempt { get; init; }
}

/// <summary>Plan zapisu bez tokenów. Numery GitHub mogą być nieznane przy pracy offline.</summary>
public sealed record ReportDestination(string? Issues, string? Files, long? IssuesId = null, long? FilesId = null, bool? OwnBranch = null, string? Branch = null, string? Profile = null)
{
    internal static ReportDestination For(AppConfig config, ProgramProfile program, RepositoryCheck? check)
    {
        var issues = ProgramProfile.ParseRepository(program.IssuesRepository);
        var files = program.SeparateFiles ? ProgramProfile.ParseRepository(program.FilesRepository) : issues;
        var own = files is not null && (string.Equals(issues, files, StringComparison.OrdinalIgnoreCase)
            || config.Programs.Any(other => ReportSender.IsRepository(other, files)));
        return new(issues ?? "", files ?? "", check?.IssuesId, check?.FilesId, own, own ? ReportSender.FilesBranch : check?.FilesBranch, program.Id);
    }

    internal bool Matches(ReportDestination actual, bool withFiles) =>
        (Profile is null || Profile == actual.Profile) && Same(Issues, IssuesId, actual.Issues, actual.IssuesId)
        && (!withFiles || (Same(Files, FilesId, actual.Files, actual.FilesId)
            && (Branch is null || Branch == actual.Branch)
            && (OwnBranch is null || OwnBranch == actual.OwnBranch)));

    private static bool Same(string? name, long? id, string? current, long? number) =>
        id.HasValue ? id == number : name is null || string.Equals(name, current, StringComparison.OrdinalIgnoreCase);

    internal string Describe() => $"Issues „{Issues ?? "?"}” (ID {IssuesId?.ToString() ?? "?"}), pliki „{Files ?? "?"}” (ID {FilesId?.ToString() ?? "?"})"
        + (Branch is null ? "" : $" na gałęzi {Branch}");
}

public sealed record DestinationChange(ReportDestination? Previous, ReportDestination Next);

/// <summary>Gdzie i kiedy mogło powstać Issue, którego numeru nie znamy.</summary>
/// <param name="RepositoryId">Zero, gdy zgłoszenie wróciło z kopii zapasowej, a w niej jest tylko nazwa.</param>
public sealed record UncertainIssue(string Repository, long RepositoryId, DateTimeOffset At)
{
    internal bool IsFromBackup => RepositoryId == 0;
}

/// <summary>Niewysłane zgłoszenie z poprzedniego uruchomienia.</summary>
/// <param name="MissingFiles">Nazwy plików, których nie udało się zachować.</param>
public sealed record ReportDraft(Report Report, IReadOnlyList<AttachmentSource> Files, IReadOnlyList<string> MissingFiles);

/// <summary>
/// Zgłoszenia i szkic na dysku. Każde zgłoszenie ma folder „kolejka/{id}”: najpierw powstają pliki,
/// a na końcu „zgloszenie.json”, więc folder bez niego nigdy nie zostanie wysłany.
/// </summary>
/// <remarks>
/// Klasa pilnuje kolejności tylko w jednym procesie. Folderu może używać naraz jeden FixSpark,
/// dlatego drugie uruchomienie ma pokazać już otwarte okno. Blokad plikowych tu nie ma.
/// </remarks>
public sealed partial class ReportQueue
{
    private const string ReportName = "zgloszenie.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new PublicPartConverter(), new JsonStringEnumConverter() },
    };

    private readonly string _folder;
    private readonly string _queue;
    private readonly string _draft;
    private readonly SemaphoreSlim _adding = new(1);
    private readonly Lock _marking = new();
    private readonly Lock _drafting = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<AttachmentSource, string> _draftFiles = new();

    /// <summary>Otwiera kolejkę i usuwa resztki przerwanych zapisów starsze niż doba.</summary>
    public ReportQueue(string folder)
    {
        _folder = folder;
        _queue = Path.Combine(folder, "kolejka");
        _draft = Path.Combine(folder, "szkic");
        RemoveLeftovers();
    }

    private string DraftJson => Path.Combine(_draft, "szkic.json");

    private string DraftFilesFolder => Path.Combine(_draft, "pliki");

    /// <summary>Komunikat dla osoby po ostatnim <see cref="LoadDraft"/>; null, gdy wszystko w porządku.</summary>
    public string? DraftProblem { get; private set; }

    /// <summary>
    /// Zapisuje zgłoszenie z plikami. <see cref="Report.Attachments"/> powstaje na nowo z zapisanych plików.
    /// Gdy coś się nie uda, w kolejce nie zostaje nic, a szkic jest nietknięty.
    /// </summary>
    /// <param name="repository">Dokąd ma iść, w postaci właściciel/nazwa.</param>
    /// <exception cref="AttachmentUnreadableException">Nie da się odczytać załącznika.</exception>
    /// <exception cref="AttachmentLimitException">Plików jest ponad 10 albo któryś ma ponad 25 MB.</exception>
    /// <exception cref="InvalidOperationException">To zgłoszenie już jest w kolejce.</exception>
    public async Task AddAsync(Report report, IReadOnlyList<AttachmentSource> files, CancellationToken cancellationToken, string? repository = null, ReportDestination? destination = null)
    {
        var target = ReportFolder(report.Id);
        if (files.Count > ReportText.MaxAttachments)
        {
            throw new AttachmentLimitException(ReportText.TooMany);
        }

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
                        Path.Combine(target, "pliki", file.FileName), FileMode.CreateNew, FileAccess.ReadWrite);
                    var size = await AttachmentFiles
                        .CopyAsync(file, stream, cancellationToken, ReportText.MaxAttachmentBytes)
                        .ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                    stream.Position = 0;
                    var hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                    attachments.Add(new ReportAttachment(file.FileName, size, file.IsImage)
                    {
                        Sha256 = Convert.ToHexString(hash),
                        CopyOf = attachments.Count < files.Count ? null : file.FileName,
                    });
                }

                cancellationToken.ThrowIfCancellationRequested();
                Write(new QueuedReport(WithoutSecrets(report) with { Attachments = attachments }, [], null, null, Repository: repository)
                {
                    Destination = destination ?? new ReportDestination(repository, null),
                });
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
        if (fileName is "." or ".." || fileName.IndexOfAny(['/', '\\', ':']) >= 0
            || TryRead(id)?.Report.Attachments.Any(file => file.FileName == fileName) != true)
        {
            throw new FileNotFoundException($"W zgłoszeniu nie ma pliku „{fileName}”.");
        }

        return File.OpenRead(Path.Combine(target, "pliki", fileName));
    }

    /// <summary>Zapamiętuje, że plik jest już w repozytorium.</summary>
    /// <returns>Fałsz, gdy zgłoszenia nie ma w kolejce albo nie da się go odczytać; nic nie zostało zapisane.</returns>
    public bool MarkSent(string id, SentAttachment attachment) =>
        Change(id, queued => queued with
        {
            Sent = [.. queued.Sent.Where(sent => sent.FileName != attachment.FileName), attachment],
        });

    /// <summary>Zapamiętuje, że Issue mogło już powstać, i gdzie. Wywołaj przed każdym wysłaniem Issue.</summary>
    /// <returns>Fałsz = nic nie zostało zapisane i Issue nie wolno wysłać, bo mogłoby powstać dwa razy.</returns>
    public bool MarkUncertain(string id, UncertainIssue attempt) => Change(id, queued => queued with { Uncertain = attempt, ApprovedAttempt = null });

    /// <summary>Zapamiętuje, że ostatnia próba na pewno nie utworzyła Issue, bo GitHub odmówił.</summary>
    /// <returns>Fałsz, gdy zgłoszenia nie ma w kolejce albo nie da się go odczytać; nic nie zostało zapisane.</returns>
    public bool ClearUncertain(string id) => Change(id, queued => queued with { Uncertain = null });

    /// <summary>
    /// „Wyślij mimo to”: osoba godzi się wysłać zgłoszenie, choć nie da się sprawdzić, czy już powstało.
    /// </summary>
    /// <param name="seen">Próba, którą widziała osoba: <see cref="ReportResult.UncertainAttempt"/>. Nowszej zgoda nie dotyczy.</param>
    /// <returns>Fałsz, gdy zgłoszenia nie ma w kolejce, nie da się go odczytać albo była już inna próba; nic nie zostało zapisane.</returns>
    public bool AllowResend(string id, UncertainIssue seen) =>
        Change(id, queued => queued.Uncertain == seen ? queued with { Uncertain = null, ApprovedAttempt = seen, NeedsConsent = false, IsRestored = false } : null);

    internal bool Bind(string id, ReportDestination? previous, ReportDestination next, bool confirmed) =>
        Change(id, queued => queued.Uncertain is not null || queued.Destination != previous ? null : queued with
        {
            Destination = next,
            Repository = next.Issues,
            Sent = confirmed ? [] : queued.Sent,
            Report = confirmed ? queued.Report with { PublicAllowed = PublicPart.None, CopiesAllowed = false } : queued.Report,
            NeedsConsent = !confirmed && queued.NeedsConsent,
            IsRestored = !confirmed && queued.IsRestored,
        });

    /// <summary>Zapamiętuje powód, dla którego zgłoszenie dalej czeka.</summary>
    /// <param name="needsConsent">Brakuje zgody osoby. Inny powód później, np. brak internetu, tego nie zmienia.</param>
    /// <returns>Fałsz, gdy zgłoszenia nie ma w kolejce albo nie da się go odczytać; nic nie zostało zapisane.</returns>
    public bool MarkFailed(string id, string error, bool needsConsent = false) =>
        Change(id, queued => queued with { LastError = SecretRedactor.Text(error), NeedsConsent = needsConsent || queued.NeedsConsent });

    /// <summary>Zapamiętuje zgodę osoby na wysłanie tego zgłoszenia do publicznego repozytorium. Nazwa komputera wtedy znika.</summary>
    /// <param name="part">To, o co zapytało okno: <see cref="ReportResult.Public"/>. Dochodzi do wcześniejszej zgody.</param>
    /// <returns>Fałsz, gdy zgłoszenia nie ma w kolejce albo nie da się go odczytać; nic nie zostało zapisane.</returns>
    public bool AllowPublic(string id, PublicPart part, ReportDestination? seen = null) =>
        Change(id, queued => seen is not null && seen != queued.Destination ? null : queued with
        {
            Report = queued.Report with { PublicAllowed = queued.Report.PublicAllowed | part, CopiesAllowed = queued.Report.CopiesAllowed || part.HasFlag(PublicPart.Files), Computer = "" },
            NeedsConsent = false,
        });

    /// <summary>
    /// Usuwa zgłoszenie z kolejki. Najpierw znika szkic tego samego zgłoszenia, żeby po awarii nie wrócił jako niewysłany,
    /// potem „zgloszenie.json”, żeby zgłoszenie nie wyszło drugi raz, a na końcu pliki.
    /// </summary>
    public void Remove(string id)
    {
        lock (_marking)
        {
            var target = ReportFolder(id);
            lock (_drafting)
            {
                if (File.Exists(DraftJson) && ParseDraft(File.ReadAllText(DraftJson))?.Report.Id == id)
                {
                    ClearDraft();
                }
            }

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
            var entries = files.Select(file => new DraftEntry(SecretRedactor.Text(file.FileName), file.IsImage, StoreInDraft(file))).ToList();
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

            var draft = ParseDraft(File.ReadAllText(DraftJson));
            if (draft is null)
            {
                var aside = $"szkic-uszkodzony-{SafeFile.Stamp()}";
                Directory.Move(_draft, Path.Combine(_folder, aside));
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
                _draftFiles.Add(source, stored.Name);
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
                stream.Flush(flushToDisk: true);
            }

            _draftFiles.AddOrUpdate(file, name);
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Także pełny dysk: tekst jest ważniejszy niż załącznik.
            SafeFile.TryDelete(path);
            return null;
        }
    }

    /// <summary>Folder z jakimkolwiek plikiem .json obok folderu „pliki” zostaje: może mieć tekst wpisany przez osobę.</summary>
    private void RemoveLeftovers()
    {
        try
        {
            if (!Directory.Exists(_queue))
            {
                return;
            }

            var limit = DateTime.UtcNow.AddDays(-1);
            foreach (var path in Directory.GetDirectories(_queue))
            {
                if (IdPattern().IsMatch(Path.GetFileName(path))
                    && Directory.GetFiles(path, "*.json").Length == 0
                    && Directory.GetFileSystemEntries(path, "*", SearchOption.AllDirectories).Append(path)
                        .All(entry => File.GetLastWriteTimeUtc(entry) < limit))
                {
                    SafeFile.TryDeleteFolder(path);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sprzątanie nie może zatrzymać programu; następna próba jest przy kolejnym starcie.
        }
    }

    /// <returns>Nazwy plików, bez których zgłoszenie albo szkic nie jest całe; null, gdy tekst jest uszkodzony.</returns>
    internal static IReadOnlyList<string>? FilesOf(string text, bool isDraft) => isDraft
        ? ParseDraft(text)?.Files.Select(file => file.StoredName).OfType<string>().ToList()
        : ParseReport(text)?.Report.Attachments.Select(file => file.FileName).ToList();

    /// <returns>Identyfikator zgłoszenia w szkicu; null, gdy szkic jest uszkodzony.</returns>
    internal static string? DraftId(string text) => ParseDraft(text)?.Report.Id;

    /// <summary>Wkłada do kolejki zgłoszenie z kopii zapasowej. Najpierw pliki, na końcu „zgloszenie.json”.</summary>
    /// <param name="open">Otwiera plik z kopii; null, gdy go tam nie ma.</param>
    /// <returns>Fałsz, gdy to zgłoszenie już czeka; null, gdy w kopii jest niepełne albo uszkodzone.</returns>
    internal bool? Restore(string id, string text, Func<string, Stream?> open, Action<string> step)
    {
        var target = ReportFolder(id);
        _adding.Wait();
        try
        {
            if (File.Exists(Path.Combine(target, ReportName)))
            {
                return false;
            }

            if (ParseReport(text) is not { } queued || queued.Report.Id != id)
            {
                return null;
            }

            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            if (!CopyFiles(Path.Combine(target, "pliki"), queued.Report.Attachments.Select(file => file.FileName), open))
            {
                SafeFile.TryDeleteFolder(target);
                return null;
            }

            step($"pliki zgłoszenia {id}");
            Write(queued with { IsRestored = true });
            step($"zgłoszenie {id}");
            return true;
        }
        finally
        {
            _adding.Release();
        }
    }

    /// <summary>
    /// Przywraca szkic z kopii zapasowej, gdy nie ma innego. Dostaje nowy identyfikator, bo tamto zgłoszenie mogło już wyjść,
    /// a wtedy wysyłka uznałaby nowy tekst za wysłany.
    /// </summary>
    /// <returns>Fałsz, gdy jest już szkic albo ten z kopii jest uszkodzony.</returns>
    internal bool RestoreDraft(string text, Func<string, Stream?> open, Action<string> step)
    {
        lock (_drafting)
        {
            if (File.Exists(DraftJson) || ParseDraft(text) is not { } draft)
            {
                return false;
            }

            _draftFiles.Clear();
            if (Directory.Exists(_draft))
            {
                Directory.Delete(_draft, recursive: true);
            }

            CopyFiles(DraftFilesFolder, draft.Files.Select(file => file.StoredName).OfType<string>(), open);
            step("pliki szkicu");
            SafeFile.WriteText(DraftJson, JsonSerializer.Serialize(draft with { Report = draft.Report with { Id = Guid.NewGuid().ToString("N") } }, Json));
            step("szkic");
            return true;
        }
    }

    /// <returns>Fałsz, gdy któregoś pliku nie ma w kopii.</returns>
    private static bool CopyFiles(string folder, IEnumerable<string> names, Func<string, Stream?> open)
    {
        Directory.CreateDirectory(folder);
        var isWhole = true;
        foreach (var name in names)
        {
            using var source = AttachmentFiles.SafeName(name) == name ? open(name) : null;
            if (source is null)
            {
                isWhole = false;
                continue;
            }

            using var target = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
            source.CopyTo(target);
            target.Flush(flushToDisk: true);
        }

        return isWhole;
    }

    private IEnumerable<string> Ids() =>
        Directory.Exists(_queue)
            ? Directory.GetDirectories(_queue).Where(path => File.Exists(Path.Combine(path, ReportName))).Select(path => Path.GetFileName(path))
            : [];

    internal int Reads { get; private set; }

    internal QueuedReport? TryRead(string id)
    {
        Reads++;
        try
        {
            // Folder o innej nazwie, np. „kopia”, nie jest zgłoszeniem z tej kolejki; zostaje na dysku.
            return IdPattern().IsMatch(id)
                && ParseReport(File.ReadAllText(Path.Combine(_queue, id, ReportName))) is { } queued && queued.Report.Id == id
                ? queued
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <param name="change">Null = zostaw bez zmian.</param>
    private bool Change(string id, Func<QueuedReport, QueuedReport?> change)
    {
        lock (_marking)
        {
            var path = Path.Combine(ReportFolder(id), ReportName);
            if (!File.Exists(path) || ParseReport(File.ReadAllText(path)) is not { } queued || queued.Report.Id != id
                || change(queued) is not { } changed)
            {
                return false;
            }

            Write(changed);
            return true;
        }
    }

    private void Write(QueuedReport queued) =>
        SafeFile.WriteText(Path.Combine(ReportFolder(queued.Report.Id), ReportName), JsonSerializer.Serialize(queued, Json));

    private static QueuedReport? ParseReport(string text) =>
        Parse<QueuedReport>(text) is { } queued && IsWhole(queued.Report) && IsWhole(queued.Sent) ? queued : null;

    private static DraftFile? ParseDraft(string text) =>
        Parse<DraftFile>(text) is { } draft && IsWhole(draft.Report) && IsWhole(draft.Files) ? draft : null;

    // Odczyt JSON pilnuje pustych pól, ale nie pustych pozycji na listach.
    private static bool IsWhole(Report report) => IsWhole(report.Links) && IsWhole(report.Attachments);

    private static bool IsWhole<T>(IReadOnlyList<T> items)
        where T : class => items.All(item => item is not null);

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
        ProgramName = SecretRedactor.Text(report.ProgramName),
        Area = SecretRedactor.Text(report.Area),
        Service = report.Service is null ? null : SecretRedactor.Text(report.Service),
        AiModel = report.AiModel is null ? null : SecretRedactor.Text(report.AiModel),
        Person = SecretRedactor.Text(report.Person),
        Computer = SecretRedactor.Text(report.Computer),
        ProgramVersion = report.ProgramVersion is null ? null : SecretRedactor.Text(report.ProgramVersion),
        Title = SecretRedactor.Text(report.Title),
        Description = SecretRedactor.Text(report.Description),
        Links = [.. report.Links.Select(SecretRedactor.Text)],
        Attachments = [.. report.Attachments.Select(file => file with { FileName = SecretRedactor.Text(file.FileName) })],
        Context = report.Context is null ? null : SecretRedactor.Data(report.Context),
        Log = report.Log is null ? null : SecretRedactor.Data(report.Log),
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
