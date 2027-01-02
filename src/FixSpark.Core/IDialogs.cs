namespace FixSpark.Core;

/// <summary>Okna, o które prosi logika programu. Wszystkie metody działają w wątku okna.</summary>
public interface IDialogs
{
    /// <summary>Pyta osobę. Każdy przycisk mówi, co zrobi.</summary>
    /// <returns>Numer przycisku od zera albo -1, gdy osoba zamknęła pytanie. Ostatni przycisk to zawsze rezygnacja.</returns>
    int Ask(string title, string text, params string[] buttons);

    /// <summary>Osoba może wybrać komentarz bez nadpisywania. Null oznacza rezygnację.</summary>
    bool? ProposeInstead();

    /// <summary>Okno i pole tekstowe, w którym osoba teraz jest; null, gdy pracuje w innym programie.</summary>
    object? Place { get; }

    /// <summary>Wybór plików do zgłoszenia; pusta lista = rezygnacja.</summary>
    IReadOnlyList<string> PickFiles();

    /// <param name="filter">Filtr w postaci „Opis|*.exe”.</param>
    /// <returns>Null = rezygnacja.</returns>
    string? PickFile(string title, string filter);

    /// <summary>Gdzie zapisać zgłoszenie; null = rezygnacja.</summary>
    string? PickSaveFile(string fileName);

    void ShowPreview(ReportPreview preview);

    void ShowSettings();

    /// <summary>Okno z listą repozytoriów; wraca po zamknięciu.</summary>
    void ShowAddRepositories(AddRepositoriesViewModel repositories);

    /// <summary>Otwiera okno nowego zgłoszenia albo pokazuje już otwarte.</summary>
    void ShowReport();

    /// <summary>Okno „Prompt AI”; wraca po zamknięciu.</summary>
    void ShowAiPrompt(AiPromptViewModel prompt);

    /// <summary>Okno „Edytuj zgłoszenie”; wraca po zamknięciu.</summary>
    void ShowEditIssue(EditIssueViewModel edit);

    /// <param name="start">Folder, od którego zaczyna się wybór.</param>
    /// <returns>Null = rezygnacja.</returns>
    string? PickFolder(string title, string start);

    /// <summary>Pokazuje folder w Eksploratorze.</summary>
    void OpenFolder(string path);

    /// <summary>Okno „Przywróć z kopii”; wraca po zamknięciu.</summary>
    void ShowRestore(RestoreViewModel restore);

    /// <summary>Otwiera stronę w przeglądarce.</summary>
    void OpenAddress(string url);
}
