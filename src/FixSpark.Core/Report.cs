namespace FixSpark.Core;

/// <summary>Rodzaj zgłoszenia.</summary>
public enum ReportKind
{
    Bug,
    Idea,
}

/// <summary>Załącznik zgłoszenia: nazwa, rozmiar w bajtach i czy jest zdjęciem.</summary>
public sealed record ReportAttachment(string FileName, long Size, bool IsImage)
{
    public string? Sha256 { get; init; }
    public string? CopyOf { get; init; }
}

/// <summary>Załącznik, który jest już w repozytorium. <paramref name="Url"/> trafia do treści bez zmian.</summary>
public sealed record SentAttachment(string FileName, string Url, bool IsImage)
{
    public string? Sha256 { get; init; }
}

/// <summary>Jedno zgłoszenie, dokładnie tak, jak wpisała je osoba.</summary>
/// <param name="Id">Litery, cyfry i myślniki, najwyżej 64 znaki. To także nazwa folderu w kolejce.</param>
/// <param name="PublicAllowed">Co osoba zgodziła się wysłać do publicznego repozytorium.</param>
/// <param name="Context">Dane z innego programu, np. numer oferty i wyliczenie.</param>
/// <param name="Log">Ostatnie wiersze dziennika programu.</param>
public sealed record Report(
    string Id,
    string ProgramId,
    string ProgramName,
    ReportKind Kind,
    string Area,
    string? Service,
    string? AiModel,
    string Title,
    string Description,
    IReadOnlyList<string> Links,
    string Person,
    string Computer,
    string? ProgramVersion,
    string Windows,
    DateTimeOffset CreatedAt,
    PublicPart PublicAllowed,
    string? Context,
    string? Log,
    IReadOnlyList<ReportAttachment> Attachments)
{
    public bool CopiesAllowed { get; init; }
}
