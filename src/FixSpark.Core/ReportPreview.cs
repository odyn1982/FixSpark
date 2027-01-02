namespace FixSpark.Core;

/// <summary>Plik tekstowy, który program dołącza sam.</summary>
public sealed record PreviewText(string Name, string Text)
{
    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => Name;
}

/// <summary>Wszystko, co opuści komputer po „Wyślij zgłoszenie”.</summary>
/// <param name="Target">Repozytorium na zgłoszenia.</param>
/// <param name="Files">Dokąd idą zdjęcia i pliki; null, gdy ich nie ma.</param>
/// <param name="PublicWarning">Co zobaczy każdy; null, gdy nic.</param>
/// <param name="PublicNote">To samo w jednym wierszu.</param>
/// <param name="Attachments">Zdjęcia i pliki dodane przez osobę, z rozmiarem.</param>
public sealed record ReportPreview(
    string Target,
    string? Files,
    string? PublicWarning,
    string? PublicNote,
    string Title,
    string Kind,
    string Labels,
    string Body,
    IReadOnlyList<PreviewText> Texts,
    IReadOnlyList<string> Attachments)
{
    /// <summary>Stoi w treści zamiast adresów plików, bo te powstają dopiero przy wysyłce.</summary>
    private const string Address = "adres-po-wysłaniu";

    internal static ReportPreview Create(AppConfig config, ProgramProfile? program, Report report, IReadOnlyList<AttachmentSource> files, PublicPart repositories, PublicPart unknown)
    {
        var repository = Repository(program?.IssuesRepository);
        var prepared = AttachmentFiles.Prepare(report, files);
        var filesRepository = program?.SeparateFiles == true ? Repository(program.FilesRepository) : repository;
        var ownBranch = string.Equals(filesRepository, repository, StringComparison.OrdinalIgnoreCase)
            || config.Programs.Any(other => ReportSender.IsRepository(other, filesRepository));
        return new ReportPreview(
            repository,
            prepared.Count == 0 ? null : filesRepository + (ownBranch ? $", gałąź „{ReportSender.FilesBranch}”" : ""),
            PublicParts.Warning(SendingViewModel.PublicPartOf(report, repositories), unknown, report, filesRepository),
            PublicParts.Note(SendingViewModel.PublicPartOf(report, repositories)),
            ReportText.Title(report),
            report.Kind == ReportKind.Bug
                ? "Błąd (typ „Bug”, a gdy repozytorium nie ma typów, etykieta „bug”)"
                : "Pomysł (typ „Feature”, a gdy repozytorium nie ma typów, etykieta „enhancement”)",
            string.Join(", ", ReportText.Labels(report, ReportSender.IsShared(config, repository), kindAsLabel: false)),
            ReportText.Body(report, [.. prepared.Select(file => new SentAttachment(file.FileName, Address, file.IsImage))]),
            [.. ReportText.TextFiles(report).Select(text => new PreviewText(text.FileName, text.Text))],
            [.. report.Attachments.Zip(prepared, (attachment, file) => $"{file.FileName} ({FileSize.Text(attachment.Size)})")]);
    }

    private static string Repository(string? text) => ProgramProfile.ParseRepository(text) ?? "(brak repozytorium)";
}
