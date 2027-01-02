using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

/// <summary>Kawałek treści w szczegółach.</summary>
public abstract class IssueBlock : ObservableObject
{
    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public abstract override string ToString();
}

/// <summary>Tekst z linkami.</summary>
public sealed class TextBlockPart(IReadOnlyList<IssueRun> runs) : IssueBlock
{
    public IReadOnlyList<IssueRun> Runs { get; } = runs;

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => string.Concat(Runs.Select(run => run.Text));
}

/// <summary>Zdjęcie. Samo wczytuje się tylko z repozytorium programu; każde inne jest linkiem.</summary>
public sealed partial class PictureBlock(string name, string address) : IssueBlock
{
    public string Name { get; } = name;

    public string Address { get; } = address;

    /// <summary>Obraz dla okna; null, dopóki się nie wczyta.</summary>
    [ObservableProperty]
    public partial object? Image { get; internal set; }

    /// <summary>Dlaczego zdjęcia nie widać.</summary>
    [ObservableProperty]
    public partial string? Note { get; internal set; } = "Wczytuję zdjęcie…";

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => Name;
}

/// <summary>Odpowiedź pod zgłoszeniem.</summary>
public sealed record CommentView(string Heading, IReadOnlyList<IssueBlock> Blocks)
{
    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => Heading;
}

/// <summary>Szczegóły jednego zgłoszenia: treść, odpowiedzi i pisanie odpowiedzi.</summary>
public sealed partial class IssueDetailsViewModel : ObservableObject
{
    // Przy przechodzeniu strzałkami po liście nie ma sensu pobierać odpowiedzi do każdego zgłoszenia.
    private static readonly TimeSpan LoadDelay = TimeSpan.FromMilliseconds(300);

    private readonly GitHubIssues _issues;
    private readonly IClipboardFiles _clipboard;
    private readonly IDialogs _dialogs;
    private readonly Func<byte[], object?> _picture;
    private readonly TimeProvider _time;
    private readonly Action<IReadOnlyList<IssueComment>, string> _replied;
    private readonly Action<IssueDetailsViewModel, string, bool> _failed;
    private readonly Action _gone;
    private readonly AttachmentIntake _files;
    private readonly List<Attempt> _attempts = [];
    private CancellationTokenSource _loading = new();
    private string _replyId = NewId();

    /// <summary>Nie ma już tego zgłoszenia, zobacz <see cref="GitHubException.IsGone"/>.</summary>
    private bool _isGone;

    /// <param name="replied">Odpowiedzi, które są już na GitHubie, i komunikat dla osoby.</param>
    /// <param name="failed">Powód, dla którego odpowiedź nie wyszła. Te szczegóły mogą już nie być w oknie.</param>
    /// <param name="gone">Przy wczytywaniu odpowiedzi okazało się, że zgłoszenia już nie ma.</param>
    internal IssueDetailsViewModel(
        IssueRow row, GitHubIssues issues, IClipboardFiles clipboard, IDialogs dialogs, Func<byte[], object?> picture, TimeProvider time, Action<IReadOnlyList<IssueComment>, string> replied,
        Action<IssueDetailsViewModel, string, bool> failed, Action gone)
    {
        Row = row;
        Issue = row.Issue;
        (_issues, _clipboard, _dialogs, _picture, _time, _replied, _failed, _gone) = (issues, clipboard, dialogs, picture, time, replied, failed, gone);
        _files = new AttachmentIntake(ReplyFiles, OnFilesAdded);
        Blocks = [];
        Show();
    }

    /// <summary>Osoba zrezygnowała z odpowiedzi.</summary>
    internal event Action? ReplyDropped;

    internal IssueRow Row { get; }

    internal IssueItem Issue { get; private set; }

    /// <summary>Wysyłanie odpowiedzi.</summary>
    internal Task Sending => SendReplyCommand.ExecutionTask ?? Task.CompletedTask;

    /// <summary>Wczytywanie odpowiedzi i zdjęć. Nie kończy się wyjątkiem.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    public string Heading => $"#{Issue.Number} {Issue.Title}";

    public string About => string.Join(" · ", new[]
    {
        Row.Program,
        Issue.Kind,
        Issue.Area,
        Issue.Service,
        Issue.OtherLabels.Count == 0 ? null : "etykiety: " + string.Join(", ", Issue.OtherLabels),
        $"{(Issue.Author.Length == 0 ? "dodane" : Issue.Author)} {Dates.Full(Issue.CreatedAt, _time.LocalTimeZone)}",
    }.Where(text => !string.IsNullOrWhiteSpace(text)));

    [ObservableProperty]
    public partial IReadOnlyList<IssueBlock> Blocks { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<CommentView> Comments { get; private set; } = [];

    /// <summary>Np. „Wczytuję odpowiedzi…” albo powód, dla którego ich nie ma; null, gdy wszystko widać.</summary>
    [ObservableProperty]
    public partial string? CommentsNote { get; private set; }

    /// <summary>Pole odpowiedzi jest otwarte.</summary>
    [ObservableProperty]
    public partial bool IsReplying { get; private set; }

    [ObservableProperty]
    public partial string ReplyText { get; set; } = "";

    public ObservableCollection<AttachmentItem> ReplyFiles { get; } = [];

    [ObservableProperty]
    public partial string? ReplyProblem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    public partial bool IsSending { get; private set; }

    public bool IsReady => !IsSending;

    internal bool HasReply => IsSending || !string.IsNullOrWhiteSpace(ReplyText) || ReplyFiles.Count > 0 || !_files.Adding.IsCompleted;

    internal void StartReply() => IsReplying = true;

    /// <summary>Zgłoszenie zmieniło się na liście.</summary>
    internal void Refresh()
    {
        if (ReferenceEquals(Issue, Row.Issue))
        {
            return;
        }

        var previous = Issue;
        Issue = Row.Issue;
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(About));
        if (previous.Body != Issue.Body)
        {
            Show();
            StartLoading();
        }
        else if (previous.Comments != Issue.Comments || previous.UpdatedAt != Issue.UpdatedAt)
        {
            StartLoading();
        }
    }

    internal void StartLoading()
    {
        StopLoading();
        _loading = new CancellationTokenSource();
        Loading = LoadAsync(_loading.Token);
    }

    internal void StopLoading() => _loading.Cancel();

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static IReadOnlyList<IssueBlock> Read(string body) =>
    [
        .. IssueText.Parse(body).Select(part => part switch
        {
            IssueImage image => (IssueBlock)new PictureBlock(image.Name, image.Address),
            IssueParagraph paragraph => new TextBlockPart(paragraph.Runs),
            _ => throw new InvalidOperationException(),
        }),
    ];

    private void Show() => Blocks = string.IsNullOrWhiteSpace(Issue.Body) ? [new TextBlockPart([new IssueRun("(bez opisu)")])] : Read(Issue.Body);

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(LoadDelay, _time, cancellationToken);
            var issue = Issue;
            var pictures = LoadPicturesAsync(Blocks, cancellationToken);
            if (issue.Comments == 0)
            {
                Comments = [];
                CommentsNote = null;
            }
            else
            {
                CommentsNote = Comments.Count == 0 ? "Wczytuję odpowiedzi…" : CommentsNote;
                var comments = await Task.Run(() => _issues.CommentsAsync(issue, cancellationToken), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Comments = [.. comments.Select(View)];
                CommentsNote = null;
                foreach (var comment in Comments)
                {
                    await LoadPicturesAsync(comment.Blocks, cancellationToken);
                }
            }

            await pictures;
        }
        catch (GitHubException ex)
        {
            CommentsNote = $"Nie udało się wczytać odpowiedzi. {ex.Message}";
            if (ex.IsGone)
            {
                _gone();
            }
        }
        catch (OperationCanceledException)
        {
            // Osoba wybrała inne zgłoszenie.
        }
    }

    private CommentView View(IssueComment comment) =>
        new($"{(comment.Author.Length == 0 ? "(nieznany autor)" : comment.Author)} · {Dates.Full(comment.CreatedAt, _time.LocalTimeZone)}", Read(comment.Body));

    private async Task LoadPicturesAsync(IReadOnlyList<IssueBlock> blocks, CancellationToken cancellationToken)
    {
        foreach (var picture in blocks.OfType<PictureBlock>().Where(picture => picture.Image is null))
        {
            try
            {
                var (isOurs, image) = await Task.Run(
                    async () => await _issues.PictureAsync(Issue, picture.Address, cancellationToken) is { } bytes ? (true, _picture(bytes)) : (false, null), cancellationToken);
                picture.Image = image;
                picture.Note = image is not null ? null
                    : isOurs ? "Windows nie umie pokazać tego zdjęcia. Kliknij nazwę, żeby je otworzyć."
                    : "To zdjęcie jest poza repozytorium programu. Kliknij nazwę, żeby je otworzyć.";
            }
            catch (GitHubException ex)
            {
                picture.Note = $"Nie udało się wczytać zdjęcia. {ex.Message}";
            }
        }
    }

    /// <summary>Otwiera stronę z linku w treści; tylko http i https.</summary>
    [RelayCommand]
    private void OpenLink(string? address)
    {
        if (ReportText.IsLink(address))
        {
            _dialogs.OpenAddress(address!);
        }
    }

    [RelayCommand]
    private void CancelReply()
    {
        if (IsSending || (HasReply && _dialogs.Ask("Usunąć odpowiedź?", _attempts.Count > 0 ? "Nie wiadomo, czy ta odpowiedź dotarła na GitHub." : "Ta odpowiedź nie jest jeszcze wysłana.", "Usuń odpowiedź", "Pisz dalej") != 0))
        {
            return;
        }

        ClearReply();
        ReplyDropped?.Invoke();
    }

    [RelayCommand]
    private Task PickFilesAsync() => _dialogs.PickFiles() is { Count: > 0 } paths
        ? AddAsync(() => [.. paths.Select(path => new FoundFile(ClipboardFiles.FromPath(path), null))])
        : Task.CompletedTask;

    [RelayCommand]
    private async Task PasteAsync()
    {
        IReadOnlyList<AttachmentSource> files;
        try
        {
            files = _clipboard.Read();
        }
        catch (Exception ex) when (ex is ExternalException or IOException)
        {
            ReplyProblem = "Schowek jest zajęty przez inny program. Spróbuj jeszcze raz za chwilę.";
            return;
        }

        if (files.Count == 0)
        {
            ReplyProblem = "W schowku nie ma obrazu ani pliku.";
            return;
        }

        await AddAsync(() => [.. files.Select(file => new FoundFile(file, null))]);
    }

    [RelayCommand]
    private void RemoveFile(AttachmentItem item) => ReplyFiles.Remove(item);

    private Task AddAsync(Func<IReadOnlyList<FoundFile>> find)
    {
        ReplyProblem = null;
        return _files.AddAsync(find);
    }

    [RelayCommand]
    private async Task SendReplyAsync()
    {
        IsSending = true;
        ReplyProblem = null;
        _isGone = false;
        try
        {
            // Plik, który się jeszcze czyta, ma wyjść razem z tekstem. Gdy się nie uda, powód jest już pod polem.
            await _files.WaitAsync();
            if (ReplyProblem is null)
            {
                await SendReadyReplyAsync();
            }
        }
        finally
        {
            IsSending = false;
            if (ReplyProblem is { } problem)
            {
                _failed(this, problem, _isGone);
            }
        }
    }

    private async Task SendReadyReplyAsync()
    {
        if (string.IsNullOrWhiteSpace(ReplyText) && ReplyFiles.Count == 0)
        {
            ReplyProblem = "Wpisz odpowiedź albo dodaj plik.";
            return;
        }

        var (issue, text, files) = (Issue, ReplyText, ReplyFiles.Select(item => item.Source).ToList());
        try
        {
            // Ten sam numer ma tylko ta sama treść. Po zmianie znaleziona wcześniejsza wersja nie może udawać nowej.
            if (_attempts.Find(attempt => attempt.Text == text && attempt.Files.SequenceEqual(files)) is { } same)
            {
                _replyId = same.Id;
            }
            else if (_attempts.Exists(attempt => attempt.Id == _replyId))
            {
                _replyId = NewId();
            }

            var options = new ReplyOptions(_replyId, Earlier: [.. _attempts.Select(attempt => new ReplyAttempt(attempt.Id, attempt.At))]);
            IssueComment? comment = null;
            while (comment is null)
            {
                try
                {
                    comment = await SendAsync(options);
                }
                catch (RepeatReplyException ex)
                {
                    if (_dialogs.Ask("Ponowić odpowiedź?", ex.Message, "Wyślij mimo to", "Nie wysyłaj") != 0)
                    {
                        SayUncertain(ex.Message);
                        return;
                    }
                    options = options with { AllowRepeat = true };
                }
                catch (PublicRepositoryException ex)
                {
                    if (_dialogs.Ask(PublicParts.Heading(ex.Part), $"{ex.Message} {Who(ex.Part)}", "Wyślij publicznie", "Nie wysyłaj") != 0)
                    {
                        return;
                    }

                    // Zgoda jest tylko na to, o co było pytanie. W czasie wysyłania plików publiczne może stać się więcej.
                    options = options with { PublicAllowed = options.PublicAllowed | ex.Part };
                }
            }

            ClearReply();
            var view = View(comment);
            Comments = [.. Comments, view];
            CommentsNote = null;
            _replied([comment], $"Odpowiedź do {Row.Number} jest wysłana.");
            _ = LoadPicturesAsync(view.Blocks, CancellationToken.None);

            Task<IssueComment> SendAsync(ReplyOptions options) => Task.Run(() => _issues.AddCommentAsync(issue, text, files, CancellationToken.None, options));
        }
        catch (EarlierReplyException ex)
        {
            _attempts.Clear();
            _replyId = NewId();
            Comments = [.. Comments, .. ex.Found.Select(View)];
            _replied(ex.Found, $"Na GitHubie jest wcześniejsza wersja odpowiedzi do {Row.Number}.");
            ReplyProblem = $"{ex.Message} Obecny tekst i pliki nie są wysłane. Możesz wysłać je jako nową odpowiedź.";
        }
        catch (UncertainReplyException ex)
        {
            // Prośba o minutę przerwy to nie nowa próba.
            if (ex.IsSent)
            {
                _attempts.RemoveAll(attempt => attempt.Id == _replyId);
                _attempts.Add(new Attempt(_replyId, _time.GetTimestamp(), text, files));
            }

            SayUncertain(ex.Message);
        }
        catch (Exception ex) when (_attempts.Count > 0 && ex is (GitHubException or IOException or UnauthorizedAccessException))
        {
            _isGone = ex is GitHubException { IsGone: true };
            SayUncertain(ex.Message);
        }
        catch (Exception ex) when (ex is GitHubException or IOException or UnauthorizedAccessException)
        {
            _isGone = ex is GitHubException { IsGone: true };
            ReplyProblem = $"Odpowiedź nie jest wysłana. {ex.Message} Tekst został, możesz spróbować jeszcze raz.";
        }

        // Numer, bo w czasie wysyłania osoba mogła zaznaczyć inne zgłoszenie.
        string Who(PublicPart part) => part switch
        {
            PublicPart.Files => $"Pliki z odpowiedzi do {Row.Number} zobaczy każdy w internecie. Sam tekst zostaje w prywatnym repozytorium.",
            PublicPart.Issues => $"Odpowiedź do {Row.Number} zobaczy każdy w internecie. Jej pliki idą do osobnego, prywatnego repozytorium, ale ich nazwy będą widoczne.",
            _ => $"Odpowiedź do {Row.Number}{(files.Count > 0 ? " i jej pliki" : "")} zobaczy każdy w internecie.",
        };

        void SayUncertain(string reason) => ReplyProblem = $"Nie wiadomo, czy odpowiedź dotarła. {reason} Tekst został. Następna próba najpierw sprawdzi, czy odpowiedź jest już na GitHubie.";
    }

    private void OnFilesAdded(IReadOnlyList<string> reasons)
    {
        if (reasons.Count > 0)
        {
            ReplyProblem = string.Join('\n', reasons);
        }
    }

    private void ClearReply()
    {
        IsReplying = false;
        ReplyText = "";
        _files.Clear();
        ReplyProblem = null;
        _attempts.Clear();
        _replyId = NewId();
    }

    /// <summary>Próba, po której nie wiadomo, czy odpowiedź dotarła, z tym, co wysyłała.</summary>
    private sealed record Attempt(string Id, long At, string Text, IReadOnlyList<AttachmentSource> Files);
}
