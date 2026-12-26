using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Zgłoszenie z innego programu, które przyszło przy otwartych Ustawieniach.</summary>
public sealed class SettingsGateTests
{
    [Fact]
    public async Task Open_settings_say_that_a_report_is_waiting()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        var gate = new SettingsGate();
        var waiting = Task.CompletedTask;

        Assert.True(gate.Show(desk.NewSettings, settings =>
        {
            Assert.False(settings.HasWaitingData);
            Assert.False(gate.Show(desk.NewSettings, _ => Assert.Fail("Drugie okno")));
            waiting = gate.WaitUntilClosedAsync(atLeastOnce: false);
            Assert.True(settings.HasWaitingData);
            Assert.False(waiting.IsCompleted);
        }));

        await waiting;

        // Dane są już w oknie zgłoszenia, więc następne Ustawienia o nich nie mówią.
        gate.Show(desk.NewSettings, settings => Assert.False(settings.HasWaitingData));
    }

    /// <summary>Pierwsze uruchomienie: dane przyszły, zanim otworzyły się Ustawienia.</summary>
    [Fact]
    public async Task Settings_opened_after_the_data_say_so_too()
    {
        using var desk = new Desk();
        await desk.Ui;
        var gate = new SettingsGate();
        var waiting = gate.WaitUntilClosedAsync(atLeastOnce: true);
        Assert.False(waiting.IsCompleted);

        gate.Show(desk.NewSettings, settings => Assert.True(settings.HasWaitingData));

        await waiting;
    }

    [Fact]
    public async Task Closed_settings_do_not_hold_anything()
    {
        await new SettingsGate().WaitUntilClosedAsync(atLeastOnce: false);
    }
}
