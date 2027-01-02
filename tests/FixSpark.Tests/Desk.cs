using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Atrapa pytań i okien: zapamiętuje pytania, odpowiada z kolejki, a bez odpowiedzi rezygnuje.</summary>
internal sealed class FakeDialogs : IDialogs
{
    public List<string> Questions { get; } = [];

    public Queue<string> Answers { get; } = [];

    /// <summary>Co się dzieje, gdy pytanie jest na ekranie.</summary>
    public Action? OnAsk { get; set; }

    public IReadOnlyList<string> Files { get; set; } = [];

    public string? SavePath { get; set; }

    public string? SuggestedName { get; private set; }

    public ReportPreview? Preview { get; private set; }

    public int SettingsShown { get; private set; }

    public Action? OnSettings { get; set; }

    public List<string> Opened { get; } = [];

    public bool? Proposal { get; set; } = false;
    public bool? ProposeInstead() => Proposal;
    public int Ask(string title, string text, params string[] buttons)
    {
        Questions.Add($"{title}\n{text}\n{string.Join('|', buttons)}");
        OnAsk?.Invoke();
        if (!Answers.TryDequeue(out var answer))
        {
            return -1;
        }

        var index = Array.IndexOf(buttons, answer);
        Assert.True(index >= 0, $"Nie ma przycisku „{answer}”, są: {string.Join(", ", buttons)}");
        return index;
    }

    public object? Place { get; set; } = "lista";

    public IReadOnlyList<string> PickFiles() => Files;

    public string? PickFile(string title, string filter) => Files.FirstOrDefault();

    public string? PickedFolder { get; set; }

    public string? PickFolder(string title, string start) => PickedFolder;

    public void OpenFolder(string path) => Opened.Add(path);

    /// <summary>Co osoba robi w oknie „Przywróć z kopii”, zanim je zamknie.</summary>
    public Action<RestoreViewModel>? OnRestore { get; set; }

    public RestoreViewModel? Restore { get; private set; }

    public void ShowRestore(RestoreViewModel restore)
    {
        Restore = restore;
        OnRestore?.Invoke(restore);
    }

    public string? PickSaveFile(string fileName)
    {
        SuggestedName = fileName;
        return SavePath;
    }

    public void ShowPreview(ReportPreview preview) => Preview = preview;

    public void ShowSettings()
    {
        SettingsShown++;
        OnSettings?.Invoke();
    }

    public void OpenAddress(string url) => Opened.Add(url);

    public int ReportsShown { get; private set; }

    public void ShowReport() => ReportsShown++;

    /// <summary>Co osoba robi w oknie z listą repozytoriów; bez tego od razu je zamyka.</summary>
    public Action<AddRepositoriesViewModel>? OnRepositories { get; set; }

    public int RepositoriesShown { get; private set; }

    public void ShowAddRepositories(AddRepositoriesViewModel repositories)
    {
        RepositoriesShown++;
        OnRepositories?.Invoke(repositories);
    }

    public AiPromptViewModel? Prompt { get; private set; }

    /// <summary>Co osoba robi w oknie „Prompt AI”, zanim je zamknie.</summary>
    public Action<AiPromptViewModel>? OnPrompt { get; set; }

    public void ShowAiPrompt(AiPromptViewModel prompt)
    {
        Prompt = prompt;
        OnPrompt?.Invoke(prompt);
    }

    public EditIssueViewModel? Edit { get; private set; }

    public IssueListViewModel? EditedList { get; set; }

    /// <summary>Co się dzieje, gdy okno „Edytuj zgłoszenie” jest otwarte.</summary>
    public Action<IssueListViewModel, EditIssueViewModel>? OnEdit { get; set; }

    public void ShowEditIssue(EditIssueViewModel edit)
    {
        Edit = edit;
        OnEdit?.Invoke(EditedList!, edit);
    }
}

internal sealed class FakeClipboard : IClipboardFiles, IClipboardText
{
    public string? Text { get; private set; }

    public void Write(string text) => Text = Busy ? throw new ExternalException("CLIPBRD_E_CANT_OPEN") : text;

    public IReadOnlyList<AttachmentSource> Content { get; set; } = [];

    public bool Busy { get; set; }

    public IReadOnlyList<AttachmentSource> Read() => Busy ? throw new ExternalException("CLIPBRD_E_CANT_OPEN") : Content;
}

/// <summary>Cały program bez okien: ustawienia, kolejka, wysyłka do atrapy GitHuba i ViewModele.</summary>
internal sealed class Desk : IDisposable
{
    public Desk(params ProgramProfile[] programs)
    {
        Store = new ConfigStore(Folder.Path, new FakeSecretBox());
        if (programs.Length > 0)
        {
            Store.Save(AppConfig.Default with { Person = "Jan", Programs = programs });
        }

        Settings = new AppSettings(Store);
        Queue = new ReportQueue(Folder.Path);
        Http = new HttpClient(GitHub);
        Backups = new Backups(Folder.Path, Settings, Queue, Time);
        Restart();
    }

    /// <summary>To, co program pamięta tylko w czasie działania, zaczyna od nowa.</summary>
    [MemberNotNull(nameof(Watch), nameof(Sender), nameof(Sending), nameof(Report))]
    public void Restart()
    {
        Report?.Dispose();
        Sender = new ReportSender(Http, Queue, () => Settings.Current, Time);
        Watch = new NewIssueWatch(Folder.Path);
        Sending = new SendingViewModel(Queue, Sender, Dialogs, action => Ui.Post(_ => action(), null), Watch);
        Report = NewReport();
    }

    public UiThread Ui { get; } = new();

    public TempFolder Folder { get; } = new();

    /// <summary>Okno zawsze doczeka się sprawdzenia repozytorium, bo limit 5 sekund nie mija.</summary>
    public ManualTime Time { get; } = new() { Endless = { TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5) } };

    public FakeGitHub GitHub { get; } = new();

    public FakeDialogs Dialogs { get; } = new();

    public FakeClipboard Clipboard { get; } = new();

    public ConfigStore Store { get; }

    public AppSettings Settings { get; }

    public ReportQueue Queue { get; }

    public Backups Backups { get; }

    public HttpClient Http { get; }

    public ReportSender Sender { get; private set; }

    public NewIssueWatch Watch { get; private set; }

    public SendingViewModel Sending { get; private set; }

    public ReportViewModel Report { get; private set; }

    public static ProgramProfile Program(string id = "p1", string name = "Mój program", string? log = null) =>
        Sample.Profile(id) with
        {
            Name = name, SeparateFiles = false, FilesRepository = null, FilesToken = null, ProgramFile = null, LogFile = log,
        };

    /// <summary>Jak ponowne uruchomienie: nowa kolejka z tego samego folderu.</summary>
    public ReportViewModel NewReport(ReportQueue? queue = null) =>
        new(Settings, queue ?? Queue, Sending, new GitHubClient(Http, Time), Clipboard, Dialogs, source => "miniatura " + source.FileName, Time);

    /// <summary>Lista zgłoszeń jak po uruchomieniu programu.</summary>
    public IssueListViewModel NewList(HttpMessageHandler? handler = null, Action? noticeHidden = null)
    {
        var gitHub = new GitHubClient(handler is null ? Http : new HttpClient(handler), Time);
        return new(
            Settings, new GitHubIssues(gitHub, () => Settings.Current, Time, new IssueCache(Folder.Path)), new IssueCache(Folder.Path), Watch, Sending, Clipboard, Clipboard, Dialogs,
            bytes => "obraz " + System.Text.Encoding.UTF8.GetString(bytes), Time)
        {
            NoticeHidden = noticeHidden,
        };
    }

    public SettingsViewModel NewSettings() => new(Settings, Queue, new GitHubClient(Http, Time), Dialogs, Backups);

    /// <summary>Otwiera okno i wpisuje poprawne zgłoszenie.</summary>
    public async Task<ReportViewModel> TypedAsync()
    {
        await Report.StartAsync();
        await Report.Checking;
        Report.Title = "Zła kwota";
        Report.Description = "Kwota jest zła.";
        return Report;
    }

    /// <summary>Czeka na coś, co dzieje się w tle.</summary>
    public static async Task UntilAsync(Func<bool> isTrue)
    {
        for (var i = 0; !isTrue(); i++)
        {
            Assert.True(i < 1000, "Nie doczekano się");
            await Task.Delay(10);
        }
    }

    public string LogFile(string text)
    {
        var path = Folder.File("program.log");
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Szkic i ustawienia zapisują się w tle, więc folder znika dopiero po ich zapisie.</summary>
    public void Dispose()
    {
        Report.Dispose();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Folder.Dispose();
                break;
            }
            catch (IOException) when (attempt < 100)
            {
                Thread.Sleep(20);
            }
        }

        Ui.Dispose();
    }
}
