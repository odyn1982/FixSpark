using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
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

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => FileName;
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

    private const string WaitsForFile = "Czekam na plik…";

    private const string DraftNotice = "Wrócił niewysłany szkic zgłoszenia.";

    private static readonly HashSet<string> DraftProperties =
    [
        nameof(Program), nameof(Kind), nameof(Area), nameof(Service), nameof(Title), nameof(Description),
        nameof(Links), nameof(AttachLog), nameof(Context),
    ];

    private readonly AppSettings _settings;
    private readonly ReportQueue _queue;
    private readonly GitHubClient _gitHub;
    private readonly IClipboardFiles _clipboard;
    private readonly IDialogs _dialogs;
    private readonly AttachmentIntake _files;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _drafts = new(1);

    private string _id = NewId();

    // Rodzaj zostaje po wysłaniu, więc w pustym oknie nie musi to być błąd.
    private ReportKind _emptyKind;
    private (string ProgramId, string Version)? _version;
    private bool _refreshing;

    // Program zgłoszenia, którego nie ma już w ustawieniach.
    private (string Id, string Name)? _lost;
    private string? _lostNotice;
    private bool _applyingLog;

    // Null = osoba nie decydowała, więc obowiązuje domyślne.
    private bool? _logWanted;

    // GitHub ostatnio nie odpowiedział, więc wysyłanie na niego nie czeka.
    private bool _isOffline;

    // Dane z innych programów: jedne po drugich, dopiero gdy szkic jest wczytany, a okno niczym nie zajęte.
    private Task _receiving = Task.CompletedTask;
    private TaskCompletionSource _stateChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _working = Task.CompletedTask;
    private bool _isStarted;
    private bool _isClosing;
    private bool _isAsking;
    private bool _isClosed;

    // Odpowiedzi mogą przyjść w innej kolejności, a liczy się tylko ta na ostatnie pytanie.
    private int _checkNumber;

    // Szkic na dysku należy do tego okna, więc wolno go usunąć.
    private bool _hasDraft;

    private int _change;
    private int _savedChange;
    private string? _missingText;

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
        _files = new AttachmentIntake(Attachments, OnFilesAdded, thumbnail);
        _time = time ?? TimeProvider.System;
        Sending = sending;
        settings.Changed += OnSettingsChanged;
        Sending.Items.CollectionChanged += OnSendingChanged;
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
    [NotifyPropertyChangedFor(nameof(LogNote))]
    public partial bool AttachLog { get; set; }

    /// <summary>Z której godziny jest dziennik, który osoba widziała i który wyjdzie; null przed podglądem.</summary>
    public string? LogNote => AttachLog && ShownLog is { } log
        ? string.Create(CultureInfo.InvariantCulture, $"Dziennik z {log.ReadAt:HH:mm}")
        : null;

    /// <summary>Dane z innego programu; null, gdy ich nie ma.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContext))]
    public partial string? Context { get; private set; }

    public bool HasContext => !string.IsNullOrWhiteSpace(Context);

    /// <summary>Które repozytorium programu jest publiczne.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPublic), nameof(PublicWarning), nameof(PublicNote))]
    public partial PublicPart Public { get; private set; }

    public bool IsPublic => Public != PublicPart.None;

    /// <summary>Czerwone ostrzeżenie; null, gdy nic nie jest publiczne.</summary>
    public string? PublicWarning => PublicParts.Warning(Public, Unknown, Report(null, null), FilesRepository);

    private string? FilesRepository => Program?.SeparateFiles == true ? Program.FilesRepository : Program?.IssuesRepository;

    public string? PublicNote => PublicParts.Note(Public);

    /// <summary>Repozytorium, którego nie udało się sprawdzić. Nie wolno nazwać go prywatnym.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PublicWarning))]
    private partial PublicPart Unknown { get; set; }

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

    /// <summary>Ostatnie zgłoszenie wysłane z tego okna: jego wynik widać na dole także wtedy, gdy lista jest poza widokiem.</summary>
    [ObservableProperty]
    public partial SendingItem? LastSent { get; private set; }

    /// <summary>Trwa zapis do kolejki albo pliku; pól nie można wtedy zmieniać.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    public partial bool IsBusy { get; private set; }

    public bool IsReady => !IsBusy;

    /// <summary>Jest co stracić: coś wpisała albo dodała osoba, albo przekazał inny program.</summary>
    public bool HasContent =>
        !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Description) || !string.IsNullOrWhiteSpace(Links)
        || !string.IsNullOrWhiteSpace(Context) || Attachments.Count > 0;

    /// <summary>Dane z innego programu mogą wejść bez pytania. Wybór na listach nie jest wart szkicu, ale pytania tak.</summary>
    private bool IsUntouched =>
        !HasContent && _files.Adding.IsCompleted && Kind == _emptyKind
        && Chosen(Area) is null && Chosen(Service) is null;

    private RepositoryCheck? _checked;
    public bool CanEndSession => _isStarted && !IsBusy && !_isAsking && _receiving.IsCompleted
        && _files.Adding.IsCompleted && _savedChange == _change;

    public async Task<bool> FlushDraftAsync()
    {
        if (IsBusy || !_files.Adding.IsCompleted) return false;
        if (await SaveDraftAsync() is { } problem)
        {
            Say(problem, isError: true);
            return false;
        }
        return _change == _savedChange;
    }
    internal Task DraftSaving { get; private set; } = Task.CompletedTask;

    internal Task Checking { get; private set; } = Task.CompletedTask;

    internal Task LastSend { get; private set; } = Task.CompletedTask;

    internal Task Remembering { get; private set; } = Task.CompletedTask;

    // Dziennik z podglądu. Wychodzi dokładnie ten, który osoba widziała, także pusty.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogNote))]
    private partial LogSnapshot? ShownLog { get; set; }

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

        _isStarted = true;
        _stateChanged.TrySetResult();
    }

    /// <summary>
    /// Wypełnia okno danymi z innego programu. Gdy okno nie jest puste, niczego nie zmienia i zwraca fałsz;
    /// po zgodzie osoby wywołaj jeszcze raz z <paramref name="replace"/>.
    /// </summary>
    /// <param name="replace">Zastąp także to, co już jest w oknie.</param>
    public bool Prefill(ReportPrefill prefill, bool replace = false)
    {
        if (IsBusy || (!IsUntouched && !replace))
        {
            return false;
        }

        Clear();
        Message = null;
        if (ProgramOf(prefill) is { } program)
        {
            Program = program;
            _version = Text(prefill.ProgramVersion) is { } version ? (program.Id, version) : null;
        }
        else
        {
            Program = null;
            SayLost("", "", "Wybierz program dla przekazanych danych.");
            SayUnknown(prefill);
        }

        Kind = prefill.Kind ?? Kind;
        SetChoices(Text(prefill.Area), Text(prefill.Service));
        Title = Text(prefill.Title) ?? "";
        Context = Text(prefill.Context);
        return true;
    }

    /// <summary>
    /// Przyjmuje dane z innego programu. Czeka, aż okno będzie gotowe, i pyta, zanim zastąpi inną treść.
    /// </summary>
    /// <returns>Fałsz, gdy okno zamknięto, zanim przyszła kolej na dane; trzeba otworzyć nowe.</returns>
    public Task<bool> ReceiveAsync(StartData data, Action? onSaved = null)
    {
        var receiving = ReceiveAfterAsync(_receiving, data, onSaved);
        _receiving = receiving;
        return receiving;
    }

    /// <summary>Dodaje pliki wybrane albo przeciągnięte do okna.</summary>
    public Task AddFilesAsync(IReadOnlyList<string> paths)
    {
        return _files.AddAsync(() => [.. paths.Select(Find)]);

        static FoundFile Find(string path) => Directory.Exists(path)
            ? new(null, $"„{Path.GetFileName(path)}” to folder. Dodaj pliki, które są w środku.")
            : new(ClipboardFiles.FromPath(path), null);
    }

    /// <summary>Zapisuje szkic przed zamknięciem okna.</summary>
    /// <returns>Fałsz, gdy nie udało się dodać ostatniego pliku, dokończyć wysyłania albo zapisać szkicu, a osoba woli zostać w oknie.</returns>
    public async Task<bool> CloseAsync()
    {
        _isClosing = true;
        try
        {
            return _isClosing = await PrepareCloseAsync();
        }
        catch
        {
            _isClosing = false;
            throw;
        }
        finally
        {
            _stateChanged.TrySetResult();
        }
    }

    private async Task<bool> PrepareCloseAsync()
    {
        if (!_files.Adding.IsCompleted)
        {
            Say(WaitsForFile);
        }

        if (IsBusy)
        {
            // Zgłoszenie jest właśnie sprawdzane przed wysłaniem. Gdyby okno znikło wcześniej, szkic zostałby obok wysłanego.
            await _working.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (Message is not null && IsError)
            {
                return false;
            }
        }

        if (!_files.Adding.IsCompleted && !await WaitForFilesAsync())
        {
            return false;
        }

        return await SaveDraftAsync() is not { } problem
            || _dialogs.Ask("Szkic nie jest zapisany", problem, "Zamknij mimo to", "Wróć do zgłoszenia") == 0;
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        Sending.Items.CollectionChanged -= OnSendingChanged;
        _isClosed = true;
        _stateChanged.TrySetResult();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            _stateChanged.TrySetResult();
        }

        if (DraftProperties.Contains(e.PropertyName ?? ""))
        {
            Touch();
            if (Public.HasFlag(PublicPart.Files)) OnPropertyChanged(nameof(PublicWarning));
        }
    }

    private async Task<bool> ReceiveAfterAsync(Task previous, StartData data, Action? onSaved)
    {
        // O tamtym błędzie wie już ten, kto podał tamte dane.
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        if (!await UntilReadyAsync())
        {
            return false;
        }

        // Niewczytane dane nie są powodem, żeby pytać o treść okna. Te, które już w nim są, też nie.
        var prefill = data.Prefill;
        var isApplied = prefill is not null && (IsUntouched || (data.Problem is null && !IsAlreadyHere(prefill)));
        if (!isApplied && prefill is not null && data.Problem is null)
        {
            if (ProgramOf(prefill) is null)
            {
                SayUnknown(prefill);
            }
            else if (Text(prefill.ProgramVersion) is { } version)
            {
                _version = (Program!.Id, version);
                Touch();
            }
        }

        if (isApplied)
        {
            var agrees = false;
            while (!Prefill(prefill!, agrees))
            {
                if (!agrees && _dialogs.Ask(
                    "W oknie jest już zgłoszenie",
                    "Inny program przekazał dane do nowego zgłoszenia. Możesz zastąpić nimi treść okna razem z plikami albo najpierw dokończyć to zgłoszenie i przekazać dane jeszcze raz.",
                    "Zastąp danymi z programu",
                    "Zostaw to zgłoszenie") != 0)
                {
                    return true;
                }

                // Pytanie mogło czekać długo, więc okno znów mogło coś zacząć.
                agrees = true;
                if (!await UntilReadyAsync())
                {
                    return false;
                }
            }
        }

        if (data.Problem is { } problem)
        {
            Say(isApplied && IsError && Message is { } message ? $"{message}\n{problem}" : problem, isError: true);
        }

        if (data.File is not null && isApplied && data.Problem is null && await FlushDraftAsync() && onSaved is not null)
            await Task.Run(onSaved);
        return true;
    }

    /// <summary>Sama nazwa programu, który jest wybrany, albo te same dane drugi raz. Własne słowa osoby niczego tu nie zmieniają.</summary>
    private bool IsAlreadyHere(ReportPrefill prefill)
    {
        if (Text(prefill.Program) is not null && ProgramOf(prefill) is null)
            return prefill with { Program = null, ProgramVersion = null } == new ReportPrefill(null, null, null, null, null, null, null);
        if (ProgramOf(prefill) is { } program && program.Id != Program?.Id)
        {
            return false;
        }

        // Dane z programu nie pochodzą od osoby, więc ich brak też jest różnicą.
        return prefill with { Program = null, ProgramVersion = null } == new ReportPrefill(null, null, null, null, null, null, null)
            || (Text(prefill.Context) == Text(Context)
                && (Text(prefill.Title) ?? Title.Trim()) == Title.Trim()
                && (prefill.Kind ?? Kind) == Kind
                && (Text(prefill.Area) ?? Chosen(Area)) == Chosen(Area)
                && (Text(prefill.Service) ?? Chosen(Service)) == Chosen(Service));
    }

    /// <returns>Null, gdy podanego programu nie ma na liście. Bez nazwy to program wybrany w oknie.</returns>
    private ProgramProfile? ProgramOf(ReportPrefill prefill) =>
        Text(prefill.Program) is { } name ? ProgramProfile.Find(Programs, name) : Program;

    private void SayUnknown(ReportPrefill prefill)
    {
        if (Text(prefill.Program) is { } name)
        {
            Say($"Programu „{name}” nie ma na liście. Wybierz inny albo dodaj go w Ustawieniach.", isError: true);
        }
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <returns>Fałsz, gdy okno się zamknęło.</returns>
    private async Task<bool> UntilReadyAsync()
    {
        while (!_isClosed && (!_isStarted || _isClosing || _isAsking || IsBusy))
        {
            _stateChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await _stateChanged.Task;
        }

        return !_isClosed;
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

        await _files.AddAsync(() => [.. files.Select(file => new FoundFile(file, null))]);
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
        ShownLog = null;
        if (LogPath is { } path && (ShownLog = await ReadLogAsync(path)) is null)
        {
            return;
        }

        if (await BuildAsync() is not { } report)
        {
            return;
        }

        var (config, program, files, part, unknown) = (_settings.Current, Program, Sources(), Public, Unknown);
        _dialogs.ShowPreview(await Task.Run(() => ReportPreview.Create(config, program, report, files, part, unknown)));
    });

    /// <summary>Bierze nowszy dziennik zamiast tego z podglądu.</summary>
    [RelayCommand]
    private Task RefreshLogAsync() => WorkAsync(async () =>
    {
        if (LogPath is { } path && await ReadLogAsync(path) is { } log)
        {
            ShownLog = log;
            Say("Dziennik jest odczytany od nowa. Zobaczysz go w „Pokaż, co wyślę”.");
        }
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

        foreach (var value in new[] { Program!.Name, Chosen(Area), Chosen(Service) }.OfType<string>())
        {
            if (SecretRedactor.Text(Clean(value)) != value)
            {
                Say("Popraw nazwę programu, obszar lub serwis. Pole zawiera dane przypominające sekret.", isError: true);
                return;
            }
        }

        await CheckBeforeSendAsync();
        if (await BuildAsync() is not { } report)
        {
            return;
        }

        var destination = ReportDestination.For(_settings.Current, Program!, _checked);
        if (SendingViewModel.PublicPartOf(report, Public) is not PublicPart.None and var part)
        {
            if (!SendingViewModel.AskPublic(_dialogs, report, part, Unknown, FilesRepository))
            {
                return;
            }

            report = report with { PublicAllowed = part, CopiesAllowed = part.HasFlag(PublicPart.Files) };
        }

        if (Program is null || destination != ReportDestination.For(_settings.Current, Program, _checked))
        {
            Say("Cel zmienił się podczas przygotowania zgłoszenia. Sprawdź podgląd i spróbuj ponownie.", isError: true);
            return;
        }
        var files = Sources();
        await _drafts.WaitAsync();
        try
        {
            await Task.Run(() => _queue.AddAsync(report, files, CancellationToken.None, destination.Issues, destination));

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
        LastSent = Sending.Items.FirstOrDefault(item => item.Id == report.Id);
        Checking = CheckAsync(Program!);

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
            switch (Ask())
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

        int Ask()
        {
            _isAsking = true;
            try
            {
                return _dialogs.Ask(
                    "Zamknąć zgłoszenie?",
                    "To zgłoszenie nie jest jeszcze wysłane. Szkic wróci przy następnym otwarciu okna.",
                    "Zachowaj szkic i zamknij",
                    "Usuń szkic",
                    "Wróć");
            }
            finally
            {
                _isAsking = false;
                _stateChanged.TrySetResult(); // Dane wejdą dopiero po tym poleceniu, a zamykane okno ich nie weźmie.
            }
        }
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

    partial void OnProgramChanged(ProgramProfile? oldValue, ProgramProfile? newValue)
    {
        if (_refreshing)
        {
            return;
        }

        ApplyProgram(oldValue);
        if (newValue is not null)
        {
            ForgetLost();
        }

        if (newValue is not null && newValue.Id != _settings.Current.LastProgramId)
        {
            Remembering = RememberAsync(newValue.Id);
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
        if (!ReferenceEquals(Programs, _settings.Current.Programs))
        {
            ShowSettings(Program?.Id);
        }
    }

    /// <summary>Pokazuje programy z ustawień; wybór i wpisana treść zostają.</summary>
    private void ShowSettings(string? programId)
    {
        var config = _settings.Current;
        var previous = Program;
        var wanted = previous is null ? _lost : (previous.Id, previous.Name);
        _refreshing = true;
        _lost = wanted; // Szkic zapisany w czasie podmiany też wie, czyje to zgłoszenie.
        try
        {
            // Lista w oknie po podmianie pozycji sama czyści wybór, dlatego wraca on na końcu.
            Programs = config.Programs;
            Program = wanted is { } known ? FindAgain(known.Id, known.Name)
                : config.Programs.FirstOrDefault(program => program.Id == programId) ?? config.Programs.FirstOrDefault();
        }
        finally
        {
            _refreshing = false;
        }

        ApplyProgram(previous);
        if (wanted is { } lost && Program is null)
        {
            SayLost(lost.Id, lost.Name, $"Programu „{lost.Name}” nie ma już na liście. Wybierz program, do którego ma pójść zgłoszenie.");
        }
        else
        {
            ForgetLost();
        }
    }

    /// <summary>Program po zmianie ustawień: ten sam wpis albo nowy pod tą samą nazwą.</summary>
    private ProgramProfile? FindAgain(string id, string name) =>
        Programs.FirstOrDefault(program => program.Id == id)
        ?? (Programs.Where(program => string.Equals(program.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)).Take(2).ToList() is [var only] ? only : null);

    /// <summary>Programu nie ma, a inny wybiera tylko osoba, bo zgłoszenie poszłoby do cudzego repozytorium.</summary>
    private void SayLost(string id, string name, string notice)
    {
        ForgetLost();
        _lost = (id, name);
        if (Programs.Count > 0)
        {
            Notices.Add(_lostNotice = notice);
        }
    }

    private void ForgetLost()
    {
        _lost = null;
        if (_lostNotice is { } notice)
        {
            Notices.Remove(notice);
            _lostNotice = null;
        }
    }

    /// <param name="previous">Program sprzed zmiany; ten sam po zapisaniu ustawień.</param>
    private void ApplyProgram(ProgramProfile? previous)
    {
        var isSame = previous is not null && previous.Id == Program?.Id;
        if (!isSame || previous!.LogFile != Program!.LogFile)
        {
            ShownLog = null;
        }

        // Zgoda na dziennik dotyczy poprzedniego programu; odmowa zostaje.
        if (!isSame && _logWanted == true)
        {
            _logWanted = null;
        }

        if (!isSame || Repositories(previous!) != Repositories(Program!))
        {
            _checked = null;
            (Public, Unknown) = (PublicPart.None, PublicPart.None);
        }

        var (area, service) = (Chosen(Area), Chosen(Service));
        SetChoices(
            area is not null && Program?.Areas.Contains(area) == true ? area : null,
            service is not null && Program?.Services.Contains(service) == true ? service : null);
        Missing = null;
        OnPropertyChanged(nameof(HasLog));
        ApplyLog();
        Checking = Program is null ? Task.CompletedTask : CheckAsync(Program);

        static (string, bool, string?) Repositories(ProgramProfile program) =>
            (program.IssuesRepository, program.SeparateFiles, program.FilesRepository);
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
        var number = ++_checkNumber;
        RepositoryCheck? check = null;
        try
        {
            check = await Task.Run(() => _gitHub.CheckAsync(program, CancellationToken.None));
        }
        catch (Exception ex) when (ex is GitHubException or OperationCanceledException)
        {
            // Bez internetu nie wiadomo. Wysyłka sprawdzi to jeszcze raz.
        }

        if (number != _checkNumber)
        {
            return;
        }

        _isOffline = check is null;
        if (check is null || !ReferenceEquals(program, Program))
        {
            return;
        }

        _checked = check;
        Missing = check.Missing.Count == 0 ? null : $"Do wysłania brakuje: {string.Join("; ", check.Missing)}.";

        // Czego teraz nie udało się sprawdzić, zostaje takie, jak było wiadomo wcześniej.
        var part = check.Public | (Public & check.Unknown);
        Unknown = check.Unknown & ~part;
        if (part != PublicPart.None)
        {
            var wasPublic = IsPublic;
            Public = part;
            if (!wasPublic)
            {
                // Zaznaczone, zanim było wiadomo, że zobaczy to każdy.
                if (_logWanted == true)
                {
                    _logWanted = null;
                }

                ApplyLog();
            }
        }
        else if (IsPublic)
        {
            // Dziennik, którego osoba nie widzi zaznaczonego, nie może dojść sam.
            _logWanted ??= AttachLog;
            Public = PublicPart.None;
        }
    }

    /// <summary>Repozytorium mogło stać się publiczne przy otwartym oknie. Bez internetu to nie wstrzymuje wysyłania.</summary>
    private async Task CheckBeforeSendAsync()
    {
        // Zawsze od nowa: trwające sprawdzenie mogło już dostać odpowiedź sprzed zmiany.
        Checking = CheckAsync(Program!);
        if (!_isOffline && await Task.WhenAny(Checking, Task.Delay(CheckWait, _time)) != Checking)
        {
            _isOffline = true;
        }
    }

    private async Task RestoreAsync(ReportDraft draft)
    {
        var report = draft.Report;
        _id = report.Id;
        if (FindAgain(report.ProgramId, report.ProgramName) is { } program)
        {
            Program = program;
        }
        else if (Programs.Count > 0)
        {
            Program = null;
            SayLost(report.ProgramId, report.ProgramName, report.ProgramName == ""
                ? "W szkicu nie był wybrany program. Wybierz go."
                : $"Programu „{report.ProgramName}” ze szkicu nie ma już na liście. Wybierz program, do którego ma pójść zgłoszenie.");
        }

        Kind = report.Kind;
        SetChoices(Chosen(report.Area is "" ? null : report.Area), report.Service);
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
            Attachments.Add(new AttachmentItem(source, attachment.Size, await _files.ThumbnailAsync(source)));
        }

        if (draft.MissingFiles.Count > 0)
        {
            Notices.Add($"Ze szkicu nie udało się odzyskać: {string.Join(", ", draft.MissingFiles)}. Dodaj te pliki jeszcze raz.");
        }

        if (HasContent)
        {
            Notices.Add(DraftNotice);
        }
    }

    /// <summary>Puste okno na następne zgłoszenie. Program i rodzaj zostają.</summary>
    private void Clear()
    {
        _id = NewId();
        _version = null;
        _logWanted = null;
        ShownLog = null;
        _emptyKind = Kind;
        Notices.Remove(DraftNotice);
        Title = Description = Links = "";
        Context = null;
        SetChoices(null, null);
        _files.Clear();
        ApplyLog();
    }

    private void Say(string message, bool isError = false)
    {
        Message = message;
        IsError = isError;
    }

    /// <summary>Jedna dłuższa czynność naraz; błąd dysku trafia do okna, a wpisana treść zostaje.</summary>
    private Task WorkAsync(Func<Task> work) => IsBusy ? Task.CompletedTask : _working = WorkNowAsync(work);

    private async Task WorkNowAsync(Func<Task> work)
    {
        IsBusy = true;
        Message = null;
        try
        {
            if (await WaitForFilesAsync())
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

    /// <returns>Fałsz, gdy pliku nie udało się dodać; powód jest w oknie. Przed wywołaniem wyczyść <see cref="Message"/>.</returns>
    private async Task<bool> WaitForFilesAsync()
    {
        await _files.WaitAsync();
        if (Message == WaitsForFile)
        {
            Message = null;
        }

        return Message is null || !IsError;
    }

    private bool IsComplete()
    {
        if (WhatIsMissing() is not { } missing)
        {
            return true;
        }

        _missingText = missing;
        Say(missing, isError: true);
        return false;
    }

    /// <returns>Czego brakuje w zgłoszeniu; null, gdy jest kompletne.</returns>
    private string? WhatIsMissing()
    {
        var problems = ReportText.Problems(Report(null, null));
        if (Program is null)
        {
            problems = ["Wybierz program. Gdy lista jest pusta, dodaj go w Ustawieniach.", .. problems];
        }

        return problems.Count > 0 ? string.Join('\n', problems) : null;
    }

    /// <returns>Null, gdy nie da się odczytać dziennika; powód jest w oknie.</returns>
    private async Task<Report?> BuildAsync()
    {
        var file = Program?.ProgramFile;
        var version = await Task.Run(() => SystemInfo.FileVersion(file));
        string? log = null;
        if (LogPath is { } path)
        {
            if ((ShownLog ?? await ReadLogAsync(path)) is not { } snapshot)
            {
                return null;
            }

            log = snapshot.Text;
        }

        return Report(version, string.IsNullOrWhiteSpace(log) ? null : log);
    }

    /// <summary>Dziennik do dołączenia; null, gdy osoba go nie chce albo program go nie ma.</summary>
    private string? LogPath => AttachLog ? Program?.LogFile?.Trim() : null;

    /// <returns>Null, gdy nie da się odczytać dziennika; powód jest w oknie.</returns>
    private async Task<LogSnapshot?> ReadLogAsync(string path)
    {
        try
        {
            var readAt = _time.GetLocalNow();
            return new LogSnapshot(await Task.Run(() => LogTail.Read(path)), readAt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Say($"Nie da się odczytać dziennika „{path}”. Odznacz „Dołącz ostatnie wpisy dziennika” albo popraw plik w Ustawieniach.", isError: true);
            return null;
        }
    }

    private string Clean(string value) => Program is null ? value : AiPrompt.HideTokens(value, Program);

    private Report Report(string? version, string? log) => new(
        _id,
        Program?.Id ?? _lost?.Id ?? "",
        Clean(Program?.Name ?? _lost?.Name ?? ""),
        Kind,
        Clean(Chosen(Area) ?? ""),
        Chosen(Service) is { } service ? Clean(service) : null,
        null, // Model ustawia programista na liście zgłoszeń.
        Clean(Title.Trim()),
        Clean(Description),
        [.. Links.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Clean)],
        Clean(_settings.Current.Person),
        _settings.Current.AddComputer && !IsPublic ? Environment.MachineName : "",
        _version is { } known && known.ProgramId == Program?.Id ? known.Version : version,
        SystemInfo.Windows,
        _time.GetLocalNow(),
        PublicPart.None,
        Context is null ? null : Clean(Context),
        log is null ? null : Clean(log),
        [.. Attachments.Select(item => new ReportAttachment(Clean(item.FileName), item.Size, item.Source.IsImage))]);

    private IReadOnlyList<AttachmentSource> Sources() => [.. Attachments.Select(item =>
        Clean(item.FileName) is var name && name != item.FileName ? item.Source with { FileName = name } : item.Source)];

    private void OnSendingChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (LastSent is { } item && !Sending.Items.Contains(item))
        {
            LastSent = null; // Usunięte z listy.
        }
    }

    private void OnFilesAdded(IReadOnlyList<string> reasons)
    {
        if (reasons.Count > 0)
        {
            Say(string.Join('\n', reasons), isError: true);
        }
        else if (!IsBusy)
        {
            Message = null;
        }
    }

    /// <summary>Coś się zmieniło: szkic zapisze się w ciągu sekundy.</summary>
    private void Touch()
    {
        _change++;
        if (HasContent)
        {
            LastSent = null; // Powstaje następne zgłoszenie. Poprzednie, jeśli czeka, widać na liście.
        }

        if (_missingText is { } shown)
        {
            // „Wpisz opis.” znika, gdy opis już jest. Nowszej wiadomości to nie rusza.
            _missingText = Message == shown ? WhatIsMissing() : null;
            if (Message == shown)
            {
                Message = _missingText;
            }
        }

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
            var report = Report(null, AttachLog ? "" : null);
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
            if (missing.Count == 0) _savedChange = change;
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

    private sealed record LogSnapshot(string Text, DateTimeOffset ReadAt);
}
