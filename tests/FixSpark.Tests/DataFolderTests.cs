using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Dane obok FixSpark.exe i jedno przeniesienie z folderu wersji 1.0.</summary>
public sealed class DataFolderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    private string Program => _folder.File("program");

    private string Data => Path.Combine(Program, "dane");

    private string Old => _folder.File("FixSpark");

    public DataFolderTests() => Directory.CreateDirectory(Program);

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void New_user_has_the_data_next_to_the_program()
    {
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old));
        Assert.False(Directory.Exists(Old));
        Assert.Equal(["dane"], Entries(Program));
    }

    /// <summary>Resztka przerwanego zapisu w „dane” to nie dane, więc nie może zasłonić starych.</summary>
    [Fact]
    public async Task Leftover_of_a_broken_write_does_not_stop_the_move()
    {
        await FillOldAsync();
        Directory.CreateDirectory(Data);
        await File.WriteAllTextAsync(Path.Combine(Data, "proba.1.tmp"), "");
        DataFolder.Choose(Program, Old);
        Check();
    }

    [Fact]
    public async Task Everything_moves_and_the_old_folder_is_no_longer_a_source()
    {
        await FillOldAsync();
        var before = Content(Old);

        var place = DataFolder.Choose(Program, Old);

        Assert.Equal(Data, place.Path);
        Assert.Contains(Data, place.Notice);
        Check();
        Assert.False(Directory.Exists(Old));
        var kept = Assert.Single(Directory.GetDirectories(_folder.Path, "FixSpark-przeniesione-*"));
        Assert.Equal(before, Content(kept));

        // Druga kopia programu w innym folderze zaczyna od nowa i niczego nie wyśle drugi raz.
        Directory.CreateDirectory(_folder.File("drugi"));
        Assert.False(DataFolder.HasData(DataFolder.Choose(_folder.File("drugi"), Old).Path!));
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old));
    }

    /// <summary>Program ginie przed każdym krokiem po kolei. Następne uruchomienie ma komplet, a kolejka jest w jednym miejscu.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_move_loses_nothing(bool oldVersionStartsMeanwhile)
    {
        var points = 0;
        for (var stopAt = 0; ; stopAt++)
        {
            Clear();
            await FillOldAsync();
            var number = 0;
            try
            {
                DataFolder.Choose(Program, Old, _ =>
                {
                    if (number++ == stopAt)
                    {
                        throw new InvalidOperationException("koniec prądu");
                    }
                });
                break;
            }
            catch (InvalidOperationException)
            {
                points++;
            }

            var isRetired = !Directory.Exists(Old);
            if (oldVersionStartsMeanwhile)
            {
                // Wersja 1.0 zapisuje ustawienia tam, gdzie zawsze; bez starego folderu robi nowy.
                Directory.CreateDirectory(Old);
                await File.WriteAllTextAsync(Path.Combine(Old, "nowe.txt"), "z wersji 1.0");
            }

            var place = DataFolder.Choose(Program, Old);

            Assert.Equal(Data, place.Path);
            Check();
            Assert.False(Directory.Exists(Path.Combine(Old, "kolejka")));
            Assert.Equal(oldVersionStartsMeanwhile && !isRetired, File.Exists(Path.Combine(Data, "nowe.txt")));
            Assert.Equal(["dane"], Entries(Program));
        }

        Assert.True(points > 10, $"Sprawdzone miejsca: {points}");
    }

    [Fact]
    public async Task Old_version_that_still_runs_is_not_touched()
    {
        await FillOldAsync();
        var before = Content(Old);
        using (FolderLock.TryTake(Old))
        {
            var place = DataFolder.Choose(Program, Old);
            Assert.Null(place.Path);
            Assert.Contains("jest jeszcze otwarta", place.Notice);
            Assert.False(DataFolder.HasData(Data));
        }

        Assert.Equal(before, Content(Old));
        Assert.Equal(Data, DataFolder.Choose(Program, Old).Path);
        Check();
    }

    [Fact]
    public async Task Second_program_waits_while_the_first_moves()
    {
        await FillOldAsync();
        DataPlace? second = null;
        DataFolder.Choose(Program, Old, step => second ??= step == "znacznik" ? DataFolder.Choose(Program, Old) : null);
        Assert.Equal(new DataPlace(null, null), second);
        Check();
    }

    [Fact]
    public async Task Program_folder_without_the_right_to_write_uses_the_old_folder()
    {
        await FillOldAsync();
        var place = DataFolder.Choose(Program, Old, step => throw new UnauthorizedAccessException(step));
        Assert.Equal(Old, place.Path);
        Assert.Contains("nie może zapisywać", place.Notice);
        Assert.Contains(Program, place.Notice);
        Assert.Equal(new DataPlace(Old, null), DataFolder.Choose(Program, Old, step => throw new UnauthorizedAccessException(step)));
    }

    /// <summary>Nowa osoba zaczęła w Program Files i nic nie zapisała. Notatka, że o tym wie, to nie dane.</summary>
    [Fact]
    public void Note_about_the_old_folder_is_not_data()
    {
        DataFolder.Choose(Program, Old, step => throw new UnauthorizedAccessException(step));
        Assert.NotEmpty(Directory.GetFiles(Old));
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old));
    }

    /// <summary>Np. drugie konto Windows z własnymi danymi wersji 1.0: nic się nie miesza, ale widać, że czekają.</summary>
    [Fact]
    public async Task Data_in_both_places_are_never_merged()
    {
        await FillOldAsync();
        Directory.CreateDirectory(Data);
        await File.WriteAllTextAsync(Path.Combine(Data, "ustawienia.json"), "{}");

        var place = DataFolder.Choose(Program, Old);

        Assert.Equal(Data, place.Path);
        Assert.Contains("czekają na wysłanie: 1", place.Notice);
        Assert.Equal(["ustawienia.json"], Entries(Data));
        Assert.True(Directory.Exists(Path.Combine(Old, "kolejka")));
    }

    private static IEnumerable<string?> Entries(string folder) => Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Order();

    private static List<(string, string)> Content(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(path => !path.EndsWith("fixspark.lock", StringComparison.Ordinal))
            .Order().Select(path => (Path.GetRelativePath(folder, path), File.ReadAllText(path)))];

    private async Task FillOldAsync()
    {
        new ConfigStore(Old, new FakeSecretBox()).Save(AppConfig.Default with { Person = "Jan", Programs = [Sample.Profile()] });
        var queue = new ReportQueue(Old);
        await queue.AddAsync(Sample.Report(), [Sample.File("a.txt", "treść")], default);
        queue.SaveDraft(Sample.Report("szkic1"), [Sample.File("b.txt", "szkic")]);
        new IssueCache(Old).Save(new CachedRepository("ktos/repo", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, [], []));
        FolderLock.TryTake(Old)!.Dispose();
    }

    private void Check()
    {
        var config = new ConfigStore(Data, new FakeSecretBox()).Load();
        Assert.Equal(("Jan", Sample.Token), (config.Person, config.Programs[0].IssuesToken));
        var queue = new ReportQueue(Data);
        Assert.Equal("abc123", Assert.Single(queue.Waiting()).Report.Id);
        using var file = queue.OpenAttachment("abc123", "a.txt");
        Assert.Equal("treść", Sample.Read(file));
        Assert.Equal("szkic1", queue.LoadDraft()!.Report.Id);
        Assert.NotNull(new IssueCache(Data).Load("ktos/repo"));
    }

    private void Clear()
    {
        foreach (var folder in Directory.GetDirectories(_folder.Path))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.CreateDirectory(Program);
    }
}
