using System.Globalization;
using System.Net;
using System.Text.Json;

namespace FixSpark.Core;

/// <summary>Repozytorium, które widzi token.</summary>
/// <param name="FullName">„właściciel/nazwa”.</param>
/// <param name="Blocked">Dlaczego nie da się wysyłać do niego zgłoszeń; null, gdy nic nie przeszkadza.</param>
/// <param name="IsAdded">Ma je już program z listy. GitHub tego nie wie, więc uzupełnia to okno.</param>
public sealed record RepositoryItem(string FullName, bool IsPrivate, DateTimeOffset? PushedAt, string? Blocked, bool IsAdded);

/// <summary>Pobiera listę repozytoriów widocznych dla tokenu. Tylko czyta.</summary>
public sealed class RepositoryList(GitHubClient gitHub)
{
    /// <summary>Wszystkie strony listy.</summary>
    /// <remarks>
    /// GitHub podaje tu prawa konta, a nie tokenu: token z węższymi uprawnieniami może nie móc zapisywać mimo braku <see cref="RepositoryItem.Blocked"/>.
    /// Pokaże to dopiero pierwsze zgłoszenie, bo „Sprawdź połączenie” tylko czyta.
    /// </remarks>
    /// <exception cref="GitHubException">Listy nie da się pobrać. Komunikat można pokazać; nie ma w nim tokenu.</exception>
    public async Task<IReadOnlyList<RepositoryItem>> LoadAsync(string token, CancellationToken cancellationToken)
    {
        if (!GitHubClient.IsToken(token))
        {
            throw new GitHubException("Token ma odstępy albo niedozwolone znaki. Wklej go jeszcze raz.");
        }

        var access = new RepositoryAccess("lista repozytoriów", token);
        var items = new List<RepositoryItem>();
        var visited = new HashSet<Uri>();
        var next = new Uri("https://api.github.com/user/repos?per_page=100&sort=full_name");
        while (next is not null && visited.Add(next))
        {
            var reply = await SendAsync(access, next, cancellationToken).ConfigureAwait(false);
            if (reply.Status != HttpStatusCode.OK || reply.Body.ValueKind != JsonValueKind.Array)
            {
                throw new GitHubException(
                    $"GitHub nie podał listy repozytoriów (kod {((int)reply.Status).ToString(CultureInfo.InvariantCulture)}).{GitHubClient.Answer(reply, access)}",
                    reply.Status);
            }

            items.AddRange(reply.Body.EnumerateArray().Select(Read).OfType<RepositoryItem>());
            next = reply.Next;
        }

        return items;
    }

    private async Task<GitHubReply> SendAsync(RepositoryAccess access, Uri address, CancellationToken cancellationToken)
    {
        try
        {
            return await gitHub.SendAsync(HttpMethod.Get, access, address, null, cancellationToken).ConfigureAwait(false);
        }
        catch (GitHubException ex) when (ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect)
        {
            // Zwykły komunikat mówi o jednym repozytorium, a tu nie ma żadnego.
            throw new GitHubException(
                ex.Status == HttpStatusCode.Unauthorized
                    ? "GitHub nie przyjął tokenu. Mógł wygasnąć albo nie skopiował się w całości."
                    : "GitHub podał nieznany adres listy repozytoriów.",
                ex.Status);
        }
    }

    private static RepositoryItem? Read(JsonElement json)
    {
        if (ProgramProfile.ParseRepository(GitHubClient.Text(json, "full_name")) is not { } name)
        {
            return null;
        }

        var rights = GitHubClient.Property(json, "permissions");
        var canOnlyRead = GitHubClient.Flag(rights, "push") == false && GitHubClient.Flag(rights, "triage") != true;
        var blocked = GitHubClient.Flag(json, "disabled") == true ? "wyłączone przez GitHub"
            : GitHubClient.Flag(json, "archived") == true ? "zarchiwizowane"
            : GitHubClient.Flag(json, "has_issues") == false ? "Issues są wyłączone"
            : canOnlyRead ? "tylko do odczytu"
            : null;
        return new RepositoryItem(
            name,
            GitHubClient.Flag(json, "private") == true,
            DateTimeOffset.TryParse(GitHubClient.Text(json, "pushed_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var pushed) ? pushed : null,
            blocked,
            IsAdded: false);
    }
}
