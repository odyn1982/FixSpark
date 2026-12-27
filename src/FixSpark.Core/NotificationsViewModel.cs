using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FixSpark.Core;

public interface IScreenState
{
    /// <summary>Fałsz podczas pełnego ekranu, prezentacji i cichych godzin oraz na zablokowanym ekranie.</summary>
    bool AcceptsNotifications { get; }
}

/// <summary>Zgłoszenie na karcie.</summary>
/// <param name="Initial">Pierwsza litera imienia, do kółka.</param>
/// <param name="About">Program i data utworzenia.</param>
public sealed record NotificationItem(IssueRow Row, string Title, string Person, string Initial, string About, string? Kind)
{
    private const int MaxTitle = 200;

    /// <summary>Wszystko w jednym wierszu, gdy zgłoszeń jest kilka.</summary>
    public string Details => $"{Person} · {About}";

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => string.Join(", ", new[] { Title, Person, About, Kind }.Where(text => !string.IsNullOrEmpty(text)));

    internal static NotificationItem From(IssueRow row, TimeZoneInfo zone)
    {
        var person = Text(row.Author);
        return new(
            row, Text(row.Title), person, StringInfo.GetNextTextElement(person).ToUpperInvariant(),
            $"{Text(row.Program)} · {Dates.Full(row.Issue.CreatedAt, zone)}", row.Kind is { } kind ? Text(kind) : null);
    }

    /// <summary>Tytuł i autor pochodzą od obcych: jeden wiersz, bez znaków sterujących i odwracających kierunek pisma.</summary>
    private static string Text(string text)
    {
        var clean = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            clean.Append(Rune.IsWhiteSpace(rune) ? " " : Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format ? "" : rune.ToString());
        }

        var line = ReportText.OneLine(clean.ToString());
        return line.Length <= MaxTitle ? line : line[..(char.IsHighSurrogate(line[MaxTitle - 1]) ? MaxTitle - 1 : MaxTitle)].TrimEnd() + "…";
    }
}

/// <summary>Jedna karta o nowych zgłoszeniach nad zegarem. Następne zgłoszenia uaktualniają tę samą kartę.</summary>
public sealed partial class NotificationsViewModel : ObservableObject, IDisposable
{
    private const int MaxItems = 3;

    private static readonly TimeSpan VisibleFor = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AskScreenEvery = TimeSpan.FromSeconds(15);

    private readonly IssueListViewModel _list;
    private readonly AppSettings _settings;
    private readonly IScreenState _screen;
    private readonly IDialogs _dialogs;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<IssueRow> _waiting = [];
    private CancellationTokenSource _hiding = new();
    private IReadOnlyList<IssueRow> _rows = [];
    private bool _isAsking;
    private bool _isHeld;
    private bool _isPaused;
    private IReadOnlyList<IssueRow> _returning = [];

    public NotificationsViewModel(IssueListViewModel list, AppSettings settings, IScreenState screen, IDialogs dialogs, TimeProvider? time = null)
    {
        (_list, _settings, _screen, _dialogs, _time) = (list, settings, screen, dialogs, time ?? TimeProvider.System);
        list.Arrived += OnArrived;
    }

    /// <summary>Osoba chce zobaczyć okno główne.</summary>
    public event Action? ListRequested;

    [ObservableProperty]
    public partial bool IsVisible { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Announcement))]
    public partial string Header { get; private set; } = "";

    /// <summary>Najwyżej trzy, od najnowszego.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<NotificationItem> Items { get; private set; } = [];

    /// <summary>Jedyne zgłoszenie; null, gdy jest ich kilka.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeveral))]
    public partial NotificationItem? Single { get; private set; }

    public bool HasSeveral => Single is null;

    /// <summary>„i 2 inne”; null, gdy widać wszystkie.</summary>
    [ObservableProperty]
    public partial string? More { get; private set; }

    /// <summary>Cała karta dla czytnika ekranu, bo nie da się na nią przejść klawiaturą.</summary>
    public string Announcement => $"{Header}: {string.Join("; ", Items)}{(More is null ? "" : $"; {More}")}";

    /// <summary>Mysz jest nad kartą, więc karta nie znika.</summary>
    public void Hold(bool isHeld)
    {
        _isHeld = isHeld;
        HideLater();
    }

    /// <summary>
    /// Nad programem otworzyło się okno, które wyłącza inne jego okna. Karta zasłaniałaby jego przyciski, a sama by nie działała,
    /// więc chowa się i wraca po jego zamknięciu.
    /// </summary>
    public void Pause(bool isPaused)
    {
        _isPaused = isPaused;
        if (isPaused && IsVisible)
        {
            _returning = _rows;
            Close();
        }
        else if (!isPaused && _returning.Count + _waiting.Count > 0 && !_isAsking)
        {
            _ = ShowWhenAllowedAsync();
        }
    }

    public void Dispose()
    {
        _list.Arrived -= OnArrived;
        _stop.Cancel();
        _hiding.Cancel();
        IsVisible = false;
    }

    [RelayCommand]
    private void Show(NotificationItem? item)
    {
        if (item is not null)
        {
            ShowInList([item.Row]);
        }
    }

    [RelayCommand]
    private void ShowList() => ShowInList(_rows);

    private void ShowInList(IReadOnlyList<IssueRow> rows)
    {
        Close();
        ListRequested?.Invoke();
        _list.ShowIssues(rows);
    }

    [RelayCommand]
    private void OpenOnGitHub()
    {
        if (Single is { } item)
        {
            Close();
            _dialogs.OpenAddress(item.Row.Issue.Url);
        }
    }

    [RelayCommand]
    private void Close()
    {
        _hiding.Cancel();
        IsVisible = false;
    }

    private void OnArrived(IReadOnlyList<IssueRow> rows)
    {
        if (!_settings.Current.Notify)
        {
            _list.MarkShown(rows);
            return;
        }

        _waiting.AddRange(rows.Except(_waiting));
        if (!_isAsking)
        {
            _ = ShowWhenAllowedAsync();
        }
    }

    private async Task ShowWhenAllowedAsync()
    {
        _isAsking = true;
        try
        {
            while (!_screen.AcceptsNotifications)
            {
                await Task.Delay(AskScreenEvery, _time, _stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return; // Niepokazane zostają w pamięci na następne uruchomienie.
        }
        finally
        {
            _isAsking = false;
        }

        if (_isPaused)
        {
            return; // Reszta po zamknięciu tamtego okna.
        }

        var arrived = _waiting.ToList();
        _waiting.Clear();
        _list.MarkShown(arrived);
        if (_settings.Current.Notify)
        {
            Show([.. arrived.Concat(IsVisible ? _rows : _returning).Where(_list.IsCurrent)]);
        }

        _returning = [];
    }

    private void Show(IReadOnlyList<IssueRow> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        _rows = [.. rows.Distinct().OrderByDescending(row => row.Issue.CreatedAt).ThenByDescending(row => row.Issue.Number)];
        var count = _rows.Count;
        Items = [.. _rows.Take(MaxItems).Select(row => NotificationItem.From(row, _time.LocalTimeZone))];
        Single = count == 1 ? Items[0] : null;
        More = count <= MaxItems ? null : $"i {count - MaxItems} {(count == MaxItems + 1 || IsFew(count - MaxItems) ? "inne" : "innych")}";
        Header = count == 1 ? $"Nowe zgłoszenie {_rows[0].Number}" : $"{count} {(IsFew(count) ? "nowe zgłoszenia" : "nowych zgłoszeń")}"; // Na końcu, bo z nim idzie cała zapowiedź.
        IsVisible = true;
        HideLater();

        static bool IsFew(int count) => count % 10 is >= 2 and <= 4 && count % 100 is < 12 or > 14;
    }

    private void HideLater()
    {
        _hiding.Cancel();
        if (IsVisible && !_isHeld)
        {
            _hiding = new CancellationTokenSource();
            _ = HideLaterAsync(_hiding.Token);
        }

        async Task HideLaterAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(VisibleFor, _time, cancellationToken);
                IsVisible = false;
            }
            catch (OperationCanceledException)
            {
                // Osoba czyta kartę, zamknęła ją albo przyszło następne zgłoszenie.
            }
        }
    }
}
