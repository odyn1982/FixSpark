using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Małe podglądy zdjęć. Działa w tle, a gotowy obraz jest zamrożony, więc okno może go pokazać.</summary>
public static class Thumbnails
{
    /// <returns>Null, gdy Windows nie umie pokazać tego obrazu (np. SVG); okno pokazuje wtedy ikonę pliku.</returns>
    public static object? Create(AttachmentSource source)
    {
        try
        {
            using var stream = source.Open();
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelHeight = 128;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FormatException or ArgumentException
            or OverflowException or InvalidOperationException or UnauthorizedAccessException or ExternalException)
        {
            return null;
        }
    }
}
