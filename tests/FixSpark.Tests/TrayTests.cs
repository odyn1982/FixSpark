using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class TrayTests : IDisposable
{
    private readonly Desk _desk = new(Desk.Program());
    private readonly FakeTrayIcon _icon = new();
    private readonly FakeWindow _window = new();
    private readonly Tray _tray;

    public TrayTests() => _tray = new Tray(_desk.Settings, _icon) { Window = _window };

    public void Dispose() => _desk.Dispose();

    [Fact]
    public void Without_the_options_nothing_changes()
    {
        _tray.OnMinimized();

        Assert.False(_tray.HoldsClosing());
        Assert.False(_window.IsHidden);
        Assert.False(_icon.IsShown);
    }

    [Fact]
    public async Task Minimized_window_hides_and_one_click_brings_it_back()
    {
        await Set(minimize: true);
        Assert.True(_icon.IsShown);

        _tray.OnMinimized();
        Assert.True(_window.IsHidden);

        _tray.Restore();
        Assert.False(_window.IsHidden);
        Assert.False(_tray.HoldsClosing());
    }

    [Fact]
    public async Task Closed_window_hides_but_quitting_closes_it()
    {
        await Set(close: true);

        Assert.True(_tray.HoldsClosing());
        Assert.True(_window.IsHidden);

        _tray.IsQuitting = true;
        Assert.False(_tray.HoldsClosing());
    }

    [Fact]
    public async Task Each_option_works_alone()
    {
        await Set(close: true);
        _tray.OnMinimized();
        Assert.False(_window.IsHidden);

        await Set(minimize: true);
        Assert.False(_tray.HoldsClosing());
        Assert.False(_window.IsHidden);
    }

    /// <summary>Gdy pasek zadań nie działa, schowanego okna nie dałoby się przywrócić.</summary>
    [Fact]
    public async Task Window_does_not_hide_without_the_icon()
    {
        _icon.IsBroken = true;
        await Set(minimize: true, close: true);

        _tray.OnMinimized();
        Assert.False(_window.IsHidden);

        Assert.True(_tray.HoldsClosing());
        Assert.False(_window.IsHidden);
        Assert.True(_window.IsMinimized);
    }

    [Fact]
    public async Task Icon_stays_until_the_hidden_window_returns()
    {
        await Set(close: true);
        Assert.True(_tray.HoldsClosing());

        await Set();
        Assert.True(_icon.IsShown);

        _tray.Restore();
        Assert.False(_icon.IsShown);
    }

    /// <summary>Uruchamiający się pasek zadań potrafi chwilę nie przyjmować ikon, a schowanego okna bez niej nie widać.</summary>
    [Theory]
    [InlineData(3, true)]
    [InlineData(1000, false)]
    public async Task Refused_icon_is_added_again_or_the_window_returns(int refusals, bool isHidden)
    {
        await Set(close: true);
        Assert.True(_tray.HoldsClosing());
        _icon.Refusals = refusals;

        await _tray.RenewIconAsync(_desk.Time);

        Assert.Equal(isHidden, _icon.IsShown);
        Assert.Equal(isHidden, _window.IsHidden);
        Assert.Contains(TimeSpan.FromSeconds(1), _desk.Time.Waits);
    }

    [Fact]
    public async Task Icon_goes_away_when_the_option_is_turned_off()
    {
        await Set(minimize: true);
        Assert.True(_icon.IsShown);

        await Set();
        Assert.False(_icon.IsShown);
    }

    [Fact]
    public async Task Icon_is_there_from_the_start_when_the_option_is_on()
    {
        await Set(minimize: true);
        var icon = new FakeTrayIcon();

        _ = new Tray(_desk.Settings, icon);

        Assert.True(icon.IsShown);
    }

    [Fact]
    public async Task Options_are_saved()
    {
        Assert.False(_desk.Store.Load().MinimizeToTray);
        Assert.False(_desk.Store.Load().CloseToTray);

        await Set(minimize: true);
        Assert.True(_desk.Store.Load().MinimizeToTray);
        Assert.False(_desk.Store.Load().CloseToTray);

        await Set(close: true);
        Assert.False(_desk.Store.Load().MinimizeToTray);
        Assert.True(_desk.Store.Load().CloseToTray);
    }

    private Task Set(bool minimize = false, bool close = false) =>
        _desk.Settings.UpdateAsync(config => config with { MinimizeToTray = minimize, CloseToTray = close });

    private sealed class FakeWindow : ITrayWindow
    {
        public bool IsHidden { get; private set; }

        public bool IsMinimized { get; private set; }

        public void Hide() => IsHidden = true;

        public void Minimize() => IsMinimized = true;

        public void Restore() => IsHidden = IsMinimized = false;
    }
}

internal sealed class FakeTrayIcon : ITrayIcon
{
    public bool IsShown { get; private set; }

    public bool IsBroken { get; set; }

    public bool Show() => IsShown = !IsBroken;

    /// <summary>Ile razy pasek zadań jeszcze odmówi.</summary>
    public int Refusals { get; set; }

    public bool Renew() => IsShown = Refusals-- <= 0;

    public void Hide() => IsShown = false;
}
