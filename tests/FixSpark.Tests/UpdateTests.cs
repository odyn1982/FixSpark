using System.ComponentModel;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Atrapa wydań na GitHubie. Pobieranie idzie przez przekierowanie, tak jak naprawdę.</summary>
internal sealed class FakeReleases : HttpMessageHandler
{
    public const string Storage = "https://release-assets.githubusercontent.com/plik/";

    public List<object> Releases { get; } = [];

    public List<string> Tags { get; } = [];

    public Dictionary<string, byte[]> Files { get; } = [];

    public List<HttpRequestMessage> Requests { get; } = [];

    public Func<HttpRequestMessage, HttpResponseMessage?> Before { get; set; } = _ => null;

    public string RedirectTo { get; set; } = Storage;

    public void Add(string tag, bool withDigest = true, bool withSums = false, bool prerelease = false, bool draft = false, params (string Name, byte[] Content)[] files)
    {
        Tags.Add(tag);
        if (withSums)
        {
            files = [.. files, ("SHA256SUMS.txt", Encoding.UTF8.GetBytes(string.Concat(files.Select(file => $"{Sum(file.Content)}  {file.Name}\n"))))];
        }

        foreach (var (name, content) in files)
        {
            Files[$"{tag}/{name}"] = content;
        }

        Releases.Add(new
        {
            tag_name = tag,
            name = "Tytuł 9.9.9",
            draft,
            prerelease,
            html_url = $"https://github.com/odyn1982/FixSpark/releases/tag/{tag}",
            assets = files.Select(file => new
            {
                name = file.Name,
                state = "uploaded",
                size = file.Content.Length,
                digest = withDigest ? "sha256:" + Sum(file.Content) : null,
                browser_download_url = $"https://github.com/odyn1982/FixSpark/releases/download/{tag}/{file.Name}",
            }),
        });
    }

    public static string Sum(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        var address = request.RequestUri!;
        if (Before(request) is { } reply)
        {
            return Task.FromResult(reply);
        }

        const string Download = "/odyn1982/FixSpark/releases/download/";
        return Task.FromResult(address.AbsolutePath switch
        {
            "/repos/odyn1982/FixSpark/releases" => Json(Releases),
            "/repos/odyn1982/FixSpark/tags" => Json(Tags.Select(tag => new { name = tag })),
            var path when path.StartsWith(Download, StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new(RedirectTo + path[Download.Length..]) } },
            var path when Files.TryGetValue(path.Replace("/plik/", ""), out var content) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
    }

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}

public sealed class ReleaseSourceTests : IDisposable
{
    private static readonly byte[] Exe = Encoding.UTF8.GetBytes("MZ wersja 1.2.0");

    private readonly TempFolder _folder = new();
    private readonly FakeReleases _gitHub = new();
    private readonly ReleaseSource _source;

    public ReleaseSourceTests() => _source = new ReleaseSource(new HttpClient(_gitHub));

    public void Dispose() => _folder.Dispose();

    private static byte[] Zip(params (string Name, byte[] Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var target = zip.CreateEntry(name).Open();
                target.Write(content);
            }
        }

        return stream.ToArray();
    }

    private async Task<Release> NewestAsync() => (await _source.CheckAsync(false, default)).Newest!;

    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("1.10.3", "1.10.3")]
    [InlineData("V2.0.0", "2.0.0")]
    [InlineData("v1.2.0-beta", null)]
    [InlineData("1.2", null)]
    [InlineData("v1.2.0.4", null)]
    [InlineData("wydanie 1.2.0", null)]
    [InlineData("v99999999999.0.0", null)]
    [InlineData(null, null)]
    public void Version_comes_from_the_tag(string? tag, string? version) => Assert.Equal(version, ReleaseSource.ParseTag(tag)?.ToString());

    [Fact]
    public async Task Newest_is_chosen_by_numbers_and_only_from_stable_releases()
    {
        _gitHub.Add("v1.9.0", files: ("FixSpark.exe", Exe));
        _gitHub.Add("1.10.0", files: ("FixSpark.exe", Exe));
        _gitHub.Add("v3.0.0", prerelease: true, files: ("FixSpark.exe", Exe));
        _gitHub.Add("v4.0.0", draft: true, files: ("FixSpark.exe", Exe));

        var check = await _source.CheckAsync(withTags: false, default);

        Assert.Equal(new Version(1, 10, 0), check.Newest!.Version);
        Assert.Equal("https://github.com/odyn1982/FixSpark/releases/tag/1.10.0", check.Newest.Page);
        Assert.Single(_gitHub.Requests);
        Assert.All(_gitHub.Requests, request => Assert.Null(request.Headers.Authorization));
    }

    [Fact]
    public async Task Exe_is_better_than_zip_and_both_are_found()
    {
        _gitHub.Add("v1.2.0", files: [("FixSpark-1.2.0.zip", Zip()), ("FixSpark-1.2.0.exe", Exe), ("kod.zip", Exe)]);
        Assert.Equal("FixSpark-1.2.0.exe", (await NewestAsync()).File.Name);
        _gitHub.Add("v1.3.0", files: ("FixSpark-1.3.0.zip", Zip()));
        Assert.Equal("FixSpark-1.3.0.zip", (await NewestAsync()).File.Name);
    }

    [Fact]
    public async Task Tag_without_a_file_is_told_only_when_asked()
    {
        _gitHub.Add("v1.1.0", files: ("FixSpark.exe", Exe));
        _gitHub.Add("v1.2.0", files: ("opis.txt", Exe));
        _gitHub.Tags.Add("v1.3.0");
        _gitHub.Tags.Add("v1.4.0-beta");

        Assert.Null((await _source.CheckAsync(withTags: false, default)).EmptyTag);
        var check = await _source.CheckAsync(withTags: true, default);

        Assert.Equal("v1.3.0", check.EmptyTag);
        Assert.Equal(new Version(1, 1, 0), check.Newest!.Version);
    }

    [Fact]
    public async Task There_may_be_no_release_at_all()
    {
        Assert.Equal(new(null, null), await _source.CheckAsync(withTags: true, default));
        _gitHub.Before = _ => new(HttpStatusCode.NotFound);
        Assert.Equal(new(null, null), await _source.CheckAsync(withTags: true, default));
    }

    [Theory]
    [InlineData("brak sieci", "Nie da się połączyć")]
    [InlineData("limit", "ogranicza")]
    [InlineData("błąd", "500")]
    [InlineData("śmieci", "inaczej niż zwykle")]
    public async Task Trouble_is_explained(string kind, string text)
    {
        _gitHub.Before = _ => kind switch
        {
            "brak sieci" => throw new HttpRequestException("no such host"),
            "limit" => new(HttpStatusCode.Forbidden) { Headers = { { "x-ratelimit-remaining", "0" } } },
            "błąd" => new(HttpStatusCode.InternalServerError),
            _ => new(HttpStatusCode.OK) { Content = new StringContent("<html>") },
        };
        Assert.Contains(text, (await Assert.ThrowsAsync<UpdateException>(() => _source.CheckAsync(true, default))).Message);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Exe_is_downloaded_and_checked(bool withDigest, bool withSums)
    {
        _gitHub.Add("v1.2.0", withDigest, withSums, files: ("FixSpark.exe", Exe));
        var progress = new List<int>();
        var release = await NewestAsync();

        var path = await _source.DownloadAsync(release, _folder.File("aktualizacja"), progress.Add, default);

        Assert.Equal(Exe, File.ReadAllBytes(path));
        Assert.Equal(100, progress[^1]);
        var count = _gitHub.Files.Count + _gitHub.Requests.Count;
        await _source.DownloadAsync(release, _folder.File("aktualizacja"), progress.Add, default);
        Assert.DoesNotContain(_gitHub.Requests.Skip(count - _gitHub.Files.Count), request => request.RequestUri!.AbsolutePath.EndsWith(".exe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Program_is_taken_out_of_the_zip()
    {
        _gitHub.Add("v1.2.0", files: ("FixSpark-1.2.0.zip", Zip(("FixSpark-1.2.0/CZYTAJ.md", [1]), ("FixSpark-1.2.0/kod/src/FixSpark.exe", [2]), ("FixSpark-1.2.0/FixSpark.exe", Exe))));
        Assert.Equal(Exe, File.ReadAllBytes(await _source.DownloadAsync(await NewestAsync(), _folder.File("a"), _ => { }, default)));
    }

    [Theory]
    [InlineData("zła suma", "suma")]
    [InlineData("różne sumy", "suma")]
    [InlineData("bez sumy", "sumy")]
    [InlineData("za krótki", "suma")]
    [InlineData("za długi", "większy")]
    [InlineData("zip bez programu", "nie ma programu")]
    [InlineData("zip uszkodzony", "nie da się rozpakować")]
    [InlineData("obcy adres", "adres")]
    [InlineData("bez https", "adres")]
    [InlineData("urwane", "Nie da się połączyć")]
    public async Task Wrong_file_is_refused(string kind, string text)
    {
        var file = kind switch
        {
            "zip bez programu" => ("FixSpark-1.2.0.zip", Zip(("x/../../FixSpark.dll", Exe))),
            "zip uszkodzony" => ("FixSpark-1.2.0.zip", Exe),
            _ => ("FixSpark.exe", Exe),
        };
        _gitHub.Add("v1.2.0", withDigest: kind != "bez sumy", withSums: kind == "różne sumy", files: file);
        switch (kind)
        {
            case "zła suma":
                _gitHub.Files["v1.2.0/FixSpark.exe"] = [.. Exe[..^1], 0];
                break;
            case "różne sumy":
                _gitHub.Files["v1.2.0/SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(new string('0', 64) + "  FixSpark.exe\n");
                break;
            case "za krótki":
                _gitHub.Files["v1.2.0/FixSpark.exe"] = Exe[..^1];
                break;
            case "za długi":
                _gitHub.Files["v1.2.0/FixSpark.exe"] = [.. Exe, 0];
                break;
            case "obcy adres":
                _gitHub.RedirectTo = "https://example.com/plik/";
                break;
            case "bez https":
                _gitHub.RedirectTo = FakeReleases.Storage.Replace("https", "http");
                break;
            case "urwane":
                _gitHub.Before = request => request.RequestUri!.Host == "release-assets.githubusercontent.com" ? throw new HttpRequestException("reset") : null;
                break;
        }

        var release = await NewestAsync();
        var error = await Assert.ThrowsAsync<UpdateException>(() => _source.DownloadAsync(release, _folder.File("a"), _ => { }, default));
        Assert.Contains(text, error.Message);
        Assert.DoesNotContain(_gitHub.Requests, request => request.RequestUri!.Host == "example.com" || request.RequestUri.Scheme == "http");
        Assert.Empty(Directory.Exists(_folder.File("a")) ? Directory.GetFiles(_folder.File("a"), "*.exe") : []);
    }

    [Fact]
    public async Task Address_of_the_file_must_be_in_the_repository()
    {
        _gitHub.Releases.Add(new
        {
            tag_name = "v9.0.0",
            html_url = "https://github.com/odyn1982/FixSpark/releases/tag/v9.0.0",
            assets = new[] { new { name = "FixSpark.exe", state = "uploaded", size = 5, browser_download_url = "https://github.com/ktos/inne/releases/download/v9.0.0/FixSpark.exe" } },
        });
        Assert.Null((await _source.CheckAsync(false, default)).Newest);
    }

    [Fact]
    public async Task Silent_server_is_not_waited_for_forever()
    {
        _gitHub.Add("v1.2.0", files: ("FixSpark.exe", Exe));
        var release = await NewestAsync();
        _gitHub.Before = request => request.RequestUri!.Host == "github.com" ? null : new(HttpStatusCode.OK) { Content = new StreamContent(new Silent()) };
        var source = new ReleaseSource(new HttpClient(_gitHub), new ManualTime());
        await Assert.ThrowsAsync<UpdateException>(() => source.DownloadAsync(release, _folder.File("a"), _ => { }, default)).WaitAsync(TimeSpan.FromSeconds(20));
    }

    private sealed class Silent : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task Downloading_can_be_stopped()
    {
        _gitHub.Add("v1.2.0", files: ("FixSpark.exe", Exe));
        var release = await NewestAsync();
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _source.DownloadAsync(release, _folder.File("a"), _ => { }, stop.Token));
    }
}

public sealed class ProgramUpdateTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly List<string> _started = [];
    private readonly ManualTime _time = new();
    private Func<string, string, IRunningProgram> _start;
    private string? _killAt;

    public ProgramUpdateTests()
    {
        File.WriteAllText(Exe, "1.1.0");
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "nowy.exe"), "1.2.0");
        _start = (path, argument) =>
        {
            NewUpdate().Confirm();
            return new Program(null);
        };
    }

    // Nazwa pliku jest dowolna, bo przeglądarka zapisuje też „FixSpark (1).exe”.
    private string Exe => _folder.File("FixSpark (1).exe");

    private string Data => _folder.File("aktualizacja");

    public void Dispose() => _folder.Dispose();

    private ProgramUpdate NewUpdate() => new(
        Exe, Data, path => Version.TryParse(File.ReadAllText(path), out var version) ? version : null,
        (path, argument) =>
        {
            _started.Add($"{File.ReadAllText(path)} {argument}");
            return _start(path, argument);
        },
        _time, step => { if (step == _killAt) { throw new KilledException(); } });

    private ProgramUpdate Prepared()
    {
        var update = NewUpdate();
        update.CheckPlace();
        update.Prepare(Path.Combine(Data, "nowy.exe"), new(1, 2, 0));
        return update;
    }

    private sealed record Program(int? ExitCode) : IRunningProgram;

    [Fact]
    public async Task Running_program_is_replaced_under_its_present_name()
    {
        var update = Prepared();
        Assert.Equal("1.1.0", File.ReadAllText(Exe));
        update.Swap();
        Assert.Equal("1.2.0", File.ReadAllText(Exe));
        Assert.Equal("1.1.0", File.ReadAllText(Exe + ".stary"));

        Assert.Null(await update.StartAsync(new(1, 2, 0)));
        Assert.Equal(["1.2.0 --po-aktualizacji"], _started);
        Assert.True(File.Exists(Exe + ".stary"));

        NewUpdate().CleanUp();
        Assert.Equal([Exe], Directory.GetFiles(_folder.Path));
        Assert.False(Directory.Exists(Data));
    }

    [Fact]
    public void Version_in_the_file_must_match_the_tag()
    {
        var error = Assert.Throws<UpdateException>(() => NewUpdate().Prepare(Path.Combine(Data, "nowy.exe"), new(1, 3, 0)));
        Assert.Contains("1.2.0", error.Message);
        Assert.Contains("1.3.0", error.Message);
        File.WriteAllText(Path.Combine(Data, "nowy.exe"), "coś innego");
        Assert.Contains("nie jest FixSpark", Assert.Throws<UpdateException>(() => NewUpdate().Prepare(Path.Combine(Data, "nowy.exe"), new(1, 2, 0))).Message);
        Assert.Equal([Exe], Directory.GetFiles(_folder.Path));
    }

    [Fact]
    public void Place_without_the_right_to_write_is_told_before_downloading()
    {
        var update = new ProgramUpdate(Path.Combine(Exe, "FixSpark.exe"), Data);
        Assert.Contains("nie da się zapisać", Assert.Throws<UpdateException>(update.CheckPlace).Message);
    }

    /// <summary>Po awarii w każdym kroku zostaje cały, działający program, a następna próba kończy pracę.</summary>
    [Theory]
    [InlineData("skopiowany")]
    [InlineData("sprawdzony")]
    [InlineData("usunięty dawny")]
    [InlineData("odłożony stary")]
    [InlineData("podmieniony")]
    public void Interrupted_swap_leaves_a_working_program(string killedAt)
    {
        File.WriteAllText(Exe + ".stary", "1.0.0");
        _killAt = killedAt;
        Assert.Throws<KilledException>(() => Prepared().Swap());
        _killAt = null;

        // Między dwiema zmianami nazwy program leży tylko pod nazwą „.stary”.
        var working = killedAt == "odłożony stary" ? Exe + ".stary" : Exe;
        Assert.Contains(File.ReadAllText(working), new[] { "1.1.0", "1.2.0" });
        if (killedAt == "odłożony stary")
        {
            Assert.Equal("1.2.0", File.ReadAllText(Exe + ".nowy"));
            File.Move(Exe + ".stary", Exe);
        }

        var next = NewUpdate();
        next.CleanUp();
        Assert.Equal([Exe], Directory.GetFiles(_folder.Path));
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "nowy.exe"), "1.2.0");
        Prepared().Swap();
        Assert.Equal("1.2.0", File.ReadAllText(Exe));
    }

    [Fact]
    public void New_file_that_cannot_be_moved_leaves_the_old_one_in_place()
    {
        var update = Prepared();
        File.Delete(Exe + ".nowy");
        Assert.Contains("Nie ma takiego folderu albo pliku", Assert.Throws<UpdateException>(update.Swap).Message);
        Assert.Equal("1.1.0", File.ReadAllText(Exe));
        Assert.Equal([Exe], Directory.GetFiles(_folder.Path));
    }

    /// <summary>Np. antywirus zabiera nowy plik, gdy stary jest już odłożony.</summary>
    [Fact]
    public void Failed_second_rename_puts_the_old_program_back()
    {
        Prepared();
        var update = new ProgramUpdate(Exe, Data, step: name =>
        {
            if (name == "odłożony stary")
            {
                File.Delete(Exe + ".nowy");
            }
        });
        Assert.Throws<UpdateException>(update.Swap);
        Assert.Equal("1.1.0", File.ReadAllText(Exe));
        Assert.Equal([Exe], Directory.GetFiles(_folder.Path));
    }

    [Theory]
    [InlineData("awaria przy starcie")]
    [InlineData("nie da się uruchomić")]
    public async Task New_version_that_does_not_start_is_taken_back(string kind)
    {
        _start = (path, argument) =>
            argument != ProgramUpdate.UpdatedArgument ? new Program(null)
            : kind == "nie da się uruchomić" ? throw new Win32Exception("Zablokowane")
            : new Program(-532462766);
        var update = Prepared();
        update.Swap();

        Assert.Null(await update.StartAsync(new(1, 2, 0)));

        Assert.Equal(["1.2.0 --po-aktualizacji", "1.1.0 --aktualizacja-nieudana=1.2.0"], _started);
        Assert.Equal([Exe], Directory.GetFiles(_folder.Path));
        Assert.Equal("1.1.0", File.ReadAllText(Exe));
    }

    [Theory]
    [InlineData("odłożony nieudany")]
    [InlineData("przywrócony stary")]
    public async Task Interrupted_return_leaves_a_working_program(string killedAt)
    {
        _start = (_, _) => new Program(1);
        var update = Prepared();
        update.Swap();
        _killAt = killedAt;
        await Assert.ThrowsAsync<KilledException>(() => update.StartAsync(new(1, 2, 0)));
        Assert.Equal("1.1.0", File.ReadAllText(killedAt == "przywrócony stary" ? Exe : Exe + ".stary"));
    }

    /// <summary>Osoba zamknęła nową wersję, zanim ta pokazała listę, albo ta długo się uruchamia: to nie awaria.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public async Task Program_closed_by_the_person_or_slow_is_not_taken_back(int? exitCode)
    {
        _start = (_, _) => new Program(exitCode);
        var update = Prepared();
        update.Swap();
        Assert.Null(await update.StartAsync(new(1, 2, 0)));
        Assert.Equal("1.2.0", File.ReadAllText(Exe));
        Assert.Single(_started);
    }

    [Fact]
    public async Task Confirmation_of_an_earlier_update_does_not_count()
    {
        NewUpdate().Confirm();
        _start = (_, argument) => new Program(argument == ProgramUpdate.UpdatedArgument ? 1 : null);
        var update = Prepared();
        update.Swap();
        await update.StartAsync(new(1, 2, 0));
        Assert.Equal("1.1.0", File.ReadAllText(Exe));
    }

    [Fact]
    public async Task When_nothing_starts_the_person_learns_what_to_do()
    {
        _start = (_, _) => throw new Win32Exception("Zablokowane");
        var update = Prepared();
        update.Swap();
        Assert.Contains("FixSpark (1).exe", await update.StartAsync(new(1, 2, 0)));
        Assert.Equal("1.1.0", File.ReadAllText(Exe));
    }

    [Theory]
    [InlineData("--po-aktualizacji", true, null)]
    [InlineData("--aktualizacja-nieudana=1.2.0", false, "1.2.0")]
    public void Program_learns_that_it_was_updated(string argument, bool isUpdated, string? failed)
    {
        var start = StartArguments.Parse([argument]);
        Assert.Equal((isUpdated, failed, true), (start.IsUpdated, start.FailedUpdate, start.IsEmpty));
    }

    private sealed class KilledException : Exception;
}

public sealed class UpdateViewModelTests : IDisposable
{
    private readonly Desk _desk = new(Desk.Program());
    private readonly TempFolder _place = new();
    private readonly FakeReleases _gitHub = new();
    private readonly List<string> _log = [];
    private bool _canClose = true;

    public UpdateViewModelTests()
    {
        File.WriteAllText(_place.File("FixSpark.exe"), "1.1.0");
        _desk.Time.Endless.Add(ReleaseSource.Silence);
    }

    public void Dispose()
    {
        _desk.Dispose();
        _place.Dispose();
    }

    private void Publish(string tag = "v1.2.0", string content = "1.2.0") => _gitHub.Add(tag, files: ("FixSpark.exe", Encoding.UTF8.GetBytes(content)));

    private UpdateViewModel New(bool canUpdate = true, string? program = null) => new(
        new(1, 1, 0), new ReleaseSource(new HttpClient(_gitHub), _desk.Time),
        canUpdate ? new ProgramUpdate(program ?? _place.File("FixSpark.exe"), _desk.Folder.File("aktualizacja"), path => Version.Parse(File.ReadAllText(path)), time: _desk.Time) : null,
        _desk.Settings, _desk.Backups, _desk.Dialogs, _desk.Time)
    {
        WaitForSending = _ =>
        {
            _log.Add("wysyłka");
            return Task.CompletedTask;
        },
        Install = (_, version) =>
        {
            _log.Add($"podmiana {version}, kopie {Backups.List(_desk.Backups.DefaultFolder).Count}, obok {File.Exists(_place.File("FixSpark.exe.nowy"))}");
            return Task.FromResult(_canClose);
        },
    };

    private async Task<UpdateViewModel> CheckedAsync()
    {
        await _desk.Ui;
        var update = New();
        await update.CheckCommand.ExecuteAsync(null);
        return update;
    }

    [Fact]
    public async Task Newer_version_shows_a_bar_and_waits_for_a_click()
    {
        Publish();
        var update = await CheckedAsync();
        Assert.True(update.IsBarShown);
        Assert.Equal("Jest wersja 1.2.0", update.BarText);
        Assert.Equal("Jest wersja 1.2.0.", update.Status);
        Assert.Equal("Masz wersję 1.1.0.", update.CurrentText);
        Assert.DoesNotContain(_gitHub.Requests, request => request.RequestUri!.AbsolutePath.Contains("/download/"));

        update.ShowNewsCommand.Execute(null);
        Assert.Equal(["https://github.com/odyn1982/FixSpark/releases/tag/v1.2.0"], _desk.Dialogs.Opened);
        update.HideBarCommand.Execute(null);
        Assert.False(update.IsBarShown);
    }

    [Theory]
    [InlineData("v1.1.0")]
    [InlineData("v1.0.9")]
    public async Task Same_or_older_version_is_not_offered(string tag)
    {
        Publish(tag);
        var update = await CheckedAsync();
        Assert.False(update.IsBarShown);
        Assert.Equal("Masz najnowszą wersję.", update.Status);
    }

    [Fact]
    public async Task No_release_and_a_tag_without_a_file_are_explained_when_asked()
    {
        var update = await CheckedAsync();
        Assert.Equal("Nie ma jeszcze żadnego wydania na GitHubie.", update.Status);

        _gitHub.Tags.Add("v1.3.0");
        await update.CheckCommand.ExecuteAsync(null);
        Assert.Equal("Jest tag v1.3.0, ale bez pliku do pobrania.", update.Status);
        update.OpenStatusPageCommand.Execute(null);
        Assert.Equal(["https://github.com/odyn1982/FixSpark/releases/tag/v1.3.0"], _desk.Dialogs.Opened);
    }

    [Fact]
    public async Task Start_checks_quietly_and_again_after_a_day()
    {
        await _desk.Ui;
        _gitHub.Before = _ => throw new HttpRequestException("brak sieci");
        var hour = TimeSpan.FromHours(1);
        _desk.Time.Endless.Add(hour);
        var update = New();
        using var stop = new CancellationTokenSource();
        var running = update.RunAsync(stop.Token);
        await Desk.UntilAsync(() => _desk.Time.Waits.Contains(hour));
        Assert.Null(update.Status);
        Assert.Empty(_desk.Dialogs.Questions);
        Assert.False(update.IsBarShown);

        await update.LookAsync(default);
        _gitHub.Before = _ => null;
        Publish();
        await update.LookAsync(default);
        Assert.True(update.IsBarShown);
        var count = _gitHub.Requests.Count;
        await update.LookAsync(default);
        Assert.Equal(count, _gitHub.Requests.Count);
        _desk.Time.Now += TimeSpan.FromHours(25);
        await update.LookAsync(default);
        Assert.Equal(count + 1, _gitHub.Requests.Count);
    }

    [Fact]
    public async Task Checking_can_be_switched_off()
    {
        await _desk.Ui;
        var settings = _desk.NewSettings();
        Assert.True(settings.CheckUpdates);
        settings.CheckUpdates = false;
        Assert.True(settings.HasChanges);
        await settings.SaveCommand.ExecuteAsync(null);
        Assert.False(_desk.Store.Load().CheckUpdates);

        await New().LookAsync(default);
        Assert.Empty(_gitHub.Requests);
    }

    [Fact]
    public async Task Update_downloads_checks_waits_for_sending_makes_a_copy_and_installs()
    {
        Publish();
        var update = await CheckedAsync();
        await update.UpdateCommand.ExecuteAsync(null);

        Assert.Equal(["wysyłka", "podmiana 1.2.0, kopie 1, obok True"], _log);
        Assert.Equal(BackupReason.BeforeUpdate, Assert.Single(Backups.List(_desk.Backups.DefaultFolder)).Reason);
        Assert.Empty(_desk.Dialogs.Questions);
    }

    [Fact]
    public async Task Person_who_stays_can_update_later()
    {
        Publish();
        _canClose = false;
        var update = await CheckedAsync();
        await update.UpdateCommand.ExecuteAsync(null);
        Assert.True(update.IsBarShown);
        Assert.True(update.UpdateCommand.CanExecute(null));
        Assert.Equal("Jest wersja 1.2.0", update.BarText);
    }

    [Theory]
    [InlineData("zła wersja", "1.2.0")]
    [InlineData("zła suma", "suma")]
    [InlineData("brak kopii", "kopii zapasowej")]
    [InlineData("bez prawa zapisu", "nie da się zapisać")]
    [InlineData("kopia z archiwum", "wypakuj")]
    public async Task Failure_leaves_the_program_and_gives_the_link(string kind, string text)
    {
        await _desk.Ui;
        Publish(content: kind == "zła wersja" ? "1.3.0" : "1.2.0");
        if (kind == "zła suma")
        {
            _gitHub.Files["v1.2.0/FixSpark.exe"] = "1.2.1"u8.ToArray();
        }

        if (kind == "brak kopii")
        {
            await _desk.Settings.UpdateAsync(config => config with { BackupFolder = Path.Combine(_place.File("FixSpark.exe"), "x") });
            File.WriteAllText(_desk.Backups.DefaultFolder, "");
        }

        var update = New(kind != "kopia z archiwum", kind == "bez prawa zapisu" ? Path.Combine(_place.File("FixSpark.exe"), "x.exe") : null);
        await update.CheckCommand.ExecuteAsync(null);
        _desk.Dialogs.Answers.Enqueue("Otwórz stronę wydania");
        await update.UpdateCommand.ExecuteAsync(null);

        var question = Assert.Single(_desk.Dialogs.Questions);
        Assert.StartsWith("Aktualizacja się nie udała\n", question);
        Assert.Contains(text, question);
        Assert.Equal(["https://github.com/odyn1982/FixSpark/releases/tag/v1.2.0"], _desk.Dialogs.Opened);
        Assert.DoesNotContain(_log, line => line.StartsWith("podmiana", StringComparison.Ordinal));
        Assert.Equal("1.1.0", File.ReadAllText(_place.File("FixSpark.exe")));
        Assert.True(update.UpdateCommand.CanExecute(null));
    }

    /// <summary>Odłączony dysk z kopiami nie wstrzymuje aktualizacji, ale osoba wie, gdzie jest kopia.</summary>
    [Theory]
    [InlineData("Aktualizuj", true)]
    [InlineData("Nie teraz", false)]
    public async Task Copy_made_in_another_place_is_told_before_the_change(string answer, bool isInstalled)
    {
        Publish();
        var gone = Path.Combine(_place.File("FixSpark.exe"), "x");
        await _desk.Settings.UpdateAsync(config => config with { BackupFolder = gone });
        var update = await CheckedAsync();
        _desk.Dialogs.Answers.Enqueue(answer);
        await update.UpdateCommand.ExecuteAsync(null);

        var copy = Assert.Single(Backups.List(_desk.Backups.DefaultFolder)).Path;
        Assert.Equal($"Kopia jest w innym miejscu\nW „{gone}” nie da się teraz zapisać, więc kopia sprzed aktualizacji jest w „{copy}”.\nAktualizuj|Nie teraz", Assert.Single(_desk.Dialogs.Questions));
        Assert.Equal(isInstalled, _log.Contains("podmiana 1.2.0, kopie 1, obok True"));
        Assert.True(update.UpdateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Stopped_download_is_not_an_error()
    {
        Publish();
        var update = await CheckedAsync();
        _gitHub.Before = request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/download/"))
            {
                update.StopCommand.Execute(null);
            }

            return null;
        };
        await update.UpdateCommand.ExecuteAsync(null);
        Assert.Empty(_desk.Dialogs.Questions);
        Assert.Empty(_log);
        Assert.Equal("Jest wersja 1.2.0", update.BarText);
    }
}
