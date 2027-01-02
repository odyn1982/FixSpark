using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FixSpark.Core;

/// <summary>Zapis zgłoszenia do jednego pliku zip. Działa bez internetu i bez tokenu.</summary>
public static class ReportFile
{
    /// <summary>Proponowana nazwa: program, tytuł i data.</summary>
    public static string DefaultName(Report report)
    {
        var program = Part(ReportText.OneLine(SecretRedactor.Text(report.ProgramName)), 30, "FixSpark");
        var title = Part(ReportText.Title(report), 60, "zgłoszenie");
        var date = report.CreatedAt.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture);
        return $"{program} - {title} - {date}.zip";

        static string Part(string text, int length, string empty) =>
            AttachmentFiles.Clean(ReportText.Cut(text, length)) is { Length: > 0 } clean ? clean : empty;
    }

    /// <summary>
    /// Zapisuje „zgloszenie.html” (zdjęcia są w środku strony), „zgloszenie.md” i folder „pliki”.
    /// Zapis idzie do pliku obok, więc błąd albo przerwanie nie rusza starszego pliku.
    /// </summary>
    /// <exception cref="AttachmentUnreadableException">Nie da się odczytać załącznika.</exception>
    public static async Task WriteAsync(
        string path, Report report, IReadOnlyList<AttachmentSource> files, CancellationToken cancellationToken)
    {
        var prepared = AttachmentFiles.Prepare(report, files);
        var temporary = SafeFile.TemporaryPath(path);
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    await WritePageAsync(zip, report, prepared, cancellationToken).ConfigureAwait(false);

                    var links = prepared.Select(file => new SentAttachment(file.FileName, Address(file), file.IsImage)).ToList();
                    await using (var text = Writer(zip.CreateEntry("zgloszenie.md").Open()))
                    {
                        await text.WriteAsync($"# {ReportText.Title(report)}\n\n{ReportText.Body(report, links)}\n").ConfigureAwait(false);
                    }

                    foreach (var file in prepared)
                    {
                        await using var entry = zip.CreateEntry("pliki/" + file.FileName).Open();
                        await AttachmentFiles.CopyAsync(file, entry, cancellationToken).ConfigureAwait(false);
                    }
                }

                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            SafeFile.TryDelete(temporary);
            throw;
        }
    }

    private static async Task WritePageAsync(
        ZipArchive zip, Report report, IReadOnlyList<AttachmentSource> files, CancellationToken cancellationToken)
    {
        await using var stream = zip.CreateEntry("zgloszenie.html").Open();
        await using var page = Writer(stream);

        var title = HtmlEncode(ReportText.Title(report));
        await page.WriteAsync($$"""
            <!DOCTYPE html>
            <html lang="pl">
            <head>
            <meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'">
            <title>{{title}}</title>
            <style>
            body { font-family: "Segoe UI", sans-serif; max-width: 960px; margin: 24px auto; padding: 0 16px; color: #222; }
            .tekst, pre { white-space: pre-wrap; overflow-wrap: anywhere; }
            pre { background: #f4f4f4; padding: 12px; }
            img { max-width: 100%; border: 1px solid #ccc; }
            th { text-align: left; padding-right: 16px; vertical-align: top; }
            </style>
            </head>
            <body>
            <h1>{{title}}</h1>
            <table>

            """).ConfigureAwait(false);
        foreach (var (name, value) in ReportText.Details(report))
        {
            await page.WriteAsync($"<tr><th>{name}</th><td>{Encode(value)}</td></tr>\n").ConfigureAwait(false);
        }

        await page.WriteAsync($"</table>\n<h2>Opis</h2>\n<div class=\"tekst\">{Encode(report.Description)}</div>\n").ConfigureAwait(false);

        var links = ReportText.Links(report);
        if (links.Count > 0)
        {
            await page.WriteAsync("<h2>Linki</h2>\n<ul>\n").ConfigureAwait(false);
            foreach (var link in links)
            {
                await page.WriteAsync($"<li><a href=\"{HtmlEncode(link)}\">{HtmlEncode(link)}</a></li>\n").ConfigureAwait(false);
            }

            await page.WriteAsync("</ul>\n").ConfigureAwait(false);
        }

        if (files.Any(file => file.IsImage))
        {
            await page.WriteAsync("<h2>Zdjęcia</h2>\n").ConfigureAwait(false);
        }

        foreach (var file in files.Where(file => file.IsImage))
        {
            await page.WriteAsync($"<p>{HtmlEncode(file.FileName)}</p>\n<img alt=\"\" src=\"data:{ImageType(file.FileName)};base64,").ConfigureAwait(false);
            await page.FlushAsync(cancellationToken).ConfigureAwait(false);
            await using (var encoded = new CryptoStream(stream, new ToBase64Transform(), CryptoStreamMode.Write, leaveOpen: true))
            {
                await AttachmentFiles.CopyAsync(file, encoded, cancellationToken).ConfigureAwait(false);
            }

            await page.WriteAsync("\">\n").ConfigureAwait(false);
        }

        if (files.Any(file => !file.IsImage))
        {
            await page.WriteAsync("<h2>Pliki</h2>\n<p>Pliki są w folderze „pliki” obok tej strony. Najpierw rozpakuj archiwum.</p>\n<ul>\n").ConfigureAwait(false);
            foreach (var file in files.Where(file => !file.IsImage))
            {
                await page.WriteAsync($"<li><a href=\"{Address(file)}\">{HtmlEncode(file.FileName)}</a></li>\n").ConfigureAwait(false);
            }

            await page.WriteAsync("</ul>\n").ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(report.Context))
        {
            await page.WriteAsync($"<h2>Dane z programu</h2>\n<pre>{HtmlEncode(SecretRedactor.Data(report.Context))}</pre>\n").ConfigureAwait(false);
        }

        await page.WriteAsync("</body>\n</html>\n").ConfigureAwait(false);
    }

    private static StreamWriter Writer(Stream stream) => new(stream, new UTF8Encoding(false));

    /// <summary>Tylko znaki ważne dla HTML; polskie litery zostają czytelne w pliku.</summary>
    private static string HtmlEncode(string text) => text
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;")
        .Replace("\"", "&quot;")
        .Replace("'", "&#39;");

    private static string Encode(string text) => HtmlEncode(SecretRedactor.Text(text));

    private static string Address(AttachmentSource file) => "pliki/" + Uri.EscapeDataString(file.FileName);

    private static string ImageType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        _ => "image/png",
    };
}
