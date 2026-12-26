using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using FixSpark.Core;
using Microsoft.Win32;

namespace FixSpark;

/// <summary>Okna pytań, wyboru plików, podglądu i ustawień.</summary>
/// <param name="settings">Nowy ViewModel przy każdym otwarciu ustawień.</param>
/// <param name="showReport">Otwiera okno zgłoszenia albo pokazuje już otwarte.</param>
public sealed class WpfDialogs(Func<SettingsViewModel> settings, Action showReport) : IDialogs
{
    // Dwa okna Ustawień: ostatni zapis skasowałby programy i tokeny z pierwszego.
    private readonly SingleDialog _settings = new();
    private readonly TaskCompletionSource _firstClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Window? _settingsWindow;

    /// <summary>Kończy się, gdy Ustawienia są zamknięte.</summary>
    /// <param name="atLeastOnce">Ustawienia dopiero się otworzą, bo nie ma jeszcze programów.</param>
    public async Task WaitForSettingsAsync(bool atLeastOnce)
    {
        if (atLeastOnce)
        {
            await _firstClosed.Task;
        }

        while (!_settings.Closed.IsCompleted)
        {
            await _settings.Closed;
        }
    }

    public int Ask(string title, string text, params string[] buttons)
    {
        var window = Owned(new MessageWindow(title, text, buttons));
        window.ShowDialog();
        return window.Answer;
    }

    public IReadOnlyList<string> PickFiles()
    {
        var dialog = new OpenFileDialog { Title = "Dodaj zdjęcia i pliki", Multiselect = true, Filter = "Wszystkie pliki|*.*" };
        return Show(dialog) ? dialog.FileNames : [];
    }

    public string? PickFile(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter };
        return Show(dialog) ? dialog.FileName : null;
    }

    public string? PickSaveFile(string fileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Zapisz zgłoszenie do pliku",
            FileName = fileName,
            DefaultExt = ".zip",
            Filter = "Archiwum zip|*.zip",
        };
        return Show(dialog) ? dialog.FileName : null;
    }

    public void ShowPreview(ReportPreview preview) => Owned(new PreviewWindow { DataContext = preview }).ShowDialog();

    public void ShowSettings()
    {
        var isShown = _settings.Show(() =>
        {
            _settingsWindow = Owned(new SettingsWindow(settings()));
            _settingsWindow.ShowDialog();
        });
        if (isShown)
        {
            _settingsWindow = null;
            _firstClosed.TrySetResult();
        }
        else if (_settingsWindow is { } open)
        {
            SingleInstance.BringToFront(open);
        }
    }

    public void ShowAddRepositories(AddRepositoriesViewModel repositories) => Owned(new AddRepositoriesWindow(repositories)).ShowDialog();

    public void ShowReport() => showReport();

    public void ShowAiPrompt(AiPromptViewModel prompt) => Owned(new AiPromptWindow(prompt)).ShowDialog();

    public void OpenAddress(string url)
    {
        if (ReportText.Address(url) is not { } address)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Owned(new MessageWindow("Nie udało się otworzyć strony", "Skopiuj adres (Ctrl+C) i otwórz go w przeglądarce:", ["Zamknij"], address)).ShowDialog();
        }
    }

    private static Window? Active =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
        ?? Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.IsVisible);

    private static bool Show(CommonDialog dialog) => (Active is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true;

    private static T Owned<T>(T window)
        where T : Window
    {
        if (Active is { } owner)
        {
            window.Owner = owner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return window;
    }
}
