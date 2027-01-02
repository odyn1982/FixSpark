using System.IO.Compression;
using System.Text.Json.Nodes;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly Desk _desk = new(Desk.Program());
    private readonly TempFolder _other = new();
    private readonly Backups _backups;

    public BackupTests() => _backups = new Backups(_desk.Folder.Path, _desk.Settings, _desk.Queue, _desk.Time, "KOMPUTER-A");

    public void Dispose()
    {
        _desk.Dispose();
        _other.Dispose();
    }

    private static readonly AttachmentSource Picture = Sample.File("zrzut.png", "obraz", true);

    /// <summary>Kolejka z jednym zgłoszeniem, szkic i zapisana lista.</summary>
    private async Task FillAsync()
    {
        await _desk.Queue.AddAsync(Sample.Report("a1") with { ProgramId = "p1" }, [Picture], default);
        _desk.Queue.SaveDraft(Sample.Report("szkic1") with { Title = "Szkic" }, [Sample.File("b.txt", "plik")]);
        new IssueCache(_desk.Folder.Path).Save(new("ktos/repo", _desk.Time.Now, _desk.Time.Now, [], []));
    }

    private string Make() => _backups.Make(BackupReason.Daily);

    /// <summary>Cała treść folderu danych poza kopiami.</summary>
    private string State() => string.Join('\n', Directory.GetFiles(_desk.Folder.Path, "*", SearchOption.AllDirectories)
        .Where(path => !path.StartsWith(_backups.DefaultFolder, StringComparison.Ordinal)).Order(StringComparer.Ordinal)
        .Select(path => path + "=" + File.ReadAllText(path)));

    private Task ChangeAsync(string person) => _desk.Settings.UpdateAsync(config => config with { Person = person });

    private static List<string> Names(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        return [.. archive.Entries.Select(entry => entry.FullName)];
    }

    [Fact]
    public async Task Copy_has_everything_but_the_other_copies()
    {
        await FillAsync();
        File.WriteAllText(_desk.Folder.File("fixspark.lock"), "");
        File.WriteAllText(_desk.Folder.File("fixspark.id"), "x");
        Make();
        _desk.Time.Now += TimeSpan.FromSeconds(1);
        var path = Make();

        Assert.Matches(@"^FixSpark-kopia-20261226-141001-KOMPUTER-A-[0-9a-f]{8}\.zip$", Path.GetFileName(path));
        var names = Names(path);
        Assert.Contains("ustawienia.json", names);
        Assert.Contains("kolejka/a1/zgloszenie.json", names);
        Assert.Contains("kolejka/a1/pliki/zrzut.png", names);
        Assert.Contains("szkic/szkic.json", names);
        Assert.Contains("zgloszenia/ktos__repo.json", names);
        Assert.DoesNotContain(names, name => name.Contains("kopie") || name.StartsWith("fixspark", StringComparison.Ordinal));
        using var archive = ZipFile.OpenRead(path);
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            Assert.DoesNotContain(Sample.Token, reader.ReadToEnd());
        }

        var content = _backups.Check(path);
        Assert.Equal(("Jan", 0, true), (content.Settings!.Person, content.LostTokens, content.HasDraft));
        Assert.Equal(["a1"], content.Waiting);
        Assert.Equal(new DateTime(2026, 12, 26, 14, 10, 1), content.CreatedAt);
    }

    [Fact]
    public void Two_copies_in_the_same_second_have_different_names()
    {
        Assert.NotEqual(Make(), Make());
        Assert.Equal(2, Backups.List(_backups.DefaultFolder).Count);
    }

    [Fact]
    public async Task Only_the_newest_copies_stay()
    {
        await _desk.Settings.UpdateAsync(config => config with { BackupsKept = 3, BackupFolder = _other.Path });
        File.WriteAllText(_other.File("FixSpark-kopia-moja.zip"), "nie ruszać");
        File.WriteAllText(_other.File("zdjecia.zip"), "nie ruszać");
        var made = new List<string>();
        for (var day = 0; day < 5; day++)
        {
            made.Add(Make());
            _desk.Time.Now += TimeSpan.FromDays(1);
        }

        Assert.Equal(made[2..].AsEnumerable().Reverse(), Backups.List(_other.Path).Select(file => file.Path));
        Assert.Equal(5, Directory.GetFiles(_other.Path).Length);
    }

    [Fact]
    public async Task Copy_made_after_the_clock_went_back_is_not_the_first_to_go()
    {
        await _desk.Settings.UpdateAsync(config => config with { BackupsKept = 3 });
        for (var day = 0; day < 3; day++)
        {
            Make();
            _desk.Time.Now += TimeSpan.FromDays(1);
        }

        _desk.Time.Now -= TimeSpan.FromDays(400);
        Assert.True(File.Exists(Make()));
    }

    [Theory]
    [InlineData("zapisana")]
    [InlineData("sprawdzona")]
    [InlineData("nazwana")]
    [InlineData("usunięte najstarsze")]
    public async Task Interrupted_copy_leaves_the_older_ones(string killedAt)
    {
        await FillAsync();
        await _desk.Settings.UpdateAsync(config => config with { BackupsKept = 3 });
        for (var number = 0; number < 3; number++)
        {
            Make();
            _desk.Time.Now += TimeSpan.FromSeconds(1);
        }

        var before = State();
        Assert.Throws<KilledException>(() => _backups.Make(BackupReason.Daily, _backups.DefaultFolder, null, step => { if (step == killedAt) { throw new KilledException(); } }));

        Assert.Equal(before, State());
        Assert.True(Backups.List(_backups.DefaultFolder).Count >= 3);
        Assert.All(Backups.List(_backups.DefaultFolder), file => _backups.Check(file.Path));

        _desk.Time.Now += TimeSpan.FromDays(2);
        foreach (var rest in Directory.GetFiles(_backups.DefaultFolder, "*.tmp"))
        {
            File.SetLastWriteTimeUtc(rest, DateTime.UtcNow.AddDays(-2));
        }

        Make();
        Assert.Equal(3, Directory.GetFiles(_backups.DefaultFolder).Length);
    }

    [Fact]
    public async Task Failed_copy_explains_and_leaves_nothing()
    {
        var file = _other.File("plik");
        File.WriteAllText(file, "to nie folder");
        await _desk.Settings.UpdateAsync(config => config with { BackupFolder = Path.Combine(file, "kopie") });

        var error = Assert.Throws<BackupException>(Make);

        Assert.StartsWith("Nie udało się zrobić kopii zapasowej", error.Message);
        Assert.Contains(file, error.Message);
    }

    [Fact]
    public async Task Report_sent_while_copying_is_not_half_copied()
    {
        await FillAsync();
        File.Delete(Path.Combine(_desk.Folder.Path, "kolejka", "a1", "pliki", "zrzut.png"));

        Assert.Empty(_backups.Check(Make()).Waiting);
    }

    [Fact]
    public async Task Restoring_the_settings_leaves_the_queue_alone_and_keeps_a_copy_of_the_present()
    {
        await FillAsync();
        var path = Make();
        _desk.Queue.Remove("a1");
        _desk.Queue.ClearDraft();
        await ChangeAsync("Ola");
        _desk.Time.Now += TimeSpan.FromMinutes(1);
        var changes = 0;
        _desk.Settings.Changed += () => changes++;

        var result = await _backups.RestoreAsync(path, new(Settings: true));

        Assert.Equal("Jan", _desk.Settings.Current.Person);
        Assert.Equal("Jan", _desk.Store.Load().Person);
        Assert.Equal(Sample.Token, _desk.Settings.Current.Programs[0].IssuesToken);
        Assert.Equal(1, changes);
        Assert.Empty(_desk.Queue.Waiting());
        Assert.Null(_desk.Queue.LoadDraft());
        Assert.Equal("Ola", _backups.Check(result.Copy).Settings!.Person);
        Assert.Equal(BackupReason.BeforeRestore, Backups.List(_backups.DefaultFolder)[0].Reason);
        Assert.Equal((0, null), (result.Waiting, result.Draft));
    }

    [Fact]
    public async Task Place_of_the_copies_is_not_restored()
    {
        var path = Make();
        await _desk.Settings.UpdateAsync(config => config with { BackupFolder = _other.Path, BackupsKept = 30 });

        await _backups.RestoreAsync(path, new(Settings: true));

        Assert.Equal((_other.Path, 30), (_desk.Settings.Current.BackupFolder, _desk.Settings.Current.BackupsKept));
    }

    [Fact]
    public async Task Tokens_from_another_computer_stay_in_the_file_and_are_counted()
    {
        using var second = new TempFolder();
        var settings = new AppSettings(new ConfigStore(second.Path, new FakeSecretBox("B")));
        var elsewhere = new Backups(second.Path, settings, new ReportQueue(second.Path), _desk.Time);
        var path = Make();
        await settings.UpdateAsync(config => config with { Person = "Ktoś inny" });

        Assert.Equal(1, elsewhere.Check(path).LostTokens);
        await elsewhere.RestoreAsync(path, new(Settings: true));

        Assert.Null(settings.Current.Programs[0].IssuesToken);
        Assert.True(settings.HasUnreadableToken("p1", files: false));
        await settings.UpdateAsync(config => config with { Person = "Ola" });
        Assert.Equal(Sample.Token, new ConfigStore(second.Path, new FakeSecretBox("A")).Load().Programs[0].IssuesToken);
    }

    [Fact]
    public async Task Restored_reports_are_looked_for_before_they_are_sent()
    {
        await FillAsync();
        var path = Make();
        Assert.Null((await _desk.Sender.SendAsync("a1", default)).Error);
        Assert.Single(_desk.GitHub.Issues);

        // Jak po ponownym uruchomieniu: wysyłka nie pamięta, co już wyszło.
        var sender = new ReportSender(_desk.Http, _desk.Queue, () => _desk.Settings.Current, _desk.Time);
        var told = 0;
        _backups.WaitingRestored += () => told++;
        var result = await _backups.RestoreAsync(path, new(Settings: false, Waiting: true));
        Assert.Equal((1, 0, 0), (result.Waiting, result.AlreadyWaiting, result.Damaged));
        Assert.Equal(1, told);
        Assert.True(Assert.Single(_desk.Queue.Waiting()).IsRestored);
        Assert.Equal("obraz", Sample.Read(_desk.Queue.OpenAttachment("a1", "zrzut.png")));

        Assert.Null((await sender.SendAsync("a1", default)).Error);

        Assert.Single(_desk.GitHub.Issues);
        Assert.Empty(_desk.Queue.Waiting());
    }

    [Fact]
    public async Task Restored_report_that_never_went_out_is_sent()
    {
        await FillAsync();
        var path = Make();
        _desk.Queue.Remove("a1");
        await _backups.RestoreAsync(path, new(Settings: false, Waiting: true));

        var result = await _desk.Sender.SendAsync("a1", default);
        Assert.Empty(_desk.GitHub.Writes);
        Assert.True(_desk.Queue.AllowResend("a1", Assert.IsType<UncertainIssue>(result.UncertainAttempt)));
        Assert.Null((await _desk.Sender.SendAsync("a1", default)).Error);
        Assert.Single(_desk.GitHub.Issues);
    }

    /// <summary>Po wysłaniu program dostał inne repozytorium. Zgłoszenie jest dalej w poprzednim i nie może powstać drugi raz.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restored_report_is_looked_for_also_where_it_was_going(bool isReadable)
    {
        await _desk.Queue.AddAsync(Sample.Report("a1") with { ProgramId = "p1" }, [], default, "ktos/repo");
        var path = Make();
        Assert.Null((await _desk.Sender.SendAsync("a1", default)).Error);
        await _desk.Settings.UpdateAsync(config => config with
        {
            Programs = [Desk.Program() with { IssuesRepository = "ktos/pliki" }, .. isReadable ? new[] { Desk.Program("p2", "Drugi") } : []],
        });
        var sender = new ReportSender(_desk.Http, _desk.Queue, () => _desk.Settings.Current, _desk.Time);
        await _backups.RestoreAsync(path, new(Settings: false, Waiting: true));

        var result = await sender.SendAsync("a1", default);

        Assert.Single(_desk.GitHub.Issues);
        if (isReadable)
        {
            Assert.Equal(1, result.Number);
            Assert.Empty(_desk.Queue.Waiting());
            return;
        }

        // Nie ma czym sprawdzić, więc decyduje osoba. Zgoda dotyczy tylko poprzedniego repozytorium.
        Assert.True(result.NeedsResendConsent);
        Assert.Contains("ktos/repo", result.Error);
        Assert.True((await sender.SendAsync("a1", default)).NeedsResendConsent);
        Assert.True(_desk.Queue.AllowResend("a1", result.UncertainAttempt!));
        var change = Assert.IsType<DestinationChange>((await sender.SendAsync("a1", default)).Change);
        Assert.True(_desk.Queue.Bind("a1", change.Previous, change.Next, confirmed: true));
        Assert.Null((await sender.SendAsync("a1", default)).Error);
        Assert.Equal(2, _desk.GitHub.Issues.Count);
    }

    /// <summary>Znalezione w obecnym repozytorium: o poprzednie nie trzeba pytać.</summary>
    [Fact]
    public async Task Restored_report_found_in_the_present_repository_asks_nothing()
    {
        await _desk.Queue.AddAsync(Sample.Report("a1") with { ProgramId = "p1" }, [], default, "ktos/dawne");
        var path = Make();
        var change = Assert.IsType<DestinationChange>((await _desk.Sender.SendAsync("a1", default)).Change);
        Assert.True(_desk.Queue.Bind("a1", change.Previous, change.Next, confirmed: true));
        Assert.Null((await _desk.Sender.SendAsync("a1", default)).Error);
        var sender = new ReportSender(_desk.Http, _desk.Queue, () => _desk.Settings.Current, _desk.Time);
        await _backups.RestoreAsync(path, new(Settings: false, Waiting: true));

        Assert.Equal(1, (await sender.SendAsync("a1", default)).Number);
        Assert.Single(_desk.GitHub.Issues);
    }

    /// <summary>To zgłoszenie mogło już wyjść. Z tym samym znakiem nowy tekst zginąłby jako „już wysłany”.</summary>
    [Fact]
    public async Task Restored_draft_is_a_new_report()
    {
        await FillAsync();
        var path = Make();
        _desk.Queue.ClearDraft();
        await _desk.Queue.AddAsync(Sample.Report("szkic1") with { ProgramId = "p1" }, [], default);
        Assert.Null((await _desk.Sender.SendAsync("szkic1", default)).Error);

        await _backups.RestoreAsync(path, new(Settings: false, Draft: true));
        var draft = _desk.Queue.LoadDraft()!;
        Assert.NotEqual("szkic1", draft.Report.Id);
        Assert.Equal(("Szkic", "plik"), (draft.Report.Title, Sample.Read(Assert.Single(draft.Files).Open())));
        await _desk.Queue.AddAsync(draft.Report with { ProgramId = "p1", Description = "Nowa sprawa" }, draft.Files, default);

        Assert.Equal(2, (await _desk.Sender.SendAsync(draft.Report.Id, default)).Number);
        Assert.Contains(_desk.GitHub.Issues, issue => ((string)issue["body"]!).Contains("Nowa sprawa"));
    }

    /// <summary>Awaria między kolejką a usunięciem szkicu: ten szkic już czeka jako zgłoszenie, więc nie wraca drugi raz.</summary>
    [Fact]
    public async Task Draft_that_is_already_waiting_is_not_offered()
    {
        await FillAsync();
        _desk.Queue.SaveDraft(Sample.Report("a1"), []);
        Assert.False(_backups.Check(Make()).HasDraft);
    }

    [Fact]
    public async Task Waiting_report_and_newer_draft_are_not_replaced()
    {
        await FillAsync();
        var path = Make();
        _desk.Queue.MarkFailed("a1", "Nowszy stan");
        _desk.Queue.SaveDraft(Sample.Report("szkic2") with { Title = "Nowszy" }, []);

        var result = await _backups.RestoreAsync(path, new(Settings: false, Waiting: true, Draft: true));

        Assert.Equal((0, 1, false), (result.Waiting, result.AlreadyWaiting, result.Draft));
        Assert.Equal("Nowszy stan", Assert.Single(_desk.Queue.Waiting()).LastError);
        Assert.Equal("Nowszy", _desk.Queue.LoadDraft()!.Report.Title);
    }

    [Fact]
    public async Task Draft_comes_back_with_its_files()
    {
        await FillAsync();
        var path = Make();
        _desk.Queue.ClearDraft();

        Assert.True((await _backups.RestoreAsync(path, new(Settings: false, Draft: true))).Draft);

        var draft = new ReportQueue(_desk.Folder.Path).LoadDraft()!;
        Assert.Equal("Szkic", draft.Report.Title);
        Assert.Equal("plik", Sample.Read(Assert.Single(draft.Files).Open()));
    }

    /// <summary>Awaria w każdym kroku: ustawienia są całe, stare albo nowe, zgłoszenie jest całe albo go nie ma, a druga próba kończy pracę.</summary>
    [Theory]
    [InlineData("sprawdzona")]
    [InlineData("kopia obecnego stanu")]
    [InlineData("ustawienia")]
    [InlineData("pliki zgłoszenia a1")]
    [InlineData("zgłoszenie a1")]
    [InlineData("pliki szkicu")]
    [InlineData("szkic")]
    public async Task Interrupted_restoring_never_leaves_a_half(string killedAt)
    {
        await FillAsync();
        var path = Make();
        _desk.Queue.Remove("a1");
        _desk.Queue.ClearDraft();
        await ChangeAsync("Ola");
        var all = new RestoreChoice(true, true, true);

        await Assert.ThrowsAsync<KilledException>(() => _backups.RestoreAsync(path, all, step => { if (step == killedAt) { throw new KilledException(); } }));

        var settings = new AppSettings(new ConfigStore(_desk.Folder.Path, new FakeSecretBox()));
        var queue = new ReportQueue(_desk.Folder.Path);
        Assert.Contains(settings.Current.Person, new[] { "Jan", "Ola" });
        Assert.Null(settings.Problem);
        Assert.Equal(killedAt is "zgłoszenie a1" or "pliki szkicu" or "szkic" ? 1 : 0, queue.Waiting().Count);
        Assert.Empty(queue.Unreadable());
        Assert.Equal(killedAt == "szkic", queue.LoadDraft() is not null);
        Assert.Null(queue.DraftProblem);

        await new Backups(_desk.Folder.Path, settings, queue, _desk.Time).RestoreAsync(path, all);
        Assert.Equal("Jan", settings.Current.Person);
        Assert.Equal("obraz", Sample.Read(queue.OpenAttachment(Assert.Single(queue.Waiting()).Report.Id, "zrzut.png")));
        Assert.Equal("Szkic", queue.LoadDraft()!.Report.Title);
    }

    [Fact]
    public async Task Without_a_copy_of_the_present_nothing_is_restored()
    {
        var path = Path.Combine(_other.Path, "kopia.zip");
        File.Move(Make(), path);
        var file = _other.File("plik");
        File.WriteAllText(file, "to nie folder");
        await _desk.Settings.UpdateAsync(config => config with { Person = "Ola", BackupFolder = Path.Combine(file, "kopie") });
        BlockDefault();
        var before = State();

        var error = await Assert.ThrowsAsync<BackupException>(() => _backups.RestoreAsync(path, new(true)));

        Assert.Contains("nic nie zostało zmienione", error.Message);
        Assert.Contains("Podłącz dysk albo zmień folder w Ustawienia → Kopie zapasowe.", error.Message);
        Assert.Equal(before, State());
    }

    /// <summary>Bez dysku z kopiami ratunek nie może czekać: poprzedni stan trafia obok danych.</summary>
    [Fact]
    public async Task Missing_folder_does_not_block_restoring_from_a_file()
    {
        var path = _other.File("kopia.zip");
        File.Move(Make(), path);
        var gone = Path.Combine(path, "odłączony");
        await _desk.Settings.UpdateAsync(config => config with { Person = "Ola", BackupFolder = gone });
        var message = Assert.Throws<BackupException>(Make).Message;
        Assert.Contains("Podłącz dysk albo zmień folder w Ustawienia → Kopie zapasowe.", message);

        var result = await _backups.RestoreAsync(path, new(true));

        Assert.Equal(("Jan", gone), (_desk.Settings.Current.Person, _desk.Settings.Current.BackupFolder));
        Assert.Equal(_backups.DefaultFolder, Path.GetDirectoryName(result.Copy));
        Assert.Equal("Ola", _backups.Check(result.Copy).Settings!.Person);
    }

    /// <summary>Dwa komputery z jednym folderem kopii w sieci albo na dysku wspólnym: każdy liczy, usuwa i pokazuje tylko swoje.</summary>
    [Theory]
    [InlineData("KOMPUTER-B", false)]
    [InlineData("KOMPUTER-A", false)]
    [InlineData("KOMPUTER-B", true)]
    public async Task Copies_of_others_in_the_same_folder_are_left_alone(string computer, bool isSameData)
    {
        using var second = new Desk(Desk.Program());
        second.Time.Now = _desk.Time.Now;
        await _desk.Settings.UpdateAsync(config => config with { BackupFolder = _other.Path, BackupsKept = 3 });
        await second.Settings.UpdateAsync(config => config with { BackupFolder = _other.Path, BackupsKept = 3 });
        var first = Make();
        if (isSameData)
        {
            // Skopiowany cały folder „dane”.
            foreach (var file in Directory.GetFiles(_desk.Folder.Path).Where(file => !File.Exists(second.Folder.File(Path.GetFileName(file)))))
            {
                File.Copy(file, second.Folder.File(Path.GetFileName(file)));
            }
        }

        var others = new Backups(second.Folder.Path, second.Settings, second.Queue, second.Time, computer);
        Assert.Empty(others.ListOwn(_other.Path));
        new BackupSchedule(others, second.Time).MakeDaily();
        var their = Assert.Single(others.ListOwn(_other.Path));
        Assert.Equal(computer, their.Computer);

        for (var number = 0; number < 5; number++)
        {
            second.Time.Now += TimeSpan.FromDays(1);
            others.Make(BackupReason.Daily);
        }

        Assert.True(File.Exists(first));
        Assert.Equal(3, others.ListOwn(_other.Path).Count);
        Assert.Equal(first, Assert.Single(_backups.ListOwn(_other.Path)).Path);

        var content = others.Check(first);
        Assert.Equal(("KOMPUTER-A", computer == "KOMPUTER-A", false), (content.Computer, content.IsFromHere, content.IsOwn));
        Assert.True(_backups.Check(first).IsOwn);
    }

    /// <summary>Po przeniesieniu danych do nowego folderu programu kopie są dalej swoje.</summary>
    [Fact]
    public void Copies_stay_own_after_the_data_move()
    {
        using var place = new TempFolder();
        var made = Path.GetFileName(Make());
        var (program, old) = (place.File("program"), place.File("FixSpark"));
        Directory.CreateDirectory(program);
        Directory.Move(_desk.Folder.Path, old);

        var data = DataFolder.Choose(program, old).Path!;

        var settings = new AppSettings(new ConfigStore(data, new FakeSecretBox()));
        var moved = new Backups(data, settings, new ReportQueue(data), _desk.Time, "KOMPUTER-A");
        Assert.Equal(made, Path.GetFileName(Assert.Single(moved.ListOwn(moved.DefaultFolder)).Path));
        Directory.CreateDirectory(_desk.Folder.Path);
    }

    [Theory]
    [InlineData("PC-12345678", "PC-12345678")]
    [InlineData("Żółty/kąt:1", "Żółty_kąt_1")]
    [InlineData("", "komputer")]
    public void Any_computer_name_fits_in_the_file_name(string computer, string name)
    {
        var backups = new Backups(_desk.Folder.Path, _desk.Settings, _desk.Queue, _desk.Time, computer);
        backups.Make(BackupReason.BeforeUpdate);
        backups.Make(BackupReason.BeforeUpdate);
        Assert.Equal(2, backups.ListOwn(backups.DefaultFolder).Count);
        Assert.All(backups.ListOwn(backups.DefaultFolder), file => Assert.Equal((name, BackupReason.BeforeUpdate), (file.Computer, file.Reason)));
    }

    [Fact]
    public async Task Restored_copy_is_not_deleted_as_the_oldest()
    {
        await _desk.Settings.UpdateAsync(config => config with { BackupsKept = 3 });
        var path = Make();
        for (var number = 0; number < 2; number++)
        {
            _desk.Time.Now += TimeSpan.FromMinutes(1);
            Make();
        }

        _desk.Time.Now += TimeSpan.FromMinutes(1);
        await _backups.RestoreAsync(path, new(true));

        Assert.True(File.Exists(path));
    }

    /// <summary>Uszkodzony, obcy albo złośliwy plik: odmowa bez żadnej zmiany.</summary>
    [Theory]
    [InlineData("nie zip", "nie jest kopią")]
    [InlineData("obcy zip", "nie jest kopią")]
    [InlineData("inny program", "nie jest kopią")]
    [InlineData("nowszy format", "nowszej wersji")]
    [InlineData("ucięty", "uszkodzon")]
    [InlineData("zmieniony bajt", "uszkodzon")]
    [InlineData("brak pliku", "uszkodzon")]
    [InlineData("dodatkowy plik", "uszkodzon")]
    [InlineData("wyjście z folderu", "uszkodzon")]
    [InlineData("wyjście z folderu przez \\", "uszkodzon")]
    [InlineData("pełna ścieżka", "uszkodzon")]
    [InlineData("dwa razy ten sam plik", "uszkodzon")]
    [InlineData("ustawienia to śmieci", "uszkodzon")]
    public async Task Bad_file_is_refused_and_changes_nothing(string kind, string text)
    {
        await FillAsync();
        var path = _other.File("zla.zip");
        File.Copy(Make(), path);
        switch (kind)
        {
            case "nie zip":
                File.WriteAllText(path, "to nie jest zip");
                break;
            case "obcy zip":
                File.Delete(path);
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    Write(zip, "ustawienia.json", "{}");
                }

                break;
            case "ucięty":
                File.WriteAllBytes(path, File.ReadAllBytes(path)[..^200]);
                break;
            case "inny program":
                Change(path, list => list["Program"] = "Inny");
                break;
            case "nowszy format":
                Change(path, list => list["Format"] = 2);
                break;
            case "zmieniony bajt":
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
                {
                    zip.GetEntry("kolejka/a1/pliki/zrzut.png")!.Delete();
                    Write(zip, "kolejka/a1/pliki/zrzut.png", "obraX");
                }

                break;
            case "brak pliku":
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
                {
                    zip.GetEntry("kolejka/a1/pliki/zrzut.png")!.Delete();
                }

                break;
            case "dodatkowy plik":
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
                {
                    Write(zip, "zgloszenia/x.json", "{}");
                }

                break;
            case "dwa razy ten sam plik":
                Add(path, "zgloszenia/KTOS__repo.json", "{}");
                break;
            case "ustawienia to śmieci":
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
                {
                    zip.GetEntry("ustawienia.json")!.Delete();
                }

                Change(path, list => list["Files"]!.AsArray().RemoveAll(file => (string?)file!["Name"] == "ustawienia.json"));
                Add(path, "ustawienia.json", "to nie json");
                break;
            default:
                Add(path, kind switch
                {
                    "wyjście z folderu" => "kolejka/a1/pliki/../../../../x.txt",
                    "wyjście z folderu przez \\" => "kolejka/a1/pliki/..\\..\\x.txt",
                    _ => "/tmp/x.txt",
                }, "x");
                break;
        }

        var before = State();
        var copies = Directory.GetFiles(_backups.DefaultFolder).Length;

        Assert.Contains(text, Assert.Throws<BackupException>(() => _backups.Check(path)).Message);
        Assert.Contains(text, (await Assert.ThrowsAsync<BackupException>(() => _backups.RestoreAsync(path, new(true, true, true)))).Message);

        Assert.Equal(before, State());
        Assert.Equal(copies, Directory.GetFiles(_backups.DefaultFolder).Length);

        static void Write(ZipArchive zip, string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }

        // Dopisuje plik razem z prawdziwą sumą w spisie, więc odmówić może tylko sprawdzenie nazwy albo treści.
        static void Add(string path, string name, string text)
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                Write(zip, name, text);
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            Change(path, list => list["Files"]!.AsArray().Add(new JsonObject
            {
                ["Name"] = name,
                ["Size"] = bytes.Length,
                ["Sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
            }));
        }

        static void Change(string path, Action<JsonNode> change)
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
            var entry = zip.GetEntry("kopia.json")!;
            JsonNode list;
            using (var stream = entry.Open())
            {
                list = JsonNode.Parse(stream)!;
            }

            change(list);
            entry.Delete();
            Write(zip, "kopia.json", list.ToJsonString());
        }
    }

    [Fact]
    public async Task Copy_is_made_once_a_day_also_when_the_program_stays_open()
    {
        var schedule = new BackupSchedule(_backups, _desk.Time);
        schedule.MakeDaily();
        schedule.MakeDaily();
        Assert.Single(Backups.List(_backups.DefaultFolder));
        _desk.Time.Now += TimeSpan.FromHours(10);
        schedule.MakeDaily();
        Assert.Equal(2, Backups.List(_backups.DefaultFolder).Count);

        using var stop = new CancellationTokenSource();
        var running = schedule.RunAsync(stop.Token);
        await Desk.UntilAsync(() => Backups.List(_backups.DefaultFolder).Count >= 4);
        await stop.CancelAsync();
        await running;
        Assert.Contains(TimeSpan.FromHours(1), _desk.Time.Waits);
    }

    [Fact]
    public async Task Failed_daily_copy_is_told_once_and_forgotten_after_a_good_one()
    {
        await _desk.Settings.UpdateAsync(config => config with { BackupFolder = Path.Combine(_desk.Folder.File("ustawienia.json"), "x") });
        var schedule = new BackupSchedule(_backups, _desk.Time);
        var told = new List<string?>();
        schedule.ProblemChanged += () => told.Add(schedule.Problem);
        schedule.MakeDaily();
        schedule.MakeDaily();
        Assert.StartsWith("Nie udało się zrobić kopii zapasowej", Assert.Single(told));

        await _desk.Settings.UpdateAsync(config => config with { BackupFolder = null });
        schedule.MakeDaily();
        Assert.Equal(2, told.Count);
        Assert.Null(schedule.Problem);
    }

    [Fact]
    public void Nothing_is_copied_before_the_first_settings()
    {
        using var empty = new Desk();
        var backups = new Backups(empty.Folder.Path, empty.Settings, empty.Queue, empty.Time);
        new BackupSchedule(backups, empty.Time).MakeDaily();
        Assert.False(Directory.Exists(backups.DefaultFolder));
    }

    /// <summary>Na miejscu folderu „kopie” leży plik.</summary>
    private void BlockDefault()
    {
        if (Directory.Exists(_backups.DefaultFolder))
        {
            Directory.Delete(_backups.DefaultFolder, recursive: true);
        }

        File.WriteAllText(_backups.DefaultFolder, "");
    }

    private sealed class KilledException : Exception;
}
