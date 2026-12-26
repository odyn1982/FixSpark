using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Pliki i obraz ze schowka Windows. Wywoływać w wątku okna.</summary>
public sealed class WpfClipboardFiles : IClipboardFiles
{
    public IReadOnlyList<AttachmentSource> Read()
    {
        if (Clipboard.GetDataObject() is not { } data)
        {
            return [];
        }

        var paths = data.GetDataPresent(DataFormats.FileDrop) ? data.GetData(DataFormats.FileDrop) as string[] : null;
        return ClipboardFiles.From(paths ?? [], ReadImage(data));
    }

    /// <summary>Czy w schowku jest tekst, który pole tekstowe ma wkleić samo.</summary>
    /// <exception cref="System.Runtime.InteropServices.ExternalException">Schowek jest zajęty.</exception>
    public static bool HasText() => Clipboard.ContainsText();

    private static Func<Stream>? ReadImage(IDataObject data)
    {
        // Programy do zrzutów i przeglądarki dają gotowy PNG. Zwykła bitmapa bywa zapisana z zepsutą przezroczystością.
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream { Length: > 0 } png)
        {
            var bytes = png.ToArray();
            return () => new MemoryStream(bytes, writable: false);
        }

        if (!data.GetDataPresent(DataFormats.Bitmap) || Clipboard.GetImage() is not { } image)
        {
            return null;
        }

        // Kopia bez przezroczystości i bez związku ze schowkiem; zamiana na PNG idzie już w tle.
        var copy = new WriteableBitmap(new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0));
        copy.Freeze();
        return () =>
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(copy));
            var stream = new MemoryStream();
            encoder.Save(stream);
            stream.Position = 0;
            return stream;
        };
    }
}

/// <summary>Kopiuje tekst do schowka Windows. Wywoływać w wątku okna.</summary>
public sealed class WpfClipboardText : IClipboardText
{
    public void Write(string text) => Clipboard.SetText(text);
}
