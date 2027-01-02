using System.Buffers;
using System.Globalization;
using System.Text;

namespace FixSpark.Core;

/// <summary>Wspólne dla kolejki, szkicu i zapisu do pliku: nazwy załączników i kopiowanie zawartości.</summary>
internal static class AttachmentFiles
{
    private const int MaxName = 100;

    /// <summary>
    /// Załączniki osoby i pliki dodane przez program (dziennik, za długie teksty), każdy pod inną, bezpieczną nazwą.
    /// Nazwy plików programu są stałe, bo wymienia je treść zgłoszenia; zmienia się nazwa pliku osoby.
    /// </summary>
    public static IReadOnlyList<AttachmentSource> Prepare(Report report, IReadOnlyList<AttachmentSource> files)
    {
        var texts = ReportText.TextFiles(report);
        var used = new HashSet<string>(texts.Select(text => text.FileName), StringComparer.OrdinalIgnoreCase);
        return
        [
            .. files.Select(file => file with { FileName = Unique(SafeName(file.FileName), used) }),
            .. texts.Select(text => new AttachmentSource(text.FileName, false, () => new MemoryStream(Encoding.UTF8.GetBytes(text.Text)))),
        ];
    }

    /// <summary>Sama nazwa pliku, bez folderu i bez znaków, których nie przyjmuje Windows.</summary>
    public static string SafeName(string name)
    {
        name = SecretRedactor.Text(name).Replace("***", "ukryto", StringComparison.Ordinal);
        name = Clean(name[(name.LastIndexOfAny(['/', '\\']) + 1)..]);
        if (name.Length == 0)
        {
            return "plik";
        }

        var device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL"
            || (device.Length == 4 && device[..3] is "COM" or "LPT" && char.IsDigit(device[3])))
        {
            name = "_" + name;
        }

        return WithSuffix(name, "");
    }

    /// <summary>Zamienia niedozwolone znaki na „_” i usuwa niewidoczne.</summary>
    public static string Clean(string text)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                continue;
            }

            clean.Append(rune.IsAscii && "<>:\"/\\|?*".Contains((char)rune.Value) ? "_" : rune.ToString());
        }

        return clean.ToString().Trim().TrimEnd('.', ' ');
    }

    /// <summary>Dodaje „-2”, „-3”…, gdy nazwa jest już zajęta. Wielkość liter nie ma znaczenia, tak jak w Windows.</summary>
    public static string Unique(string name, HashSet<string> used)
    {
        var candidate = name;
        for (var number = 2; !used.Add(candidate); number++)
        {
            candidate = WithSuffix(name, "-" + number.ToString(CultureInfo.InvariantCulture));
        }

        return candidate;
    }

    /// <summary>
    /// Kopiuje załącznik i zwraca jego rozmiar. Błąd odczytu to <see cref="AttachmentUnreadableException"/>,
    /// a błąd zapisu (np. pełny dysk) zostaje taki, jaki jest.
    /// </summary>
    /// <exception cref="AttachmentLimitException">Plik ma więcej niż <paramref name="maxBytes"/> bajtów.</exception>
    public static async Task<long> CopyAsync(
        AttachmentSource file, Stream target, CancellationToken cancellationToken, long maxBytes = long.MaxValue)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            await using var source = Reading(file, file.Open);
            long size = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read;
                try
                {
                    read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new AttachmentUnreadableException(file.FileName, ex);
                }

                if (read == 0)
                {
                    return size;
                }

                size += read;
                if (size > maxBytes)
                {
                    throw new AttachmentLimitException(ReportText.TooBig(file.FileName));
                }

                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>To samo co <see cref="CopyAsync"/>, dla zapisu szkicu.</summary>
    public static void Copy(AttachmentSource file, Stream target)
    {
        using var source = Reading(file, file.Open);
        var buffer = new byte[81920];
        while (Reading(file, () => source.Read(buffer)) is var read and > 0)
        {
            target.Write(buffer, 0, read);
        }
    }

    private static T Reading<T>(AttachmentSource file, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AttachmentUnreadableException(file.FileName, ex);
        }
    }

    private static string WithSuffix(string name, string suffix)
    {
        var extension = Path.GetExtension(name);
        if (extension.Length > 20)
        {
            extension = "";
        }

        var stem = name[..^extension.Length];
        return ReportText.Cut(stem, MaxName - extension.Length - suffix.Length).TrimEnd('.', ' ') + suffix + extension;
    }
}
