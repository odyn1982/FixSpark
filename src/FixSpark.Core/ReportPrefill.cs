namespace FixSpark.Core;

/// <summary>Dane zgłoszenia przygotowane przez inny program. Puste pola zostają do wypełnienia.</summary>
/// <param name="Program">Nazwa programu z listy; wielkość liter nie ma znaczenia.</param>
/// <param name="Context">Dane z programu, np. numer i wyliczenie. Osoba widzi je w podglądzie i może je usunąć.</param>
public sealed record ReportPrefill(
    string? Program,
    ReportKind? Kind,
    string? Area,
    string? Service,
    string? Title,
    string? Context,
    string? ProgramVersion);
