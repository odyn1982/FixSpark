using System.Globalization;
using System.Net;
using System.Text.Json;

namespace FixSpark.Core;

/// <summary>Zapis zdjęć i plików do repozytorium, wspólny dla zgłoszeń i odpowiedzi.</summary>
internal sealed class GitHubFiles(GitHubClient gitHub, TimeProvider? time = null)
{
    private const int MaxConflicts = 3;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Folder programu i miesiąca.</summary>
    public static string Folder(string programName, DateTimeOffset at)
    {
        var program = ReportText.Cut(AttachmentFiles.Clean(SecretRedactor.Text(programName)).TrimStart('.', ' '), 50).TrimEnd('.', ' ');
        return $"{(program.Length == 0 ? "program" : program)}/{at.ToString("yyyy/MM", CultureInfo.InvariantCulture)}";
    }

    /// <summary>Adres, pod którym jest sam obraz, a nie strona z obrazem.</summary>
    public static string PictureAddress(string url) => url + "?raw=true";

    /// <summary>Tworzy gałąź na pliki bez historii kodu, jeśli jej nie ma.</summary>
    public async Task EnsureBranchAsync(RepositoryAccess repository, RepositoryInfo info, CancellationToken cancellationToken)
    {
        if (info.DefaultBranch == ReportSender.FilesBranch)
        {
            throw new GitHubException($"Repozytorium „{repository}” ma „{ReportSender.FilesBranch}” jako gałąź domyślną. Ustaw inną gałąź domyślną na GitHubie.");
        }

        if (await ExistsAsync().ConfigureAwait(false))
        {
            return;
        }

        var tree = await CreateAsync("/git/trees", new
        {
            tree = new[]
            {
                new { path = "README.md", mode = "100644", type = "blob", content = "# Pliki zgłoszeń\n\nZdjęcia i pliki do zgłoszeń z FixSparka. Zgłoszenia mają do nich linki, więc nie usuwaj tej gałęzi.\n" },
            },
        }).ConfigureAwait(false);
        var commit = await CreateAsync("/git/commits", new { message = "Gałąź na pliki zgłoszeń", tree, parents = Array.Empty<string>() })
            .ConfigureAwait(false);
        var reply = await gitHub
            .SendAsync(HttpMethod.Post, repository, "/git/refs", JsonSerializer.SerializeToUtf8Bytes(new { @ref = "refs/heads/" + ReportSender.FilesBranch, sha = commit }), cancellationToken)
            .ConfigureAwait(false);

        // 422 także wtedy, gdy gałąź w tej samej chwili utworzył inny komputer.
        if (reply.Status != HttpStatusCode.Created
            && !(reply.Status == HttpStatusCode.UnprocessableEntity && await ExistsAsync().ConfigureAwait(false)))
        {
            throw GitHubClient.Refused(reply, repository, GitHubClient.ContentsPermission);
        }

        async Task<bool> ExistsAsync()
        {
            var branch = await gitHub.SendAsync(HttpMethod.Get, repository, "/git/ref/heads/" + ReportSender.FilesBranch, null, cancellationToken)
                .ConfigureAwait(false);
            return branch.Status switch
            {
                HttpStatusCode.OK => true,
                HttpStatusCode.NotFound => false,
                HttpStatusCode.Conflict => throw new GitHubException($"Repozytorium „{repository}” jest puste. Dodaj w nim na GitHubie choć jeden plik, np. README."),
                _ => throw GitHubClient.Refused(branch, repository, GitHubClient.ContentsPermission),
            };
        }

        async Task<string> CreateAsync(string path, object body)
        {
            var created = await gitHub.SendAsync(HttpMethod.Post, repository, path, JsonSerializer.SerializeToUtf8Bytes(body), cancellationToken).ConfigureAwait(false);
            return created.Status == HttpStatusCode.Created && GitHubClient.Text(created.Body, "sha") is { } sha
                ? sha
                : throw GitHubClient.Refused(created, repository, GitHubClient.ContentsPermission);
        }
    }

    /// <summary>Zapisuje plik. Ścieżka musi być tylko tego jednego pliku, bo istniejący plik liczy się jako już wysłany.</summary>
    /// <param name="message">Opis zmiany. Bez nazwy pliku: „fixes #3.png” zamknęłoby cudze zgłoszenie.</param>
    /// <returns>Adres strony pliku. Adresu „download_url” nie używamy, bo może mieć w sobie tymczasowy token.</returns>
    public async Task<string> PutAsync(
        RepositoryAccess repository, bool ownBranch, string filePath, string message, byte[] content, CancellationToken cancellationToken, Func<Task> check)
    {
        var path = "/contents/" + GitHubClient.Escape(filePath);
        var body = new Dictionary<string, object> { ["message"] = message, ["content"] = content };
        if (ownBranch)
        {
            body["branch"] = ReportSender.FilesBranch;
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(body);
        for (var conflicts = 0; ; conflicts++)
        {
            await check().ConfigureAwait(false);
            var reply = await gitHub.SendAsync(HttpMethod.Put, repository, path, json, cancellationToken).ConfigureAwait(false);
            if (reply.Status is HttpStatusCode.Created or HttpStatusCode.OK
                && GitHubClient.Text(GitHubClient.Property(reply.Body, "content"), "html_url") is { } url)
            {
                return url;
            }

            if (reply.Status == HttpStatusCode.Conflict && conflicts < MaxConflicts)
            {
                await Task.Delay(TimeSpan.FromSeconds(conflicts + 1), _time, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // Plik już tam jest, gdy poprzednia odpowiedź nie dotarła. Folder zgłoszenia jest tylko jego, więc to ten sam plik.
            if (reply.Status == HttpStatusCode.UnprocessableEntity)
            {
                var existing = await gitHub
                    .SendAsync(HttpMethod.Get, repository, path + (ownBranch ? "?ref=" + ReportSender.FilesBranch : ""), null, cancellationToken)
                    .ConfigureAwait(false);
                if (existing.Status == HttpStatusCode.OK && GitHubClient.Text(existing.Body, "html_url") is { } existingUrl)
                {
                    var raw = await gitHub.SendAsync(HttpMethod.Get, repository,
                        path + (ownBranch ? "?ref=" + ReportSender.FilesBranch : ""), null, cancellationToken, raw: true).ConfigureAwait(false);
                    if (raw.Status != HttpStatusCode.OK || !content.AsSpan().SequenceEqual(raw.Content))
                    {
                        throw new GitHubException("Nie potwierdzono zgodności pliku na GitHubie z lokalną kopią. Sprawdź zawartość przed wznowieniem.");
                    }
                    return existingUrl;
                }
            }

            throw GitHubClient.Refused(reply, repository, GitHubClient.ContentsPermission);
        }
    }
}
