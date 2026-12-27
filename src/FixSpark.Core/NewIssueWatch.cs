using System.Text.Json;

namespace FixSpark.Core;

/// <summary>
/// Pamięta, które zgłoszenia FixSpark już widział i o których osoba już wie, także po ponownym uruchomieniu.
/// Repozytorium bez takiej pamięci zaczyna od nowa: wszystko, co ma, jest już znane.
/// </summary>
/// <remarks>Jeden obiekt na cały program, używany w wątku okna. W tle działa tylko to, co zwraca <see cref="Save"/>.</remarks>
/// <param name="folder">Folder danych FixSparka.</param>
public sealed class NewIssueWatch(string folder)
{
    // Pull requesty biorą numery z tej samej puli, więc większość brakujących nigdy się nie pojawi.
    private const int MaxMissing = 200;

    /// <summary>Tyle ostatnich własnych zgłoszeń wystarczy: starsze są już znane po numerze.</summary>
    internal const int MaxOwn = 300;

    private readonly string _path = Path.Combine(folder, "powiadomienia.json");
    private readonly Lock _writing = new();
    private Memory? _memory;
    private int _asked;
    private int _saved;

    private Memory Saved => _memory ??= Load();

    private Dictionary<string, Known> All => Saved.Repositories;

    /// <summary>Lista zapisana na dysku mówi, co osoba już widziała, gdy samej pamięci nie ma.</summary>
    public void Begin(string repository, IEnumerable<int> cached)
    {
        if (!All.ContainsKey(repository))
        {
            All[repository] = new Known { Highest = cached.DefaultIfEmpty().Max(), Missing = [], Waiting = [] };
        }
    }

    /// <summary>Zapamiętuje wczytane zgłoszenia.</summary>
    /// <returns>Numery, o których trzeba powiedzieć, także te, których osoba nie zobaczyła przed zamknięciem programu.</returns>
    public IReadOnlyList<int> Find(string repository, IReadOnlyCollection<IssueData> listed)
    {
        if (!All.TryGetValue(repository, out var known))
        {
            Begin(repository, listed.Select(issue => issue.Number));
            return [];
        }

        foreach (var issue in listed.OrderBy(issue => issue.Number))
        {
            if (known.See(issue.Number) && !issue.IsClosed && !IsOwn(issue))
            {
                known.Waiting.Add(issue.Number);
            }
            else if (issue.IsClosed)
            {
                known.Waiting.Remove(issue.Number);
            }
        }

        return [.. known.Waiting];
    }

    /// <summary>
    /// Zgłoszenie wychodzi z tego FixSparka. Liczy się znak w treści, a nie numer: GitHub może je pokazać, zanim dotrze odpowiedź,
    /// a po przeniesieniu do innego repozytorium ma ono inny numer.
    /// </summary>
    /// <returns>Fałsz, gdy było już zapamiętane.</returns>
    public bool AddOwn(string id)
    {
        var own = Saved.Own;
        if (own.Contains(id))
        {
            return false;
        }

        own.Add(id);
        own.RemoveRange(0, Math.Max(0, own.Count - MaxOwn));
        return true;
    }

    private bool IsOwn(IssueData issue) => Saved.Own.Any(id => issue.Body.Contains(ReportText.Marker(id), StringComparison.Ordinal));

    /// <summary>Osoba już o nim wie.</summary>
    public void MarkShown(string repository, int number) => All.GetValueOrDefault(repository)?.Waiting.Remove(number);

    /// <summary>Program usunięty i dodany ponownie zaczyna od nowa.</summary>
    public void KeepOnly(IReadOnlyCollection<string> repositories)
    {
        foreach (var gone in All.Keys.Except(repositories, StringComparer.OrdinalIgnoreCase).ToList())
        {
            All.Remove(gone);
        }
    }

    /// <summary>Stan z tej chwili; zapis można zrobić w tle.</summary>
    /// <returns>Zapis zgłasza <see cref="IOException"/> albo <see cref="UnauthorizedAccessException"/>, gdy się nie uda.</returns>
    public Action Save()
    {
        var text = JsonSerializer.Serialize(Saved);
        var number = ++_asked;
        return () =>
        {
            lock (_writing)
            {
                if (number < _saved)
                {
                    return; // Zapisał się już nowszy stan.
                }

                Directory.CreateDirectory(folder);
                SafeFile.WriteText(_path, text);
                _saved = number;
            }
        };
    }

    private Memory Load()
    {
        var loaded = new Memory(new(StringComparer.OrdinalIgnoreCase), []);
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<Memory>(File.ReadAllText(_path)) is { } saved)
            {
                foreach (var (repository, known) in saved.Repositories ?? [])
                {
                    if (known is { Highest: >= 0, Missing: not null, Waiting: not null })
                    {
                        loaded.Repositories[repository] = known;
                    }
                }

                loaded.Own.AddRange((saved.Own ?? []).OfType<string>().Take(MaxOwn));
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Bez pamięci zaczyna od nowa.
        }

        return loaded;
    }

    private sealed record Memory(Dictionary<string, Known> Repositories, List<string> Own);

    private sealed class Known
    {
        public required int Highest { get; set; }

        /// <summary>Mniejsze numery, których nie było na liście: spóźnione zgłoszenia i pull requesty.</summary>
        public required SortedSet<int> Missing { get; init; }

        /// <summary>Nowe, o których osoba jeszcze nie wie.</summary>
        public required SortedSet<int> Waiting { get; init; }

        /// <returns>Prawda, gdy tego numeru jeszcze nie było.</returns>
        public bool See(int number)
        {
            if (number <= Highest)
            {
                return Missing.Remove(number);
            }

            for (var missing = Math.Max(Highest + 1, number - MaxMissing); missing < number; missing++)
            {
                Missing.Add(missing);
            }

            while (Missing.Count > MaxMissing)
            {
                Missing.Remove(Missing.Min);
            }

            Highest = number;
            return true;
        }
    }
}
