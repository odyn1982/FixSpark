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
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Zdjęcie do szczegółów zgłoszenia. Większe jest zmniejszane już przy odczycie, żeby nie zajęło pamięci.</summary>
    /// <returns>Null, gdy Windows nie umie pokazać tego obrazu.</returns>
    public static object? Picture(byte[] content)
    {
        const int maxWidth = 1600;
        try
        {
            using var probe = new MemoryStream(content, writable: false);
            var isWide = BitmapFrame.Create(probe, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).PixelWidth > maxWidth;
            using var stream = new MemoryStream(content, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (isWide)
            {
                image.DecodePixelWidth = maxWidth;
            }

            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
