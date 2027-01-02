using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FixSpark.Tests;

/// <summary>Zapytanie, które dotarło do atrapy.</summary>
internal sealed record Request(string Method, string Path, string Query, string? Token, string Body, string Host, string Accept = "")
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
    private readonly Dictionary<string, byte[]> _originals = [];

    public List<JsonObject> Issues { get; } = [];

    /// <summary>Repozytoria widoczne dla tokenu w „/user/repos”; token spoza listy jest nieważny.</summary>
    public Dictionary<string, List<JsonObject>> Visible { get; } = [];

    /// <summary>Odpowiedzi z „{repozytorium}#{numer}”.</summary>
    public Dictionary<string, JsonArray> Comments { get; } = [];

    /// <summary>Etykiety repozytoriów, także te, których nie ma żadne zgłoszenie.</summary>
    public JsonArray Labels { get; } = [];

    /// <summary>Lista zgłoszeń jeszcze nie pokazuje najnowszych.</summary>
    public bool HideIssues { get; set; }

    /// <summary>Typy zgłoszeń; null = repozytorium ich nie ma (404).</summary>
    public JsonArray? Types { get; set; }

    /// <summary>Własna odpowiedź zamiast zwykłej; null = zwykła.</summary>
    public Func<Request, HttpResponseMessage?>? Before { get; set; }

    /// <summary>Wywoływane po zwykłej obsłudze: może zgubić odpowiedź.</summary>
    public Action<Request>? After { get; set; }

    public DateTimeOffset Now { get; set; } = new(2026, 12, 26, 14, 10, 0, TimeSpan.Zero);

    public IEnumerable<Request> Writes => Snapshot().Where(request => request.Method != "GET");

    public IEnumerable<Request> Sent(string method, string pathPart) =>
        Snapshot().Where(request => request.Method == method && request.Path.Contains(pathPart, StringComparison.Ordinal));

    /// <summary>W tle może właśnie dochodzić następne zapytanie.</summary>
    private List<Request> Snapshot()
    {
        lock (Requests)
        {
            return [.. Requests];
        }
    }

    public static JsonObject Repository(int id, bool isPrivate = true) => new()
    {
        ["id"] = id,
        ["private"] = isPrivate,
        ["has_issues"] = true,
        ["archived"] = false,
        ["default_branch"] = "main",
        ["permissions"] = new JsonObject { ["push"] = true },
    };

    /// <summary>Pozycja listy „/user/repos”.</summary>
    public static JsonObject Listed(string name, bool isPrivate = true, bool push = true, bool triage = true, bool issues = true, bool archived = false) => new()
    {
        ["full_name"] = name,
        ["private"] = isPrivate,
        ["has_issues"] = issues,
        ["archived"] = archived,
        ["pushed_at"] = "2026-12-20T10:00:00Z",
        ["permissions"] = new JsonObject { ["admin"] = false, ["push"] = push, ["triage"] = triage, ["pull"] = true },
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
            uri.Host,
            string.Join(',', message.Headers.TryGetValues("Accept", out var accept) ? accept : []));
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
        if (request.Path == "/user/repos")
        {
            return ListVisible(request);
        }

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
            if (request.Method == "GET" && request.Accept.Contains("raw", StringComparison.Ordinal))
            {
                return Files.TryGetValue(key, out var content)
                    ? new HttpResponseMessage { Content = new ByteArrayContent(_originals.TryGetValue(key, out var raw)
                        && Encoding.UTF8.GetString(raw) == content ? raw : Encoding.UTF8.GetBytes(content)) }
                    : Reply(404, "Not Found");
            }

            if (request.Method == "GET")
            {
                return Files.ContainsKey(key) ? Json(200, file) : Reply(404, "Not Found");
            }

            if (!Branches.Contains($"{name}:{branch}"))
            {
                return Reply(404, $"Branch {branch} not found");
            }

            var bytes = Convert.FromBase64String((string)request.Json["content"]!);
            if (!Files.TryAdd(key, Encoding.UTF8.GetString(bytes))) return Reply(422, "Invalid request. Missing sha");
            _originals[key] = bytes;
            return Json(201, new JsonObject { ["content"] = file });
        }

        if (rest.StartsWith(reference, StringComparison.Ordinal))
        {
            return !Branches.Any(branch => branch.StartsWith(name + ":", StringComparison.Ordinal))
                ? Reply(409, "Git Repository is empty.")
                : Branches.Contains($"{name}:{rest[reference.Length..]}") ? Json(200, new JsonObject()) : Reply(404, "Not Found");
        }

        if (rest.StartsWith("/issues/", StringComparison.Ordinal))
        {
            return HandleIssue(request, name, rest["/issues/".Length..].Split('/', 3));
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
                var query = System.Web.HttpUtility.ParseQueryString(request.Query);
                var page = int.Parse(query["page"] ?? "1");
                var since = query["since"] is { } text ? DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture) : DateTimeOffset.MinValue;
                return Json(200, new JsonArray([.. Issues.AsEnumerable().Reverse().Where(issue => !HideIssues && (int)issue["repository_id"]! == (int)repository["id"]! && (DateTimeOffset)issue["updated_at"]! >= since).Skip((page - 1) * 100).Take(100).Select(issue => issue.DeepClone())]));
            case ("GET", "/labels"):
                return Json(200, Labels.DeepClone());
            case ("POST", "/issues"):
                var added = AddIssue((string)request.Json["body"]!, repository: name);
                if (request.Json["labels"] is JsonArray labels)
                    added["labels"] = new JsonArray([.. labels.Select(label => new JsonObject { ["name"] = label?.ToString() })]);
                if (request.Json["type"] is { } type) added["type"] = new JsonObject { ["name"] = type.ToString() };
                return Json(201, added.DeepClone());
            default:
                return Reply(404, "Not Found");
        }
    }

    private HttpResponseMessage ListVisible(Request request)
    {
        if (!Visible.TryGetValue(request.Token ?? "", out var visible))
        {
            return Reply(401, "Bad credentials");
        }

        var query = System.Web.HttpUtility.ParseQueryString(request.Query);
        var (page, size) = (int.Parse(query["page"] ?? "1"), int.Parse(query["per_page"] ?? "30"));
        var response = Json(200, new JsonArray([.. visible.Skip((page - 1) * size).Take(size).Select(repository => repository.DeepClone())]));
        if (visible.Count > page * size)
        {
            response.Headers.TryAddWithoutValidation("Link", $"<https://api.github.com/user/repos?per_page={size}&sort=full_name&page={page + 1}>; rel=\"next\"");
        }

        return response;
    }

    private HttpResponseMessage HandleIssue(Request request, string name, string[] parts)
    {
        var issue = Issues.FirstOrDefault(issue => (string)issue["number"]!.ToString() == parts[0] && (int)issue["repository_id"]! == (int)Repositories[name]["id"]!);
        if (issue is null)
        {
            return Reply(404, "Not Found");
        }

        var labels = (JsonArray)issue["labels"]!;
        switch (request.Method, parts.ElementAtOrDefault(1))
        {
            case ("GET", null):
                return Json(200, issue.DeepClone());
            case ("PATCH", null):
                foreach (var (field, value) in request.Json.AsObject())
                {
                    // Prawdziwy GitHub pomija powód, gdy stan się nie zmienia.
                    if (field == "state_reason" && (string?)request.Json["state"] == (string?)issue["state"])
                    {
                        continue;
                    }

                    if (field != "state")
                    {
                        issue[field] = field == "type" && value is not null ? new JsonObject { ["name"] = (string)value! } : value?.DeepClone();
                    }
                }

                issue["state"] = (string?)request.Json["state"] ?? (string)issue["state"]!;
                issue["updated_at"] = Now;
                return Json(200, issue.DeepClone());
            case ("POST", "labels"):
                foreach (var label in request.Json["labels"]!.AsArray())
                {
                    labels.Add(new JsonObject { ["name"] = (string)label! });
                }

                issue["updated_at"] = Now;
                return Json(200, labels.DeepClone());
            case ("DELETE", "labels"):
                if (labels.FirstOrDefault(label => (string)label!["name"]! == parts[2]) is not { } removed)
                {
                    return Reply(404, "Label does not exist");
                }

                labels.Remove(removed);
                issue["updated_at"] = Now;
                return Json(200, labels.DeepClone());
            case ("GET", "comments"):
                return Json(200, Comments.GetValueOrDefault($"{name}#{parts[0]}")?.DeepClone() ?? new JsonArray());
            case ("POST", "comments"):
                var comment = Comment((string)request.Json["body"]!, "ja", Now);
                (Comments.TryGetValue($"{name}#{parts[0]}", out var all) ? all : Comments[$"{name}#{parts[0]}"] = []).Add(comment);
                issue["comments"] = (int)issue["comments"]! + 1;
                issue["updated_at"] = Now;
                return Json(201, comment.DeepClone());
            default:
                return Reply(404, "Not Found");
        }
    }

    public static JsonObject Comment(string body, string author, DateTimeOffset at) => new()
    {
        ["body"] = body,
        ["user"] = new JsonObject { ["login"] = author },
        ["created_at"] = at,
    };

    /// <summary>Zgłoszenie z podanymi etykietami, takie jak na liście z GitHuba.</summary>
    public JsonObject Add(string title, string? body = "Opis", string[]? labels = null, string? type = null, string author = "jan", string repository = "ktos/repo")
    {
        var issue = AddIssue(body, repository: repository);
        issue["title"] = title;
        issue["labels"] = new JsonArray([.. (labels ?? []).Select(label => new JsonObject { ["name"] = label })]);
        issue["type"] = type is null ? null : new JsonObject { ["name"] = type };
        issue["user"] = new JsonObject { ["login"] = author };
        return issue;
    }

    public static string[] LabelsOf(JsonObject issue) => [.. ((JsonArray)issue["labels"]!).Select(label => (string)label!["name"]!)];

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
            ["title"] = "Zgłoszenie",
            ["labels"] = new JsonArray(),
            ["user"] = new JsonObject { ["login"] = "jan" },
            ["comments"] = 0,
            ["created_at"] = Now,
            ["updated_at"] = Now,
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

    /// <summary>O ile ktoś przestawił zegar; czas od włączenia komputera się wtedy nie zmienia.</summary>
    public TimeSpan ClockShift { get; set; }

    public override DateTimeOffset GetUtcNow() => Now + ClockShift;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Now.UtcTicks;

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
