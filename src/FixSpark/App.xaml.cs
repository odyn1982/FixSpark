using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Składa program: jedne ustawienia, jedna kolejka, jeden klient HTTP i jedna wysyłka dla wszystkich okien.</summary>
public partial class App : Application
{
    private static readonly string Folder =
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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        // Bez tego okna używają dat i liczb po angielsku.
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("pl-PL")));

        WheelForwarding.Register();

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

        var issues = new GitHubIssues(_gitHub, () => _settings!.Current);
        new MainWindow(new IssueListViewModel(
            _settings!, issues, new IssueCache(Folder), _sending, new WpfClipboardFiles(), new WpfClipboardText(), _dialogs, Thumbnails.Picture)).Show();
        _keepSending = _sending.StartAsync(_stop.Token);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stop.Cancel();

        // Przerwana wysyłka zapisuje jeszcze, czy zgłoszenie mogło już powstać.
        SpinWait.SpinUntil(() => _sender?.CurrentId is null && _keepSending.IsCompleted, TimeSpan.FromSeconds(2));
        _http.Dispose();
        base.OnExit(e);
    }

    /// <summary>Otwiera okno zgłoszenia albo pokazuje już otwarte, bo szkic jest jeden.</summary>
    private void ShowReport()
    {
        if (_report is not null)
        {
            if (_report.WindowState == WindowState.Minimized)
            {
                _report.WindowState = WindowState.Normal;
            }

            _report.Activate();

            // Samo Activate czasem zostawia okno pod spodem.
            _report.Topmost = true;
            _report.Topmost = false;
            return;
        }

        var report = new ReportViewModel(_settings!, _queue!, _sending!, _gitHub!, new WpfClipboardFiles(), _dialogs!, Thumbnails.Create);
        _report = new ReportWindow(report);
        _report.Closed += (_, _) => _report = null;
        _report.Show();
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
                var question = new MessageWindow(
                    "Nie da się otworzyć ustawień",
                    $"{ex.Message}\n\nZamknij program, który używa tego pliku, i spróbuj jeszcze raz.",
                    ["Spróbuj ponownie", "Zamknij FixSpark"])
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                };

                // Zamknięcie jedynego okna nie może tu zakończyć programu.
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                question.ShowDialog();
                ShutdownMode = ShutdownMode.OnLastWindowClose;
                if (question.Answer != 0)
                {
                    return false;
                }
            }
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        var text = SecretRedactor.Text(e.Exception.Message);
        MessageBox.Show(
            $"Wystąpił nieoczekiwany błąd: {text}\n\nWpisana treść zapisuje się w szkicu. Jeśli okno nie działa, uruchom FixSpark ponownie.",
            "FixSpark",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        if (Windows.Count == 0)
        {
            Shutdown();
        }
    }
}
