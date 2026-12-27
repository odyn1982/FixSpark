using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Dane obok FixSpark.exe i jedno przeniesienie z folderu wersji 1.0.</summary>
public sealed class DataFolderTests : IDisposable
{
    private readonly TempFolder _folder = new();

    private string Program => _folder.File("program");

    private string Data => Path.Combine(Program, "dane");

    private string Old => _folder.File("FixSpark");

    private string Other => _folder.File("FixSpark-1.1.0");

    private string OtherData => Path.Combine(Other, "dane");

    private string Registered => Path.Combine(Other, "FixSpark.exe");

    public static TheoryData<string, bool, bool> Troubles
    {
        get
        {
            var data = new TheoryData<string, bool, bool>();
            foreach (var trouble in new[] { "koniec prądu", "zajęty raz", "zajęty stale", "bez dostępu raz", "bez dostępu stale" })
            {
                data.Add(trouble, false, false);
                data.Add(trouble, true, false);
                data.Add(trouble, false, true);
                data.Add(trouble, true, true);
            }

            return data;
        }
    }

    static DataFolderTests() => DataFolder.Pause = TimeSpan.Zero;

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

    /// <summary>
    /// W każdym kroku osobno: koniec prądu, jednorazowy i trwały błąd pliku. Potem uruchamiają się różne kopie programu, także wersja 1.0,
    /// i każda wysyła to, co ma. Każde zgłoszenie wychodzi dokładnie raz, a pierwszy program, który ruszy, nie jest pusty.
    /// </summary>
    [Theory]
    [MemberData(nameof(Troubles))]
    public async Task Trouble_in_any_step_sends_every_report_once(string trouble, bool otherCopyIsNext, bool fromOtherCopy)
    {
        var mistakes = new List<string>();
        var points = 0;
        for (var at = 0; ; at++)
        {
            Clear();
            await FillAsync(fromOtherCopy ? OtherData : Old);
            var gitHub = new FakeGitHub();
            var (a, b) = (Program, Directory.CreateDirectory(_folder.File("drugi")).FullName);
            var (number, name) = (0, (string?)null);
            void Break(string step)
            {
                name ??= number++ == at ? step : null;
                if (step == name && (trouble.EndsWith("stale", StringComparison.Ordinal) || number++ == at + 1))
                {
                    throw trouble.StartsWith("koniec", StringComparison.Ordinal) ? new InvalidOperationException()
                        : trouble.StartsWith("bez", StringComparison.Ordinal) ? new UnauthorizedAccessException() : new IOException();
                }
            }

            try
            {
                var first = DataFolder.Choose(a, Old, Break, false, Registered, DataChoice.Move);
                if (first.Path is not null && !DataFolder.HasData(first.Path) && first.Notice?.Contains(OtherData, StringComparison.Ordinal) != true)
                {
                    mistakes.Add($"{name}: pusty program od razu");
                }

                await SendAsync(first.Path, gitHub);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                // Osoba uruchamia program jeszcze raz.
            }

            if (name is null)
            {
                break;
            }

            points++;
            var starts = otherCopyIsNext ? new[] { b, a, b, a } : [a, b, a, b];
            for (var i = 0; i < starts.Length; i++)
            {
                var place = DataFolder.Choose(starts[i], Old, false, Registered);
                if (place.Found is not null)
                {
                    place = DataFolder.Choose(starts[i], Old, false, Registered, DataChoice.Move);
                }

                // Gdy pierwsza kopia skończyła, dane są u niej, a druga jest osobnym programem.
                if (place.Path is null || (i == 0 && !DataFolder.HasData(place.Path) && !DataFolder.HasData(Data)))
                {
                    mistakes.Add($"{name}: start {i} bez danych");
                }

                await SendAsync(place.Path, gitHub);
                if (i == 0)
                {
                    // Wersja 1.0 dostaje nowe zgłoszenie i je wysyła, o ile ktoś ją jeszcze włączy.
                    await new ReportQueue(Old).AddAsync(Sample.Report("nowe2"), [], default);
                    await SendAsync(Old, gitHub);
                }
            }

            var sent = gitHub.Issues.Select(issue => ((string)issue["body"]!).Split("zgloszenie:")[1].Split(' ')[0]).Order().ToList();
            if (!sent.SequenceEqual(["abc123", "nowe2"]))
            {
                mistakes.Add($"{name}: wysłane {string.Join(", ", sent)}");
            }

            if (Directory.EnumerateFiles(_folder.Path, DataFolder.Claim, SearchOption.AllDirectories).Any())
            {
                mistakes.Add($"{name}: przenoszenie się nie skończyło");
            }
        }

        Assert.Empty(mistakes);
        Assert.True(points > 15, $"Sprawdzone miejsca: {points}");
    }

    /// <summary>Kopia, której poprzedni folder zabrał ktoś inny, mogła już wyjść stamtąd.</summary>
    [Fact]
    public async Task Copy_without_its_source_is_never_used()
    {
        await FillAsync(Path.Combine(Program, "dane.nowe"));
        await File.WriteAllTextAsync(Path.Combine(Program, "dane.nowe", DataFolder.Marker), Old + "-przeniesione-nie-ma");
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old));
        Assert.Equal(["dane"], Entries(Program));
        Assert.False(DataFolder.HasData(Data));
    }

    [Fact]
    public async Task Old_folder_that_cannot_be_renamed_stays_the_only_source()
    {
        await FillOldAsync();
        var before = Content(Old);
        var error = Assert.Throws<IOException>(() => DataFolder.Choose(Program, Old, step =>
        {
            if (step == "odłożenie poprzedniego folderu")
            {
                throw new IOException("zajęty");
            }
        }));
        Assert.Contains("Nic nie zginęło", error.Message);
        Assert.Equal(before, Content(Old));
        Assert.Equal(["dane"], Entries(Program));
        Assert.False(DataFolder.HasData(Data));
    }

    /// <summary>Po odłożeniu folderu wiadomość mówi, gdzie są dane, a nie tylko „plik jest używany”.</summary>
    [Fact]
    public async Task Error_after_the_rename_says_where_the_data_are()
    {
        await FillOldAsync();
        var error = Assert.Throws<IOException>(() => DataFolder.Choose(Program, Old, step =>
        {
            if (step == "nowy folder")
            {
                throw new IOException("zajęty");
            }
        }));
        Assert.Contains(Assert.Single(Directory.GetDirectories(_folder.Path, "FixSpark-przeniesione-*")), error.Message);
        Assert.Contains("Spróbuj ponownie", error.Message);

        // To samo, gdy przy następnym uruchomieniu nie ma prawa zapisu: nie pusty program, tylko wyjaśnienie.
        var denied = DataFolder.Choose(Program, Old, step => throw new UnauthorizedAccessException());
        Assert.Null(denied.Path);
        Assert.Contains("FixSpark-przeniesione-", denied.Notice);

        // Tymczasem ktoś zapisał coś w „dane”: jedno i drugie zostaje, a osoba wie gdzie.
        Directory.CreateDirectory(Data);
        await File.WriteAllTextAsync(Path.Combine(Data, "ustawienia.json"), "{}");
        var place = DataFolder.Choose(Program, Old);
        Assert.Equal(Data, place.Path);
        Assert.Contains("czekają na wysłanie: 1", place.Notice);
        Assert.Contains("FixSpark-przeniesione-", place.Notice);
        Directory.Move(Data, Path.Combine(Program, "odłożone"));
        DataFolder.Choose(Program, Old);
        Check();
    }

    [Theory]
    [InlineData("")]
    [InlineData("program")]
    public async Task Program_inside_the_old_folder_uses_it(string folder)
    {
        await FillOldAsync();
        var program = Directory.CreateDirectory(Path.Combine(Old, folder)).FullName;
        await File.WriteAllTextAsync(Path.Combine(program, "FixSpark.exe"), "");
        var place = DataFolder.Choose(program, Old);
        Assert.Equal(Old, place.Path);
        Assert.Contains("przenieś FixSpark.exe", place.Notice);
        Assert.Equal(new DataPlace(Old, null), DataFolder.Choose(program, Old));
    }

    /// <summary>FixSpark w Program Files uruchomiony raz jako administrator przeniósłby dane tam, gdzie zwykły start nie może pisać.</summary>
    [Fact]
    public async Task Administrator_does_not_move_the_data()
    {
        await FillOldAsync();
        var before = Content(Old);

        var place = DataFolder.Choose(Program, Old, isElevated: true);

        Assert.Equal(Old, place.Path);
        Assert.Contains("administrator", place.Notice);
        Assert.False(DataFolder.HasData(Data));
        Assert.Equal(before, Content(Old));
        Assert.Equal(Data, DataFolder.Choose(Program, Old).Path);
        Check();

        // Dane, które już są obok programu, są prawdziwe także dla administratora.
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old, isElevated: true));
    }

    [Fact]
    public async Task Administrator_does_not_start_empty_after_an_interrupted_move()
    {
        await FillOldAsync();
        Assert.Throws<InvalidOperationException>(() => DataFolder.Choose(Program, Old, step =>
        {
            if (step == "nowy folder")
            {
                throw new InvalidOperationException();
            }
        }));
        var place = DataFolder.Choose(Program, Old, isElevated: true);
        Assert.Null(place.Path);
        Assert.Contains("administrator", place.Notice);
    }

    [Fact]
    public async Task Data_that_cannot_be_written_are_named_with_a_way_out()
    {
        await FillAsync(Data);
        var place = DataFolder.Choose(Program, Old, step => throw new UnauthorizedAccessException());
        Assert.Equal(Old, place.Path);
        Assert.Contains($"są w „{Data}”", place.Notice);
        Assert.Contains("czekają na wysłanie: 1", place.Notice);
        Assert.Contains("Przenieś cały folder", place.Notice);
    }

    [Fact]
    public async Task Fallback_names_the_data_next_to_the_program()
    {
        await FillOldAsync();
        await FillAsync(Data);
        var place = DataFolder.Choose(Program, Old, step => throw new UnauthorizedAccessException());
        Assert.Equal(Old, place.Path);
        Assert.Contains(Data, place.Notice);
        Assert.Equal(place, DataFolder.Choose(Program, Old, step => throw new UnauthorizedAccessException()));
    }

    /// <summary>Nowa wersja wypakowana do nowego folderu: bez pytania osoba zobaczyłaby pusty program, a czekające zgłoszenie by nie wyszło.</summary>
    [Fact]
    public async Task Data_of_the_other_copy_move_here_when_the_person_agrees()
    {
        await FillAsync(OtherData);
        var before = Content(OtherData);

        var question = DataFolder.Choose(Program, Old, false, Registered);
        Assert.Equal(new DataPlace(null, null, OtherData), question);
        Assert.Equal(before, Content(OtherData));

        var place = DataFolder.Choose(Program, Old, false, Registered, DataChoice.Move);

        Assert.Equal(Data, place.Path);
        Assert.Contains(Data, place.Notice);
        Check();
        Assert.False(Directory.Exists(OtherData));
        Assert.Equal(before, Content(Assert.Single(Directory.GetDirectories(Other, "dane-przeniesione-*"))));
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old, false, Registered));

        // Tamta kopia, uruchomiona znowu, pyta w drugą stronę, a sama nie wysyła niczego.
        Assert.Equal(Data, DataFolder.Choose(Other, Old, false, Path.Combine(Program, "FixSpark.exe")).Found);
        Assert.False(DataFolder.HasData(OtherData));
    }

    /// <summary>Nową wersję łatwo wypakować do folderu starej. Bez pytania program byłby pusty, a zgłoszenie dalej by czekało.</summary>
    [Fact]
    public async Task Data_of_the_other_copy_are_found_from_its_subfolder()
    {
        await FillAsync(OtherData);
        var before = Content(OtherData);
        var inside = Path.Combine(Other, "FixSpark-1.1.1");
        Directory.CreateDirectory(inside);

        Assert.Equal(new DataPlace(null, null, OtherData), DataFolder.Choose(inside, Old, false, Registered));

        var place = DataFolder.Choose(inside, Old, false, Registered, DataChoice.Move);
        Assert.Equal(Path.Combine(inside, "dane"), place.Path);
        Assert.Equal(before, Content(place.Path!).Where(file => file.Item1 != "przeniesione.txt"));
        Assert.False(Directory.Exists(OtherData));

        // Ta sama kopia, także zapisana inaczej, i program wewnątrz jej danych o nic nie pytają.
        await FillAsync(OtherData);
        Assert.Null(DataFolder.FindOther(Other + Path.DirectorySeparatorChar, Registered));
        Assert.Null(DataFolder.FindOther(OtherData, Registered));
        Assert.Null(DataFolder.FindOther(Path.Combine(OtherData, "kopie"), Registered));
    }

    /// <summary>Druga kopia programu kończy przenoszenie w chwili, gdy ta już wybrała ten sam odłożony folder, i nie zdążyła usunąć znaku.</summary>
    [Fact]
    public async Task Move_finished_meanwhile_is_not_repeated()
    {
        await FillOldAsync();
        Directory.CreateDirectory(Other);
        Assert.Throws<IOException>(() => DataFolder.Choose(Other, Old, step => StopAt(step, "miejsce na kopię")));

        var isFinished = false;
        var place = DataFolder.Choose(Program, Old, step =>
        {
            if (step == "blokada odłożonego folderu" && !isFinished)
            {
                isFinished = true;
                Assert.Throws<EndOfStreamException>(() => DataFolder.Choose(Other, Old, inner => StopAt(inner, "koniec")));
            }
        });

        Assert.True(isFinished);
        Assert.Equal(new DataPlace(null, null), place);
        Assert.Single(new ReportQueue(OtherData).Waiting());
        Assert.False(DataFolder.HasData(Data));

        static void StopAt(string step, string last)
        {
            if (step == last)
            {
                throw new EndOfStreamException(step);
            }
        }
    }

    /// <summary>Skaner antywirusowy i znikająca blokada przeszkadzają chwilę, więc jedno uruchomienie musi wystarczyć.</summary>
    [Theory]
    [InlineData("plik blokady", true)]
    [InlineData("odłożenie poprzedniego folderu", true)]
    [InlineData("odłożenie poprzedniego folderu", false)]
    [InlineData("usunięcie pustego folderu", false)]
    [InlineData("nowy folder", true)]
    [InlineData("nowy folder", false)]
    public async Task Short_trouble_is_waited_out_in_the_same_start(string where, bool isForbidden)
    {
        await FillOldAsync();
        var left = 3;

        var place = DataFolder.Choose(Program, Old, step =>
        {
            if (step == where && left-- > 0)
            {
                throw isForbidden ? new UnauthorizedAccessException(step) : new IOException(step);
            }
        });

        Assert.Equal(Data, place.Path);
        Assert.True(left < 0);
        Check();
    }

    /// <summary>Folder innego konta Windows: nie wiadomo, co w nim jest, więc nie wolno go uznać za pusty i usunąć.</summary>
    [Fact]
    public void Unreadable_folder_counts_as_data()
    {
        Directory.CreateDirectory(Data);
        Assert.False(DataFolder.HasData(Data));
        Assert.True(DataFolder.HasData(Data, _ => throw new UnauthorizedAccessException()));
    }

    [Fact]
    public async Task Fresh_start_is_asked_about_only_once()
    {
        await FillAsync(OtherData);

        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old, false, Registered, DataChoice.Fresh));

        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old, false, Registered));
        Assert.True(DataFolder.HasData(OtherData));
        Assert.Empty(new ConfigStore(Data, new FakeSecretBox()).Load().Programs);
    }

    [Fact]
    public async Task Other_copy_that_still_runs_is_not_touched()
    {
        await FillAsync(OtherData);
        var before = Content(OtherData);
        using (FolderLock.TryTake(OtherData))
        {
            var place = DataFolder.Choose(Program, Old, false, Registered, DataChoice.Move);
            Assert.Null(place.Path);
            Assert.Contains(Other, place.Notice);
            Assert.Contains("jest jeszcze otwart", place.Notice);
            Assert.Contains("ikona przy zegarze", place.Notice);
        }

        Assert.Equal(before, Content(OtherData));
        Assert.Equal(Data, DataFolder.Choose(Program, Old, false, Registered, DataChoice.Move).Path);
        Check();
    }

    [Fact]
    public async Task Nothing_to_ask_about_without_the_other_data()
    {
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old, false, Registered));
        Directory.CreateDirectory(OtherData);
        FolderLock.TryTake(OtherData)!.Dispose();
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old, false, Registered));
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old, false, "nie ścieżka\0"));

        // Wpis wskazuje tę samą kopię, która ma już dane.
        await FillAsync(Data);
        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old, false, Path.Combine(Program, "FixSpark.exe")));
    }

    [Fact]
    public async Task Closed_message_about_separate_data_does_not_return()
    {
        await FillOldAsync();
        await FillAsync(Data);
        var place = DataFolder.Choose(Program, Old);
        Assert.Equal(place, DataFolder.Choose(Program, Old));
        Assert.NotNull(place.Notice);

        DataFolder.HideNotice(place);

        Assert.Equal(new DataPlace(Data, null), DataFolder.Choose(Program, Old));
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
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(path => Path.GetFileName(path) is not ("fixspark.lock" or "fixspark.id"))
            .Order().Select(path => (Path.GetRelativePath(folder, path), File.ReadAllText(path)))];

    private static async Task SendAsync(string? folder, FakeGitHub gitHub)
    {
        if (folder is null || !DataFolder.HasData(folder))
        {
            return;
        }

        var queue = new ReportQueue(folder);
        var sender = new ReportSender(new HttpClient(gitHub), queue, () => AppConfig.Default with { Programs = [Sample.Profile() with { SeparateFiles = false, FilesRepository = null, FilesToken = null }] }, new ManualTime());
        foreach (var waiting in queue.Waiting())
        {
            Assert.Null((await sender.SendAsync(waiting.Report.Id, default)).Error);
        }
    }

    private Task FillOldAsync() => FillAsync(Old);

    private static async Task FillAsync(string folder)
    {
        new ConfigStore(folder, new FakeSecretBox()).Save(AppConfig.Default with { Person = "Jan", Programs = [Sample.Profile()] });
        var queue = new ReportQueue(folder);
        await queue.AddAsync(Sample.Report(), [Sample.File("a.txt", "treść")], default);
        queue.SaveDraft(Sample.Report("szkic1"), [Sample.File("b.txt", "szkic")]);
        new IssueCache(folder).Save(new CachedRepository("ktos/repo", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, [], []));
        FolderLock.TryTake(folder)!.Dispose();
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
