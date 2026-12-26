namespace FixSpark.Core;

/// <summary>Co z tego, co wychodzi, trafia do publicznego repozytorium.</summary>
public enum PublicPart
{
    None,

    /// <summary>Tylko treść, bo pliki idą do osobnego, prywatnego repozytorium.</summary>
    Issues,

    /// <summary>Tylko zdjęcia i pliki.</summary>
    Files,

    /// <summary>Treść i pliki.</summary>
    All,
}

/// <summary>Zdania o publicznych repozytoriach, wspólne dla okien i pytań.</summary>
internal static class PublicParts
{
    /// <param name="files">Repozytorium na pliki; null, gdy jest to samo albo plików nie ma.</param>
    public static PublicPart Of(bool issues, bool? files) => (issues, files ?? issues) switch
    {
        (true, true) => PublicPart.All,
        (true, false) => PublicPart.Issues,
        (false, true) => PublicPart.Files,
        _ => PublicPart.None,
    };

    /// <summary>Tytuł pytania o zgodę.</summary>
    public static string Heading(PublicPart part) => part switch
    {
        PublicPart.Issues => "Repozytorium na zgłoszenia jest publiczne",
        PublicPart.Files => "Repozytorium na pliki jest publiczne",
        _ => "Repozytorium jest publiczne",
    };

    /// <summary>Ostrzeżenie widoczne przed wysłaniem; null, gdy nic nie jest publiczne.</summary>
    public static string? Warning(PublicPart part) => part switch
    {
        PublicPart.Issues => "Repozytorium na zgłoszenia jest publiczne. Treść zgłoszenia i dane z programu zobaczy każdy w internecie. Zdjęcia i pliki idą do osobnego, prywatnego repozytorium.",
        PublicPart.Files => "Repozytorium na pliki jest publiczne. Zdjęcia, pliki i dziennik zobaczy każdy w internecie. Treść zgłoszenia zostaje w prywatnym repozytorium.",
        PublicPart.All => "Repozytorium jest publiczne. Zgłoszenie, zdjęcia, dziennik i dane z programu zobaczy każdy w internecie.",
        _ => null,
    };
}
