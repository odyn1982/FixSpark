using System.Diagnostics;
using System.Windows;
using System.Windows.Markup;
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
    private GitHubClient? _gitHub;
    private WpfDialogs? _dialogs;
    private ReportWindow? _report;
    private ReportViewModel? _reportContent;

    private DataPlace _place = new(null, null);

    // Trzyma folder do końca procesu: wysyłka może się kończyć jeszcze po zamknięciu okien.
    private IDisposable? _folderLock;

    // Uruchomienia, które przyszły, zanim powstało okno; null, gdy okno już jest.
    private List<StartArguments>? _waiting = [];

    // Potwierdzone uruchomienia, których danych nie ma jeszcze w oknie.
    private readonly TaskLine _starts = new();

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
        if (!TakeFolder(arguments))
        {
            Shutdown();
            return;
        }

        SingleInstance.RememberPlace();
        _ = StartChannel.ListenAsync(SingleInstance.ChannelName(Folder), (next, token) => Dispatcher.InvokeAsync(() => Accept(next), DispatcherPriority.Normal, token).Task, _stop.Token);
        if (!LoadSettings())
        {
            Shutdown();
            return;
        }

        _gitHub = new GitHubClient(_http);
        _dialogs = new WpfDialogs(() => new SettingsViewModel(_settings!, _queue!, _gitHub, _dialogs!), ShowReport);
        _queue = new ReportQueue(Folder);
        _sender = new ReportSender(_http, _queue, () => _settings!.Current, gitHub: _gitHub);
        _sending = new SendingViewModel(_queue, _sender, _dialogs, action => Dispatcher.BeginInvoke(action));

        ShowList();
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

        // Przerwana wysyłka zapisuje jeszcze, czy zgłoszenie mogło już powstać.
        SpinWait.SpinUntil(() => _sender?.CurrentId is null && _keepSending.IsCompleted, TimeSpan.FromSeconds(2));
        _http.Dispose();
        base.OnExit(e);
    }

    private void ShowList()
    {
        var list = new IssueListViewModel(
            _settings!, new GitHubIssues(_gitHub!, () => _settings!.Current), new IssueCache(Folder), _sending!,
            new WpfClipboardFiles(), new WpfClipboardText(), _dialogs!, Thumbnails.Picture)
        {
            Notice = _place.Notice,
        };
        _place = _place with { Notice = null };
        new MainWindow(list).Show();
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
        _report.Closed += (_, _) => (_report, _reportContent) = (null, null);
        _report.Show();
    }

    /// <summary>Następne uruchomienie: pokazuje otwarte okno, a z danymi także zgłoszenie.</summary>
    /// <exception cref="InvalidOperationException">Program się kończy; bez potwierdzenia tamto uruchomienie samo zajmie folder.</exception>
    private void Accept(StartArguments start)
    {
        if (_waiting is null && _starts.IsEmpty && Windows.Count == 0)
        {
            throw new InvalidOperationException("FixSpark właśnie się zamyka.");
        }

        if (_waiting is not null)
        {
            _waiting.Add(start);
            return;
        }

        // Lista mogła zostać zamknięta, gdy okno zgłoszenia było jeszcze otwarte.
        var top = Windows.OfType<Window>().LastOrDefault(window => window.IsVisible);
        if (start.IsEmpty && top is null or ReportWindow && !Windows.OfType<MainWindow>().Any())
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
                if (Windows.Count == 0)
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

    /// <summary>Folder „dane” obok programu; przy pierwszym uruchomieniu nowej wersji trafiają tam dane ze starego.</summary>
    /// <returns>Fałsz = osoba zrezygnowała.</returns>
    /// <exception cref="IOException">Danych nie da się teraz przenieść.</exception>
    private bool FindFolder()
    {
        var temporary = Path.GetTempPath();
        if (!StartArguments.IsPublished(Environment.ProcessPath, temporary))
        {
            _place = new(OldFolder, StartArguments.IsInside(temporary, Environment.ProcessPath ?? "")
                ? "FixSpark działa prosto z archiwum zip albo z folderu tymczasowego. Wypakuj go do zwykłego folderu, żeby dane były obok programu."
                : null);
            return true;
        }

        for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(100))
        {
            _place = DataFolder.Choose(Path.GetDirectoryName(Environment.ProcessPath)!, OldFolder);
            if (_place.Path is not null)
            {
                return true;
            }

            if ((_place.Notice is not null || clock.Elapsed > TimeSpan.FromSeconds(10))
                && !Retry("FixSpark nie może jeszcze zacząć", _place.Notice ?? "Drugi FixSpark właśnie przenosi dane. Poczekaj chwilę i spróbuj ponownie."))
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

    /// <summary>Pytanie, zanim jest jakiekolwiek okno programu.</summary>
    private bool Retry(string title, string text)
    {
        var question = new MessageWindow(title, text, ["Spróbuj ponownie", "Zamknij"])
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };

        // Zamknięcie jedynego okna nie może tu zakończyć programu.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        question.ShowDialog();
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        return question.Answer == 0;
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        var text = SecretRedactor.Text(e.Exception.Message);
        MessageBox.Show(
            $"Wystąpił nieoczekiwany błąd: {text}\n\nTreść nowego zgłoszenia zapisuje się w szkicu. Niewysłana odpowiedź i niezapisane zmiany w Ustawieniach nie mają szkicu, więc najpierw je wyślij albo zapisz. Jeśli okno nie działa, uruchom FixSpark ponownie.",
            "FixSpark",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        if (Windows.Count == 0)
        {
            Shutdown();
        }
    }
}
