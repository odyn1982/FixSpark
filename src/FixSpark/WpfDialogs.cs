using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FixSpark.Core;
using Microsoft.Win32;

namespace FixSpark;

/// <summary>Okna pytań, wyboru plików, podglądu i ustawień.</summary>
/// <param name="settings">Nowy ViewModel przy każdym otwarciu ustawień.</param>
/// <param name="showReport">Otwiera okno zgłoszenia albo pokazuje już otwarte.</param>
public sealed class WpfDialogs(Func<SettingsViewModel> settings, Action showReport) : IDialogs
{
    private readonly SettingsGate _settings = new();
    private Window? _settingsWindow;

    /// <summary>Kończy się, gdy Ustawienia są zamknięte.</summary>
    /// <param name="atLeastOnce">Ustawienia dopiero się otworzą, bo nie ma jeszcze programów.</param>
    public Task WaitForSettingsAsync(bool atLeastOnce) => _settings.WaitUntilClosedAsync(atLeastOnce);

    public int Ask(string title, string text, params string[] buttons)
    {
        var window = Owned(new MessageWindow(title, text, buttons));
        window.ShowDialog();
        return window.Answer;
    }
    public bool? ProposeInstead() => Ask("Jak zapisać zmiany?",
        "GitHub nie blokuje równoległych zmian. Zapis może nadpisać tekst zmieniony w ostatniej chwili. "
        + "Propozycja wysyła tylko tekst w komentarzu. Pozostałe pola zostaną bez zmian.",
        "Zapisz zmiany", "Zaproponuj w komentarzu", "Wróć do edycji") switch
    {
        0 => false,
        1 => true,
        _ => null,
    };

    public object? Place => (App.OpenWindows.FirstOrDefault(window => window.IsActive), Keyboard.FocusedElement as TextBoxBase);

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
        var isShown = _settings.Show(settings, content =>
        {
            _settingsWindow = Owned(new SettingsWindow(content));
            _settingsWindow.ShowDialog();
        });
        if (isShown)
        {
            _settingsWindow = null;
        }
        else if (_settingsWindow is { } open)
        {
            SingleInstance.BringToFront(open);
        }
    }

    public void ShowAddRepositories(AddRepositoriesViewModel repositories) => Owned(new AddRepositoriesWindow(repositories)).ShowDialog();

    public void ShowReport() => showReport();

    public void ShowAiPrompt(AiPromptViewModel prompt) => Owned(new AiPromptWindow(prompt)).ShowDialog();

    public void ShowEditIssue(EditIssueViewModel edit) => Owned(new EditIssueWindow(edit)).ShowDialog();

    public string? PickFolder(string title, string start)
    {
        var dialog = new OpenFolderDialog { Title = title, InitialDirectory = Directory.Exists(start) ? start : "" };
        return Show(dialog) ? dialog.FolderName : null;
    }

    public void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Owned(new MessageWindow("Nie udało się otworzyć folderu", "Skopiuj ścieżkę (Ctrl+C) i otwórz ją w Eksploratorze:", ["Zamknij"], path)).ShowDialog();
        }
    }

    public void ShowRestore(RestoreViewModel restore) => Owned(new RestoreWindow(restore)).ShowDialog();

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
        App.OpenWindows.FirstOrDefault(window => window.IsActive) ?? App.OpenWindows.LastOrDefault(window => window.IsVisible);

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
