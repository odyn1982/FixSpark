using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Składa program: jedne ustawienia, jedna kolejka, jeden klient HTTP i jedna wysyłka dla wszystkich okien.</summary>
public partial class App : Application
{
    // Folder danych wersji 1.0; dziś tylko wtedy, gdy obok programu nie da się pisać.
    private static readonly string OldFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FixSpark");

    private readonly CancellationTokenSource _stop = new();
    private readonly HttpClient _http = GitHubClient.CreateHttpClient();
    private Task _keepSending = Task.CompletedTask;
    private AppSettings? _settings;
    private ReportQueue? _queue;
    private ReportSender? _sender;
    private SendingViewModel? _sending;
    private NewIssueWatch? _watch;
    private GitHubClient? _gitHub;
    private WpfDialogs? _dialogs;
    private Backups? _backups;
    private BackupSchedule? _backupSchedule;
    private IssueListViewModel? _list;
    private ProgramUpdate? _program;
    private UpdateViewModel? _update;
    private string? _updateNote;

    // Poprzednia wersja czeka, aż ta pokaże okno. Do tego czasu każdy błąd oznacza powrót do poprzedniej.
    private bool _isUnconfirmed;
    private ReportWindow? _report;
    private ReportViewModel? _reportContent;
    private TrayIcon? _trayIcon;
    private Tray? _tray;
    private NotificationsViewModel? _notifications;

    // „Nowe zgłoszenie” z zasobnika czeka, aż osoba zamknie okno, w którym pracuje.
    private bool _wantsReport;

    private DataPlace _place = new(null, null);

    // Trzyma folder do końca procesu: wysyłka może się kończyć jeszcze po zamknięciu okien.
    private IDisposable? _folderLock;

    // Uruchomienia, które przyszły, zanim powstało okno; null, gdy okno już jest.
    private List<StartArguments>? _waiting = [];

    // Potwierdzone uruchomienia, których danych nie ma jeszcze w oknie.
    private readonly TaskLine _starts = new();

    /// <summary>Okna programu, bez karty nad zegarem i bez okna aktualizacji: tamte same znikają i nie mogą trzymać programu ani pytań.</summary>
    internal static IEnumerable<Window> OpenWindows => Current.Windows.OfType<Window>().Where(window => window is not (NotificationWindow or UpdatingWindow));

    private string Folder => _place.Path!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // Bez tego okna używają dat i liczb po angielsku.
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("pl-PL")));

        WheelForwarding.Register();
        PlainLetters.Register();

        var arguments = StartArguments.Parse(e.Args);
        _isUnconfirmed = arguments.IsUpdated;
        if (!TakeFolder(arguments))
        {
            Shutdown();
            return;
        }

        _ = StartChannel.ListenAsync(SingleInstance.ChannelName(Folder), (next, token) => Dispatcher.InvokeAsync(() => Accept(next), DispatcherPriority.Normal, token).Task, _stop.Token);
        if (!LoadSettings())
        {
            Shutdown();
            return;
        }

        RememberPlace();
        _settings!.Changed += RememberPlace;
        _gitHub = new GitHubClient(_http);
        _dialogs = new WpfDialogs(() => new SettingsViewModel(_settings!, _queue!, _gitHub, _dialogs!, _backups!) { NewVersion = _update }, ShowReport);
        _queue = new ReportQueue(Folder);
        _backups = new Backups(Folder, _settings, _queue);
        _sender = new ReportSender(_http, _queue, () => _settings!.Current, gitHub: _gitHub);
        _watch = new NewIssueWatch(Folder);
        _sending = new SendingViewModel(_queue, _sender, _dialogs, action => Dispatcher.BeginInvoke(action), _watch);

        _trayIcon = new TrayIcon(TrayMenu());
        _trayIcon.Clicked += RestoreList;
        _tray = new Tray(_settings!, _trayIcon);
        _trayIcon.TaskbarCreated += () => _ = _tray.RenewIconAsync();
        ComponentDispatcher.EnterThreadModal += (_, _) => _notifications?.Pause(true);
        ComponentDispatcher.LeaveThreadModal += (_, _) => Dispatcher.BeginInvoke(OnDialogClosed, DispatcherPriority.Background);

        _backups.WaitingRestored += () => _ = _sending.SendRestoredAsync();
        _backupSchedule = new BackupSchedule(_backups);
        _backupSchedule.ProblemChanged += () => Dispatcher.BeginInvoke(ShowBackupProblem);

        var version = typeof(App).Assembly.GetName().Version!;
        version = new Version(version.Major, version.Minor, version.Build);
        _updateNote = arguments.IsUpdated ? $"FixSpark jest zaktualizowany do wersji {version}."
            : arguments.FailedUpdate is { } failed ? $"Wersja {failed} się nie uruchomiła, więc wróciła {version}. Nic nie zginęło."
            : null;
        _program = StartArguments.IsInPlace(Environment.ProcessPath, AppContext.BaseDirectory, Path.GetTempPath())
            ? new ProgramUpdate(Environment.ProcessPath!, Path.Combine(Folder, "aktualizacja"))
            : null;
        _update = new UpdateViewModel(version, new ReleaseSource(_http), _program, _settings, _backups, _dialogs)
        {
            WaitForSending = WaitForSendingAsync,
            Install = InstallAsync,
        };

        ShowList();
        _ = _backupSchedule.RunAsync(_stop.Token);
        _ = Dispatcher.InvokeAsync(() => FinishStart(arguments.IsUpdated), DispatcherPriority.Background);
        _keepSending = _sending.StartAsync(_stop.Token);

        var waiting = _waiting!;
        _waiting = null;
        foreach (var start in waiting.Prepend(arguments).Where(start => !start.IsEmpty))
        {
            Accept(start);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stop.Cancel();
        _trayIcon?.Dispose();

        // Przerwana wysyłka zapisuje jeszcze, czy zgłoszenie mogło już powstać.
        SpinWait.SpinUntil(() => IsSendingOver, TimeSpan.FromSeconds(2));
        _http.Dispose();
        base.OnExit(e);
    }

    private bool IsSendingOver => _sender?.CurrentId is null && _keepSending.IsCompleted;

    /// <summary>Okno już widać: poprzednia wersja może się skończyć, a po zwykłym starcie znikają pliki po aktualizacji.</summary>
    private async void FinishStart(bool isUpdated)
    {
        if (_program is { } program)
        {
            await Task.Run(isUpdated ? program.Confirm : program.CleanUp);
        }

        _isUnconfirmed = false;
        await _update!.RunAsync(_stop.Token);
    }

    private async Task WaitForSendingAsync(CancellationToken cancellationToken)
    {
        while (_sender!.CurrentId is not null)
        {
            await Task.Delay(200, cancellationToken);
        }
    }

    /// <summary>Zamyka okna, podmienia plik programu, oddaje folder danych i uruchamia nową wersję.</summary>
    /// <returns>Fałsz, gdy osoba wolała zostać.</returns>
    /// <exception cref="UpdateException">Pliku nie udało się podmienić; okno jest znowu otwarte.</exception>
    private async Task<bool> InstallAsync(ProgramUpdate program, Version version)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (!await CloseWindowsAsync())
        {
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            return false;
        }

        // Kliknięta ikona otworzyłaby okno w programie, który się właśnie kończy.
        _trayIcon!.Hide();
        var updating = new UpdatingWindow();
        updating.Show();
        try
        {
            await Task.Run(program.Swap);
        }
        catch (UpdateException)
        {
            updating.Finish();
            ShowList();
            _tray!.Restore();
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            throw;
        }

        await _stop.CancelAsync();
        _trayIcon.Dispose();
        for (var clock = Stopwatch.StartNew(); !IsSendingOver && clock.Elapsed < TimeSpan.FromSeconds(30);)
        {
            await Task.Delay(50);
        }

        _folderLock!.Dispose();
        var problem = await Task.Run(() => program.StartAsync(version));
        updating.Finish();
        if (problem is not null)
        {
            MessageBox.Show(problem, "FixSpark", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        Shutdown();
        return true;
    }

    private void ShowList()
    {
        var place = _place;
        var list = new IssueListViewModel(
            _settings!, new GitHubIssues(_gitHub!, () => _settings!.Current), new IssueCache(Folder), _watch!, _sending!,
            new WpfClipboardFiles(), new WpfClipboardText(), _dialogs!, Thumbnails.Picture)
        {
            Notice = _updateNote is null || place.Notice is null ? _updateNote ?? place.Notice : $"{_updateNote}\n{place.Notice}",
            NoticeHidden = () => DataFolder.HideNotice(place),
            NewVersion = _update,
        };
        _updateNote = null;
        _list = list;
        ShowBackupProblem();
        _place = _place with { Notice = null };
        var window = new MainWindow(list, _tray!);
        _tray!.Window = window;
        var notifications = _notifications = new NotificationsViewModel(list, _settings!, new ScreenState(), _dialogs!);
        notifications.ListRequested += () =>
        {
            RestoreList();
            window.FocusList();
        };
        NotificationWindow.Follow(notifications);
        window.Closed += (_, _) =>
        {
            _tray.Window = null;
            notifications.Dispose();
            _notifications = null;
        };
        window.Show();
    }

    /// <summary>Pokazuje okno główne: schowane, zminimalizowane albo od nowa, gdy zostało zamknięte przy otwartym zgłoszeniu.</summary>
    private void RestoreList()
    {
        var isBlocked = ComponentDispatcher.IsThreadModal;
        if (_tray!.Window is not null)
        {
            _tray.Restore();
        }
        else if (!isBlocked)
        {
            ShowList();
        }

        if (isBlocked && OpenWindows.LastOrDefault(window => window.IsVisible) is { } top)
        {
            SingleInstance.BringToFront(top); // Najpierw trzeba odpowiedzieć na to, co jest nad listą.
        }
    }

    /// <summary>„Nowe zgłoszenie” w menu ikony. Pod otwartym pytaniem albo Ustawieniami nie dałoby się go wypełnić, więc czeka.</summary>
    private void ShowReportWhenFree()
    {
        if (!ComponentDispatcher.IsThreadModal)
        {
            ShowReport();
            return;
        }

        RestoreList();
        if (!_wantsReport)
        {
            _wantsReport = true;
            _dialogs!.Ask("Najpierw zamknij otwarte okno", "Nowe zgłoszenie otworzy się, gdy zamkniesz okno, w którym teraz pracujesz.", "Dobrze");
        }
    }

    /// <summary>Zamknęło się okno, które wyłączało pozostałe.</summary>
    private void OnDialogClosed()
    {
        if (ComponentDispatcher.IsThreadModal)
        {
            return; // Otworzyło się już następne.
        }

        if (_wantsReport)
        {
            _wantsReport = false;
            if (!_tray!.IsQuitting && OpenWindows.Any())
            {
                ShowReport();
            }
        }

        PauseNotifications();
    }

    /// <summary>Karta nie zasłania okna z pytaniem ani zgłoszenia, które osoba właśnie pisze.</summary>
    private void PauseNotifications() => _notifications?.Pause(ComponentDispatcher.IsThreadModal || _report is { IsActive: true });

    private void ShowBackupProblem() => _list!.BackupProblem = _backupSchedule!.Problem;

    private ContextMenu TrayMenu()
    {
        var menu = new ContextMenu();
        TextOptions.SetTextFormattingMode(menu, TextFormattingMode.Display);
        Add("_Pokaż FixSpark", RestoreList);
        Add("_Nowe zgłoszenie", ShowReportWhenFree);
        menu.Items.Add(new Separator());
        Add("_Zakończ", Quit);
        return menu;

        void Add(string name, Action action)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    private async void Quit() => await CloseWindowsAsync();

    /// <summary>„Zakończ”: zamyka okna od najnowszego. Każde pyta o niewysłane i niezapisane jak zwykle, a „zostań” przerywa całość.</summary>
    /// <returns>Czy wszystkie są zamknięte.</returns>
    private async Task<bool> CloseWindowsAsync()
    {
        if (_tray!.IsQuitting)
        {
            return false;
        }

        _tray.IsQuitting = true;
        try
        {
            foreach (var window in OpenWindows.Reverse().ToList())
            {
                if (window is MainWindow { IsHidden: true, AsksBeforeClosing: true })
                {
                    _tray.Restore();
                }

                // Nad tym oknem jest pytanie systemu, np. wybór pliku.
                var isBlocked = window.IsVisible && !IsWindowEnabled(new WindowInteropHelper(window).Handle);
                if (!isBlocked)
                {
                    window.Close();
                }

                while (window is MainWindow { IsClosing: true } or ReportWindow { IsClosing: true } && IsOpen(window))
                {
                    await Task.Delay(50);
                }

                await Dispatcher.Yield(DispatcherPriority.Background);
                if (IsOpen(window))
                {
                    SingleInstance.BringToFront(window);
                    return false;
                }
            }

            return !OpenWindows.Any();
        }
        finally
        {
            _tray.IsQuitting = false;
        }

        bool IsOpen(Window window) => OpenWindows.Contains(window);
    }

    /// <summary>Otwiera okno zgłoszenia albo pokazuje już otwarte, bo szkic jest jeden.</summary>
    private void ShowReport()
    {
        if (_report is not null)
        {
            SingleInstance.BringToFront(_report);
            return;
        }

        _reportContent = new ReportViewModel(_settings!, _queue!, _sending!, _gitHub!, new WpfClipboardFiles(), _dialogs!, Thumbnails.Create);
        _report = new ReportWindow(_reportContent);
        _report.Closed += (_, _) =>
        {
            (_report, _reportContent) = (null, null);
            PauseNotifications();
        };
        _report.Activated += (_, _) => PauseNotifications();
        _report.Deactivated += (_, _) => PauseNotifications();
        _report.Show();
    }

    /// <summary>Następne uruchomienie: pokazuje otwarte okno, a z danymi także zgłoszenie.</summary>
    /// <exception cref="InvalidOperationException">Program się kończy; bez potwierdzenia tamto uruchomienie samo zajmie folder.</exception>
    private void Accept(StartArguments start)
    {
        if (_waiting is null && _starts.IsEmpty && !OpenWindows.Any())
        {
            throw new InvalidOperationException("FixSpark właśnie się zamyka.");
        }

        if (_waiting is not null)
        {
            _waiting.Add(start);
            return;
        }

        var isBlocked = ComponentDispatcher.IsThreadModal;
        if (isBlocked || _tray!.Window is { IsHidden: true })
        {
            RestoreList();
        }

        // Lista mogła zostać zamknięta, gdy okno zgłoszenia było jeszcze otwarte.
        var top = OpenWindows.LastOrDefault(window => window.IsVisible);
        if (!isBlocked && start.IsEmpty && top is null or ReportWindow && !OpenWindows.OfType<MainWindow>().Any())
        {
            ShowList();
        }
        else if (top is not null)
        {
            SingleInstance.BringToFront(top);
        }

        if (!start.IsEmpty)
        {
            Receive(start);
        }
    }

    private async void Receive(StartArguments start)
    {
        // Zamknięcie ostatniego okna nie może teraz zakończyć programu, bo potwierdzone dane by przepadły.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            await _starts.AddAsync(async () =>
            {
                var data = await Task.Run(() => start.Read(Path.GetTempPath()));
                do
                {
                    // Bez programów lista zgłoszeń sama otwiera Ustawienia, a zgłoszenie nie ma dokąd iść.
                    await _dialogs!.WaitForSettingsAsync(atLeastOnce: _settings!.Current.Programs.Count == 0);
                    ShowReport();
                }
                while (!await _reportContent!.ReceiveAsync(data));
                await Task.Run(data.DeleteFile);
            });
        }
        finally
        {
            if (_starts.IsEmpty)
            {
                ShutdownMode = ShutdownMode.OnLastWindowClose;
                if (!OpenWindows.Any())
                {
                    Shutdown();
                }
            }
        }
    }

    /// <summary>Zajmuje folder z ustawieniami i kolejką.</summary>
    /// <returns>Fałsz, gdy ten program ma się zakończyć, zwykle dlatego, że przekazał dane już otwartemu.</returns>
    private bool TakeFolder(StartArguments arguments)
    {
        while (true)
        {
            try
            {
                if (!FindFolder())
                {
                    return false;
                }

                if (SingleInstance.TryStart(Folder, arguments, out _folderLock))
                {
                    return _folderLock is not null;
                }

                if (!Retry(
                    "FixSpark już działa, ale nie odpowiada",
                    "Poczekaj chwilę i spróbuj jeszcze raz. Jeśli to nie pomoże, zakończ FixSpark w Menedżerze zadań (Ctrl+Shift+Esc). Mógł też zostać uruchomiony jako administrator albo w innej sesji Windows.\n\nDrugi FixSpark się nie uruchomi, żeby zgłoszenia nie wyszły dwa razy."))
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!Retry("Nie da się użyć folderu FixSparka", ex.Message))
                {
                    return false;
                }
            }
        }
    }

    /// <summary>Zapisuje miejsce programu dopiero, gdy ta kopia ma programy albo żadna inna nie ma danych.</summary>
    private void RememberPlace()
    {
        SingleInstance.RememberPlace(_settings!.Current.Programs.Count > 0);
        if (_settings.Current.Programs.Count > 0)
        {
            _settings.Changed -= RememberPlace;
        }
    }

    /// <summary>Folder „dane” obok programu; przy pierwszym uruchomieniu nowej wersji trafiają tam dane ze starego, a dane innej kopii po pytaniu.</summary>
    /// <returns>Fałsz = osoba zrezygnowała.</returns>
    /// <exception cref="IOException">Danych nie da się teraz przenieść.</exception>
    private bool FindFolder()
    {
        var temporary = Path.GetTempPath();
        if (!StartArguments.IsInPlace(Environment.ProcessPath, AppContext.BaseDirectory, temporary))
        {
            _place = new(OldFolder, StartArguments.IsInside(temporary, Environment.ProcessPath ?? "")
                ? "FixSpark działa prosto z archiwum zip albo z folderu tymczasowego. Wypakuj go do zwykłego folderu, żeby dane były obok programu."
                : null);
            return true;
        }

        var choice = DataChoice.None;
        for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(100))
        {
            _place = DataFolder.Choose(Path.GetDirectoryName(Environment.ProcessPath)!, OldFolder, Elevation.IsElevated, SingleInstance.RememberedPlace(), choice);
            if (_place.Path is not null)
            {
                return true;
            }

            if (_place.Found is { } found)
            {
                choice = AskAtStart(
                    "Przenieść ustawienia?",
                    $"Znaleziono ustawienia FixSparka w „{found}”. Są tam Twoje programy, tokeny i czekające zgłoszenia.\n\nPo przeniesieniu poprzedni folder zostanie jako zapas.",
                    main: 0,
                    "Przenieś tutaj", "Zacznij od nowa", "Zamknij") switch
                {
                    0 => DataChoice.Move,
                    1 => DataChoice.Fresh,
                    _ => DataChoice.None,
                };
                if (choice == DataChoice.None)
                {
                    return false;
                }

                clock.Restart();
                continue;
            }

            if ((_place.Notice is not null || clock.Elapsed > TimeSpan.FromSeconds(10))
                && !Retry("Nie można jeszcze zacząć", _place.Notice ?? "Drugi FixSpark właśnie przenosi dane. Poczekaj chwilę i spróbuj ponownie."))
            {
                return false;
            }
        }
    }

    /// <summary>Gdy plik ustawień jest zajęty, pyta o ponowną próbę, bo puste ustawienia zastąpiłyby dobre.</summary>
    private bool LoadSettings()
    {
        while (true)
        {
            try
            {
                _settings = new AppSettings(new ConfigStore(Folder, new DpapiSecretBox()));
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!Retry("Nie da się otworzyć ustawień", $"{ex.Message}\n\nZamknij program, który używa tego pliku, i spróbuj jeszcze raz."))
                {
                    return false;
                }
            }
        }
    }

    private bool Retry(string title, string text) => AskAtStart(title, text, main: 1, "Spróbuj ponownie", "Zamknij") == 0;

    /// <summary>Pytanie, zanim jest jakiekolwiek okno programu.</summary>
    /// <param name="main">Przycisk, który wybiera Enter. Esc wybiera ostatni.</param>
    private int AskAtStart(string title, string text, int main, params string[] buttons)
    {
        var question = new MessageWindow(title, text, buttons, main: main)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };

        // Zamknięcie jedynego okna nie może tu zakończyć programu.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        question.ShowDialog();
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        return question.Answer;
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (_isUnconfirmed)
        {
            Shutdown(1); // Poprzednia wersja czeka i zaraz wróci.
            return;
        }

        var text = SecretRedactor.Text(e.Exception.Message);
        MessageBox.Show(
            $"Wystąpił nieoczekiwany błąd: {text}\n\nTreść nowego zgłoszenia zapisuje się w szkicu. Niewysłana odpowiedź i niezapisane zmiany w Ustawieniach nie mają szkicu, więc najpierw je wyślij albo zapisz. Jeśli okno nie działa, uruchom FixSpark ponownie.",
            "FixSpark",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        if (!OpenWindows.Any())
        {
            Shutdown(1);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(nint window);
}
