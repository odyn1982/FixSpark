using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FixSpark.Tests;

/// <summary>Zapytanie, które dotarło do atrapy.</summary>
internal sealed record Request(string Method, string Path, string Query, string? Token, string Body, string Host)
{
    public JsonNode Json => JsonNode.Parse(Body)!;

    public override string ToString() => $"{Method} {Path}";
}

/// <summary>Atrapa GitHuba w pamięci: repozytoria, gałęzie, pliki i zgłoszenia. Nic nie wychodzi do sieci.</summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    public const string FilesBranch = "zgloszenia-pliki";

    public List<Request> Requests { get; } = [];

    /// <summary>Repozytoria: nazwa i dane z odpowiedzi.</summary>
    public Dictionary<string, JsonObject> Repositories { get; } = new()
    {
        ["ktos/repo"] = Repository(1),
        ["ktos/pliki"] = Repository(2),
    };

    /// <summary>Gałęzie z „{repozytorium}:{gałąź}”.</summary>
    public HashSet<string> Branches { get; } = ["ktos/repo:main", "ktos/pliki:main"];

    /// <summary>Pliki z „{repozytorium}:{gałąź}:{ścieżka}”.</summary>
    public Dictionary<string, string> Files { get; } = [];

    public List<JsonObject> Issues { get; } = [];

    /// <summary>Lista zgłoszeń jeszcze nie pokazuje najnowszych.</summary>
    public bool HideIssues { get; set; }

    /// <summary>Typy zgłoszeń; null = repozytorium ich nie ma (404).</summary>
    public JsonArray? Types { get; set; }

    /// <summary>Własna odpowiedź zamiast zwykłej; null = zwykła.</summary>
    public Func<Request, HttpResponseMessage?>? Before { get; set; }

    /// <summary>Wywoływane po zwykłej obsłudze: może zgubić odpowiedź.</summary>
    public Action<Request>? After { get; set; }

    public DateTimeOffset Now { get; set; } = new(2026, 12, 26, 14, 10, 0, TimeSpan.Zero);

    public IEnumerable<Request> Writes => Requests.Where(request => request.Method != "GET");

    public IEnumerable<Request> Sent(string method, string pathPart) =>
        Requests.Where(request => request.Method == method && request.Path.Contains(pathPart, StringComparison.Ordinal));

    public static JsonObject Repository(int id, bool isPrivate = true) => new()
    {
        ["id"] = id,
        ["private"] = isPrivate,
        ["has_issues"] = true,
        ["archived"] = false,
        ["default_branch"] = "main",
        ["permissions"] = new JsonObject { ["push"] = true },
    };

    public static HttpResponseMessage Reply(int status, string message, params (string Name, string Value)[] headers)
    {
        var response = Json(status, new JsonObject { ["message"] = message });
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    public static HttpResponseMessage Json(int status, JsonNode body) => new((HttpStatusCode)status)
    {
        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        var uri = message.RequestUri!;
        var request = new Request(
            message.Method.Method,
            Uri.UnescapeDataString(uri.AbsolutePath),
            Uri.UnescapeDataString(uri.Query),
            message.Headers.Authorization?.Parameter,
            message.Content is null ? "" : await message.Content.ReadAsStringAsync(cancellationToken),
            uri.Host);
        lock (Requests)
        {
            Requests.Add(request);
            var response = Before?.Invoke(request) ?? Handle(request);
            response.Headers.Date = Now;
            After?.Invoke(request);
            return response;
        }
    }

    private HttpResponseMessage Handle(Request request)
    {
        var parts = request.Path.Split('/', 5, StringSplitOptions.RemoveEmptyEntries);
        var name = $"{parts[1]}/{parts[2]}";
        if (parts[0] != "repos" || !Repositories.TryGetValue(name, out var repository))
        {
            return Reply(404, "Not Found");
        }

        var rest = request.Path[$"/repos/{name}".Length..];
        const string contents = "/contents/";
        const string reference = "/git/ref/heads/";
        if (rest.StartsWith(contents, StringComparison.Ordinal))
        {
            var branch = request.Method == "PUT"
                ? (string?)request.Json["branch"] ?? "main"
                : request.Query.StartsWith("?ref=", StringComparison.Ordinal) ? request.Query[5..] : "main";
            var path = rest[contents.Length..];
            var key = $"{name}:{branch}:{path}";
            var file = new JsonObject
            {
                ["html_url"] = $"https://github.com/{name}/blob/{branch}/" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString)),
                ["download_url"] = $"https://raw.example/{path}?token=TYMCZASOWY",
            };
            if (request.Method == "GET")
            {
                return Files.ContainsKey(key) ? Json(200, file) : Reply(404, "Not Found");
            }

            if (!Branches.Contains($"{name}:{branch}"))
            {
                return Reply(404, $"Branch {branch} not found");
            }

            return Files.TryAdd(key, Encoding.UTF8.GetString(Convert.FromBase64String((string)request.Json["content"]!)))
                ? Json(201, new JsonObject { ["content"] = file })
                : Reply(422, "Invalid request.\n\n\"sha\" wasn't supplied.");
        }

        if (rest.StartsWith(reference, StringComparison.Ordinal))
        {
            return !Branches.Any(branch => branch.StartsWith(name + ":", StringComparison.Ordinal))
                ? Reply(409, "Git Repository is empty.")
                : Branches.Contains($"{name}:{rest[reference.Length..]}") ? Json(200, new JsonObject()) : Reply(404, "Not Found");
        }

        switch (request.Method, rest)
        {
            case ("GET", ""):
                return Json(200, repository.DeepClone());
            case ("GET", "/issue-types"):
                return Types is null ? Reply(404, "Not Found") : Json(200, Types.DeepClone());
            case ("POST", "/git/trees"):
                return Json(201, new JsonObject { ["sha"] = "drzewo" });
            case ("POST", "/git/commits"):
                return Json(201, new JsonObject { ["sha"] = "zapis" });
            case ("POST", "/git/refs"):
                return Branches.Add($"{name}:{((string)request.Json["ref"]!)["refs/heads/".Length..]}")
                    ? Json(201, new JsonObject())
                    : Reply(422, "Reference already exists");
            case ("GET", "/issues"):
                var page = int.Parse(System.Web.HttpUtility.ParseQueryString(request.Query)["page"] ?? "1");
                return Json(200, new JsonArray([.. Issues.AsEnumerable().Reverse().Where(issue => !HideIssues && (int)issue["repository_id"]! == (int)repository["id"]!).Skip((page - 1) * 100).Take(100).Select(issue => issue.DeepClone())]));
            case ("POST", "/issues"):
                return Json(201, AddIssue((string)request.Json["body"]!, repository: name).DeepClone());
            default:
                return Reply(404, "Not Found");
        }
    }

    public JsonObject AddIssue(string? body, string state = "open", string repository = "ktos/repo")
    {
        var number = Issues.Count + 1;
        var issue = new JsonObject
        {
            ["number"] = number,
            ["html_url"] = $"https://github.com/{repository}/issues/{number}",
            ["repository_id"] = (int)Repositories[repository]["id"]!,
            ["body"] = body,
            ["state"] = state,
        };
        Issues.Add(issue);
        return issue;
    }
}

/// <summary>Zegar testu: każde czekanie mija od razu i przesuwa czas.</summary>
internal sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 26, 14, 10, 0, TimeSpan.Zero);

    public List<TimeSpan> Waits { get; } = [];

    /// <summary>Czekanie tej długości nigdy się nie kończy; każde inne kończy się od razu.</summary>
    public HashSet<TimeSpan> Endless { get; } = [];

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow() => Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Waits.Add(dueTime);
        if (Endless.Contains(dueTime))
        {
            return new Done();
        }

        Now += dueTime;
        ThreadPool.QueueUserWorkItem(_ => callback(state));
        return new Done();
    }

    private sealed class Done : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => default;
    }
}
