using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FixSpark.Core;

/// <summary>Szyfruje tokeny tak, żeby odczytało je tylko to samo konto Windows na tym samym komputerze.</summary>
public interface ISecretBox
{
    string Protect(string text);

    /// <summary>Zwraca null, gdy tekstu nie da się odszyfrować (np. inny komputer). Nie zgłasza wyjątku.</summary>
    string? Unprotect(string text);
}

/// <summary>Ustawienia w pliku „ustawienia.json”. Tokeny są w nim zaszyfrowane.</summary>
public sealed class ConfigStore(string folder, ISecretBox secrets)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions PartJson = new(Json)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path = Path.Combine(folder, "ustawienia.json");

    // Tokeny z innego komputera lub konta: zaszyfrowany tekst zostaje w pliku, dopóki osoba nie wpisze nowego.
    private readonly Dictionary<(string ProgramId, string Field), string> _unreadableTokens = [];

    /// <summary>Komunikat dla osoby po ostatnim <see cref="Load"/>; null, gdy wszystko w porządku.</summary>
    public string? Problem { get; private set; }

    /// <summary>Czy w pliku jest token programu, którego to konto Windows nie umie odszyfrować.</summary>
    /// <param name="files">Token do repozytorium na pliki zamiast tokenu zgłoszeń.</param>
    public bool HasUnreadableToken(string programId, bool files) =>
        _unreadableTokens.ContainsKey((programId, files ? nameof(ProgramProfile.FilesToken) : nameof(ProgramProfile.IssuesToken)));

    /// <summary>
    /// Czyta ustawienia. Uszkodzony plik zostaje odłożony pod inną nazwą, a <see cref="Problem"/> mówi, pod jaką.
    /// Gdy pliku nie da się otworzyć (np. jest zajęty), zgłasza wyjątek, żeby puste ustawienia nie zastąpiły dobrych.
    /// </summary>
    public AppConfig Load()
    {
        Problem = null;
        _unreadableTokens.Clear();
        if (!File.Exists(_path))
        {
            return AppConfig.Default;
        }

        if (Parse(File.ReadAllText(_path)) is not { } config)
        {
            var aside = $"ustawienia-uszkodzone-{SafeFile.Stamp()}.json";
            File.Move(_path, Path.Combine(folder, aside));
            Problem = $"Plik ustawień był uszkodzony. FixSpark zaczyna od nowa, a stary plik został w tym samym folderze jako „{aside}”.";
            return AppConfig.Default;
        }

        return config;
    }

    /// <inheritdoc cref="AppSettings.Read"/>
    internal (AppConfig Config, int LostTokens)? Read(string text)
    {
        var store = new ConfigStore(folder, secrets);
        return store.Parse(text) is { } config ? (config, store._unreadableTokens.Count) : null;
    }

    /// <summary>Zapisuje ustawienia z kopii w miejsce obecnych, razem z tokenami, których nie da się tu odczytać.</summary>
    /// <exception cref="InvalidDataException">Tekst jest uszkodzony.</exception>
    internal AppConfig Replace(string text, Func<AppConfig, AppConfig> change)
    {
        var before = _unreadableTokens.ToList();
        try
        {
            _unreadableTokens.Clear();
            var config = change(Parse(text) ?? throw new InvalidDataException("Ustawienia w kopii są uszkodzone."));
            Save(config);
            return config;
        }
        catch
        {
            _unreadableTokens.Clear();
            before.ForEach(token => _unreadableTokens.Add(token.Key, token.Value));
            throw;
        }
    }

    /// <returns>Null, gdy tekst jest uszkodzony.</returns>
    private AppConfig? Parse(string text)
    {
        ConfigFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ConfigFile>(text, Json);
        }
        catch (JsonException)
        {
            file = null;
        }

        return file is null ? null : new AppConfig(
            file.Person ?? AppConfig.Default.Person,
            [.. (file.Programs ?? []).OfType<ProgramEntry>().Select(Read)],
            file.AiModels is null
                ? AppConfig.DefaultAiModels
                : [.. file.AiModels.OfType<ModelEntry>().Select(m => new AiModel(m.Name ?? "", m.Thinking ?? "", Clean(m.BugSkills), Clean(m.IdeaSkills), m.ChatLink ?? AiModel.DefaultChatLink(m.Name ?? "")))],
            file.BugPrompt,
            file.IdeaPrompt,
            file.LastProgramId,
            Part<IssueFilter>(file.Filter)?.Cleaned(),
            file.LastAiModel,
            Part<List<AiChoice>>(file.AiChoices)?.Where(choice => choice is not null).ToList(),
            file.AddComputer ?? true,
            Math.Clamp(file.DetailsShare ?? AppConfig.DefaultDetailsShare, 0.1, 0.9),
            file.SaveAiModel ?? true,
            file.MinimizeToTray ?? false,
            file.CloseToTray ?? false,
            file.Notify ?? true,
            file.RefreshMinutes is { } minutes && AppConfig.RefreshChoices.Contains(minutes) ? minutes : AppConfig.DefaultRefreshMinutes,
            string.IsNullOrWhiteSpace(file.BackupFolder) ? null : file.BackupFolder,
            file.BackupsKept is { } kept && AppConfig.BackupChoices.Contains(kept) ? kept : AppConfig.DefaultBackupsKept,
            file.CheckUpdates ?? true);
    }

    /// <summary>Zapisuje ustawienia. Gdy zapis się nie uda, zostaje poprzedni plik.</summary>
    public void Save(AppConfig config)
    {
        var file = new ConfigFile
        {
            Person = config.Person,
            AddComputer = config.AddComputer,
            Programs = [.. config.Programs.Select(Write)],
            AiModels = [.. config.AiModels.Select(m => new ModelEntry
            {
                Name = m.Name,
                Thinking = m.Thinking,
                BugSkills = [.. m.BugSkills],
                IdeaSkills = [.. m.IdeaSkills],
                ChatLink = m.ChatLink,
            })],
            BugPrompt = config.BugPrompt,
            IdeaPrompt = config.IdeaPrompt,
            LastProgramId = config.LastProgramId,
            Filter = config.Filter is null ? null : JsonSerializer.SerializeToElement(config.Filter, PartJson),
            LastAiModel = config.LastAiModel,
            DetailsShare = config.DetailsShare,
            SaveAiModel = config.SaveAiModel,
            MinimizeToTray = config.MinimizeToTray,
            CloseToTray = config.CloseToTray,
            Notify = config.Notify,
            RefreshMinutes = config.RefreshMinutes,
            BackupFolder = config.BackupFolder,
            BackupsKept = config.BackupsKept,
            CheckUpdates = config.CheckUpdates,
            AiChoices = config.AiChoices is null ? null : JsonSerializer.SerializeToElement(config.AiChoices, PartJson),
        };
        var text = JsonSerializer.Serialize(file, Json);
        Directory.CreateDirectory(folder);
        SafeFile.WriteText(_path, text);
        foreach (var program in config.Programs)
        {
            Forget(program.Id, nameof(program.IssuesToken), program.IssuesToken);
            Forget(program.Id, nameof(program.FilesToken), program.FilesToken);
        }

        void Forget(string id, string field, string? token)
        {
            if (!string.IsNullOrWhiteSpace(token))
            {
                _unreadableTokens.Remove((id, field));
            }
        }
    }

    private ProgramProfile Read(ProgramEntry entry)
    {
        var id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id;
        return new ProgramProfile(
            id,
            entry.Name ?? "",
            entry.IssuesRepository ?? "",
            Unprotect(id, nameof(ProgramProfile.IssuesToken), entry.IssuesTokenProtected),
            Clean(entry.Areas),
            Clean(entry.Services),
            entry.SeparateFiles,
            entry.FilesRepository,
            Unprotect(id, nameof(ProgramProfile.FilesToken), entry.FilesTokenProtected),
            entry.ProgramFile,
            entry.LogFile,
            entry.AiRules);
    }

    private ProgramEntry Write(ProgramProfile program) => new()
    {
        Id = program.Id,
        Name = program.Name,
        IssuesRepository = program.IssuesRepository,
        IssuesTokenProtected = Protect(program.Id, nameof(program.IssuesToken), program.IssuesToken),
        Areas = [.. program.Areas],
        Services = [.. program.Services],
        SeparateFiles = program.SeparateFiles,
        FilesRepository = program.FilesRepository,
        FilesTokenProtected = Protect(program.Id, nameof(program.FilesToken), program.FilesToken),
        ProgramFile = program.ProgramFile,
        LogFile = program.LogFile,
        AiRules = program.AiRules,
    };

    private string? Protect(string id, string field, string? token) =>
        string.IsNullOrWhiteSpace(token) ? _unreadableTokens.GetValueOrDefault((id, field)) : secrets.Protect(token);

    private string? Unprotect(string id, string field, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var token = secrets.Unprotect(text);
        if (token is null)
        {
            _unreadableTokens[(id, field)] = text;
        }

        return token;
    }

    /// <summary>Zapamiętane wybory są mniej ważne niż reszta: gdy nie da się ich odczytać, ustawienia i tak są dobre.</summary>
    private static T? Part<T>(JsonElement? json)
        where T : class
    {
        try
        {
            return json?.Deserialize<T>(PartJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> Clean(List<string?>? values) => [.. (values ?? []).OfType<string>()];

    // Postać w pliku: każde pole może nie istnieć, bo plik mógł powstać w innej wersji programu.
    private sealed class ConfigFile
    {
        public string? Person { get; set; }
        public bool? AddComputer { get; set; }
        public List<ProgramEntry?>? Programs { get; set; }
        public List<ModelEntry?>? AiModels { get; set; }
        public string? BugPrompt { get; set; }
        public string? IdeaPrompt { get; set; }
        public string? LastProgramId { get; set; }
        public JsonElement? Filter { get; set; }
        public string? LastAiModel { get; set; }
        public bool? SaveAiModel { get; set; }
        public bool? MinimizeToTray { get; set; }
        public bool? CloseToTray { get; set; }
        public bool? Notify { get; set; }
        public int? RefreshMinutes { get; set; }
        public string? BackupFolder { get; set; }
        public int? BackupsKept { get; set; }
        public bool? CheckUpdates { get; set; }
        public JsonElement? AiChoices { get; set; }
        public double? DetailsShare { get; set; }
    }

    private sealed class ProgramEntry
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? IssuesRepository { get; set; }
        public string? IssuesTokenProtected { get; set; }
        public List<string?>? Areas { get; set; }
        public List<string?>? Services { get; set; }
        public bool SeparateFiles { get; set; }
        public string? FilesRepository { get; set; }
        public string? FilesTokenProtected { get; set; }
        public string? ProgramFile { get; set; }
        public string? LogFile { get; set; }
        public string? AiRules { get; set; }
    }

    private sealed class ModelEntry
    {
        public string? Name { get; set; }
        public string? Thinking { get; set; }
        public List<string?>? BugSkills { get; set; }
        public List<string?>? IdeaSkills { get; set; }
        public string? ChatLink { get; set; }
    }
}
