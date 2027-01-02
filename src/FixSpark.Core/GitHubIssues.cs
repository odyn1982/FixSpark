using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace FixSpark.Core;

/// <summary>Wczytane zgłoszenia jednego repozytorium.</summary>
/// <param name="Labels">Etykiety, które ma repozytorium; null, gdy pobrane zostały tylko zmiany.</param>
/// <param name="ServerTime">Godzina GitHuba z początku wczytywania; od niej liczy się następne odświeżenie.</param>
public sealed record IssueBatch(IReadOnlyList<IssueData> Issues, IReadOnlyList<string>? Labels, DateTimeOffset? ServerTime);

/// <summary>Jak wysłać odpowiedź.</summary>
/// <param name="Id">Ten sam przy ponownej próbie. Litery, cyfry i myślniki.</param>
/// <param name="PublicAllowed">Co z odpowiedzi może zobaczyć każdy w internecie, bo osoba się zgodziła.</param>
/// <param name="Earlier">Poprzednie próby, które mogły się udać. Najpierw trzeba ich poszukać.</param>
public sealed record ReplyOptions(string Id, PublicPart PublicAllowed = PublicPart.None, IReadOnlyList<ReplyAttempt>? Earlier = null, bool AllowRepeat = false);

internal sealed class RepeatReplyException() : Exception("Nie znaleziono poprzedniej odpowiedzi. Jeżeli GitHub jej jeszcze nie wyświetla, może powstać duplikat.");

/// <summary>Próba wysłania odpowiedzi, po której nie wiadomo, czy dotarła.</summary>
/// <param name="At">Kiedy, według <see cref="TimeProvider.GetTimestamp"/>, więc zmiana godziny w komputerze nie przeszkadza.</param>
public sealed record ReplyAttempt(string Id, long At);

/// <summary>Nie wiadomo, czy odpowiedź dotarła na GitHub. Komunikat można pokazać osobie.</summary>
/// <param name="isSent">Zapytanie wyszło teraz; fałsz = nie wyszło, bo niepewna jest jedna z wcześniejszych prób.</param>
public sealed class UncertainReplyException(string message, bool isSent) : Exception(message)
{
    public bool IsSent { get; } = isSent;
}

/// <summary>Na GitHubie jest już odpowiedź z wcześniejszej próby, a nowej nie ma. Nic nie zostało wysłane.</summary>
public sealed class EarlierReplyException(IReadOnlyList<IssueComment> found) : Exception("Wcześniejsza wersja odpowiedzi jest już na GitHubie.")
{
    public IReadOnlyList<IssueComment> Found { get; } = found;
}

/// <summary>Repozytorium jest publiczne i potrzebna jest zgoda osoby. Nic nie zostało wysłane.</summary>
/// <param name="part">Co zobaczyłby każdy.</param>
public sealed class PublicRepositoryException(string message, PublicPart part) : Exception(message)
{
    public PublicPart Part { get; } = part;
}

/// <summary>Zmiana zgłoszenia się nie udała. Komunikat można pokazać osobie.</summary>
/// <param name="current">Zgłoszenie takie, jakie jest teraz na GitHubie; null, gdy nie wiadomo.</param>
public sealed class IssueChangeException(string message, IssueData? current) : Exception(message)
{
    /// <inheritdoc cref="GitHubException.IsGone"/>
    public bool IsGone { get; init; }

    /// <summary>Odpowiedź nie przyszła, więc zmiana mogła się zapisać.</summary>
    public bool IsUncertain { get; init; }

    public IssueData? Current { get; } = current;
}

/// <summary>Zgłoszenie razem z tytułem i treścią dokładnie takimi, jakie są na GitHubie, do edycji.</summary>
public sealed record IssueSource(IssueData Data, string RawTitle, string RawBody)
{
    /// <summary>Część napisana przez osobę; bez budowy FixSparka cała treść.</summary>
    public string Description => GitHubIssues.Clean(IssueBody.Read(RawBody).Description);

    /// <summary>Co trzeba wysłać, żeby na GitHubie był ten tekst; null = nic. Taki sam tekst jak nasz to poprzednia próba, po której nie przyszła odpowiedź.</summary>
    internal (string? Title, string? Body) ToSave(string? title, string? description)
    {
        var newTitle = title is null ? null : ReportText.OneLine(SecretRedactor.Text(title));
        var newBody = description is null ? null : IssueBody.Read(RawBody).With(description);
        return (newTitle == RawTitle ? null : newTitle, newBody == RawBody ? null : newBody);
    }

    /// <summary>Czy zapis zastąpiłby tekst, który ktoś zmienił po otwarciu.</summary>
    internal (bool Title, bool Description) Overwrites(IssueSource opened, string? title, string? description)
    {
        var (newTitle, newBody) = ToSave(title, description);
        return (newTitle is not null && RawTitle != opened.RawTitle, newBody is not null && RawBody != opened.RawBody);
    }
}

/// <summary>Ktoś zmienił w międzyczasie to, co miało się zapisać. Nic nie zostało zapisane.</summary>
/// <param name="current">Co jest teraz na GitHubie.</param>
public sealed class IssueConflictException(IssueSource current) : Exception("Ktoś zmienił to zgłoszenie na GitHubie.")
{
    public IssueSource Current { get; } = current;
}

/// <summary>
/// Czyta i zmienia zgłoszenia na GitHubie. Etykiety zmienia pojedynczo, więc te dodane w międzyczasie zostają.
/// Metody zmieniające zwracają zgłoszenie takie, jakie jest po zmianie na GitHubie.
/// </summary>
/// <param name="gitHub">Jeden na cały program.</param>
/// <param name="config">Aktualne ustawienia; stąd są tokeny.</param>
public sealed class GitHubIssues(GitHubClient gitHub, Func<AppConfig> config, TimeProvider? time = null, IssueCache? cache = null)
{
    private const int PageSize = 100;

    // Tyle GitHub przyjmuje w jednej odpowiedzi, z zapasem na linki do plików.
    private const int MaxReply = 60_000;

    // Po zerwanym połączeniu GitHub może jeszcze przez chwilę nie pokazywać odpowiedzi. Tak samo jest przy zgłoszeniach.
    private static readonly TimeSpan UncertainPause = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    internal long Timestamp => _time.GetTimestamp();
    private readonly GitHubFiles _files = new(gitHub, time);

    /// <summary>Wczytuje zgłoszenia z repozytorium programu, także innych programów, które mają to samo repozytorium.</summary>
    /// <param name="since">Tylko zmienione od tej chwili, według zegara GitHuba; null = wszystkie.</param>
    /// <exception cref="GitHubException">Nie udało się wczytać całości.</exception>
    public async Task<IssueBatch> LoadAsync(ProgramProfile program, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        var repository = Access(program);
        var changed = since is { } from ? "&since=" + from.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : "";
        DateTimeOffset? serverTime = null;

        // Zgłoszenie dodane w trakcie przesuwa strony, więc to samo może przyjść dwa razy.
        var issues = new Dictionary<int, IssueData>();
        await foreach (var reply in PagesAsync(repository, "/issues?state=all&sort=created&direction=desc" + changed, cancellationToken).ConfigureAwait(false))
        {
            serverTime ??= reply.ServerTime;
            foreach (var json in reply.Body.EnumerateArray())
            {
                if (GitHubClient.Property(json, "pull_request").ValueKind != JsonValueKind.Object && Read(repository.Name, json) is { } issue)
                {
                    issues[issue.Number] = issue;
                }
            }
        }

        return new IssueBatch([.. issues.Values], since is null ? await LabelsAsync(repository, cancellationToken).ConfigureAwait(false) : null, serverTime);
    }

    /// <summary>Jedno zgłoszenie po numerze. GitHub zna je tak od razu, a na liście pokazuje nowe z opóźnieniem.</summary>
    /// <exception cref="GitHubException">Nie udało się go wczytać.</exception>
    public async Task<IssueData> FindAsync(ProgramProfile program, int number, CancellationToken cancellationToken)
    {
        var repository = Access(program);
        var reply = await gitHub.SendAsync(
            HttpMethod.Get, repository, "/issues/" + number.ToString(CultureInfo.InvariantCulture), null, cancellationToken).ConfigureAwait(false);
        return reply.Status == HttpStatusCode.OK && Read(repository.Name, reply.Body) is { } issue ? issue : throw Refused(reply, repository);
    }

    /// <summary>Zgłoszenie takie, jakie jest teraz na GitHubie.</summary>
    /// <exception cref="GitHubException">Nie udało się go wczytać albo zostało przeniesione.</exception>
    public Task<IssueData> FreshAsync(IssueItem issue, CancellationToken cancellationToken) => FreshAsync(Access(issue).Access, issue, cancellationToken);

    /// <summary>To samo, z nietkniętym tekstem do edycji.</summary>
    /// <exception cref="GitHubException">Nie udało się go wczytać albo zostało przeniesione.</exception>
    public Task<IssueSource> SourceAsync(IssueItem issue, CancellationToken cancellationToken) => SourceAsync(Access(issue).Access, issue, cancellationToken);

    /// <summary>Zapisuje tytuł i opis. Zmienia tylko to, co jest podane.</summary>
    /// <param name="opened">Zgłoszenie, które osoba zobaczyła przed zmianą.</param>
    /// <param name="title">Null = bez zmiany.</param>
    /// <param name="description">Część osoby, zobacz <see cref="IssueSource.Description"/>; null = bez zmiany.</param>
    /// <param name="publicAllowed">Czy osoba zgodziła się na publiczne repozytorium.</param>
    /// <exception cref="IssueConflictException">Ktoś zmienił ten sam tekst.</exception>
    /// <exception cref="PublicRepositoryException">Brakuje zgody na publiczne repozytorium.</exception>
    /// <exception cref="IssueChangeException">Nie udało się.</exception>
    public async Task<IssueSource> SetTextAsync(
        IssueItem issue, IssueSource opened, string? title, string? description, bool publicAllowed, CancellationToken cancellationToken, Action<IssueSource>? remember = null)
    {
        IssueSource? current = null;
        try
        {
            var repository = Access(issue).Access;
            remember?.Invoke(opened);
            if (!publicAllowed && (await gitHub.GetRepositoryAsync(repository, cancellationToken).ConfigureAwait(false)).IsPublic)
            {
                throw new PublicRepositoryException($"Repozytorium „{repository}” jest publiczne.", PublicPart.Issues);
            }
            current = await SourceAsync(repository, issue, cancellationToken).ConfigureAwait(false);
            var (newTitle, newBody) = current.ToSave(title, description);
            if (newTitle is null && newBody is null)
            {
                return current;
            }

            if (current.Overwrites(opened, title, description) is not (false, false))
            {
                throw new IssueConflictException(current);
            }

            if (newTitle?.Length > ReportText.MaxTitle || newBody?.Length > ReportText.MaxBody)
            {
                throw new GitHubException(newTitle?.Length > ReportText.MaxTitle
                    ? $"Tytuł jest za długi. Może mieć najwyżej {ReportText.MaxTitle} znaków."
                    : "Opis jest za długi. Skróć go.");
            }

            var fields = new Dictionary<string, string>();
            if (newTitle is not null)
            {
                fields["title"] = newTitle;
            }

            if (newBody is not null)
            {
                fields["body"] = newBody;
            }

            var reply = await SaveAsync(repository, fields).ConfigureAwait(false);
            return ReadSource(issue.Repository, reply.Body) is { } saved && reply.Status == HttpStatusCode.OK ? saved : throw Refused(reply, repository);
        }
        catch (GitHubException ex)
        {
            throw new IssueChangeException(ex.Message, current?.Data) { IsGone = ex.IsGone };
        }

        async Task<GitHubReply> SaveAsync(RepositoryAccess repository, Dictionary<string, string> fields)
        {
            try
            {
                return await gitHub.SendAsync(HttpMethod.Patch, repository, Path(issue), Json(fields), cancellationToken).ConfigureAwait(false);
            }
            catch (GitHubException ex) when (IsUncertain(ex))
            {
                throw new IssueChangeException($"Nie wiadomo, czy GitHub zapisał zmianę. {ex.Message} Naciśnij „Zapisz” jeszcze raz.", null) { IsUncertain = true };
            }
        }
    }

    /// <summary>Odpowiedzi od najstarszej.</summary>
    /// <exception cref="GitHubException">Nie udało się ich wczytać.</exception>
    public Task<IReadOnlyList<IssueComment>> CommentsAsync(IssueItem issue, CancellationToken cancellationToken) =>
        CommentsAsync(Access(issue).Access, issue, cancellationToken);

    /// <summary>Dodaje odpowiedź; zdjęcia i pliki idą tam, gdzie pliki zgłoszeń tego programu.</summary>
    /// <exception cref="PublicRepositoryException">Brakuje zgody na publiczne repozytorium.</exception>
    /// <exception cref="GitHubException">Odpowiedź nie została wysłana.</exception>
    /// <exception cref="UncertainReplyException">Nie wiadomo, czy ta albo któraś z <see cref="ReplyOptions.Earlier"/> dotarła.</exception>
    /// <exception cref="EarlierReplyException">Dotarła jedna z <see cref="ReplyOptions.Earlier"/> z innym numerem.</exception>
    public async Task<IssueComment> AddCommentAsync(
        IssueItem issue, string text, IReadOnlyList<AttachmentSource> files, CancellationToken cancellationToken, ReplyOptions? options = null)
    {
        options ??= new ReplyOptions(Guid.NewGuid().ToString("N"));
        if (text.Length > MaxReply)
        {
            throw new GitHubException("Odpowiedź jest za długa. Skróć ją albo dołącz tekst jako plik.");
        }

        var (repository, program) = Access(issue);
        await FreshAsync(repository, issue, cancellationToken).ConfigureAwait(false);
        var previous = cache?.PreviousReply(issue);
        if (previous is not null && options.Earlier?.Any(item => item.Id == previous) != true)
        {
            options = options with { Earlier = [.. options.Earlier ?? [], new ReplyAttempt(previous, _time.GetTimestamp() - _time.TimestampFrequency * 60)] };
        }
        if (options.Earlier is { Count: > 0 } && await FindEarlierAsync().ConfigureAwait(false) is { } existing)
        {
            cache?.RememberReply(issue, null);
            return existing;
        }

        var info = await gitHub.GetRepositoryAsync(repository, cancellationToken).ConfigureAwait(false);
        var target = files.Count > 0 && program.SeparateFiles ? Access(program.FilesRepository, program.FilesToken, program) : repository;
        var targetInfo = target == repository ? info : await gitHub.GetRepositoryAsync(target, cancellationToken).ConfigureAwait(false);
        CheckConsent(info);
        var sent = await SendFilesAsync().ConfigureAwait(false);
        var payload = Json(new { body = ReportText.Comment(AiPrompt.HideTokens(text, program), sent, options.Id) });
        await VerifyAsync(forFile: false).ConfigureAwait(false);
        cache?.RememberReply(issue, options.Id);

        async Task VerifyAsync(bool forFile)
        {
            async Task<RepositoryInfo> Fresh(RepositoryAccess access, long id)
            {
                var current = await gitHub.GetRepositoryAsync(access, cancellationToken).ConfigureAwait(false);
                if (current.Id != id || current.IsArchived) throw new GitHubException($"Repozytorium „{access}” zmieniło się podczas wysyłki.");
                return current;
            }

            if (!forFile && target != repository) targetInfo = await Fresh(target, targetInfo.Id).ConfigureAwait(false);
            info = await Fresh(repository, info.Id).ConfigureAwait(false);
            if (forFile && target != repository) targetInfo = await Fresh(target, targetInfo.Id).ConfigureAwait(false);
            CheckConsent(info);
        }

        try
        {
            var reply = await gitHub.SendAsync(
                HttpMethod.Post, repository, $"{Path(issue)}/comments", payload, cancellationToken).ConfigureAwait(false);
            if (reply.Status != HttpStatusCode.Created) throw Refused(reply, repository);
            var comment = ReadComment(reply.Body);
            cache?.RememberReply(issue, null);
            return comment;
        }
        catch (GitHubException ex) when (IsUncertain(ex))
        {
            throw new UncertainReplyException(ex.Message, isSent: true);
        }
        catch (GitHubException)
        {
            cache?.RememberReply(issue, previous);
            throw;
        }

        async Task<IssueComment?> FindEarlierAsync()
        {
            var comments = await CommentsAsync(repository, issue, cancellationToken).ConfigureAwait(false);
            if (Find(options.Id) is { } same)
            {
                return same;
            }

            var found = new List<IssueComment>();
            foreach (var attempt in options.Earlier)
            {
                if (Find(attempt.Id) is { } comment)
                {
                    found.Add(comment);
                }
                else if (_time.GetElapsedTime(attempt.At) < UncertainPause)
                {
                    throw new UncertainReplyException("Poprzednia próba była przed chwilą i GitHub mógł jeszcze jej nie pokazać. Spróbuj ponownie za minutę.", isSent: false);
                }
            }

            if (found.Count != 0)
            {
                cache?.RememberReply(issue, null);
                throw new EarlierReplyException(found);
            }
            if (!options.AllowRepeat) throw new RepeatReplyException();
            return null;

            IssueComment? Find(string id)
            {
                var matches = comments.Where(comment => ReportText.EndsWithMarker(comment.Body, ReportText.CommentMarker(id))).Take(2).ToList();
                if (matches.Count > 1) throw new GitHubException("Kilka odpowiedzi ma ten sam identyfikator. Sprawdź komentarze.");
                return matches.SingleOrDefault();
            }
        }

        void CheckConsent(RepositoryInfo current)
        {
            var part = PublicParts.Of(current.IsPublic, target == repository ? null : targetInfo.IsPublic);
            if (!options.PublicAllowed.Covers(part))
            {
                throw new PublicRepositoryException($"Repozytorium „{(current.IsPublic ? repository : target)}” jest publiczne.", part);
            }
        }

        async Task<IReadOnlyList<SentAttachment>> SendFilesAsync()
        {
            var result = new List<SentAttachment>();
            if (files.Count == 0)
            {
                return result;
            }

            // Tak samo jak przy zgłoszeniu: w repozytorium z kodem pliki nie idą na gałąź domyślną.
            var ownBranch = targetInfo.Id == info.Id || config().Programs.Any(other => ReportSender.IsRepository(other, target.Name));
            if (ownBranch)
            {
                await _files.EnsureBranchAsync(target, targetInfo, cancellationToken).ConfigureAwait(false);
            }

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                using var content = new MemoryStream();
                await AttachmentFiles.CopyAsync(file, content, cancellationToken, ReportText.MaxAttachmentBytes).ConfigureAwait(false);

                // Skrót zawartości w ścieżce: przy ponownej próbie ten sam plik jest już na miejscu, a zmieniony trafia obok.
                var hash = Convert.ToHexStringLower(SHA256.HashData(content.ToArray()))[..12];
                var name = AttachmentFiles.Unique(AttachmentFiles.SafeName(AiPrompt.HideTokens(file.FileName, program)), used);
                var url = await _files.PutAsync(
                    target,
                    ownBranch,
                    $"{GitHubFiles.Folder(AiPrompt.HideTokens(program.Name, program), issue.CreatedAt)}/odpowiedz-{options.Id}-{hash}/{name}",
                    $"Odpowiedź {options.Id}",
                    content.ToArray(),
                    cancellationToken, () => VerifyAsync(forFile: true)).ConfigureAwait(false);
                result.Add(new SentAttachment(name, file.IsImage ? GitHubFiles.PictureAddress(url) : url, file.IsImage));
            }

            return result;
        }
    }

    /// <exception cref="IssueChangeException">Nie udało się albo udało się tylko częściowo.</exception>
    public Task<IssueData> SetStatusAsync(IssueItem issue, IssueStatus status, CancellationToken cancellationToken) =>
        ChangeAsync(issue, cancellationToken, async change =>
        {
            if (IssueStatuses.IsClosed(status))
            {
                var reason = status == IssueStatus.Done ? "completed" : "not_planned";
                if (!change.Issue.IsClosed || IssueStatuses.Read(change.Issue) != status)
                {
                    await change.PatchAsync(new { state = "closed", state_reason = reason }).ConfigureAwait(false);
                }

                if (IssueStatuses.Read(change.Issue) != status)
                {
                    // GitHub zmienia powód tylko razem ze stanem, więc zamknięte trzeba na chwilę otworzyć.
                    await change.PatchAsync(new { state = "open" }).ConfigureAwait(false);
                    await change.PatchAsync(new { state = "closed", state_reason = reason }).ConfigureAwait(false);
                }
            }

            await change.ReplaceLabelsAsync(IssueStatuses.IsOwn, IssueStatuses.Label(status)).ConfigureAwait(false);
            if (!IssueStatuses.IsClosed(status) && change.Issue.IsClosed)
            {
                await change.PatchAsync(new { state = "open", state_reason = "reopened" }).ConfigureAwait(false);
            }

            if (IssueStatuses.Read(change.Issue) != status)
            {
                throw new GitHubException("GitHub przyjął zapytanie, ale nie zmienił statusu. Sprawdź, czy token może zapisywać w Issues.");
            }
        });

    /// <param name="kind">Nazwa z <see cref="IssueKinds"/>; null = bez rodzaju.</param>
    /// <exception cref="IssueChangeException">Nie udało się albo udało się tylko częściowo.</exception>
    public Task<IssueData> SetKindAsync(IssueItem issue, string? kind, CancellationToken cancellationToken) =>
        ChangeAsync(issue, cancellationToken, async change =>
        {
            var type = kind is null ? null : await FindTypeAsync(change.Repository, IssueKinds.Type(kind), cancellationToken).ConfigureAwait(false);
            var label = kind is null || type is not null ? null : IssueKinds.Label(kind);
            if (kind is not null && type is null && label is null)
            {
                throw new GitHubException($"W repozytorium „{change.Repository}” nie ma typu „{IssueKinds.Type(kind)}”, więc nie da się ustawić rodzaju „{kind}”.");
            }

            if (!string.Equals(type, change.Issue.Type, StringComparison.OrdinalIgnoreCase))
            {
                await change.PatchAsync(new { type }).ConfigureAwait(false);
                if (!string.Equals(type, change.Issue.Type, StringComparison.OrdinalIgnoreCase))
                {
                    throw new GitHubException("GitHub przyjął zapytanie, ale nie zmienił rodzaju. Token może nie mieć do tego uprawnień.");
                }
            }

            // Etykieta poprzedniego rodzaju przeczyłaby nowemu.
            await change.ReplaceLabelsAsync(other => IssueKinds.All.Any(name => IssueKinds.Label(name) is { } own && IssueItem.IsSame(own, other)), label)
                .ConfigureAwait(false);
        });

    /// <summary>
    /// Ustawia naszą etykietę „przedrostek: wartość” zamiast tej, którą widać w <paramref name="issue"/>, i zamiast innych wartości z ustawień.
    /// Etykieta zrobiona ręcznie, której FixSpark nie pokazał jako wartości, zostaje.
    /// </summary>
    /// <param name="value">Null = zdejmij.</param>
    /// <exception cref="IssueChangeException">Nie udało się albo udało się tylko częściowo.</exception>
    public Task<IssueData> SetLabelAsync(IssueItem issue, string prefix, string? value, CancellationToken cancellationToken) =>
        ChangeAsync(issue, cancellationToken, change => change.ReplaceLabelsAsync(
            label => IssueItem.IsReplaceable(label, prefix, issue, config()), string.IsNullOrWhiteSpace(value) ? null : ReportText.Label(prefix, value)));

    /// <summary>Dodaje albo zdejmuje jedną zwykłą etykietę.</summary>
    /// <exception cref="IssueChangeException">Nie udało się.</exception>
    public Task<IssueData> SetOtherLabelAsync(IssueItem issue, string label, bool isPresent, CancellationToken cancellationToken) =>
        ChangeAsync(issue, cancellationToken, change => change.ReplaceLabelsAsync(other => IssueItem.IsSame(other, label), isPresent ? label : null));

    /// <summary>
    /// Zdjęcie z repozytorium programu, pobrane przez API z jego tokenem. Każdy inny adres daje null i żadnego zapytania:
    /// token nie może trafić gdzie indziej, a obcy serwer nie ma wiedzieć, że ktoś czyta zgłoszenie.
    /// </summary>
    /// <exception cref="GitHubException">Nie udało się pobrać.</exception>
    public async Task<byte[]?> PictureAsync(IssueItem issue, string address, CancellationToken cancellationToken)
    {
        if (FindFile(address) is not var (name, reference, path))
        {
            return null;
        }

        var (repository, program) = Access(issue);
        if (!string.Equals(name, repository.Name, StringComparison.OrdinalIgnoreCase))
        {
            if (!program.SeparateFiles || !string.Equals(name, ProgramProfile.ParseRepository(program.FilesRepository), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            repository = Access(program.FilesRepository, program.FilesToken, program);
        }

        var reply = await gitHub.SendAsync(
            HttpMethod.Get, repository, $"/contents/{GitHubClient.Escape(path)}?ref={Uri.EscapeDataString(reference)}", null, cancellationToken, raw: true).ConfigureAwait(false);
        return reply.Status == HttpStatusCode.OK
            ? reply.Content
            : throw GitHubClient.Refused(reply, repository, GitHubClient.ContentsPermission);
    }

    /// <summary>Czy to strona GitHuba: https, bez innego portu i bez nazwy użytkownika w adresie.</summary>
    public static bool IsGitHub(string? address) => GitHubPage(address) is { Host: "github.com" };

    /// <summary>Repozytorium, gałąź i ścieżka z adresu pliku; null, gdy to inny adres.</summary>
    internal static (string Repository, string Reference, string Path)? FindFile(string address)
    {
        if (GitHubPage(address) is not { } page)
        {
            return null;
        }

        var parts = page.AbsolutePath.Trim('/').Split('/').Select(Uri.UnescapeDataString).ToList();
        if (page.Host == "github.com")
        {
            if (parts.Count < 5 || parts[2] is not ("blob" or "raw"))
            {
                return null;
            }

            parts.RemoveAt(2);
        }

        return parts.Count >= 4 && parts.TrueForAll(part => part.Length > 0 && part is not ("." or "..") && part.IndexOfAny(['/', '\\']) < 0)
            ? ($"{parts[0]}/{parts[1]}", parts[2], string.Join('/', parts.Skip(3)))
            : null;
    }

    private static Uri? GitHubPage(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.Host is "github.com" or "raw.githubusercontent.com"
            ? uri
            : null;

    private static string Path(IssueItem issue) => "/issues/" + issue.Number.ToString(CultureInfo.InvariantCulture);

    private static byte[] Json(object body) => JsonSerializer.SerializeToUtf8Bytes(body);

    private static IssueData? Read(string repository, JsonElement json)
    {
        if (GitHubClient.Number(json, "number") is not { } number || GitHubClient.Text(json, "html_url") is not { } url)
        {
            return null;
        }

        var created = Date(json, "created_at") ?? default;
        return new IssueData(
            repository,
            (int)number,
            Clean(GitHubClient.Text(json, "title")),
            Clean(GitHubClient.Text(json, "body")),
            GitHubClient.Text(json, "state") == "closed",
            GitHubClient.Text(json, "state_reason"),
            GitHubClient.Text(GitHubClient.Property(json, "type"), "name"),
            ReadLabels(GitHubClient.Property(json, "labels")),
            GitHubClient.Text(GitHubClient.Property(json, "user"), "login") ?? "",
            created,
            Date(json, "updated_at") ?? created,
            (int)(GitHubClient.Number(json, "comments") ?? 0),
            url);
    }

    private static IssueSource? ReadSource(string repository, JsonElement json) =>
        Read(repository, json) is { } data ? new IssueSource(data, GitHubClient.Text(json, "title") ?? "", GitHubClient.Text(json, "body") ?? "") : null;

    private static IssueComment ReadComment(JsonElement json) => new(
        GitHubClient.Text(GitHubClient.Property(json, "user"), "login") ?? "",
        Date(json, "created_at") ?? default,
        Clean(GitHubClient.Text(json, "body")));

    private static IReadOnlyList<string> ReadLabels(JsonElement labels) => labels.ValueKind == JsonValueKind.Array
        ? [.. labels.EnumerateArray().Select(label => label.ValueKind == JsonValueKind.String ? label.GetString() : GitHubClient.Text(label, "name")).OfType<string>()]
        : [];

    /// <summary>Niewidoczny znak, który FixSpark dodaje przy wysyłaniu, przeszkadzałby w szukaniu i kopiowaniu.</summary>
    internal static string Clean(string? text) => (text ?? "").Replace(ReportText.Joiner, "", StringComparison.Ordinal);

    private static DateTimeOffset? Date(JsonElement json, string name) =>
        DateTimeOffset.TryParse(GitHubClient.Text(json, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    private static RepositoryAccess Access(ProgramProfile program) => Access(program.IssuesRepository, program.IssuesToken, program);

    private static RepositoryAccess Access(string? repository, string? token, ProgramProfile program)
    {
        if (ProgramProfile.ParseRepository(repository) is not { } name)
        {
            throw new GitHubException($"Popraw nazwę repozytorium w ustawieniach programu „{program.Name}”.");
        }

        return string.IsNullOrWhiteSpace(token)
            ? throw new GitHubException($"Brakuje tokenu do repozytorium „{name}”. Wpisz go w ustawieniach programu „{program.Name}”.")
            : new RepositoryAccess(name, token.Trim());
    }

    /// <summary>Program zgłoszenia, a gdy go nie ma albo nie ma tokenu, inny z tym samym repozytorium.</summary>
    private (RepositoryAccess Access, ProgramProfile Program) Access(IssueItem issue)
    {
        var programs = config().Programs.Where(program => ReportSender.IsRepository(program, issue.Repository)).ToList();
        var program = programs
            .OrderByDescending(program => !string.IsNullOrWhiteSpace(program.IssuesToken))
            .ThenByDescending(program => program.Id == issue.ProgramId)
            .FirstOrDefault()
            ?? throw new GitHubException($"Żaden program na liście nie ma już repozytorium „{issue.Repository}”.");
        return (Access(program), programs.Find(other => other.Id == issue.ProgramId) ?? program);
    }

    private async IAsyncEnumerable<GitHubReply> PagesAsync(
        RepositoryAccess repository, string path, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken, bool isOfIssue = false)
    {
        path += $"{(path.Contains('?') ? '&' : '?')}per_page={PageSize}";
        Uri? next = null;
        for (var page = 1; ; page++)
        {
            var reply = next is not null
                ? await gitHub.SendAsync(HttpMethod.Get, repository, next, null, cancellationToken).ConfigureAwait(false)
                : await gitHub.SendAsync(HttpMethod.Get, repository, page == 1 ? path : $"{path}&page={page}", null, cancellationToken).ConfigureAwait(false);
            if (isOfIssue && reply.Status != HttpStatusCode.OK)
            {
                throw Refused(reply, repository);
            }

            if (reply.Status == HttpStatusCode.NotFound)
            {
                throw new GitHubException(
                    $"Token nie widzi repozytorium „{repository}” albo nie ma w nim uprawnienia „{GitHubClient.IssuesPermission}”. Sprawdź to w Ustawieniach.", reply.Status);
            }

            if (reply.Status != HttpStatusCode.OK || reply.Body.ValueKind != JsonValueKind.Array)
            {
                throw GitHubClient.Refused(reply, repository, GitHubClient.IssuesPermission);
            }

            yield return reply;
            next = reply.Next;
            if (next is null && reply.Body.GetArrayLength() < PageSize)
            {
                yield break;
            }
        }
    }

    private async Task<IReadOnlyList<IssueComment>> CommentsAsync(RepositoryAccess repository, IssueItem issue, CancellationToken cancellationToken)
    {
        var comments = new List<IssueComment>();
        await foreach (var reply in PagesAsync(repository, $"{Path(issue)}/comments", cancellationToken, isOfIssue: true).ConfigureAwait(false))
        {
            comments.AddRange(reply.Body.EnumerateArray().Select(ReadComment));
        }

        return comments;
    }

    /// <returns>Null, gdy się nie udało: bez nich lista działa, tylko w menu jest mniej etykiet.</returns>
    private async Task<IReadOnlyList<string>?> LabelsAsync(RepositoryAccess repository, CancellationToken cancellationToken)
    {
        try
        {
            var labels = new List<string>();
            await foreach (var reply in PagesAsync(repository, "/labels", cancellationToken).ConfigureAwait(false))
            {
                labels.AddRange(ReadLabels(reply.Body));
            }

            return labels;
        }
        catch (GitHubException)
        {
            return null;
        }
    }

    /// <returns>Null, gdy repozytorium nie ma takiego typu.</returns>
    private async Task<string?> FindTypeAsync(RepositoryAccess repository, string wanted, CancellationToken cancellationToken)
    {
        var reply = await gitHub.SendAsync(HttpMethod.Get, repository, "/issue-types", null, cancellationToken).ConfigureAwait(false);
        return reply.Status == HttpStatusCode.OK && reply.Body.ValueKind == JsonValueKind.Array
            ? reply.Body.EnumerateArray()
                .Where(type => GitHubClient.Flag(type, "is_enabled") != false)
                .Select(type => GitHubClient.Text(type, "name"))
                .FirstOrDefault(name => string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    /// <summary>Odmowa przy jednym zgłoszeniu.</summary>
    private static GitHubException Refused(GitHubReply reply, RepositoryAccess repository) => reply.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone
        ? new GitHubException("Zgłoszenie zostało usunięte na GitHubie albo token go już nie widzi.", reply.Status) { IsGone = true }
        : GitHubClient.Refused(reply, repository, GitHubClient.IssuesPermission);

    /// <summary>Czy po tym błędzie zapis mógł się jednak udać: odpowiedzi nie było, zawiódł serwer, minął jego czas (408) albo potwierdził co innego.</summary>
    private static bool IsUncertain(GitHubException error) => error.Status is null || (int)error.Status is >= 500 or 408 or < 300;

    /// <summary>Zgłoszenie takie, jakie jest teraz. Przeniesione jest już czym innym, więc nie wolno go zmieniać.</summary>
    private async Task<IssueData> FreshAsync(RepositoryAccess repository, IssueItem issue, CancellationToken cancellationToken) =>
        (await SourceAsync(repository, issue, cancellationToken).ConfigureAwait(false)).Data;

    private async Task<IssueSource> SourceAsync(RepositoryAccess repository, IssueItem issue, CancellationToken cancellationToken)
    {
        var reply = await gitHub.SendAsync(HttpMethod.Get, repository, Path(issue), null, cancellationToken).ConfigureAwait(false);
        if (reply.Status != HttpStatusCode.OK || ReadSource(issue.Repository, reply.Body) is not { } fresh)
        {
            throw Refused(reply, repository);
        }

        return string.Equals(fresh.Data.Url, issue.Url, StringComparison.OrdinalIgnoreCase)
            ? fresh
            : throw new GitHubException("Zgłoszenie ma na GitHubie inny adres, np. zostało przeniesione. FixSpark wczytuje listę od nowa.") { IsGone = true };
    }

    /// <summary>Czyta zgłoszenie na nowo, żeby zmienić tylko to, co trzeba, i wykonuje zmianę.</summary>
    private async Task<IssueData> ChangeAsync(IssueItem issue, CancellationToken cancellationToken, Func<Change, Task> work)
    {
        Change? change = null;
        try
        {
            var repository = Access(issue).Access;
            var fresh = await FreshAsync(repository, issue, cancellationToken).ConfigureAwait(false);
            change = new Change(gitHub, repository, fresh, _time, cancellationToken);
            await work(change).ConfigureAwait(false);
            return change.Issue;
        }
        catch (GitHubException ex)
        {
            var message = change is { IsUnknown: true } ? $"Nie wiadomo, czy GitHub zapisał zmianę. {ex.Message} Odśwież listę, żeby to sprawdzić."
                : change is { HasWritten: true } ? $"Zmiana zapisała się tylko częściowo. {ex.Message}"
                : ex.Message;
            throw new IssueChangeException(message, change?.Issue) { IsGone = ex.IsGone, IsUncertain = change is { IsUnknown: true } };
        }
    }

    /// <summary>Zmiana jednego zgłoszenia, krok po kroku; po każdym <see cref="Issue"/> jest takie jak na GitHubie.</summary>
    private sealed class Change(GitHubClient gitHub, RepositoryAccess repository, IssueData issue, TimeProvider time, CancellationToken cancellationToken)
    {
        public IssueData Issue { get; private set; } = issue;

        public RepositoryAccess Repository => repository;

        public bool HasWritten { get; private set; }

        /// <summary>Ostatni zapis nie dostał odpowiedzi.</summary>
        public bool IsUnknown { get; private set; }

        private string Path { get; } = "/issues/" + issue.Number.ToString(CultureInfo.InvariantCulture);

        public async Task PatchAsync(object body)
        {
            var reply = await WriteAsync(HttpMethod.Patch, Path, body).ConfigureAwait(false);
            if (reply.Status != HttpStatusCode.OK || Read(Issue.Repository, reply.Body) is not { } changed)
            {
                throw GitHubClient.Refused(reply, repository, GitHubClient.IssuesPermission);
            }

            Issue = changed;
        }

        /// <summary>Zostawia z tej grupy tylko <paramref name="wanted"/>. Najpierw dodaje, potem zdejmuje, więc przerwana zmiana nie gubi obu.</summary>
        public async Task ReplaceLabelsAsync(Func<string, bool> isInGroup, string? wanted)
        {
            if (wanted is not null && !Issue.Labels.Contains(wanted, StringComparer.OrdinalIgnoreCase))
            {
                var hadWritten = HasWritten;
                var reply = await WriteAsync(HttpMethod.Post, Path + "/labels", new { labels = new[] { wanted } }).ConfigureAwait(false);
                SetLabels(reply, reply.Status == HttpStatusCode.OK);
                if (!Issue.Labels.Contains(wanted, StringComparer.OrdinalIgnoreCase))
                {
                    HasWritten = hadWritten;
                    throw new GitHubException($"GitHub przyjął zapytanie, ale nie dodał etykiety „{wanted}”. Token może nie mieć do tego uprawnień.");
                }
            }

            foreach (var label in Issue.Labels.Where(label => isInGroup(label) && (wanted is null || !IssueItem.IsSame(label, wanted))).ToList())
            {
                // Tu także „/” w nazwie etykiety musi być zakodowane.
                var reply = await WriteAsync(HttpMethod.Delete, $"{Path}/labels/{Uri.EscapeDataString(label)}", null).ConfigureAwait(false);
                if (reply.Status == HttpStatusCode.NotFound)
                {
                    // Ktoś zdjął ją w międzyczasie.
                    Issue = Issue with { Labels = [.. Issue.Labels.Where(other => other != label)] };
                    continue;
                }

                SetLabels(reply, reply.Status == HttpStatusCode.OK);
            }
        }

        private void SetLabels(GitHubReply reply, bool isDone)
        {
            if (!isDone || reply.Body.ValueKind != JsonValueKind.Array)
            {
                throw GitHubClient.Refused(reply, repository, GitHubClient.IssuesPermission);
            }

            // Odpowiedź ma tylko etykiety, więc godzina zmiany jest z zegara GitHuba.
            var at = reply.ServerTime ?? time.GetUtcNow();
            Issue = Issue with { Labels = ReadLabels(reply.Body), UpdatedAt = at > Issue.UpdatedAt ? at : Issue.UpdatedAt };
        }

        private async Task<GitHubReply> WriteAsync(HttpMethod method, string path, object? body)
        {
            try
            {
                var reply = await gitHub.SendAsync(method, repository, path, body is null ? null : Json(body), cancellationToken).ConfigureAwait(false);
                HasWritten |= (int)reply.Status < 300;
                IsUnknown |= reply.Status == HttpStatusCode.RequestTimeout;
                return reply;
            }
            catch (GitHubException ex) when (IsUncertain(ex))
            {
                IsUnknown = true;
                throw;
            }
        }
    }
}
