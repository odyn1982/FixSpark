namespace FixSpark.Core;

/// <summary>Plik dodany do zgłoszenia. <paramref name="Open"/> może być wywołane kilka razy i za każdym razem daje całą zawartość.</summary>
public sealed record AttachmentSource(string FileName, bool IsImage, Func<Stream> Open);

/// <summary>Załączników jest za dużo albo jeden jest za duży. Komunikat można pokazać osobie.</summary>
public sealed class AttachmentLimitException(string message) : IOException(message);

/// <summary>Nie da się odczytać jednego z załączników. Komunikat można pokazać osobie.</summary>
public sealed class AttachmentUnreadableException(string fileName, Exception inner)
    : IOException($"Nie można odczytać pliku „{fileName}”. Usuń go ze zgłoszenia albo spróbuj jeszcze raz.", inner)
{
    public string FileName { get; } = fileName;
}
