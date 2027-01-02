using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class StartArgumentsTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

    [Fact]
    public void Arguments_are_read_and_unknown_ones_ignored()
    {
        Assert.Equal(new StartArguments("Mój program", null), StartArguments.Parse(["--program", " Mój program "]));
        Assert.Equal(new StartArguments("Mój program", Path.GetFullPath("dane.json")), StartArguments.Parse(["--DANE=dane.json", "--inne", "x", "--Program=Mój program"]));
        Assert.True(StartArguments.Parse([]).IsEmpty);
        Assert.True(StartArguments.Parse(["--program", "--dane"]).IsEmpty);
        Assert.True(StartArguments.Parse(["--program", " "]).IsEmpty);
        Assert.False(StartArguments.Parse(["--dane", "zła\0ścieżka"]).IsEmpty); // Okno powie, że danych nie ma.
    }

    [Fact]
    public async Task Program_is_chosen_by_name_ignoring_case()
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi"));
        await desk.Ui;
        await desk.Report.StartAsync();

        // Nazwa z polecenia jest ważniejsza niż ta z pliku.
        var file = Write(desk.Folder, """{ "program": "Mój program", "KIND": "pomysł", "area": "Wyliczenie", "title": "Oferta 12", "context": "cena: 5", "programVersion": 2.5, "inne": [1] }""");
        var data = new StartArguments("DRUGI", file).Read(desk.Folder.Path);

        Assert.Null(data.Problem);
        Assert.True(await desk.Report.ReceiveAsync(data));
        Assert.True(File.Exists(file)); // Usunięcie należy do wywołującego.
        Assert.Equal("Oferta 12", desk.Queue.LoadDraft()!.Report.Title);
        data.DeleteFile();
        Assert.False(File.Exists(file));
        Assert.Equal(
            ("p2", true, "Wyliczenie", "Oferta 12", "cena: 5"),
            (desk.Report.Program!.Id, desk.Report.IsIdea, desk.Report.Area, desk.Report.Title, desk.Report.Context));
        Assert.Equal("2.5", data.Prefill!.ProgramVersion);
    }

    [Fact]
    public async Task Unknown_program_requires_a_choice()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Report.StartAsync();

        await desk.Report.ReceiveAsync(new StartArguments("Nieznany", null).Read(desk.Folder.Path));

        Assert.Null(desk.Report.Program);
        Assert.Contains("„Nieznany”", desk.Report.Message);
        Assert.True(desk.Report.IsError);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ \"title\": ")]
    [InlineData("[1, 2]")]
    [InlineData("null")]
    public async Task Broken_or_missing_data_file_still_opens_the_window(string? content)
    {
        using var desk = new Desk(Desk.Program(), Desk.Program("p2", "Drugi"));
        await desk.Ui;
        await desk.Report.StartAsync();
        var file = content is null ? desk.Folder.File("brak.json") : Write(desk.Folder, content);

        var data = new StartArguments("Drugi", file).Read(desk.Folder.Path);
        Assert.True(await desk.Report.ReceiveAsync(data));

        Assert.Equal("p2", desk.Report.Program!.Id);
        Assert.Contains("danych", desk.Report.Message);
        Assert.True(desk.Report.IsError);
        data.DeleteFile(); // Uszkodzony też mógł mieć dane klientów.
        Assert.False(File.Exists(file));

        // Wpisana treść zostaje i nikt o nic nie pyta, bo nie ma czym jej zastąpić.
        desk.Report.Description = "Moje słowa";
        Assert.True(await desk.Report.ReceiveAsync(data));
        Assert.Equal("Moje słowa", desk.Report.Description);
        Assert.Empty(desk.Dialogs.Questions);
        Assert.Contains("danych", desk.Report.Message);
    }

    [Fact]
    public void Data_over_1_MB_is_refused()
    {
        using var folder = new TempFolder();
        var most = Write(folder, Json(1024 * 1024));
        Assert.Null(new StartArguments(null, most).Read(folder.Path).Problem);

        var tooBig = Write(folder, Json(1024 * 1024 + 1));
        var data = new StartArguments(null, tooBig).Read(folder.Path);
        Assert.Null(data.Prefill);
        Assert.Contains("1 MB", data.Problem);
        data.DeleteFile();
        Assert.True(File.Exists(tooBig)); // Nieprzeczytany, więc może to nie są dane dla FixSparka.

        static string Json(int size) => "{\"context\":\"" + new string('a', size - 14) + "\"}";
    }

    [Fact]
    public void Data_file_is_deleted_only_from_the_temporary_folder()
    {
        using var folder = new TempFolder();
        var temporary = Directory.CreateDirectory(folder.File("temp")).FullName;
        Directory.CreateDirectory(Path.Combine(temporary, "w środku"));
        const string json = """{ "title": "Oferta" }""";
        var good = Path.Combine(temporary, "w środku", "dane.json");
        File.WriteAllText(good, json);
        var read = new StartArguments(null, good).Read(temporary);
        Assert.Equal("Oferta", read.Prefill!.Title);
        read.DeleteFile();
        Assert.False(File.Exists(good));

        var outside = Write(folder, json);
        Directory.CreateDirectory(folder.File("temp2"));
        var sibling = Path.Combine(folder.File("temp2"), "dane.json");
        File.WriteAllText(sibling, json);
        var other = Path.Combine(temporary, "dane.txt");
        File.WriteAllText(other, json);
        var link = Path.Combine(temporary, "link.json");
        File.CreateSymbolicLink(link, outside);
        Directory.CreateSymbolicLink(Path.Combine(temporary, "folder"), folder.File("temp2"));
        string[] refused =
        [
            outside, sibling, other, link, temporary, Path.Combine(temporary, "folder", "dane.json"),
            Path.Combine(temporary, "..", Path.GetFileName(outside)), "zła\0ścieżka",
        ];
        foreach (var path in refused)
        {
            var data = new StartArguments(null, path).Read(temporary);
            Assert.True(data is { Prefill: null, Problem: not null }, path);
            data.DeleteFile();
        }

        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(sibling));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(link));
    }

    [Fact]
    public void Data_is_cleaned_of_secrets()
    {
        using var folder = new TempFolder();
        var file = Write(folder, JsonSerializer.Serialize(new { title = "Błąd\n " + Sample.Token, context = $"hasło=tajne123\nklient jan@example.com\nBearer {Sample.Token}", service = Sample.Token }));

        var data = new StartArguments(null, file).Read(folder.Path).Prefill!;

        Assert.Equal("Błąd ***", data.Title);
        Assert.DoesNotContain("tajne123", data.Context);
        Assert.DoesNotContain("jan@", data.Context);
        Assert.DoesNotContain(Sample.Token, data.Context + data.Service);
    }

    [Fact]
    public async Task Prefill_asks_before_replacing_what_is_typed()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        await desk.Report.StartAsync();
        desk.Report.Description = "Moje słowa";
        var data = new StartData(new("Mój program", null, null, null, "Oferta", null, null), null);

        desk.Dialogs.Answers.Enqueue("Zostaw to zgłoszenie");
        Assert.True(await desk.Report.ReceiveAsync(data));
        Assert.Equal(("Moje słowa", ""), (desk.Report.Description, desk.Report.Title));

        desk.Dialogs.Answers.Enqueue("Zastąp danymi z programu");
        Assert.True(await desk.Report.ReceiveAsync(data));
        Assert.Equal(("", "Oferta"), (desk.Report.Description, desk.Report.Title));
        Assert.Equal(2, desk.Dialogs.Questions.Count);
    }

    /// <summary>Szkic wczytuje się w tle, a dane przychodzą od razu po otwarciu okna.</summary>
    [Fact]
    public async Task Data_waits_for_the_draft_and_for_a_closing_window()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.Dialogs.Answers.Enqueue("Zastąp danymi z programu");
        var data = new StartData(new(null, null, null, null, "Oferta", null, null), null);
        var early = desk.Report.ReceiveAsync(data);
        var second = desk.Report.ReceiveAsync(data with { Prefill = data.Prefill! with { Title = "Oferta 2" } });
        Assert.False(early.IsCompleted);
        Assert.Equal("", desk.Report.Title);

        await desk.Report.StartAsync();
        Assert.True(await early);
        Assert.True(await second);
        Assert.Equal("Oferta 2", desk.Report.Title);

        using var closed = desk.NewReport();
        var late = closed.ReceiveAsync(data);
        closed.Dispose();
        Assert.False(await late); // Trzeba otworzyć nowe okno.
    }

    /// <summary>Szkic jest już zapisany, więc dane wpisane teraz do starego okna by przepadły.</summary>
    [Fact]
    public async Task Data_does_not_go_into_a_window_that_is_closing()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var data = new StartData(new(null, null, null, null, "Oferta", null, null), null);
        await desk.Report.StartAsync();

        Assert.True(await desk.Report.CloseAsync());
        var receiving = desk.Report.ReceiveAsync(data);
        Assert.False(receiving.IsCompleted);
        Assert.Equal("", desk.Report.Title);
        desk.Report.Dispose();
        Assert.False(await receiving);
    }

    [Fact]
    public void Only_one_FixSpark_uses_the_folder()
    {
        using var folder = new TempFolder();
        var path = folder.File("nowy");
        var first = FolderLock.TryTake(path);
        Assert.NotNull(first);
        Assert.Null(FolderLock.TryTake(path));

        first.Dispose();
        using var next = FolderLock.TryTake(path);
        Assert.NotNull(next);
    }

    /// <summary>„FixSpark już działa” przy zepsutym folderze wysłałoby osobę do Menedżera zadań po nic.</summary>
    [Fact]
    public void Other_folder_errors_are_not_taken_for_another_FixSpark()
    {
        using var folder = new TempFolder();
        File.CreateSymbolicLink(folder.File("fixspark.lock"), folder.File("fixspark.lock"));
        Assert.ThrowsAny<IOException>(() => FolderLock.TryTake(folder.Path));
    }

    /// <summary>Okno zajęte pierwszym uruchomieniem dochodzi do drugiego, gdy tamto już powiedziało, że się nie udało.</summary>
    [Fact]
    public async Task Start_that_gave_up_is_not_received_later()
    {
        var name = Name();
        using var stop = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var isReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new List<string?>();
        var listening = StartChannel.ListenAsync(
            name, async (arguments, _) =>
            {
                received.Add(arguments.Program);
                isReceived.TrySetResult();
                await release.Task;
            },
            stop.Token, Long);

        var first = StartChannel.SendAsync(name, new("pierwszy", null), Long);
        await isReceived.Task.WaitAsync(Long); // Inaczej drugie uruchomienie mogłoby dojść przed pierwszym.
        Assert.False(await StartChannel.SendAsync(name, new("spóźniony", null), Short));
        release.SetResult();
        Assert.True(await first);
        Assert.True(await StartChannel.SendAsync(name, new("trzeci", null), Long));

        Assert.Equal(["pierwszy", "trzeci"], received);
        await stop.CancelAsync();
        await listening.WaitAsync(Long);
    }

    [Fact]
    public async Task Starts_are_handled_one_by_one_and_in_order()
    {
        var line = new TaskLine();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new List<int>();
        var first = line.AddAsync(async () => { await release.Task; done.Add(1); throw new InvalidOperationException(); });
        var second = line.AddAsync(() => { done.Add(2); return Task.CompletedTask; });
        Assert.False(line.IsEmpty);
        Assert.Empty(done);

        release.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        await second;
        Assert.Equal([1, 2], done);
        Assert.True(line.IsEmpty);
    }

    /// <summary>Dwa okna Ustawień: zapis w drugim skasowałby programy i tokeny z pierwszego.</summary>
    [Fact]
    public async Task Settings_open_once_at_a_time()
    {
        var settings = new SingleDialog();
        Assert.True(settings.Closed.IsCompleted);
        Task? closed = null;
        Assert.True(settings.Show(() =>
        {
            closed = settings.Closed;
            Assert.False(settings.Show(() => Assert.Fail("drugie okno")));
        }));
        await closed!.WaitAsync(Long);
        Assert.Throws<InvalidOperationException>(() => settings.Show(() => throw new InvalidOperationException()));
        Assert.True(settings.Closed.IsCompleted);
        Assert.True(settings.Show(() => { }));
    }

    [Fact]
    public async Task Second_start_hands_its_arguments_to_the_first()
    {
        var name = Name();
        using var stop = new CancellationTokenSource();
        var received = new List<StartArguments>();
        var listening = StartChannel.ListenAsync(name, (arguments, _) => { received.Add(arguments); return Task.CompletedTask; }, stop.Token);

        var sent = new StartArguments("Żółty „program”", "/tmp/dane.json");
        Assert.True(await StartChannel.SendAsync(name, sent, Long));
        Assert.True(await StartChannel.SendAsync(name, new(null, null), Long));

        Assert.Equal([sent, new(null, null)], received);
        await stop.CancelAsync();
        await listening.WaitAsync(Long);
    }

    [Fact]
    public async Task No_answer_is_reported_in_time()
    {
        Assert.False(await StartChannel.SendAsync(Name(), new("x", null), Short));

        // Zawieszone okno: potok działa, ale nikt nie potwierdza.
        var name = Name();
        using var stop = new CancellationTokenSource();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var isReceived = false;
        var listening = StartChannel.ListenAsync(
            name, async (_, token) =>
            {
                isReceived = true;
                token.Register(() => cancelled.TrySetResult());
                await Task.Delay(Timeout.Infinite, token);
            },
            stop.Token, Short);
        for (var i = 0; i < 20 && !Volatile.Read(ref isReceived); i++) // Na zajętym komputerze dane mogą dojść już po czasie i wtedy okno ich nie dostaje.
        {
            Assert.False(await StartChannel.SendAsync(name, new("x", null), Short * 2));
        }

        await cancelled.Task.WaitAsync(Long); // Spóźnione dane nie pokażą się po komunikacie, że się nie udało.
        await stop.CancelAsync();
        await listening.WaitAsync(Long);
    }

    [Fact]
    public async Task Malformed_input_is_ignored_and_the_channel_keeps_working()
    {
        var name = Name();
        using var stop = new CancellationTokenSource();
        var received = 0;
        var listening = StartChannel.ListenAsync(name, (_, _) => { received++; return Task.CompletedTask; }, stop.Token, Short);

        byte[][] inputs = [[], [1, 2], Frame(int.MaxValue, []), Frame(-1, []), Frame(0, []), Frame(100, [1]), Frame(3, "abc"u8), Frame(4, "null"u8), Frame(2, "[]"u8), Frame(13, "{\"Program\":5}"u8)];
        foreach (var input in inputs)
        {
            await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync((int)Long.TotalMilliseconds);
            try
            {
                await pipe.WriteAsync(input);
                Assert.Equal(0, await pipe.ReadAsync(new byte[1]).AsTask().WaitAsync(Long));
            }
            catch (IOException)
            {
                // Zerwane połączenie też jest odmową.
            }
        }

        Assert.Equal(0, received);
        Assert.True(await StartChannel.SendAsync(name, new("x", null), Long));
        Assert.Equal(1, received);
        await stop.CancelAsync();
        await listening.WaitAsync(Long);
    }

    [Fact]
    public async Task Failure_in_the_window_does_not_stop_the_channel()
    {
        var name = Name();
        using var stop = new CancellationTokenSource();
        var isFirst = true;
        var listening = StartChannel.ListenAsync(
            name, (_, _) =>
            {
                var fails = isFirst;
                isFirst = false;
                return fails ? throw new InvalidOperationException() : Task.CompletedTask;
            },
            stop.Token);

        Assert.False(await StartChannel.SendAsync(name, new("x", null), Long));
        Assert.True(await StartChannel.SendAsync(name, new("x", null), Long));
        await stop.CancelAsync();
        await listening.WaitAsync(Long);
    }

    [Fact]
    public void Place_is_remembered_only_for_the_published_program()
    {
        using var folder = new TempFolder();
        var temporary = Directory.CreateDirectory(folder.File("temp")).FullName;
        var exe = folder.File("FixSpark.exe");
        Assert.True(StartArguments.IsPublished(exe, temporary));
        Assert.False(StartArguments.IsPublished(null, temporary));
        Assert.False(StartArguments.IsPublished(folder.File("dotnet.exe"), temporary));
        Assert.False(StartArguments.IsPublished(Path.Combine(temporary, "zip", "FixSpark.exe"), temporary)); // Uruchomiony wprost z archiwum.

        File.WriteAllText(folder.File("FixSpark.dll"), "");
        Assert.False(StartArguments.IsPublished(exe, temporary));
    }

    /// <summary>Przeglądarka zapisuje „FixSpark (1).exe”, a wydanie może mieć „FixSpark-1.2.0.exe”. Dane obok programu są te same.</summary>
    [Fact]
    public void Name_of_the_file_does_not_choose_the_data_folder()
    {
        using var folder = new TempFolder();
        var temporary = Directory.CreateDirectory(folder.File("temp")).FullName;
        foreach (var name in new[] { "FixSpark.exe", "FixSpark-1.2.0.exe", "FixSpark (1).exe", "zgloszenia.exe" })
        {
            Assert.True(StartArguments.IsInPlace(folder.File(name), folder.Path, temporary));
            Assert.False(StartArguments.IsInPlace(Path.Combine(temporary, "zip", name), Path.Combine(temporary, "zip"), temporary));
        }

        Assert.False(StartArguments.IsInPlace(null, folder.Path, temporary));

        // Budowany przez programistę: „dotnet FixSpark.dll” i FixSpark.exe z biblioteką obok.
        var built = Directory.CreateDirectory(folder.File("bin")).FullName;
        File.WriteAllText(Path.Combine(built, "FixSpark.dll"), "");
        Assert.False(StartArguments.IsInPlace(folder.File("dotnet.exe"), built, temporary));
        Assert.False(StartArguments.IsInPlace(Path.Combine(built, "FixSpark.exe"), built, temporary));
    }

    /// <summary>Do tego samego folderu prowadzą też skrót, dysk sieciowy i ścieżka sieciowa, więc ścieżka nie rozpoznaje właściciela.</summary>
    [Fact]
    public void Owner_of_a_folder_is_the_same_through_every_path()
    {
        using var folder = new TempFolder();
        var data = Directory.CreateDirectory(folder.File("dane")).FullName;
        Directory.CreateSymbolicLink(folder.File("skrot"), data);
        string first;
        using (FolderLock.TryTake(data))
        {
            first = FolderLock.Owner(data)!;
            Assert.Equal(first, FolderLock.Owner(folder.File("skrot")));
            Assert.Null(FolderLock.TryTake(folder.File("skrot")));
            Assert.Equal(first, FolderLock.Owner(data));
        }

        // Skopiowany folder ma po uruchomieniu innego właściciela.
        using (FolderLock.TryTake(data))
        {
            Assert.NotEqual(first, FolderLock.Owner(data));
        }

        Assert.False(DataFolder.HasData(data));
    }

    /// <summary>Przykład z opisu ma naprawdę działać.</summary>
    [Fact]
    public void Example_in_the_manual_is_read_whole()
    {
        using var folder = new TempFolder();
        var manual = File.ReadAllText(Manual()).ReplaceLineEndings("\n");
        var json = manual.Split("```json\n")[1].Split("```")[0];

        var data = new StartArguments(null, Write(folder, json)).Read(folder.Path);

        Assert.Equal(
            new ReportPrefill("Mój program", ReportKind.Bug, "Wyliczenie", "Sklep", "Zła kwota w zamówieniu 12", "Zamówienie: 12\nKwota: 5,00", "2.1.0"),
            data.Prefill);
    }

    private static string Manual([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "CZYTAJ.md");

    private static string Name() => "fixspark-test-" + Guid.NewGuid().ToString("N")[..12];

    private static byte[] Frame(int length, ReadOnlySpan<byte> body)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, length);
        body.CopyTo(frame.AsSpan(4));
        return frame;
    }

    private static string Write(TempFolder folder, string content)
    {
        var path = folder.File(Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: content.Length % 2 == 0 && content.Length < 1000));
        return path;
    }
}
