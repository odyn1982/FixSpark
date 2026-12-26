using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Zdjęcie albo plik dodany do zgłoszenia.</summary>
/// <param name="Thumbnail">Miniatura dla okna; null, gdy to nie jest zdjęcie albo nie da się go pokazać.</param>
public sealed record AttachmentItem(AttachmentSource Source, long Size, object? Thumbnail)
{
    public string FileName => Source.FileName;

    public string SizeText => FileSize.Text(Size);

    public string RemoveText => $"Usuń „{FileName}”";
}

/// <summary>Okno zgłoszenia: wpisana treść, załączniki, szkic i przekazanie do kolejki.</summary>
/// <param name="thumbnail">Robi miniaturę zdjęcia; wywoływane w tle.</param>
public sealed partial class ReportViewModel : ObservableObject, IDisposable
{
    /// <summary>Pierwsza pozycja list, w których nic nie trzeba wybierać.</summary>
    public const string None = "(brak)";

    private static readonly TimeSpan DraftEvery = TimeSpan.FromSeconds(1);

    // Na wynik sprawdzenia repozytorium przy wysyłaniu czekamy krótko; w razie czego i tak sprawdzi je sama wysyłka.
    private static readonly TimeSpan CheckWait = TimeSpan.FromSeconds(5);

    private static readonly HashSet<string> DraftProperties =
    [
        nameof(Program), nameof(Kind), nameof(Area), nameof(Service), nameof(AiModel), nameof(Title), nameof(Description),
        nameof(Links), nameof(AttachLog), nameof(Context),
    ];

    private readonly AppSettings _settings;
    private readonly ReportQueue _queue;
    private readonly GitHubClient _gitHub;
    private readonly IClipboardFiles _clipboard;
    private readonly IDialogs _dialogs;
    private readonly Func<AttachmentSource, object?> _thumbnail;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _drafts = new(1);
    private readonly Dictionary<ProgramProfile, RepositoryCheck> _checks = new(ReferenceEqualityComparer.Instance);

    private string _id = NewId();
    private string _prefilledTitle = "";
    private (string ProgramId, string Version)? _version;
    private bool _refreshing;
    private bool _applyingLog;

    // Null = osoba nie decydowała, więc obowiązuje domyślne.
    private bool? _logWanted;

    // Dziennik z podglądu. Wychodzi dokładnie ten, który osoba widziała.
    private string? _shownLog;

    // Szkic na dysku należy do tego okna, więc wolno go usunąć.
    private bool _hasDraft;

    private int _change;
    private int _savedChange;

    public ReportViewModel(
        AppSettings settings,
        ReportQueue queue,
        SendingViewModel sending,
        GitHubClient gitHub,
        IClipboardFiles clipboard,
        IDialogs dialogs,
        Func<AttachmentSource, object?>? thumbnail = null,
        TimeProvider? time = null)
    {
        _settings = settings;
        _queue = queue;
        _gitHub = gitHub;
        _clipboard = clipboard;
        _dialogs = dialogs;
        _thumbnail = thumbnail ?? (_ => null);
        _time = time ?? TimeProvider.System;
        Sending = sending;
        settings.Changed += OnSettingsChanged;
        Attachments.CollectionChanged += (_, _) => Touch();
    }

    /// <summary>Okno ma się zamknąć.</summary>
    public event Action? CloseRequested;

    public SendingViewModel Sending { get; }

    [ObservableProperty]
    public partial IReadOnlyList<ProgramProfile> Programs { get; private set; } = [];

    [ObservableProperty]
    public partial ProgramProfile? Program { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBug), nameof(IsIdea))]
    public partial ReportKind Kind { get; set; }

    public bool IsBug
    {
        get => Kind == ReportKind.Bug;
        set => Kind = value ? ReportKind.Bug : Kind;
    }

    public bool IsIdea
    {
        get => Kind == ReportKind.Idea;
        set => Kind = value ? ReportKind.Idea : Kind;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAreas))]
    public partial IReadOnlyList<string> Areas { get; private set; } = [];

    [ObservableProperty]
    public partial string? Area { get; set; } = None;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasServices))]
    public partial IReadOnlyList<string> Services { get; private set; } = [];

    [ObservableProperty]
    public partial string? Service { get; set; } = None;

    [ObservableProperty]
    public partial IReadOnlyList<string> AiModels { get; private set; } = [];

    [ObservableProperty]
    public partial string? AiModel { get; set; } = None;

    public bool HasAreas => Areas.Count > 1;

    public bool HasServices => Services.Count > 1;

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial string Description { get; set; } = "";

    /// <summary>Adresy oddzielone spacją albo nowym wierszem.</summary>
    [ObservableProperty]
    public partial string Links { get; set; } = "";

    public ObservableCollection<AttachmentItem> Attachments { get; } = [];

    /// <summary>Program ma wskazany plik dziennika.</summary>
    public bool HasLog => !string.IsNullOrWhiteSpace(Program?.LogFile);

    [ObservableProperty]
    public partial bool AttachLog { get; set; }

    /// <summary>Dane z innego programu; null, gdy ich nie ma.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContext))]
    public partial string? Context { get; private set; }

    public bool HasContext => !string.IsNullOrWhiteSpace(Context);

    /// <summary>Repozytorium jest publiczne: okno pokazuje czerwone ostrzeżenie.</summary>
    [ObservableProperty]
    public partial bool IsPublic { get; private set; }

    /// <summary>Czego brakuje do wysłania, np. tokenu; null, gdy nic nie wiadomo o brakach.</summary>
    [ObservableProperty]
    public partial string? Missing { get; private set; }

    /// <summary>Informacje po uruchomieniu, np. o szkicu.</summary>
    public ObservableCollection<string> Notices { get; } = [];

    /// <summary>Wynik ostatniej czynności; null, gdy nie ma o czym mówić.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial bool IsError { get; private set; }

    /// <summary>Trwa zapis do kolejki albo pliku; pól nie można wtedy zmieniać.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    public partial bool IsBusy { get; private set; }

    public bool IsReady => !IsBusy;

    /// <summary>
    /// Osoba coś wpisała albo dodała. Same dane z <see cref="Prefill"/> się nie liczą, bo da się je podać jeszcze raz.
    /// </summary>
    public bool HasContent =>
        (Title.Trim() is { Length: > 0 } title && title != _prefilledTitle)
        || !string.IsNullOrWhiteSpace(Description) || !string.IsNullOrWhiteSpace(Links) || Attachments.Count > 0;

    internal Task DraftSaving { get; private set; } = Task.CompletedTask;

    internal Task Checking { get; private set; } = Task.CompletedTask;

    internal Task LastSend { get; private set; } = Task.CompletedTask;

    internal Task Remembering { get; private set; } = Task.CompletedTask;

    private Task Adding { get; set; } = Task.CompletedTask;

    /// <summary>Wczytuje listę programów i szkic. Przy pierwszym uruchomieniu otwiera ustawienia.</summary>
    public async Task StartAsync()
    {
        if (_settings.Problem is { } problem)
        {
            Notices.Add(problem);
        }

        // Dopóki szkic się nie wczyta, nic nie może go zapisać ani skasować.
        IsBusy = true;
        await _drafts.WaitAsync();
        try
        {
            ShowSettings(_settings.Current.LastProgramId);
            var draft = await Task.Run(_queue.LoadDraft);
            if (_queue.DraftProblem is { } draftProblem)
            {
                Notices.Add(draftProblem);
            }

            if (draft is not null)
            {
                await RestoreAsync(draft);
                _hasDraft = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notices.Add($"Nie udało się odczytać szkicu: {ex.Message} Uruchom FixSpark ponownie, zanim zaczniesz pisać, bo nowa treść zastąpi szkic.");
        }
        finally
        {
            _savedChange = _change;
            _drafts.Release();
            IsBusy = false;
        }

        if (Programs.Count == 0)
        {
            OpenSettings();
        }
    }

    /// <summary>
    /// Wypełnia okno danymi z innego programu. Gdy osoba już coś wpisała, niczego nie zmienia i zwraca fałsz;
    /// po jej zgodzie wywołaj jeszcze raz z <paramref name="replace"/>.
    /// </summary>
    /// <param name="replace">Zastąp także to, co wpisała osoba.</param>
    public bool Prefill(ReportPrefill prefill, bool replace = false)
    {
        if (IsBusy || (HasContent && !replace))
        {
            return false;
        }

        Clear();
        Message = null;
        var program = string.IsNullOrWhiteSpace(prefill.Program)
            ? Program
            : Programs.FirstOrDefault(program => string.Equals(program.Name, prefill.Program.Trim(), StringComparison.OrdinalIgnoreCase));
        if (program is null)
        {
            Say($"Programu „{prefill.Program}” nie ma na liście. Wybierz inny albo dodaj go w Ustawieniach.", isError: true);
        }
        else
        {
            Program = program;
            _version = string.IsNullOrWhiteSpace(prefill.ProgramVersion) ? null : (program.Id, prefill.ProgramVersion.Trim());
        }

        Kind = prefill.Kind ?? Kind;
        SetChoices(Text(prefill.Area), Text(prefill.Service));
        Title = _prefilledTitle = Text(prefill.Title) ?? "";
        Context = Text(prefill.Context);
        return true;

        static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Dodaje pliki wybrane albo przeciągnięte do okna.</summary>
    public async Task AddFilesAsync(IReadOnlyList<string> paths)
    {
        var folders = await Task.Run(() => paths.Where(Directory.Exists).ToList());
        await AddAsync(
            [.. paths.Except(folders).Select(ClipboardFiles.FromPath)],
            [.. folders.Select(path => $"„{Path.GetFileName(path)}” to folder. Dodaj pliki, które są w środku.")]);
    }

    /// <summary>Zapisuje szkic przed zamknięciem okna.</summary>
    /// <returns>Fałsz, gdy szkicu nie da się zapisać, a osoba woli zostać w oknie.</returns>
    public async Task<bool> CloseAsync()
    {
        await Adding;
        return await SaveDraftAsync() is not { } problem
            || _dialogs.Ask("Szkic nie jest zapisany", problem, "Zamknij mimo to", "Wróć do zgłoszenia") == 0;
    }

    public void Dispose() => _settings.Changed -= OnSettingsChanged;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (DraftProperties.Contains(e.PropertyName ?? ""))
        {
            Touch();
        }
    }

    [RelayCommand]
    private async Task PasteAsync()
    {
        IReadOnlyList<AttachmentSource> files;
        try
        {
            files = _clipboard.Read();
        }
        catch (Exception ex) when (ex is ExternalException or IOException)
        {
            Say("Schowek jest zajęty przez inny program. Spróbuj jeszcze raz za chwilę.", isError: true);
            return;
        }

        if (files.Count == 0)
        {
            Say("W schowku nie ma obrazu ani pliku.");
            return;
        }

        await AddAsync(files, []);
    }

    [RelayCommand]
    private async Task PickFilesAsync()
    {
        if (_dialogs.PickFiles() is { Count: > 0 } paths)
        {
            await AddFilesAsync(paths);
        }
    }

    [RelayCommand]
    private void Remove(AttachmentItem item) => Attachments.Remove(item);

    [RelayCommand]
    private void RemoveContext() => Context = null;

    [RelayCommand]
    private void HideNotice(string notice) => Notices.Remove(notice);

    [RelayCommand]
    private Task PreviewAsync() => WorkAsync(async () =>
    {
        _shownLog = null;
        if (await BuildAsync() is not { } report)
        {
            return;
        }

        _shownLog = report.Log;
        var (config, program, files, isPublic) = (_settings.Current, Program, Sources(), IsPublic);
        _dialogs.ShowPreview(await Task.Run(() => ReportPreview.Create(config, program, report, files, isPublic)));
    });

    [RelayCommand]
    private Task SaveToFileAsync() => WorkAsync(async () =>
    {
        if (!IsComplete() || await BuildAsync() is not { } report
            || _dialogs.PickSaveFile(ReportFile.DefaultName(report)) is not { } path)
        {
            return;
        }

        var files = Sources();
        await Task.Run(() => ReportFile.WriteAsync(path, report, files, CancellationToken.None));
        Say($"Zapisano w pliku „{path}”. Nic nie zostało wysłane.");
    });

    [RelayCommand]
    private Task SendAsync() => WorkAsync(async () =>
    {
        if (!IsComplete())
        {
            return;
        }

        if (!Checking.IsCompleted)
        {
            await Task.WhenAny(Checking, Task.Delay(CheckWait, _time));
        }

        if (await BuildAsync() is not { } report)
        {
            return;
        }

        if (IsPublic)
        {
            if (!SendingViewModel.AskPublic(_dialogs, report))
            {
                return;
            }

            report = report with { PublicAllowed = true };
        }

        var files = Sources();
        await _drafts.WaitAsync();
        try
        {
            await Task.Run(() => _queue.AddAsync(report, files, CancellationToken.None));

            // Od tej chwili zgłoszenie jest bezpieczne w kolejce, a okno jest gotowe na następne.
            Clear();
            _savedChange = _change;
            _hasDraft = false;
            await Task.Run(ClearDraft);
        }
        finally
        {
            _drafts.Release();
        }

        LastSend = Sending.SendAsync(report);

        void ClearDraft()
        {
            try
            {
                _queue.ClearDraft();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Szkic zgłoszenia, które jest w kolejce, i tak się nie wczyta.
            }
        }
    });

    [RelayCommand]
    private void Cancel()
    {
        if (IsBusy)
        {
            return;
        }

        if (HasContent)
        {
            switch (_dialogs.Ask(
                "Zamknąć zgłoszenie?",
                "To zgłoszenie nie jest jeszcze wysłane. Szkic wróci przy następnym otwarciu okna.",
                "Zachowaj szkic i zamknij",
                "Usuń szkic",
                "Wróć"))
            {
                case 0:
                    break;
                case 1:
                    Clear();
                    break;
                default:
                    return;
            }
        }

        CloseRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        _dialogs.ShowSettings();
        if (Programs.Count == 0)
        {
            Say("Najpierw dodaj w Ustawieniach program, do którego chcesz wysyłać zgłoszenia.");
        }
        else
        {
            Message = null;
        }
    }

    partial void OnProgramChanged(ProgramProfile? value)
    {
        if (_refreshing)
        {
            return;
        }

        ApplyProgram();
        if (value is not null && value.Id != _settings.Current.LastProgramId)
        {
            Remembering = RememberAsync(value.Id);
        }

        async Task RememberAsync(string id)
        {
            try
            {
                await _settings.UpdateAsync(config => config with { LastProgramId = id });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                // To tylko wygoda przy następnym uruchomieniu.
            }
        }
    }

    partial void OnKindChanged(ReportKind value) => ApplyLog();

    partial void OnAttachLogChanged(bool value)
    {
        if (!_applyingLog)
        {
            _logWanted = value;
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static IReadOnlyList<string> Choices(IEnumerable<string> values, string? extra) =>
        [.. new[] { None }.Concat(values).Concat(extra is null ? [] : [extra]).Distinct()];

    private static string? Chosen(string? value) => value is null or None ? null : value;

    private void OnSettingsChanged()
    {
        if (!ReferenceEquals(Programs, _settings.Current.Programs) || !ReferenceEquals(_shownModels, _settings.Current.AiModels))
        {
            ShowSettings(Program?.Id);
        }
    }

    private IReadOnlyList<AiModel>? _shownModels;

    /// <summary>Pokazuje programy i modele z ustawień; wybór i wpisana treść zostają.</summary>
    private void ShowSettings(string? programId)
    {
        var config = _settings.Current;
        var model = Chosen(AiModel);
        _refreshing = true;
        try
        {
            // Lista w oknie po podmianie pozycji sama czyści wybór, dlatego wraca on na końcu.
            Programs = config.Programs;
            Program = config.Programs.FirstOrDefault(program => program.Id == programId) ?? config.Programs.FirstOrDefault();
        }
        finally
        {
            _refreshing = false;
        }

        _shownModels = config.AiModels;
        AiModels = Choices(config.AiModels.Select(item => item.Name), null);
        AiModel = model is not null && AiModels.Contains(model) ? model : None;
        ApplyProgram();
    }

    private void ApplyProgram()
    {
        // Dziennik i zgoda na niego dotyczą poprzedniego programu; odmowa zostaje.
        _shownLog = null;
        if (_logWanted == true)
        {
            _logWanted = null;
        }

        var (area, service) = (Chosen(Area), Chosen(Service));
        SetChoices(
            area is not null && Program?.Areas.Contains(area) == true ? area : null,
            service is not null && Program?.Services.Contains(service) == true ? service : null);
        IsPublic = false;
        Missing = null;
        OnPropertyChanged(nameof(HasLog));
        ApplyLog();
        Checking = Program is null ? Task.CompletedTask : CheckAsync(Program);
    }

    /// <summary>Wartość spoza listy programu, np. z innego programu, dochodzi na jej koniec.</summary>
    private void SetChoices(string? area, string? service)
    {
        Areas = Choices(Program?.Areas ?? [], area);
        Area = area ?? None;
        Services = Choices(Program?.Services ?? [], service);
        Service = service ?? None;
    }

    private void ApplyLog()
    {
        _applyingLog = true;
        AttachLog = HasLog && (_logWanted ?? (Kind == ReportKind.Bug && !IsPublic));
        _applyingLog = false;
    }

    /// <summary>Sprawdza w tle, czy repozytorium jest publiczne i czego brakuje do wysłania.</summary>
    private async Task CheckAsync(ProgramProfile program)
    {
        if (!_checks.TryGetValue(program, out var check))
        {
            try
            {
                check = await Task.Run(() => _gitHub.CheckAsync(program, CancellationToken.None));
            }
            catch (Exception ex) when (ex is GitHubException or OperationCanceledException)
            {
                return; // Bez internetu nie wiadomo. Wysyłka sprawdzi to jeszcze raz.
            }

            if (check.Missing.Count == 0)
            {
                _checks[program] = check;
            }
        }

        if (!ReferenceEquals(program, Program))
        {
            return;
        }

        Missing = check.Missing.Count == 0 ? null : $"Do wysłania brakuje: {string.Join("; ", check.Missing)}.";
        if (check.IsPublic)
        {
            // Zaznaczone, zanim było wiadomo, że zobaczy to każdy.
            if (_logWanted == true)
            {
                _logWanted = null;
            }

            IsPublic = true;
            ApplyLog();
        }
    }

    private async Task RestoreAsync(ReportDraft draft)
    {
        var report = draft.Report;
        _id = report.Id;
        if (Programs.FirstOrDefault(program => program.Id == report.ProgramId) is { } program)
        {
            Program = program;
        }
        else if (Programs.Count > 0)
        {
            Notices.Add($"Programu „{report.ProgramName}” ze szkicu nie ma już na liście. Sprawdź, czy wybrany jest właściwy.");
        }

        Kind = report.Kind;
        SetChoices(Chosen(report.Area is "" ? null : report.Area), report.Service);
        AiModel = report.AiModel is { } model && AiModels.Contains(model) ? model : None;
        Title = report.Title;
        Description = report.Description;
        Links = string.Join('\n', report.Links);
        Context = report.Context;
        _version = report.ProgramVersion is { } version ? (report.ProgramId, version) : null;

        // W szkicu nie ma dziennika, tylko znak, czy miał być dołączony: pusty tekst albo null.
        if (report.Log is not null != AttachLog)
        {
            _logWanted = report.Log is not null;
            ApplyLog();
        }

        foreach (var (source, attachment) in draft.Files.Zip(report.Attachments))
        {
            Attachments.Add(new AttachmentItem(source, attachment.Size, await ThumbnailAsync(source)));
        }

        if (draft.MissingFiles.Count > 0)
        {
            Notices.Add($"Ze szkicu nie udało się odzyskać: {string.Join(", ", draft.MissingFiles)}. Dodaj te pliki jeszcze raz.");
        }

        if (HasContent)
        {
            Notices.Add("Wrócił niewysłany szkic zgłoszenia.");
        }
    }

    /// <summary>Puste okno na następne zgłoszenie. Program i rodzaj zostają.</summary>
    private void Clear()
    {
        _id = NewId();
        _version = null;
        _logWanted = null;
        _shownLog = null;
        _prefilledTitle = "";
        Title = Description = Links = "";
        Context = null;
        AiModel = None;
        SetChoices(null, null);
        Attachments.Clear();
        ApplyLog();
    }

    private void Say(string message, bool isError = false)
    {
        Message = message;
        IsError = isError;
    }

    /// <summary>Jedna dłuższa czynność naraz; błąd dysku trafia do okna, a wpisana treść zostaje.</summary>
    private async Task WorkAsync(Func<Task> work)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Message = null;
        try
        {
            await Adding;
            if (Message is null || !IsError)
            {
                await work();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Say(ex.Message, isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool IsComplete()
    {
        var problems = ReportText.Problems(Report(null, null));
        if (Program is null)
        {
            problems = ["Wybierz program. Gdy lista jest pusta, dodaj go w Ustawieniach.", .. problems];
        }

        if (problems.Count > 0)
        {
            Say(string.Join('\n', problems), isError: true);
        }

        return problems.Count == 0;
    }

    /// <returns>Null, gdy nie da się odczytać dziennika; powód jest w oknie.</returns>
    private async Task<Report?> BuildAsync()
    {
        var (path, file) = (AttachLog ? Program?.LogFile?.Trim() : null, Program?.ProgramFile);
        var version = await Task.Run(() => SystemInfo.FileVersion(file));
        string? log = null;
        if (path is not null)
        {
            try
            {
                log = _shownLog ?? await Task.Run(() => LogTail.Read(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Say($"Nie da się odczytać dziennika „{path}”. Odznacz „Dołącz ostatnie wpisy dziennika” albo popraw plik w Ustawieniach.", isError: true);
                return null;
            }
        }

        return Report(version, string.IsNullOrWhiteSpace(log) ? null : log);
    }

    private Report Report(string? version, string? log) => new(
        _id,
        Program?.Id ?? "",
        Program?.Name ?? "",
        Kind,
        Chosen(Area) ?? "",
        Chosen(Service),
        Chosen(AiModel),
        Title.Trim(),
        Description,
        Links.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
        _settings.Current.Person,
        Environment.MachineName,
        _version is { } known && known.ProgramId == Program?.Id ? known.Version : version,
        SystemInfo.Windows,
        _time.GetLocalNow(),
        false,
        Context,
        log,
        [.. Attachments.Select(item => new ReportAttachment(item.FileName, item.Size, item.Source.IsImage))]);

    private IReadOnlyList<AttachmentSource> Sources() => [.. Attachments.Select(item => item.Source)];

    /// <summary>
    /// Dodaje załączniki po kolei. Zawartość trafia do pamięci od razu, bo programy do zrzutów i poczta
    /// kasują swoje pliki tymczasowe.
    /// </summary>
    private Task AddAsync(IReadOnlyList<AttachmentSource> files, IReadOnlyList<string> refused)
    {
        return Adding = AddAfterAsync(Adding);

        async Task AddAfterAsync(Task previous)
        {
            await previous;
            var reasons = refused.ToList();
            foreach (var file in files)
            {
                if (Attachments.Count >= ReportText.MaxAttachments)
                {
                    reasons.Add(ReportText.TooMany);
                    break;
                }

                var source = file.FileName.Length > 0 ? file : file with { FileName = NextImageName() };
                try
                {
                    var content = await Task.Run(() => ReadAsync(source));
                    source = source with { Open = () => new MemoryStream(content, writable: false) };
                    Attachments.Add(new AttachmentItem(source, content.Length, await ThumbnailAsync(source)));
                }
                catch (AttachmentLimitException ex)
                {
                    reasons.Add(ex.Message);
                }
                catch (AttachmentUnreadableException)
                {
                    reasons.Add($"Nie można odczytać pliku „{source.FileName}”.");
                }
            }

            if (reasons.Count > 0)
            {
                Say(string.Join('\n', reasons), isError: true);
            }
            else if (!IsBusy)
            {
                Message = null;
            }
        }

        static async Task<byte[]> ReadAsync(AttachmentSource source)
        {
            using var content = new MemoryStream();
            await AttachmentFiles.CopyAsync(source, content, CancellationToken.None, ReportText.MaxAttachmentBytes).ConfigureAwait(false);
            return content.ToArray();
        }
    }

    private string NextImageName()
    {
        for (var number = 1; ; number++)
        {
            var name = $"zrzut-{number}.png";
            if (Attachments.All(item => !string.Equals(item.FileName, name, StringComparison.OrdinalIgnoreCase)))
            {
                return name;
            }
        }
    }

    private Task<object?> ThumbnailAsync(AttachmentSource source) =>
        source.IsImage ? Task.Run(() => _thumbnail(source)) : Task.FromResult<object?>(null);

    /// <summary>Coś się zmieniło: szkic zapisze się w ciągu sekundy.</summary>
    private void Touch()
    {
        _change++;
        if (DraftSaving.IsCompleted)
        {
            DraftSaving = SaveAfterAsync();
        }

        async Task SaveAfterAsync()
        {
            while (_change != _savedChange)
            {
                await Task.Delay(DraftEvery, _time);
                if (await SaveDraftAsync() is { } problem)
                {
                    Say(problem, isError: true);
                    return; // Następna próba przy następnej zmianie.
                }
            }
        }
    }

    /// <returns>Null, gdy wszystko jest zapisane; inaczej powód dla osoby.</returns>
    private async Task<string?> SaveDraftAsync()
    {
        await _drafts.WaitAsync();
        try
        {
            if (_change == _savedChange)
            {
                return null;
            }

            var change = _change;
            var (hasContent, files) = (HasContent, Sources());
            var report = Report(_version?.Version, AttachLog ? "" : null);
            var missing = await Task.Run(() =>
            {
                if (hasContent)
                {
                    return _queue.SaveDraft(report, files);
                }

                if (_hasDraft)
                {
                    _queue.ClearDraft();
                }

                return [];
            });
            _hasDraft = hasContent;
            _savedChange = change;
            return missing.Count == 0 ? null : $"W szkicu nie udało się zapisać plików: {string.Join(", ", missing)}. Tekst jest zapisany.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Nie udało się zapisać szkicu: {ex.Message}";
        }
        finally
        {
            _drafts.Release();
        }
    }
}
