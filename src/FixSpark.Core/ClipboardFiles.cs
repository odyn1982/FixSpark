namespace FixSpark.Core;

/// <summary>Zamienia pliki i obraz ze schowka na załączniki.</summary>
public static class ClipboardFiles
{
    private static readonly HashSet<string> ImageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg" };

    /// <summary>
    /// Programy do zrzutów dają naraz obraz i jego plik. Wtedy liczą się pliki, a obraz jest pomijany,
    /// więc zrzut nie trafia do zgłoszenia dwa razy.
    /// </summary>
    /// <param name="image">Otwiera obraz jako PNG; null, gdy w schowku go nie ma.</param>
    public static IReadOnlyList<AttachmentSource> From(IReadOnlyList<string> paths, Func<Stream>? image)
    {
        var files = paths.Where(File.Exists).Select(FromPath).ToList();
        return files.Count > 0 ? files : image is null ? [] : [new AttachmentSource("", true, image)];
    }

    public static AttachmentSource FromPath(string path) =>
        new(Path.GetFileName(path), ImageExtensions.Contains(Path.GetExtension(path)), () =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
}
