using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>GitHub odmówił albo nie odpowiedział. Komunikat można pokazać osobie; nie ma w nim tokenów.</summary>
/// <param name="status">Kod odpowiedzi; null, gdy pełna odpowiedź nie dotarła.</param>
public sealed class GitHubException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;

    /// <summary>Pod tym adresem nie ma już zgłoszenia: usunięte, przeniesione albo repozytorium ma nową nazwę. Listę trzeba wczytać od nowa.</summary>
    public bool IsGone { get; init; }
}

/// <summary>Wynik „Sprawdź połączenie”.</summary>
/// <param name="Missing">Czego brakuje, gotowe do pokazania. Pusta lista = nie znaleziono braków.</param>
/// <param name="Public">Co zobaczy każdy w internecie.</param>
public sealed record RepositoryCheck(IReadOnlyList<string> Missing, PublicPart Public)
{
    /// <summary>Czego nie udało się sprawdzić, np. przez wygasły token. To nie znaczy, że jest prywatne.</summary>
    public PublicPart Unknown { get; init; }
    internal long? IssuesId { get; init; }
    internal long? FilesId { get; init; }
    internal string? FilesBranch { get; init; }
}

/// <summary>Repozytorium razem z tokenem, który do niego służy.</summary>
internal sealed record RepositoryAccess(string Name, string Token)
{
    /// <summary>Tokenu nie ma w tekście, żeby nie trafił przypadkiem do komunikatu.</summary>
    public override string ToString() => Name;
}

/// <summary>Dane repozytorium potrzebne przed wysyłką.</summary>
/// <param name="ServerTime">Godzina GitHuba, bo zegar komputera może być źle ustawiony.</param>
internal sealed record RepositoryInfo(
    long Id, bool IsPublic, bool HasIssues, bool IsArchived, string DefaultBranch, bool CanPush, DateTimeOffset? ServerTime);

/// <summary>Odpowiedź GitHuba. <paramref name="Body"/> bez wartości, gdy to nie był JSON.</summary>
/// <param name="Next">Adres następnej strony listy.</param>
/// <param name="Content">Odpowiedź bez zmian, np. zawartość pliku.</param>
internal sealed record GitHubReply(HttpStatusCode Status, JsonElement Body, DateTimeOffset? ServerTime, Uri? Next, byte[] Content);

/// <summary>Zapytania do GitHuba: token tylko do api.github.com, komunikaty bez tajnych danych, przerwy na prośbę GitHuba.</summary>
/// <param name="http">Najlepiej z <see cref="CreateHttpClient"/>.</param>
public sealed partial class GitHubClient(HttpClient http, TimeProvider? time = null)
{
    internal const string IssuesPermission = "Issues – Read and write";
    internal const string ContentsPermission = "Contents – Read and write";

    private const string Host = "api.github.com";
    private const int MaxRedirects = 3;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(100);

    // 25 MB przy bardzo wolnym łączu.
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(15);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _pausing = new();
    private readonly Dictionary<string, (long Start, TimeSpan Length, int Count)> _pauses = [];

    /// <summary>
    /// Klient HTTP dla tej klasy i <see cref="ReportSender"/>. Sam nie idzie za przekierowaniami, bo zmieniłby
    /// wysłanie zgłoszenia w odczyt listy. Limit czasu pilnuje tej klasy każde zapytanie osobno.
    /// </summary>
    public static HttpClient CreateHttpClient() => new(CreateHandler()) { Timeout = Timeout.InfiniteTimeSpan };

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(20),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    /// <summary>
    /// Sprawdza repozytoria i tokeny programu. Tylko czyta, dlatego nie wykryje tokenu, który może czytać,
    /// a nie może zapisywać; o tym powie dopiero wysyłka.
    /// </summary>
    /// <exception cref="GitHubException">Nie da się połączyć z GitHubem albo prosi on o przerwę.</exception>
    public async Task<RepositoryCheck> CheckAsync(ProgramProfile profile, CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        var issues = await LookAsync(profile.IssuesRepository, profile.IssuesToken, "zgłoszenia").ConfigureAwait(false);
        var files = profile.SeparateFiles
            ? await LookAsync(profile.FilesRepository, profile.FilesToken, "zdjęcia i pliki").ConfigureAwait(false)
            : issues;

        if (issues is var (issuesAccess, issuesInfo))
        {
            if (!issuesInfo.HasIssues)
            {
                missing.Add($"włączone Issues w repozytorium „{issuesAccess}”");
            }
            else if (!await CanReadAsync(issuesAccess, "/issues?per_page=1").ConfigureAwait(false))
            {
                missing.Add(Permission(IssuesPermission, issuesAccess));
            }
        }

        if (files is var (filesAccess, filesInfo))
        {
            var reply = await SendAsync(HttpMethod.Get, filesAccess, "/git/ref/heads/" + Escape(filesInfo.DefaultBranch), null, cancellationToken)
                .ConfigureAwait(false);
            if (!filesInfo.CanPush || reply.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                missing.Add(Permission(ContentsPermission, filesAccess));
            }
            else if (reply.Status == HttpStatusCode.Conflict && filesInfo.Id == issues?.Info.Id)
            {
                missing.Add($"choć jeden plik w repozytorium „{filesAccess}”, np. README, bo jest puste");
            }
        }

        return new RepositoryCheck([.. missing.Distinct()], PublicParts.Of(issues?.Info.IsPublic == true, files?.Info.IsPublic == true))
        {
            IssuesId = issues?.Info.Id,
            FilesId = files?.Info.Id,
            FilesBranch = files?.Info.DefaultBranch,
            Unknown = PublicParts.Of(issues is null, files is null),
        };

        async Task<(RepositoryAccess Access, RepositoryInfo Info)?> LookAsync(string? repository, string? token, string purpose)
        {
            if (ProgramProfile.ParseRepository(repository) is not { } name)
            {
                missing.Add($"repozytorium na {purpose} w postaci „właściciel/nazwa”");
                return null;
            }

            if (string.IsNullOrWhiteSpace(token))
            {
                missing.Add($"token GitHub do repozytorium „{name}”");
                return null;
            }

            try
            {
                var access = new RepositoryAccess(name, token.Trim());
                var info = await GetRepositoryAsync(access, cancellationToken).ConfigureAwait(false);
                if (info.IsArchived)
                {
                    missing.Add($"możliwość zapisu w repozytorium „{name}”, bo jest zarchiwizowane");
                }

                return (access, info);
            }
            catch (GitHubException ex) when (ex.Status == HttpStatusCode.Unauthorized)
            {
                missing.Add($"ważny token do repozytorium „{name}” (GitHub go nie przyjął)");
            }
            catch (GitHubException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                missing.Add($"dostęp tokenu do repozytorium „{name}” albo poprawna nazwa repozytorium");
            }

            return null;
        }

        async Task<bool> CanReadAsync(RepositoryAccess access, string path) =>
            (await SendAsync(HttpMethod.Get, access, path, null, cancellationToken).ConfigureAwait(false)).Status
                is not (HttpStatusCode.Forbidden or HttpStatusCode.NotFound);

        static string Permission(string permission, RepositoryAccess access) => $"uprawnienie „{permission}” w repozytorium „{access}”";
    }

    internal async Task<RepositoryInfo> GetRepositoryAsync(RepositoryAccess repository, CancellationToken cancellationToken)
    {
        var reply = await SendAsync(HttpMethod.Get, repository, "", null, cancellationToken).ConfigureAwait(false);
        if (reply.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            throw new GitHubException(
                $"Token nie widzi repozytorium „{repository}”. Sprawdź w Ustawieniach nazwę i dostęp tokenu.{Answer(reply, repository)}",
                reply.Status);
        }

        if (reply.Status != HttpStatusCode.OK || Number(reply.Body, "id") is not { } id || Text(reply.Body, "default_branch") is not { } branch)
        {
            throw Refused(reply, repository, null);
        }

        // Brak informacji o widoczności traktujemy jak repozytorium publiczne.
        return new RepositoryInfo(
            id,
            Flag(reply.Body, "private") != true,
            Flag(reply.Body, "has_issues") != false,
            Flag(reply.Body, "archived") == true,
            branch,
            Flag(Property(reply.Body, "permissions"), "push") != false,
            reply.ServerTime);
    }

    /// <param name="path">Dalsza część adresu po nazwie repozytorium, już zakodowana.</param>
    /// <param name="raw">Prosi o samą zawartość pliku zamiast jego opisu.</param>
    internal Task<GitHubReply> SendAsync(
        HttpMethod method, RepositoryAccess repository, string path, byte[]? json, CancellationToken cancellationToken, bool raw = false) =>
        SendAsync(method, repository, new Uri($"https://{Host}/repos/{repository.Name}{path}"), json, cancellationToken, raw);

    /// <summary>
    /// Wysyła jedno zapytanie. Odpowiedzi 2xx i odmowy 4xx zwraca, a brak odpowiedzi, błąd serwera, zły token
    /// i prośbę o przerwę zamienia na <see cref="GitHubException"/>.
    /// </summary>
    internal async Task<GitHubReply> SendAsync(
        HttpMethod method, RepositoryAccess repository, Uri address, byte[]? json, CancellationToken cancellationToken, bool raw = false)
    {
        if (!IsToken(repository.Token))
        {
            throw new GitHubException($"Token do repozytorium „{repository}” ma niedozwolone znaki. Wklej go jeszcze raz w Ustawieniach.");
        }

        for (var redirects = 0; ; redirects++)
        {
            if (!IsApi(address))
            {
                throw new GitHubException($"GitHub przeniósł repozytorium „{repository}” pod nieznany adres. Sprawdź jego nazwę w Ustawieniach.", HttpStatusCode.Redirect);
            }

            ThrowIfPaused(repository.Token);
            var (response, content) = await ExchangeAsync(method, repository, address, json, raw, cancellationToken).ConfigureAwait(false);
            using (response)
            {
                if ((int)response.StatusCode is 301 or 302 or 307 or 308 && response.Headers.Location is { } location && redirects < MaxRedirects)
                {
                    address = new Uri(address, location);
                    continue;
                }

                var reply = new GitHubReply(response.StatusCode, Parse(content), response.Headers.Date, NextPage(address, response), content);
                if (IsLimit(response, reply))
                {
                    Pause(repository.Token, response);
                    ThrowIfPaused(repository.Token);
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new GitHubException(
                        $"GitHub nie przyjął tokenu do repozytorium „{repository}”. Token mógł wygasnąć. Wklej nowy w Ustawieniach.",
                        reply.Status);
                }

                if ((int)response.StatusCode >= 500)
                {
                    throw new GitHubException($"GitHub ma chwilowy kłopot (kod {Code(reply)}). Spróbuj później.", reply.Status);
                }

                // Odczyty mogą działać, gdy zapisy są jeszcze wstrzymane, więc dopiero udany zapis kończy wydłużanie przerw.
                if (method != HttpMethod.Get && response.IsSuccessStatusCode)
                {
                    lock (_pausing)
                    {
                        _pauses.Remove(repository.Token);
                    }
                }

                return reply;
            }
        }
    }

    /// <summary>Czy tekst nadaje się na token: bez odstępów i znaków spoza klawiatury angielskiej.</summary>
    internal static bool IsToken(string token) => TokenPattern().IsMatch(token);

    /// <summary>Zamienia odmowę na komunikat dla osoby.</summary>
    /// <param name="permission">Uprawnienie, bez którego GitHub odpowiada 403 albo 404.</param>
    internal static GitHubException Refused(GitHubReply reply, RepositoryAccess repository, string? permission)
    {
        var reason = reply.Status switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.NotFound when permission is not null =>
                $"Token do repozytorium „{repository}” nie ma uprawnienia „{permission}”.",
            HttpStatusCode.Gone => $"W repozytorium „{repository}” są wyłączone Issues.",
            _ => $"GitHub nie wykonał zapytania do repozytorium „{repository}” (kod {Code(reply)}).",
        };
        return new GitHubException(reason + Answer(reply, repository), reply.Status);
    }

    internal static string Escape(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    internal static string? Text(JsonElement json, string name) =>
        Property(json, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    internal static long? Number(JsonElement json, string name) =>
        Property(json, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : null;

    internal static bool? Flag(JsonElement json, string name) => Property(json, name).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    internal static JsonElement Property(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) ? value : default;

    private async Task<(HttpResponseMessage Response, byte[] Content)> ExchangeAsync(
        HttpMethod method, RepositoryAccess repository, Uri address, byte[]? json, bool raw, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", repository.Token);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("FixSpark", null));
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

        // „object” działa także dla plików ponad 1 MB, a w pozostałych zapytaniach nic nie zmienia.
        request.Headers.TryAddWithoutValidation(
            "Accept", raw ? "application/vnd.github.raw+json" : address.AbsolutePath.Contains("/contents/", StringComparison.Ordinal) ? "application/vnd.github.object+json" : "application/vnd.github+json");
        if (json is not null)
        {
            request.Content = new ByteArrayContent(json);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json", "utf-8");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(method == HttpMethod.Put ? UploadTimeout : RequestTimeout);
        HttpResponseMessage? response = null;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (raw)
                await response.Content.LoadIntoBufferAsync(ReportText.MaxAttachmentBytes, limit.Token).ConfigureAwait(false);
            return (response, await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException)
        {
            // Treść wyjątku nie trafia do komunikatu, bo może zawierać adres serwera pośredniczącego z hasłem.
            response?.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            throw new GitHubException(ex is OperationCanceledException
                ? "GitHub nie odpowiedział na czas."
                : "Nie można połączyć się z GitHubem. Sprawdź internet.");
        }
    }

    private static bool IsApi(Uri address) =>
        address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0
        && string.Equals(address.Host, Host, StringComparison.OrdinalIgnoreCase);

    private static bool IsLimit(HttpResponseMessage response, GitHubReply reply) =>
        response.StatusCode == HttpStatusCode.TooManyRequests
        || (response.StatusCode == HttpStatusCode.Forbidden
            && (response.Headers.RetryAfter is not null
                || Header(response, "x-ratelimit-remaining") == "0"
                || Text(reply.Body, "message")?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true));

    /// <summary>Kolejność z dokumentacji GitHuba: Retry-After, potem x-ratelimit-reset, a bez nich minuta i coraz dłużej.</summary>
    private void Pause(string token, HttpResponseMessage response)
    {
        lock (_pausing)
        {
            // Godziny z odpowiedzi liczą się od zegara GitHuba, bo zegar komputera może być źle ustawiony.
            // Sama przerwa mierzy się czasem od włączenia komputera, więc przestawienie zegara jej nie zmienia.
            var now = _time.GetUtcNow();
            var ahead = now - (response.Headers.Date ?? now);

            // Kto tylko czyta, nie ma udanego zapisu, więc liczenie od nowa zaczyna też spokojna godzina.
            var count = _pauses.TryGetValue(token, out var earlier) && _time.GetElapsedTime(earlier.Start) - earlier.Length <= TimeSpan.FromHours(1) ? earlier.Count + 1 : 0;
            DateTimeOffset? until = null;
            if (response.Headers.RetryAfter is { } after)
            {
                until = after.Date + ahead ?? now + after.Delta;
            }
            else if (Header(response, "x-ratelimit-remaining") == "0"
                && long.TryParse(Header(response, "x-ratelimit-reset"), NumberStyles.None, CultureInfo.InvariantCulture, out var reset)
                && reset <= uint.MaxValue)
            {
                until = DateTimeOffset.FromUnixTimeSeconds(reset) + ahead;
            }

            // Godzina z przeszłości albo za ponad dobę nie ma sensu.
            if (until is null || until <= now || until > now.AddDays(1))
            {
                until = now.AddMinutes(Math.Min(60, 1 << Math.Min(count, 6)));
            }

            _pauses[token] = (_time.GetTimestamp(), until.Value - now, count);
        }
    }

    private void ThrowIfPaused(string token)
    {
        lock (_pausing)
        {
            if (_pauses.TryGetValue(token, out var pause) && pause.Length - _time.GetElapsedTime(pause.Start) is var left && left > TimeSpan.Zero)
            {
                var hour = TimeZoneInfo.ConvertTime(_time.GetUtcNow() + left, _time.LocalTimeZone).ToString("HH:mm", CultureInfo.InvariantCulture);
                throw new GitHubException($"GitHub prosi o przerwę, bo dostał za dużo zapytań. Kolejna próba po {hour}.", HttpStatusCode.TooManyRequests);
            }
        }
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static Uri? NextPage(Uri address, HttpResponseMessage response) =>
        NextLink().Match(string.Join(',', response.Headers.TryGetValues("Link", out var links) ? links : [])) is { Success: true } match
        && Uri.TryCreate(address, match.Groups["address"].Value, out var next)
            ? next
            : null;

    private static string Code(GitHubReply reply) => ((int)reply.Status).ToString(CultureInfo.InvariantCulture);

    /// <summary>Co odpisał GitHub, bez tajnych danych. Skracanie jest na końcu, żeby nie przeciąć tokenu przed ukryciem.</summary>
    internal static string Answer(GitHubReply reply, RepositoryAccess repository)
    {
        var parts = new List<string?> { Text(reply.Body, "message") };
        if (Property(reply.Body, "errors") is { ValueKind: JsonValueKind.Array } errors)
        {
            parts.AddRange(errors.EnumerateArray().Select(error => error.ValueKind == JsonValueKind.String
                ? error.GetString()
                : Text(error, "message") ?? $"{Text(error, "field")} {Text(error, "code")}"));
        }

        var text = string.Join("; ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
        text = ReportText.OneLine(SecretRedactor.Data(text.Replace(repository.Token, "***", StringComparison.Ordinal)));
        return text.Length == 0 ? "" : $" Odpowiedź GitHuba: „{ReportText.Cut(text, 300)}”.";
    }

    private static JsonElement Parse(byte[] content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    [GeneratedRegex(@"^[\x21-\x7E]+\z")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"<(?<address>[^<>]+)>[^<]*;\s*rel=""next""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NextLink();
}
