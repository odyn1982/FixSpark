using System.Collections.ObjectModel;

namespace FixSpark.Core;

/// <summary>Znaleziony plik albo powód, dla którego nie da się go dodać.</summary>
internal sealed record FoundFile(AttachmentSource? Source, string? Refusal);

/// <summary>
/// Dodaje zdjęcia i pliki do zgłoszenia albo odpowiedzi, po kolei. Zawartość trafia do pamięci od razu, bo programy
/// do zrzutów i poczta kasują swoje pliki tymczasowe. Do użycia z jednego wątku.
/// </summary>
/// <param name="items">Lista w oknie.</param>
/// <param name="finished">Dostaje powody, dla których czegoś nie ma na liście; pusta lista = wszystko się udało.</param>
/// <param name="thumbnail">Robi miniaturę zdjęcia; wywoływane w tle.</param>
internal sealed class AttachmentIntake(
    ObservableCollection<AttachmentItem> items, Action<IReadOnlyList<string>> finished, Func<AttachmentSource, object?>? thumbnail = null)
{
    // Rośnie, gdy okno jest czyszczone: plik, który kopiował się wcześniej, należy do poprzedniej treści.
    private int _content;

    /// <summary>Dodawanie, jedno po drugim. Nigdy nie kończy się wyjątkiem.</summary>
    public Task Adding { get; private set; } = Task.CompletedTask;

    /// <param name="find">Wywoływane w tle, bo na dysku sieciowym samo sprawdzenie ścieżki może trwać.</param>
    public Task AddAsync(Func<IReadOnlyList<FoundFile>> find)
    {
        // Od razu, przed pierwszym czekaniem: wysłanie i zamknięcie okna czekają na to zadanie.
        return Adding = AddAfterAsync(Adding, find, _content);
    }

    /// <summary>Czeka na wszystkie pliki, także te dodane w czasie czekania.</summary>
    public async Task WaitAsync()
    {
        while (!Adding.IsCompleted)
        {
            await Adding;
        }
    }

    /// <summary>Czyści listę. Pliki, które się jeszcze czytają, już do niej nie dojdą.</summary>
    public void Clear()
    {
        _content++;
        Adding = Task.CompletedTask;
        items.Clear();
    }

    /// <returns>Null także po każdym błędzie: załącznik jest dobry, tylko bez miniatury.</returns>
    public async Task<object?> ThumbnailAsync(AttachmentSource source)
    {
        try
        {
            return source.IsImage && thumbnail is not null ? await Task.Run(() => thumbnail(source)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task AddAfterAsync(Task previous, Func<IReadOnlyList<FoundFile>> find, int content)
    {
        await previous;
        IReadOnlyList<FoundFile> files;
        try
        {
            files = await Task.Run(find);
        }
        catch (Exception ex)
        {
            files = [new(null, $"Nie udało się dodać plików: {ex.Message}")];
        }

        var reasons = files.Select(file => file.Refusal).OfType<string>().ToList();
        foreach (var file in files.Select(file => file.Source).OfType<AttachmentSource>())
        {
            if (content != _content)
            {
                return;
            }

            if (items.Count >= ReportText.MaxAttachments)
            {
                reasons.Add(ReportText.TooMany);
                break;
            }

            var source = file.FileName.Length > 0 ? file : file with { FileName = NextImageName() };
            try
            {
                var bytes = await Task.Run(() => ReadAsync(source));
                source = source with { Open = () => new MemoryStream(bytes, writable: false) };
                var item = new AttachmentItem(source, bytes.Length, await ThumbnailAsync(source));
                if (content == _content)
                {
                    items.Add(item);
                }
            }
            catch (AttachmentLimitException ex)
            {
                reasons.Add(ex.Message);
            }
            catch (Exception)
            {
                // Każdy błąd, także brak pamięci: jeden zły plik nie może zablokować wysyłania i zamykania okna.
                reasons.Add($"Nie można odczytać pliku „{source.FileName}”.");
            }
        }

        if (content == _content)
        {
            finished(reasons);
        }
    }

    private static async Task<byte[]> ReadAsync(AttachmentSource source)
    {
        using var content = new MemoryStream();
        await AttachmentFiles.CopyAsync(source, content, CancellationToken.None, ReportText.MaxAttachmentBytes).ConfigureAwait(false);
        return content.ToArray();
    }

    private string NextImageName()
    {
        for (var number = 1; ; number++)
        {
            var name = $"zrzut-{number}.png";
            if (items.All(item => !string.Equals(item.FileName, name, StringComparison.OrdinalIgnoreCase)))
            {
                return name;
            }
        }
    }
}
