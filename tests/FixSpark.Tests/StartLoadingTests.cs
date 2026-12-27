using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>Lista z GitHuba ładuje się sama przy uruchomieniu i widać, że się ładuje.</summary>
public sealed class StartLoadingTests
{
    [Fact]
    public async Task First_start_loads_the_list_after_a_program_is_added()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.GitHub.Add("a");
        desk.Dialogs.OnSettings = () => Task.Run(() => desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program()] })).Wait();
        var list = desk.NewList();

        await list.StartAsync();

        Assert.Equal(1, desk.Dialogs.SettingsShown);
        Assert.Single(list.Rows);
    }

    [Fact]
    public async Task First_loading_after_adding_a_program_says_that_it_loads()
    {
        using var desk = new Desk();
        await desk.Ui;
        desk.Dialogs.OnSettings = () => Task.Run(() => desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program()] })).Wait();
        var list = desk.NewList();
        string? seen = null;
        desk.GitHub.Before = r =>
        {
            // Okno zgłoszenia sprawdza w tym czasie repozytorium, więc liczy się tylko zapytanie o całą listę.
            if (r.Query.Contains("state=all", StringComparison.Ordinal))
            {
                seen ??= list.EmptyText;
            }

            return null;
        };

        await list.StartAsync();

        Assert.Equal("Wczytuję zgłoszenia…", seen);
    }

    [Fact]
    public async Task Loading_is_visible_until_the_first_answer()
    {
        using var desk = new Desk();
        await desk.Ui;
        var seen = new List<string?>();
        var list = desk.NewList();
        await list.StartAsync();
        Assert.Contains("Dodaj program", list.EmptyText);
        list.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(list.EmptyText))
            {
                seen.Add(list.EmptyText);
            }
        };

        await desk.Settings.UpdateAsync(config => config with { Programs = [Desk.Program()] });
        await list.RefreshAsync();

        Assert.Equal("Wczytuję zgłoszenia…", seen[0]);
        Assert.Equal("Nie ma jeszcze żadnych zgłoszeń.", seen[^1]);

        // Zwykłe odświeżanie pustej listy już nie miga.
        seen.Clear();
        await list.RefreshAsync();
        Assert.Empty(seen);
    }

    [Fact]
    public async Task Start_without_network_tries_again_soon()
    {
        using var desk = new Desk(Desk.Program());
        await desk.Ui;
        desk.GitHub.Add("a");
        var tries = 0;
        desk.GitHub.Before = request => request.Query.Contains("state=all") && ++tries < 3 ? throw new HttpRequestException("brak sieci") : null;
        var list = desk.NewList();
        using var stop = new CancellationTokenSource();

        await list.StartAsync();
        Assert.Empty(list.Rows);
        Assert.Equal("Nie udało się wczytać zgłoszeń.", list.EmptyText);
        var refreshing = list.KeepRefreshingAsync(stop.Token);
        await Desk.UntilAsync(() => list.Rows.Count == 1);

        Assert.Empty(list.Problems);
        await stop.CancelAsync();
        await refreshing;
    }
}
