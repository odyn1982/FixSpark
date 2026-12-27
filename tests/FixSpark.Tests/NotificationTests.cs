using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Karta o nowych zgłoszeniach nad zegarem.</summary>
public sealed class NotificationTests : IDisposable
{
    private static readonly TimeSpan Visible = TimeSpan.FromSeconds(10);

    private readonly Desk _desk = new(Desk.Program());
    private readonly FakeScreen _screen = new();
    private IssueListViewModel _list = null!;
    private NotificationsViewModel _card = null!;

    public void Dispose()
    {
        _card.Dispose();
        _desk.Dispose();
    }

    [Fact]
    public async Task One_issue_shows_person_program_kind_title_and_date()
    {
        await StartAsync();
        _desk.GitHub.Now = new DateTimeOffset(2026, 12, 27, 14, 5, 0, TimeSpan.Zero);
        _desk.GitHub.Add("Raport liczy dwa razy", type: "Bug", author: "mariusz");
        await RefreshAsync();

        Assert.True(_card.IsVisible);
        Assert.Equal("Nowe zgłoszenie #1", _card.Header);
        var item = _card.Single!;
        Assert.Equal(("Raport liczy dwa razy", "mariusz", "M", "Mój program · 27.12.2026 14:05", "Błąd"), (item.Title, item.Person, item.Initial, item.About, item.Kind));
        Assert.Equal("Raport liczy dwa razy, mariusz, Mój program · 27.12.2026 14:05, Błąd", item.ToString());
        Assert.Null(_card.More);
        Assert.Equal("Nowe zgłoszenie #1: " + item, _card.Announcement);
    }

    [Theory]
    [InlineData(2, "2 nowe zgłoszenia", null)]
    [InlineData(3, "3 nowe zgłoszenia", null)]
    [InlineData(4, "4 nowe zgłoszenia", "i 1 inne")]
    [InlineData(5, "5 nowych zgłoszeń", "i 2 inne")]
    [InlineData(8, "8 nowych zgłoszeń", "i 5 innych")]
    [InlineData(22, "22 nowe zgłoszenia", "i 19 innych")]
    [InlineData(25, "25 nowych zgłoszeń", "i 22 inne")]
    public async Task Several_issues_are_one_card(int count, string header, string? more)
    {
        await StartAsync();
        for (var i = 1; i <= count; i++)
        {
            _desk.GitHub.Add("Zgłoszenie " + i);
        }

        await RefreshAsync();

        Assert.Equal((header, more), (_card.Header, _card.More));
        Assert.Null(_card.Single);
        Assert.Equal(Enumerable.Range(0, Math.Min(3, count)).Select(i => "Zgłoszenie " + (count - i)), _card.Items.Select(item => item.Title));
    }

    [Fact]
    public async Task Card_goes_away_after_ten_seconds()
    {
        await StartAsync(staysVisible: false);
        _desk.GitHub.Add("Nowe");
        await RefreshAsync();

        await Desk.UntilAsync(() => !_card.IsVisible);
        Assert.Contains(Visible, _desk.Time.Waits);
    }

    [Fact]
    public async Task Mouse_over_the_card_keeps_it()
    {
        await StartAsync();
        _desk.GitHub.Add("Nowe");
        await RefreshAsync();
        _card.Hold(true);
        _desk.Time.Endless.Remove(Visible);

        // Także wtedy, gdy w tym czasie przyjdzie następne.
        _desk.GitHub.Add("Drugie");
        await RefreshAsync();
        await Task.Delay(50);
        Assert.True(_card.IsVisible);

        _card.Hold(false);
        await Desk.UntilAsync(() => !_card.IsVisible);
    }

    [Fact]
    public async Task Next_issue_joins_the_visible_card()
    {
        await StartAsync();
        _desk.GitHub.Add("Pierwsze");
        await RefreshAsync();
        _desk.GitHub.Add("Drugie");
        await RefreshAsync();

        Assert.Equal("2 nowe zgłoszenia", _card.Header);
        Assert.Equal(["Drugie", "Pierwsze"], _card.Items.Select(item => item.Title));

        // Po zamknięciu następna karta mówi już tylko o następnym.
        _card.CloseCommand.Execute(null);
        Assert.False(_card.IsVisible);
        _desk.GitHub.Add("Trzecie");
        await RefreshAsync();
        Assert.Equal("Nowe zgłoszenie #3", _card.Header);
    }

    [Fact]
    public async Task Full_screen_waits_for_one_common_card()
    {
        await StartAsync();
        _screen.AcceptsNotifications = false;
        _desk.GitHub.Add("Pierwsze");
        await RefreshAsync();
        var closed = _desk.GitHub.Add("Załatwione w tym czasie");
        await RefreshAsync();
        _desk.GitHub.Add("Drugie");
        closed["state"] = "closed";
        await RefreshAsync();
        Assert.False(_card.IsVisible);

        _screen.AcceptsNotifications = true;
        await Desk.UntilAsync(() => _card.IsVisible);

        Assert.Equal(["Drugie", "Pierwsze"], _card.Items.Select(item => item.Title));
    }

    /// <summary>Okno z pytaniem albo Ustawienia wyłączają inne okna programu, a karta zasłaniałaby ich przyciski.</summary>
    [Fact]
    public async Task Card_waits_until_the_open_dialog_is_closed()
    {
        await StartAsync();
        _desk.GitHub.Add("Pierwsze");
        await RefreshAsync();

        _card.Pause(true);
        Assert.False(_card.IsVisible);
        _desk.GitHub.Add("Drugie");
        await RefreshAsync();
        Assert.False(_card.IsVisible);

        _card.Pause(false);
        await Desk.UntilAsync(() => _card.IsVisible);
        Assert.Equal(["Drugie", "Pierwsze"], _card.Items.Select(item => item.Title));

        // Zamknięta przez osobę już nie wraca.
        _card.CloseCommand.Execute(null);
        _card.Pause(true);
        _card.Pause(false);
        Assert.False(_card.IsVisible);
    }

    [Fact]
    public async Task Dialog_during_a_presentation_does_not_lose_the_card()
    {
        await StartAsync();
        _screen.AcceptsNotifications = false;
        _desk.GitHub.Add("Nowe");
        await RefreshAsync();
        _card.Pause(true);
        _screen.AcceptsNotifications = true;
        await Task.Delay(50);
        Assert.False(_card.IsVisible);

        _card.Pause(false);
        await Desk.UntilAsync(() => _card.IsVisible);
        Assert.Equal("Nowe", _card.Single?.Title);
    }

    [Fact]
    public async Task Turned_off_notifications_do_not_come_back_later()
    {
        await StartAsync();
        await _desk.Settings.UpdateAsync(config => config with { Notify = false });
        _desk.GitHub.Add("Po cichu");
        await RefreshAsync();
        Assert.False(_card.IsVisible);

        await _desk.Settings.UpdateAsync(config => config with { Notify = true });
        _desk.GitHub.Add("Głośno");
        await RefreshAsync();
        Assert.Equal("Głośno", _card.Single?.Title);
    }

    [Fact]
    public async Task Click_selects_the_issue()
    {
        await StartAsync();
        var requested = 0;
        _card.ListRequested += () => requested++;
        _desk.GitHub.Add("Pierwsze");
        _desk.GitHub.Add("Drugie");
        await RefreshAsync();

        _card.ShowCommand.Execute(_card.Items[1]);

        Assert.Equal((1, false), (requested, _card.IsVisible));
        Assert.Equal("Pierwsze", Assert.Single(_list.SelectedRows).Title);
        Assert.Equal("Pierwsze", _list.Details!.Row.Title);
        Assert.Null(_list.HiddenText);
    }

    [Fact]
    public async Task Issue_hidden_by_filters_can_be_seen()
    {
        await StartAsync();
        _list.Search = "czego nie ma";
        _list.IsClosedTab = true;
        _desk.GitHub.Add("Nowe");
        await RefreshAsync();

        _card.ShowCommand.Execute(_card.Single);
        Assert.Contains("#1", _list.HiddenText);
        Assert.Empty(_list.Rows);

        _list.ShowHiddenCommand.Execute(null);
        Assert.Null(_list.HiddenText);
        Assert.Equal("", _list.Search);
        Assert.Equal("Nowe", Assert.Single(_list.SelectedRows).Title);
    }

    [Fact]
    public async Task List_of_several_hidden_issues_can_be_seen()
    {
        await StartAsync();
        _list.IsClosedTab = true;
        _desk.GitHub.Add("Pierwsze");
        _desk.GitHub.Add("Drugie");
        await RefreshAsync();

        _card.ShowListCommand.Execute(null);
        Assert.Contains("2", _list.HiddenText);

        // Osoba może też sama zmienić zakładkę.
        _list.IsOpenTab = true;
        Assert.Null(_list.HiddenText);
        Assert.Equal(2, _list.Rows.Count);
    }

    [Fact]
    public async Task Issue_opens_on_github()
    {
        await StartAsync();
        _desk.GitHub.Add("Nowe");
        await RefreshAsync();

        _card.OpenOnGitHubCommand.Execute(null);

        Assert.Equal(["https://github.com/ktos/repo/issues/1"], _desk.Dialogs.Opened);
        Assert.False(_card.IsVisible);
    }

    [Fact]
    public async Task Text_from_strangers_cannot_break_the_card()
    {
        await StartAsync();
        _desk.GitHub.Add("Zły\r\n\t\u0007tytuł \u202Egnp.exe" + new string('x', 5000), author: "\u202E\u0000 😀ola");
        await RefreshAsync();

        var item = _card.Single!;
        Assert.StartsWith("Zły tytuł gnp.exe", item.Title);
        Assert.InRange(item.Title.Length, 50, 300);
        Assert.Equal(("😀ola", "😀"), (item.Person, item.Initial));
    }

    private async Task StartAsync(bool staysVisible = true)
    {
        await _desk.Ui;
        if (staysVisible)
        {
            _desk.Time.Endless.Add(Visible);
        }

        _list = _desk.NewList();
        _card = new NotificationsViewModel(_list, _desk.Settings, _screen, _desk.Dialogs, _desk.Time);
        await _list.StartAsync();
    }

    private Task RefreshAsync() => _list.RefreshAsync(whole: true);

    private sealed class FakeScreen : IScreenState
    {
        public bool AcceptsNotifications { get; set; } = true;
    }
}
