using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace FixSpark.Core;

/// <summary>Wynik wysyłki jednego zgłoszenia: numer i adres Issue albo powód, dla którego dalej czeka.</summary>
public sealed record ReportResult(string Id, int? Number, string? Url, string? Error)
{
    /// <summary>
    /// Repozytorium jest publiczne, a osoba się na to nie zgodziła. Po zgodzie wywołaj
    /// <see cref="ReportQueue.AllowPublic"/> i wyślij jeszcze raz.
    /// </summary>
    public bool NeedsConsent => Public != PublicPart.None;

    /// <summary>Co zobaczyłby każdy; <see cref="PublicPart.None"/>, gdy zgoda nie jest potrzebna.</summary>
    public PublicPart Public { get; init; }

    /// <summary>Repozytorium, którego ta próba nie sprawdziła, więc nie wiadomo, czy jest prywatne.</summary>
    public PublicPart Unknown { get; init; }

    /// <summary>
    /// Próba, po której nie da się sprawdzić, czy zgłoszenie już powstało w poprzednim repozytorium. Po „Wyślij mimo to”
    /// przekaż ją do <see cref="ReportQueue.AllowResend"/> i wyślij jeszcze raz. Null, gdy zgoda nie jest potrzebna.
    /// </summary>
    public UncertainIssue? UncertainAttempt { get; init; }

    public bool NeedsResendConsent => UncertainAttempt is not null;
}

/// <summary>
/// Wysyła zgłoszenia z kolejki: pliki, potem Issue. Zgłoszenia idą po jednym, a każdy krok jest zapisany w kolejce,
/// więc przerwana wysyłka idzie dalej od miejsca przerwania i nie tworzy drugiego Issue.
/// </summary>
/// <remarks>W programie ma być jeden obiekt tej klasy, tak samo jak jedna <see cref="ReportQueue"/>.</remarks>
/// <param name="http">Najlepiej z <see cref="GitHubClient.CreateHttpClient"/>.</param>
/// <param name="config">Aktualne ustawienia; czytane od nowa przy każdym zgłoszeniu.</param>
/// <param name="gitHub">Wspólny z listą zgłoszeń, żeby przerwa, o którą prosi GitHub, dotyczyła obu; null = własny.</param>
public sealed class ReportSender(HttpClient http, ReportQueue queue, Func<AppConfig> config, TimeProvider? time = null, GitHubClient? gitHub = null)
{
    /// <summary>Gałąź na pliki, gdy leżą w tym samym repozytorium co zgłoszenia.</summary>
    public const string FilesBranch = "zgloszenia-pliki";

    /// <summary>Koniec powodu, z którym zgłoszenie samo nie wyjdzie.</summary>
    internal const string WaitsForConsent = "Czeka na Twoją zgodę.";

    private const int PageSize = 100;

    private static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(5);

    // Po zerwanym połączeniu GitHub może jeszcze przez chwilę tworzyć Issue albo nie mieć go na liście.
    private static readonly TimeSpan UncertainPause = TimeSpan.FromMinutes(1);

    // Zapas na źle ustawiony zegar komputera.
    private static readonly TimeSpan SearchMargin = TimeSpan.FromDays(7);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly GitHubClient _gitHub = gitHub ?? new(http, time);
    private readonly SemaphoreSlim _sending = new(1);
    private readonly ConcurrentDictionary<string, ReportResult> _created = [];

    // Czym wysłano niepewne zgłoszenie. Tylko w pamięci, bo token nie może trafić do kolejki na dysku.
    private readonly Dictionary<string, RepositoryAccess> _sentWith = [];

    private GitHubFiles Files => field ??= new GitHubFiles(_gitHub, _time);

    /// <summary>Zgłoszenie, które właśnie wychodzi; null, gdy żadne. Pozostałe czekają na swoją kolej.</summary>
    public string? CurrentId { get; private set; }

    /// <summary>Zmienił się <see cref="CurrentId"/>. Wywoływane w tle; wyjątek odbiorcy nie zatrzymuje wysyłki.</summary>
    public event Action? CurrentChanged;

    /// <summary>
    /// Wysyła jedno zgłoszenie. Błąd jest w wyniku i w kolejce, a nie w wyjątku.
    /// Gdy to samo zgłoszenie właśnie wysłało inne wywołanie, zwraca jego wynik.
    /// </summary>
    /// <exception cref="OperationCanceledException">Wysyłka została przerwana; zgłoszenie czeka.</exception>
    public async Task<ReportResult> SendAsync(string id, CancellationToken cancellationToken) =>
        await SendQueuedAsync(id, null, cancellationToken).ConfigureAwait(false)
        ?? _created.GetValueOrDefault(id)
        ?? new ReportResult(id, null, null, "Tego zgłoszenia nie ma w kolejce albo jego plik jest uszkodzony.");

    /// <summary>Wysyła po kolei wszystkie czekające zgłoszenia. Błąd jednego nie zatrzymuje następnych.</summary>
    /// <param name="finished">Dostaje każdy wynik od razu, zanim ruszy następne wysyłanie; wyjątek stąd jest pomijany.</param>
    /// <returns>Wyniki zgłoszeń, które wysłało to wywołanie.</returns>
    public async Task<IReadOnlyList<ReportResult>> SendWaitingAsync(
        CancellationToken cancellationToken, Action<ReportResult>? finished = null)
    {
        var results = new List<ReportResult>();
        foreach (var queued in queue.Waiting())
        {
            if (await SendQueuedAsync(queued.Report.Id, finished, cancellationToken).ConfigureAwait(false) is { } result)
            {
                results.Add(result);
            }
        }

        return results;
    }

    /// <summary>
    /// Wysyła czekające zgłoszenia od razu i potem co 5 minut, aż do przerwania.
    /// Całość działa w tle, nigdy w wątku, który wywołał tę metodę.
    /// </summary>
    /// <param name="finished">
    /// Dostaje każdy wynik od razu, zanim ruszy następne wysyłanie, więc wyniki przychodzą w kolejności prób.
    /// Wywoływane w tle, więc okno musi samo przejść do swojego wątku. Wyjątek stąd jest pomijany.
    /// </param>
    public Task KeepSendingAsync(Action<ReportResult> finished, CancellationToken cancellationToken) =>
        Task.Run(() => RepeatAsync(finished, cancellationToken), CancellationToken.None);

    private async Task RepeatAsync(Action<ReportResult> finished, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await SendWaitingAsync(cancellationToken, finished).ConfigureAwait(false);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Np. folder kolejki jest chwilowo niedostępny; następna próba za 5 minut.
                }

                await Task.Delay(RetryEvery, _time, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Zamykanie programu.
        }
    }

    /// <returns>Null, gdy zgłoszenia nie ma już w kolejce.</returns>
    private async Task<ReportResult?> SendQueuedAsync(string id, Action<ReportResult>? finished, CancellationToken cancellationToken)
    {
        await _sending.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await SendCurrentAsync(id, cancellationToken).ConfigureAwait(false);
            if (result is not null)
            {
                Tell(() => finished?.Invoke(result));
            }

            return result;
        }
        finally
        {
            SetCurrent(null);
            _sending.Release();
        }
    }

    private async Task<ReportResult?> SendCurrentAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            if (queue.Waiting().FirstOrDefault(waiting => waiting.Report.Id == id) is not { } queued)
            {
                return null;
            }

            SetCurrent(id);
            if (!_created.TryGetValue(id, out var result))
            {
                result = await SendAsync(queued, cancellationToken).ConfigureAwait(false);
                _created[id] = result;
            }

            RemoveSent(id);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var error = ex switch
            {
                GitHubException or SendException or AttachmentUnreadableException => ex.Message,
                _ => $"Nie udało się wysłać zgłoszenia: {SecretRedactor.Text(ex.Message)}",
            };
            try
            {
                queue.MarkFailed(id, error, ex is SendException { NeedsConsent: true });
            }
            catch (Exception saving) when (saving is IOException or UnauthorizedAccessException)
            {
                // Powód i tak jest w wyniku.
            }

            return new ReportResult(id, null, null, error)
            {
                Public = (ex as SendException)?.Public ?? PublicPart.None,
                Unknown = (ex as SendException)?.Unknown ?? PublicPart.None,
                UncertainAttempt = (ex as SendException)?.UncertainAttempt,
            };
        }
    }

    private void SetCurrent(string? id)
    {
        if (CurrentId == id)
        {
            return;
        }

        CurrentId = id;
        Tell(() => CurrentChanged?.Invoke());
    }

    private static void Tell(Action tell)
    {
        try
        {
            tell();
        }
        catch (Exception)
        {
            // To tylko informacja dla okna.
        }
    }

    private async Task<ReportResult> SendAsync(QueuedReport queued, CancellationToken cancellationToken)
    {
        var report = queued.Report;
        var settings = config();
        var program = FindProgram(settings, report);
        var issues = Access(program.IssuesRepository, program.IssuesToken, "zgłoszenia", program);
        var issuesInfo = await _gitHub.GetRepositoryAsync(issues, cancellationToken).ConfigureAwait(false);
        if (queued.IsRestored && await FindIssueAsync(issues, report, issuesInfo.ServerTime, cancellationToken).ConfigureAwait(false) is { } sent)
        {
            return sent;
        }

        var attempt = queued.Uncertain;
        if (attempt is null && queued is { IsRestored: true, Repository: { } before } && !string.Equals(before, issues.Name, StringComparison.OrdinalIgnoreCase))
        {
            // Po zrobieniu kopii mogło wyjść do repozytorium, które program miał wtedy.
            MarkUncertain(report.Id, attempt = new(before, 0, report.CreatedAt));
        }

        if (attempt is not null)
        {
            var found = attempt.RepositoryId == issuesInfo.Id
                ? await FindIssueAsync(issues, report, issuesInfo.ServerTime, cancellationToken).ConfigureAwait(false)
                : await FindInPreviousAsync(settings, report, attempt, issues, cancellationToken).ConfigureAwait(false);
            if (found is not null)
            {
                return found;
            }

            WaitAfter(report.Id, attempt);
        }

        if (!issuesInfo.HasIssues)
        {
            throw new SendException($"W repozytorium „{issues}” są wyłączone Issues. Włącz je w ustawieniach repozytorium na GitHubie.");
        }

        var hasFiles = report.Attachments.Any(file => queued.Sent.All(sent => sent.FileName != file.FileName));
        var files = hasFiles && program.SeparateFiles
            ? Access(program.FilesRepository, program.FilesToken, "zdjęcia i pliki", program)
            : issues;
        var filesInfo = files != issues ? await _gitHub.GetRepositoryAsync(files, cancellationToken).ConfigureAwait(false) : issuesInfo;
        foreach (var (access, info) in new[] { (issues, issuesInfo), (files, filesInfo) })
        {
            if (info.IsArchived)
            {
                throw new SendException($"Repozytorium „{access}” jest zarchiwizowane, więc nie przyjmuje zgłoszeń.");
            }
        }

        report = Allowed(issuesInfo);

        // W repozytorium ze zgłoszeniami któregokolwiek programu może być jego kod, więc pliki nie idą tam na gałąź domyślną.
        var ownBranch = filesInfo.Id == issuesInfo.Id || settings.Programs.Any(other => IsRepository(other, files.Name));
        var sentFiles = await SendFilesAsync(queued, files, filesInfo, ownBranch, cancellationToken).ConfigureAwait(false);
        if (hasFiles)
        {
            // Wysyłanie dużych plików trwa minuty, a przez ten czas ktoś mógł zmienić repozytorium na publiczne.
            report = Allowed(await _gitHub.GetRepositoryAsync(issues, cancellationToken).ConfigureAwait(false));
        }

        return await CreateIssueAsync(settings, report, issues, issuesInfo.Id, sentFiles, cancellationToken).ConfigureAwait(false);

        // Zgłoszenie takie, jakie wolno wysłać do repozytorium z tą widocznością.
        Report Allowed(RepositoryInfo current)
        {
            var part = PublicParts.Of(current.IsPublic, files != issues ? filesInfo.IsPublic : (hasFiles || !program.SeparateFiles) && current.IsPublic);
            if (part == PublicPart.None)
            {
                return report;
            }

            if (!report.PublicAllowed.Covers(part))
            {
                var what = part == PublicPart.Files ? "pliki" : part == PublicPart.Issues || !hasFiles ? "zgłoszenie" : "zgłoszenie i pliki";
                throw new SendException(
                    $"Repozytorium „{(current.IsPublic ? issues : files)}” jest publiczne: {what} zobaczy każdy w internecie. {WaitsForConsent}")
                {
                    Public = part,

                    // Pliki wysłała już wcześniejsza próba, więc ta nie pyta o ich repozytorium.
                    Unknown = program.SeparateFiles && !hasFiles ? PublicPart.Files : PublicPart.None,
                };
            }

            // Zgoda mogła powstać, zanim repozytorium stało się publiczne, a nazwa komputera nie idzie tam nigdy.
            return report with { Computer = "" };
        }
    }

    /// <summary>
    /// Szuka zgłoszenia w repozytorium, do którego poszła niepewna próba, gdy program ma już inne.
    /// Używa tokenu programu, który ma tam zgłoszenia, albo tego samego, którym je wysłano. Innego tokenu tam nie wysyła.
    /// </summary>
    /// <exception cref="SendException">Nie da się tego sprawdzić; decyduje osoba.</exception>
    private async Task<ReportResult?> FindInPreviousAsync(
        AppConfig settings, Report report, UncertainIssue attempt, RepositoryAccess current, CancellationToken cancellationToken)
    {
        var tokens = settings.Programs
            .Where(program => IsRepository(program, attempt.Repository))
            .Select(program => program.IssuesToken?.Trim() ?? "")
            .ToList();
        if (_sentWith.TryGetValue(report.Id, out var sender) && sender.Token == current.Token
            && string.Equals(Owner(sender.Name), Owner(current.Name), StringComparison.OrdinalIgnoreCase))
        {
            tokens.Add(current.Token);
        }

        if (ProgramProfile.ParseRepository(attempt.Repository) is { } name)
        {
            foreach (var token in tokens.Where(GitHubClient.IsToken).Distinct())
            {
                var previous = new RepositoryAccess(name, token);
                try
                {
                    var info = await _gitHub.GetRepositoryAsync(previous, cancellationToken).ConfigureAwait(false);
                    if (attempt.IsFromBackup || info.Id == attempt.RepositoryId)
                    {
                        return await FindIssueAsync(previous, report, info.ServerTime, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (GitHubException ex) when (ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    or HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Redirect)
                {
                    // Może inny program ma token, który to repozytorium widzi.
                }
            }
        }

        throw new SendException($"Nie da się sprawdzić, czy zgłoszenie powstało już w „{attempt.Repository}”.") { UncertainAttempt = attempt };

        static string Owner(string repository) => repository.Split('/')[0];
    }

    /// <summary>Przerywa, gdy od niepewnej próby nie minęła minuta.</summary>
    private void WaitAfter(string id, UncertainIssue attempt)
    {
        var now = _time.GetUtcNow();
        if (attempt.At > now)
        {
            // Zegar był ustawiony naprzód. Minuta liczy się od teraz.
            MarkUncertain(id, attempt with { At = now });
        }

        if (now - attempt.At < UncertainPause)
        {
            throw new SendException("Poprzednia próba była przed chwilą i GitHub mógł jeszcze nie pokazać zgłoszenia. Spróbuj ponownie za minutę.");
        }
    }

    private void MarkUncertain(string id, UncertainIssue attempt)
    {
        if (!queue.MarkUncertain(id, attempt))
        {
            throw new SendException("Nie udało się zapisać stanu zgłoszenia, więc nie zostało wysłane.");
        }
    }

    /// <summary>Czy kilka programów ma zgłoszenia w tym samym repozytorium.</summary>
    internal static bool IsShared(AppConfig settings, string name) =>
        settings.Programs.Count(program => IsRepository(program, name)) > 1;

    internal static bool IsRepository(ProgramProfile program, string name) =>
        string.Equals(ProgramProfile.ParseRepository(program.IssuesRepository), name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Program usunięty i dodany od nowa ma inny identyfikator, dlatego liczy się też nazwa.</summary>
    /// <summary>Program zgłoszenia, także dodany od nowa pod tą samą nazwą; null, gdy nie ma go już w ustawieniach.</summary>
    internal static ProgramProfile? ProgramOf(AppConfig settings, Report report) =>
        settings.Programs.FirstOrDefault(program => program.Id == report.ProgramId)
        ?? settings.Programs.FirstOrDefault(program => string.Equals(program.Name, report.ProgramName, StringComparison.OrdinalIgnoreCase));

    private static ProgramProfile FindProgram(AppConfig settings, Report report) =>
        ProgramOf(settings, report)
        ?? throw new SendException($"Programu „{report.ProgramName}” nie ma już na liście. Dodaj go w Ustawieniach pod tą samą nazwą, a zgłoszenie wyjdzie.");

    private static RepositoryAccess Access(string? repository, string? token, string purpose, ProgramProfile program)
    {
        if (ProgramProfile.ParseRepository(repository) is not { } name)
        {
            throw new SendException($"Popraw repozytorium na {purpose} w ustawieniach programu „{program.Name}”.");
        }

        return string.IsNullOrWhiteSpace(token)
            ? throw new SendException($"Brakuje tokenu do repozytorium „{name}”. Wpisz go w ustawieniach programu „{program.Name}”.")
            : new RepositoryAccess(name, token.Trim());
    }

    private async Task<IReadOnlyList<SentAttachment>> SendFilesAsync(
        QueuedReport queued, RepositoryAccess repository, RepositoryInfo info, bool ownBranch, CancellationToken cancellationToken)
    {
        var report = queued.Report;
        var sent = queued.Sent.ToDictionary(file => file.FileName);
        var missing = report.Attachments.Where(file => !sent.ContainsKey(file.FileName)).ToList();
        if (missing.Count > 0 && ownBranch)
        {
            await Files.EnsureBranchAsync(repository, info, cancellationToken).ConfigureAwait(false);
        }

        foreach (var file in missing)
        {
            var url = await SendFileAsync(repository, ownBranch, report, file, cancellationToken).ConfigureAwait(false);
            var attachment = new SentAttachment(file.FileName, file.IsImage ? GitHubFiles.PictureAddress(url) : url, file.IsImage);
            if (!queue.MarkSent(report.Id, attachment))
            {
                throw new SendException("Zgłoszenia nie ma już w kolejce, więc wysyłka została przerwana.");
            }

            sent[file.FileName] = attachment;
        }

        return [.. report.Attachments.Select(file => sent[file.FileName])];
    }

    private async Task<string> SendFileAsync(
        RepositoryAccess repository, bool ownBranch, Report report, ReportAttachment file, CancellationToken cancellationToken) =>
        await Files.PutAsync(
            repository,
            ownBranch,
            $"{GitHubFiles.Folder(report.ProgramName, report.CreatedAt)}/{report.Id}/{file.FileName}",
            $"Zgłoszenie {report.Id}",
            await ReadAsync(report.Id, file.FileName, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    private async Task<byte[]> ReadAsync(string id, string fileName, CancellationToken cancellationToken)
    {
        try
        {
            using var content = new MemoryStream();
            await using var file = queue.OpenAttachment(id, fileName);
            await file.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
            return content.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AttachmentUnreadableException(fileName, ex);
        }
    }

    /// <summary>Szuka Issue ze znacznikiem zgłoszenia, także wśród zamkniętych. Każdy błąd przerywa wysyłkę.</summary>
    private async Task<ReportResult?> FindIssueAsync(
        RepositoryAccess repository, Report report, DateTimeOffset? serverTime, CancellationToken cancellationToken)
    {
        // Zgłoszenie „z przyszłości” ma nieprawdziwą datę, więc wtedy trzeba przejrzeć wszystkie.
        var since = report.CreatedAt > (serverTime ?? _time.GetUtcNow())
            ? ""
            : "&since=" + (report.CreatedAt - SearchMargin).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var address = $"/issues?state=all&sort=created&direction=desc&per_page={PageSize}{since}";
        var marker = ReportText.Marker(report.Id);
        Uri? next = null;
        for (var page = 1; ; page++)
        {
            var reply = next is not null
                ? await _gitHub.SendAsync(HttpMethod.Get, repository, next, null, cancellationToken).ConfigureAwait(false)
                : await _gitHub.SendAsync(HttpMethod.Get, repository, page == 1 ? address : $"{address}&page={page}", null, cancellationToken).ConfigureAwait(false);
            if (reply.Status != HttpStatusCode.OK || reply.Body.ValueKind != JsonValueKind.Array)
            {
                throw GitHubClient.Refused(reply, repository, GitHubClient.IssuesPermission);
            }

            foreach (var issue in reply.Body.EnumerateArray())
            {
                if (GitHubClient.Text(issue, "body")?.Contains(marker, StringComparison.Ordinal) == true
                    && GitHubClient.Property(issue, "pull_request").ValueKind != JsonValueKind.Object
                    && Created(report.Id, issue) is { } found)
                {
                    return found;
                }
            }

            next = reply.Next;
            if (next is null && reply.Body.GetArrayLength() < PageSize)
            {
                return null;
            }
        }
    }

    private async Task<ReportResult> CreateIssueAsync(
        AppConfig settings, Report report, RepositoryAccess repository, long repositoryId, IReadOnlyList<SentAttachment> sent,
        CancellationToken cancellationToken)
    {
        var type = await FindTypeAsync(repository, report.Kind, cancellationToken).ConfigureAwait(false);
        var shared = IsShared(settings, repository.Name);
        var body = new Dictionary<string, object>
        {
            ["title"] = ReportText.Title(report),
            ["body"] = ReportText.Body(report, sent),
            ["labels"] = ReportText.Labels(report, shared, kindAsLabel: type is null),
        };
        if (type is not null)
        {
            body["type"] = type;
        }

        while (true)
        {
            MarkUncertain(report.Id, Attempt());
            _sentWith[report.Id] = repository;
            GitHubReply reply;
            try
            {
                reply = await _gitHub.SendAsync(HttpMethod.Post, repository, "/issues", Json(body), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Update(() => queue.MarkUncertain(report.Id, Attempt()));
                throw;
            }
            catch (GitHubException ex) when (ex.Status is null || !IsRefusal(ex.Status.Value))
            {
                Update(() => queue.MarkUncertain(report.Id, Attempt()));
                throw new SendException($"Nie wiadomo, czy GitHub przyjął zgłoszenie. {ex.Message} Przy następnej próbie FixSpark najpierw to sprawdzi.");
            }
            catch (GitHubException)
            {
                Update(() => queue.ClearUncertain(report.Id));
                throw;
            }

            if (reply.Status == HttpStatusCode.Created && Created(report.Id, reply.Body) is { } created)
            {
                return created;
            }

            if (!IsRefusal(reply.Status))
            {
                Update(() => queue.MarkUncertain(report.Id, Attempt()));
                throw new SendException("GitHub odpowiedział inaczej niż zwykle. Przy następnej próbie FixSpark sprawdzi, czy zgłoszenie już jest.");
            }

            // Etykiety i typ są mniej ważne niż samo zgłoszenie. Najpierw rodzaj idzie jako etykieta, potem odpadają wszystkie.
            if (reply.Status == HttpStatusCode.UnprocessableEntity)
            {
                if (body.Remove("type"))
                {
                    body["labels"] = ReportText.Labels(report, shared, kindAsLabel: true);
                    continue;
                }

                if (body.Remove("labels"))
                {
                    continue;
                }
            }

            Update(() => queue.ClearUncertain(report.Id));
            throw GitHubClient.Refused(reply, repository, GitHubClient.IssuesPermission);
        }

        UncertainIssue Attempt() => new(repository.Name, repositoryId, _time.GetUtcNow());

        // Odmowa oznacza, że Issue na pewno nie powstało.
        static bool IsRefusal(HttpStatusCode status) => (int)status is >= 400 and < 500 and not 408;

        // Gdy zapis się nie uda, zostaje wcześniejszy ślad niepewnej próby, więc drugie Issue i tak nie powstanie bez sprawdzenia.
        static void Update(Func<bool> change)
        {
            try
            {
                change();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <returns>Nazwa typu na GitHubie albo null, gdy repozytorium go nie ma i rodzaj musi być etykietą.</returns>
    private async Task<string?> FindTypeAsync(RepositoryAccess repository, ReportKind kind, CancellationToken cancellationToken)
    {
        var wanted = kind == ReportKind.Bug ? "Bug" : "Feature";
        var reply = await _gitHub.SendAsync(HttpMethod.Get, repository, "/issue-types", null, cancellationToken).ConfigureAwait(false);
        return reply.Status == HttpStatusCode.OK && reply.Body.ValueKind == JsonValueKind.Array
            ? reply.Body.EnumerateArray()
                .Where(type => GitHubClient.Flag(type, "is_enabled") != false)
                .Select(type => GitHubClient.Text(type, "name"))
                .FirstOrDefault(name => string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    private static ReportResult? Created(string id, JsonElement issue) =>
        GitHubClient.Number(issue, "number") is { } number && GitHubClient.Text(issue, "html_url") is { } url
            ? new ReportResult(id, (int)number, url, null)
            : null;

    /// <summary>Gdy pliku nie da się teraz usunąć, zrobi to następna próba; Issue już jest, więc drugie nie powstanie.</summary>
    private void RemoveSent(string id)
    {
        try
        {
            queue.Remove(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static byte[] Json(object body) => JsonSerializer.SerializeToUtf8Bytes(body);

    /// <summary>Powód, dla którego zgłoszenie czeka, gotowy do pokazania.</summary>
    private sealed class SendException(string message) : Exception(message)
    {
        public PublicPart Public { get; init; }

        public PublicPart Unknown { get; init; }

        public UncertainIssue? UncertainAttempt { get; init; }

        public bool NeedsConsent => Public != PublicPart.None || UncertainAttempt is not null;
    }
}
