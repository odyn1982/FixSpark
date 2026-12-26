namespace FixSpark.Core;

/// <summary>Aktualne ustawienia, wspólne dla okien i wysyłki.</summary>
public sealed class AppSettings
{
    private readonly ConfigStore _store;
    private readonly Lock _saving = new();
    private volatile AppConfig _current;

    /// <exception cref="IOException">Pliku ustawień nie da się teraz otworzyć.</exception>
    /// <exception cref="UnauthorizedAccessException">Brak dostępu do pliku ustawień.</exception>
    public AppSettings(ConfigStore store)
    {
        _store = store;
        _current = store.Load();
        Problem = store.Problem;
    }

    public AppConfig Current => _current;

    /// <summary>Komunikat dla osoby o uszkodzonym pliku ustawień; null, gdy wszystko w porządku.</summary>
    public string? Problem { get; }

    /// <summary>Ustawienia się zmieniły. Wywoływane tam, gdzie wywołano <see cref="UpdateAsync"/>.</summary>
    public event Action? Changed;

    /// <inheritdoc cref="ConfigStore.HasUnreadableToken"/>
    public bool HasUnreadableToken(string programId, bool files) => _store.HasUnreadableToken(programId, files);

    /// <summary>Zmienia i zapisuje ustawienia. Gdy zapis się nie uda, zostają poprzednie.</summary>
    public async Task UpdateAsync(Func<AppConfig, AppConfig> change)
    {
        await Task.Run(() =>
        {
            lock (_saving)
            {
                var next = change(_current);
                _store.Save(next);
                _current = next;
            }
        });
        Changed?.Invoke();
    }
}
