using System.Runtime.InteropServices;

namespace FixSpark.Core;

/// <summary>Obraz albo pliki ze schowka.</summary>
public interface IClipboardFiles
{
    /// <summary>
    /// Zwraca pliki albo obraz ze schowka, a gdy ich nie ma, pustą listę. Obraz ma pustą nazwę; nadaje ją okno zgłoszenia.
    /// </summary>
    /// <exception cref="ExternalException">Schowek jest zajęty przez inny program.</exception>
    IReadOnlyList<AttachmentSource> Read();
}

/// <summary>Kopiowanie tekstu do schowka.</summary>
public interface IClipboardText
{
    /// <exception cref="ExternalException">Schowek jest zajęty przez inny program.</exception>
    void Write(string text);
}
