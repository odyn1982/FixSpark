using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FixSpark.Core;

/// <summary>Aktualizacja się nie uda. Tekst jest dla osoby, a program działa dalej bez zmian.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <param name="Sha256">Suma podana przez GitHuba; null, gdy jej nie ma.</param>
public sealed record ReleaseFile(string Name, Uri Address, long Size, string? Sha256);

/// <summary>Wydanie na GitHubie.</summary>
/// <param name="Version">Z taga, nie z tytułu ani nazwy pliku.</param>
/// <param name="Page">Strona wydania.</param>
/// <param name="File">Program do pobrania: EXE albo zip.</param>
/// <param name="Sums">SHA256SUMS.txt; null, gdy go nie ma.</param>
public sealed record Release(Version Version, string Page, ReleaseFile File, ReleaseFile? Sums);

/// <param name="Newest">Najnowsze stabilne wydanie z plikiem; null, gdy nie ma żadnego.</param>
/// <param name="EmptyTag">Tag nowszy od niego, ale bez pliku do pobrania.</param>
public sealed record ReleaseCheck(Release? Newest, string? EmptyTag);

/// <summary>
/// Wydania FixSparka na GitHubie. Repozytorium jest publiczne, więc zapytania idą bez tokenu, i tylko pod adresy GitHuba.
/// </summary>
/// <param name="http">Najlepiej z <see cref="GitHubClient.CreateHttpClient"/>, bo przekierowania sprawdza ta klasa.</param>
public sealed partial class ReleaseSource(HttpClient http, TimeProvider? time = null)
{
    private const string Repository = "odyn1982/FixSpark";
    private const string Api = "https://api.github.com/repos/" + Repository;
    private const long MaxFileBytes = 1024L * 1024 * 1024;
    private const int MaxTextBytes = 20 * 1024 * 1024;

    /// <summary>Strona z wydaniami, gdy nie wiadomo, z którym.</summary>
    public const string Page = "https://github.com/" + Repository + "/releases";

    /// <summary>Tyle GitHub może milczeć w trakcie pobierania.</summary>
    internal static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);

    private static readonly string[] Hosts = ["api.github.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <param name="withTags">Czy szukać też tagów bez wydania; to drugie zapytanie.</param>
    /// <exception cref="UpdateException">Nie da się sprawdzić.</exception>
    public async Task<ReleaseCheck> CheckAsync(bool withTags, CancellationToken cancellationToken)
    {
        var releases = await ListAsync("/releases?per_page=100", cancellationToken).ConfigureAwait(false);
        var newest = releases.Where(IsStable).Select(Read).OfType<Release>().MaxBy(release => release.Version);
        if (!withTags)
        {
            return new(newest, null);
        }

        // Wydanie próbne albo szkic to nie jest tag bez pliku.
        var unstable = releases.Where(release => !IsStable(release)).Select(release => GitHubClient.Text(release, "tag_name")).ToHashSet();
        var tag = (await ListAsync("/tags?per_page=100", cancellationToken).ConfigureAwait(false))
            .Select(tag => GitHubClient.Text(tag, "name"))
            .Where(name => ParseTag(name) is not null && !unstable.Contains(name))
            .MaxBy(ParseTag);
        return new(newest, tag is not null && (newest is null || ParseTag(tag) > newest.Version) ? tag : null);

        static bool IsStable(JsonElement release) => GitHubClient.Flag(release, "draft") != true && GitHubClient.Flag(release, "prerelease") != true;
    }

    private static Release? Read(JsonElement release)
    {
        if (ParseTag(GitHubClient.Text(release, "tag_name")) is not { } version || GitHubClient.Property(release, "assets") is not { ValueKind: JsonValueKind.Array } assets)
        {
            return null;
        }

        var files = assets.EnumerateArray().Select(File).OfType<ReleaseFile>().ToList();
        var program = files.Where(file => ExeName().IsMatch(file.Name)).MinBy(file => file.Name.Length) ?? files.FirstOrDefault(file => ZipName().IsMatch(file.Name));
        return program is null ? null : new(
            version,
            ReportText.Address(GitHubClient.Text(release, "html_url") ?? "") is { } page && page.StartsWith(Page + "/", StringComparison.OrdinalIgnoreCase) ? page : Page,
            program,
            files.FirstOrDefault(file => file.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)));

        static ReleaseFile? File(JsonElement file) =>
            GitHubClient.Text(file, "name") is { } name
            && Uri.TryCreate(GitHubClient.Text(file, "browser_download_url"), UriKind.Absolute, out var address)
            && IsAllowed(address) && address.AbsoluteUri.StartsWith(Page + "/download/", StringComparison.OrdinalIgnoreCase)
            && GitHubClient.Number(file, "size") is { } size and > 0 and <= MaxFileBytes
            && GitHubClient.Text(file, "state") is null or "uploaded"
                ? new(name, address, size, GitHubClient.Text(file, "digest") is { } digest && Digest().Match(digest) is { Success: true } sum ? sum.Groups[1].Value.ToLowerInvariant() : null)
                : null;
    }

    /// <summary>Pobiera program do folderu i sprawdza jego sumę. Pobranego wcześniej w całości nie pobiera drugi raz.</summary>
    /// <param name="progress">Procent.</param>
    /// <returns>Ścieżka pliku EXE, także gdy w wydaniu był zip.</returns>
    /// <exception cref="UpdateException">Nie da się pobrać albo plik jest inny, niż powinien.</exception>
    public async Task<string> DownloadAsync(Release release, string folder, Action<int> progress, CancellationToken cancellationToken)
    {
        var sum = await SumAsync(release, cancellationToken).ConfigureAwait(false);
        var isZip = release.File.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        var path = Path.Combine(folder, isZip ? "FixSpark.zip" : "FixSpark.exe");
        try
        {
            Directory.CreateDirectory(folder);
            if (!File.Exists(path) || await SumOfAsync(path, cancellationToken).ConfigureAwait(false) != sum)
            {
                var part = path + ".czesc";
                SafeFile.TryDelete(path);
                await SaveAsync(release.File, part, progress, cancellationToken).ConfigureAwait(false);
                if (new FileInfo(part).Length != release.File.Size || await SumOfAsync(part, cancellationToken).ConfigureAwait(false) != sum)
                {
                    SafeFile.TryDelete(part);
                    throw new UpdateException("Pobrany plik jest niepełny albo zmieniony: nie zgadza się jego suma SHA-256.");
                }

                File.Move(part, path, overwrite: true);
            }

            progress(100);
            return isZip ? await Task.Run(() => TakeOut(path, Path.Combine(folder, "FixSpark.exe")), cancellationToken).ConfigureAwait(false) : path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException($"Nie da się zapisać nowej wersji na dysku: {DiskError.Text(ex)}", ex);
        }
    }

    /// <summary>Suma z GitHuba i z pliku SHA256SUMS.txt. Gdy są obie, muszą być takie same.</summary>
    private async Task<string> SumAsync(Release release, CancellationToken cancellationToken)
    {
        string? listed = null;
        if (release.Sums is { } sums)
        {
            var text = Encoding.UTF8.GetString(await ReadAsync(sums.Address, cancellationToken).ConfigureAwait(false));
            listed = text.Split('\n').Select(line => SumLine().Match(line.Trim('\r', '\uFEFF')))
                .FirstOrDefault(line => line.Success && line.Groups[2].Value == release.File.Name)?.Groups[1].Value.ToLowerInvariant();
        }

        if (listed is not null && release.File.Sha256 is { } digest && listed != digest)
        {
            throw new UpdateException("Nie wiadomo, która suma SHA-256 jest prawdziwa: w wydaniu są dwie różne.");
        }

        return release.File.Sha256 ?? listed ?? throw new UpdateException("Wydanie nie ma sumy SHA-256, więc nie da się sprawdzić, czy plik jest prawdziwy.");
    }

    private static async Task<string> SumOfAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false));
    }

    private async Task SaveAsync(ReleaseFile file, string path, Action<int> progress, CancellationToken cancellationToken)
    {
        using var silence = new CancellationTokenSource(Silence, _time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, silence.Token);
        await using var target = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var response = await SendAsync(file.Address, stop.Token, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw Refused(response);
        }

        var buffer = new byte[81920];
        long done = 0;
        var shown = -1;
        await ConnectedAsync(async () =>
        {
            await using var source = await response.Content.ReadAsStreamAsync(stop.Token).ConfigureAwait(false);
            for (int read; (read = await ReadAsync(source)) > 0;)
            {
                silence.CancelAfter(Silence);
                done += read;
                if (done > file.Size)
                {
                    throw new UpdateException("Pobierany plik jest większy, niż zapowiada wydanie.");
                }

                await WriteAsync(buffer.AsMemory(0, read));
                var percent = (int)(done * 100 / file.Size);
                if (percent != shown)
                {
                    progress(shown = percent);
                }
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
        target.Flush(flushToDisk: true);

        async Task<int> ReadAsync(Stream source) => await source.ReadAsync(buffer, stop.Token).ConfigureAwait(false);

        // Pełny dysk to nie jest kłopot z siecią.
        async Task WriteAsync(ReadOnlyMemory<byte> bytes)
        {
            try
            {
                await target.WriteAsync(bytes, stop.Token).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                throw new UpdateException($"Nie da się zapisać nowej wersji na dysku: {DiskError.Text(ex)}", ex);
            }
        }
    }

    /// <summary>Wyjmuje z archiwum tylko FixSpark.exe, zawsze pod tę samą ścieżkę, więc nazwy w środku nie mają znaczenia.</summary>
    private static string TakeOut(string zipPath, string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var found = zip.Entries.Where(entry => entry.Name.Equals("FixSpark.exe", StringComparison.OrdinalIgnoreCase)).MinBy(entry => entry.FullName.Count(letter => letter == '/'))
                ?? throw new UpdateException("W pobranym archiwum nie ma programu FixSpark.exe.");
            if (found.Length > MaxFileBytes)
            {
                throw new UpdateException("Program w pobranym archiwum jest za duży.");
            }

            using var source = found.Open();
            using var target = new FileStream(path, FileMode.Create, FileAccess.Write);
            source.CopyTo(target);
            target.Flush(flushToDisk: true);
            return path;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            throw new UpdateException("Pobranego archiwum nie da się rozpakować.", ex);
        }
    }

    private async Task<List<JsonElement>> ListAsync(string address, CancellationToken cancellationToken)
    {
        var uri = new Uri(Api + address);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var response = await SendAsync(uri, stop.Token, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        var content = await TextAsync(response, cancellationToken).ConfigureAwait(false);
        try
        {
            using var json = JsonDocument.Parse(content);
            return json.RootElement.ValueKind == JsonValueKind.Array ? [.. json.RootElement.EnumerateArray().Select(item => item.Clone())] : throw Strange();
        }
        catch (JsonException)
        {
            throw Strange();
        }

        static UpdateException Strange() => new("GitHub odpowiedział inaczej niż zwykle. Spróbuj później.");
    }

    private async Task<byte[]> ReadAsync(Uri address, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(address, cancellationToken, cancellationToken).ConfigureAwait(false);
        return await TextAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private Task<byte[]> TextAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        response.StatusCode != HttpStatusCode.OK
            ? throw Refused(response)
            : ConnectedAsync(async () =>
            {
                using var limit = new CancellationTokenSource(Silence, _time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
                await response.Content.LoadIntoBufferAsync(MaxTextBytes, stop.Token).ConfigureAwait(false);
                return await response.Content.ReadAsByteArrayAsync(stop.Token).ConfigureAwait(false);
            }, cancellationToken);

    private static UpdateException Refused(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.TooManyRequests
        || (response.StatusCode == HttpStatusCode.Forbidden && response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.FirstOrDefault() == "0")
            ? new("GitHub chwilowo ogranicza liczbę zapytań. Spróbuj za godzinę.")
            : new($"GitHub odpowiedział błędem {(int)response.StatusCode}. Spróbuj później.");

    /// <summary>Idzie za przekierowaniami, ale tylko pod adresy GitHuba.</summary>
    /// <param name="stop">Przerywa także z powodu ciszy.</param>
    /// <param name="person">Przerwanie przez osobę.</param>
    private Task<HttpResponseMessage> SendAsync(Uri address, CancellationToken stop, CancellationToken person) => ConnectedAsync(async () =>
    {
        for (var count = 0; ; count++)
        {
            if (!IsAllowed(address) || count > 5)
            {
                throw new UpdateException("GitHub podał nieznany adres pliku, więc nic nie zostało pobrane.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("FixSpark");
            if (address.Host == "api.github.com")
            {
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            }

            using var limit = new CancellationTokenSource(Silence, _time);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, limit.Token);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, both.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } next)
            {
                return response;
            }

            response.Dispose();
            address = new Uri(address, next);
        }
    }, person);

    /// <summary>Zamienia kłopoty z siecią i zbyt długie czekanie na tekst dla osoby.</summary>
    private static async Task<T> ConnectedAsync<T>(Func<Task<T>> action, CancellationToken person)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !person.IsCancellationRequested))
        {
            throw new UpdateException("Nie da się połączyć z GitHubem. Sprawdź internet i spróbuj ponownie.", ex);
        }
    }

    private static bool IsAllowed(Uri address) =>
        address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 && Hosts.Contains(address.Host);

    /// <summary>„v1.2.0” albo „1.2.0”.</summary>
    internal static Version? ParseTag(string? tag) =>
        tag is not null && TagPattern().Match(tag) is { Success: true } match ? Version.Parse(match.Groups[1].Value) : null;

    [GeneratedRegex(@"^[vV]?([0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9})\z")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"^FixSpark(-[0-9]+(\.[0-9]+)*)?\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExeName();

    [GeneratedRegex(@"^FixSpark-[0-9]+(\.[0-9]+)*\.zip\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ZipName();

    [GeneratedRegex(@"^sha256:([0-9a-fA-F]{64})\z")]
    private static partial Regex Digest();

    [GeneratedRegex(@"^([0-9a-fA-F]{64}) [ *](.+)\z")]
    private static partial Regex SumLine();
}
