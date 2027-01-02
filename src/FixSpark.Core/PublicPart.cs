using System.Text.Json;
using System.Text.Json.Serialization;

namespace FixSpark.Core;

/// <summary>Co z tego, co wychodzi, trafia do publicznego repozytorium. Także: na co osoba się zgodziła.</summary>
[Flags]
public enum PublicPart
{
    None = 0,

    /// <summary>Tylko treść, bo pliki idą do osobnego, prywatnego repozytorium.</summary>
    Issues = 1,

    /// <summary>Tylko zdjęcia i pliki.</summary>
    Files = 2,

    /// <summary>Treść i pliki.</summary>
    All = Issues | Files,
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

    /// <summary>Czy zgoda obejmuje wszystko, co jest teraz publiczne.</summary>
    public static bool Covers(this PublicPart allowed, PublicPart part) => (part & ~allowed) == PublicPart.None;

    /// <summary>Tytuł pytania o zgodę.</summary>
    public static string Heading(PublicPart part) => part switch
    {
        PublicPart.Issues => "Repozytorium na zgłoszenia jest publiczne",
        PublicPart.Files => "Repozytorium na pliki jest publiczne",
        _ => "Repozytorium jest publiczne",
    };

    /// <summary>Ostrzeżenie widoczne przed wysłaniem; null, gdy nic nie jest publiczne.</summary>
    /// <param name="unknown">Repozytorium, którego nie udało się sprawdzić, więc nie wolno nazwać go prywatnym.</param>
    public static string? Warning(PublicPart part, PublicPart unknown = PublicPart.None, Report? report = null, string? filesRepository = null)
    {
        var warning = WarningText(part, unknown);
        return report is not null && part.HasFlag(PublicPart.Files) && ReportText.Copies(report, filesRepository) is { } copies
            ? $"{warning} {copies}" : warning;
    }

    private static string? WarningText(PublicPart part, PublicPart unknown) => part switch
    {
        PublicPart.Issues => "Repozytorium na zgłoszenia jest publiczne. Treść zgłoszenia i dane z programu zobaczy każdy w internecie. " + FilesElsewhere(unknown) + ".",
        PublicPart.Files => "Repozytorium na pliki jest publiczne. Zdjęcia, pliki i dziennik zobaczy każdy w internecie. " + TextElsewhere(unknown),
        PublicPart.All => "Repozytorium jest publiczne. Zgłoszenie, zdjęcia, dziennik i dane z programu zobaczy każdy w internecie.",
        _ => null,
    };

    /// <summary>To samo w jednym krótkim wierszu.</summary>
    public static string? Note(PublicPart part) => part switch
    {
        PublicPart.None => null,
        PublicPart.Files => "Repozytorium na pliki publiczne: zdjęcia i pliki zobaczy każdy.",
        _ => "Repozytorium publiczne: zgłoszenie zobaczy każdy.",
    };

    /// <summary>Gdzie są pliki, gdy publiczne są tylko zgłoszenia. Bez kropki.</summary>
    public static string FilesElsewhere(PublicPart unknown) => unknown.HasFlag(PublicPart.Files)
        ? "Zdjęcia i pliki idą do osobnego repozytorium, a nie wiadomo, czy ono jest prywatne"
        : "Zdjęcia i pliki idą do osobnego, prywatnego repozytorium";

    /// <summary>Gdzie jest treść, gdy publiczne są tylko pliki.</summary>
    public static string TextElsewhere(PublicPart unknown) => unknown.HasFlag(PublicPart.Issues)
        ? "Nie wiadomo, czy repozytorium na zgłoszenia jest prywatne."
        : "Samo Issue jest w prywatnym repozytorium. Pliki mogą zawierać pełny opis, linki i dane z programu.";
}

/// <summary>Zapis zgody w kolejce. Starsza wersja miała tylko „tak” albo „nie”, a pytała wtedy o wszystko naraz.</summary>
internal sealed class PublicPartConverter : JsonConverter<PublicPart>
{
    public override PublicPart Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.True => PublicPart.All,
        JsonTokenType.False => PublicPart.None,

        // Czego nie da się odczytać, to nie zgoda; FixSpark zapyta jeszcze raz.
        JsonTokenType.String => Enum.TryParse<PublicPart>(reader.GetString(), out var part) && Enum.IsDefined(part) ? part : PublicPart.None,
        _ => throw new JsonException(),
    };

    public override void Write(Utf8JsonWriter writer, PublicPart value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
