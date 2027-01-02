using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class BackupWindowTests : IDisposable
{
    private readonly Desk _desk = new(Desk.Program());
    private readonly TempFolder _other = new();

    public void Dispose()
    {
        _desk.Dispose();
        _other.Dispose();
    }

    private string Make(BackupReason reason = BackupReason.Daily)
    {
        var path = _desk.Backups.Make(reason);
        _desk.Time.Now += TimeSpan.FromMinutes(1);
        return path;
    }

    private async Task<RestoreViewModel> OpenAsync(string? folder = null)
    {
        var restore = new RestoreViewModel(_desk.Backups, _desk.Dialogs, folder ?? _desk.Backups.Folder);
        await restore.StartAsync();
        await restore.Checking;
        return restore;
    }

    [Fact]
    public async Task Copy_is_made_at_a_click_in_the_folder_shown_in_the_field()
    {
        await _desk.Ui;
        var backup = _desk.NewSettings().Backup;
        await backup.RefreshAsync();
        Assert.Equal("Nie ma jeszcze żadnej kopii.", backup.Status);
        Assert.Equal((_desk.Backups.DefaultFolder, 14), (backup.Folder, backup.Kept));

        backup.Folder = _other.Path;
        await backup.MakeCommand.ExecuteAsync(null);

        Assert.Single(Backups.List(_other.Path));
        Assert.Equal((false, "Ostatnia kopia: 26.12.2026 14:10."), (backup.IsError, backup.Status));
    }

    [Fact]
    public async Task Failed_copy_is_explained_in_the_tab()
    {
        await _desk.Ui;
        var backup = _desk.NewSettings().Backup;
        backup.Folder = Path.Combine(_desk.Folder.File("ustawienia.json"), "x");
        await backup.MakeCommand.ExecuteAsync(null);
        Assert.True(backup.IsError);
        Assert.StartsWith("Nie udało się zrobić kopii zapasowej", backup.Status);

        // Błąd dotyczył tamtego folderu, więc znika już w czasie pisania następnego.
        backup.Folder += "2";
        Assert.False(backup.IsError);
        Assert.Null(backup.Status);
        backup.UseDefaultCommand.Execute(null);
        await Desk.UntilAsync(() => !backup.IsError && backup.Status == "Nie ma jeszcze żadnej kopii.");
    }

    [Fact]
    public async Task Error_about_the_folder_goes_away_with_the_folder()
    {
        await _desk.Ui;
        var settings = _desk.NewSettings();
        settings.Backup.Folder = Path.Combine(_desk.Folder.File("ustawienia.json"), "x");
        await settings.SaveCommand.ExecuteAsync(null);
        Assert.StartsWith("Kopie zapasowe: ", settings.Error);

        settings.Backup.UseDefaultCommand.Execute(null);
        Assert.Null(settings.Error);
    }

    [Fact]
    public async Task Folder_and_number_of_copies_are_saved_with_the_rest()
    {
        await _desk.Ui;
        var settings = _desk.NewSettings();
        Assert.False(settings.HasChanges);
        settings.Backup.Kept = 30;
        Assert.True(settings.HasChanges);
        settings.Backup.Kept = 14;
        _desk.Dialogs.PickedFolder = _other.Path;
        settings.Backup.PickFolderCommand.Execute(null);
        Assert.True(settings.HasChanges);
        settings.Backup.Kept = 7;

        await settings.SaveCommand.ExecuteAsync(null);
        Assert.Null(settings.Error);
        Assert.Equal((_other.Path, 7), (_desk.Store.Load().BackupFolder, _desk.Store.Load().BackupsKept));

        settings = _desk.NewSettings();
        Assert.Equal(_other.Path, settings.Backup.Folder);
        settings.Backup.UseDefaultCommand.Execute(null);
        Assert.False(settings.Backup.UseDefaultCommand.CanExecute(null));
        await settings.SaveCommand.ExecuteAsync(null);
        Assert.Null(_desk.Store.Load().BackupFolder);
    }

    [Theory]
    [InlineData("Kopie")]
    [InlineData("plik")]
    [InlineData("dane")]
    public async Task Folder_that_cannot_hold_copies_is_not_saved(string kind)
    {
        await _desk.Ui;
        var settings = _desk.NewSettings();
        settings.Backup.Folder = kind switch
        {
            "plik" => Path.Combine(_desk.Folder.File("ustawienia.json"), "x"),
            "dane" => _desk.Folder.File("kolejka"),
            _ => kind,
        };

        await settings.SaveCommand.ExecuteAsync(null);

        Assert.StartsWith("Kopie zapasowe: ", settings.Error);
        Assert.Equal(3, settings.Tab);
        Assert.Null(_desk.Store.Load().BackupFolder);
    }

    /// <summary>Odłączony dysk nie może blokować zapisu innych ustawień.</summary>
    [Fact]
    public async Task Unchanged_folder_that_is_gone_does_not_block_saving()
    {
        await _desk.Ui;
        await _desk.Settings.UpdateAsync(config => config with { BackupFolder = Path.Combine(_desk.Folder.File("ustawienia.json"), "x") });
        var settings = _desk.NewSettings();
        settings.Person = "Ola";
        await settings.SaveCommand.ExecuteAsync(null);
        Assert.Null(settings.Error);
    }

    [Fact]
    public async Task Folder_opens_even_before_the_first_copy()
    {
        await _desk.Ui;
        await _desk.NewSettings().Backup.OpenFolderCommand.ExecuteAsync(null);
        Assert.Equal([_desk.Backups.DefaultFolder], _desk.Dialogs.Opened);
        Assert.True(Directory.Exists(_desk.Backups.DefaultFolder));
    }

    [Fact]
    public async Task List_shows_dates_from_the_newest_and_what_is_inside()
    {
        await _desk.Ui;
        await _desk.Queue.AddAsync(Sample.Report("a1"), [], default);
        Make();
        Make(BackupReason.BeforeUpdate);

        var restore = await OpenAsync();

        Assert.Equal(2, restore.Rows.Count);
        Assert.StartsWith("26.12.2026 14:11 · przed aktualizacją · ", restore.Rows[0].Text);
        Assert.StartsWith("26.12.2026 14:10 · ", restore.Rows[1].Text);
        Assert.Same(restore.Rows[0], restore.Selected);
        Assert.Equal("Ustawienia (programy: 1)", restore.SettingsText);
        Assert.Equal("Zgłoszenia, które czekały na wysłanie: 1", restore.WaitingText);
        Assert.Equal((true, true, false), (restore.HasSettings, restore.HasWaiting, restore.HasDraft));

        // Zgłoszeń nie przywraca się po cichu: osoba musi je zaznaczyć.
        Assert.Equal((true, false, false), (restore.WithSettings, restore.WithWaiting, restore.WithDraft));
        Assert.True(restore.RestoreCommand.CanExecute(null));
        restore.WithSettings = false;
        Assert.False(restore.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Damaged_copy_is_explained_and_cannot_be_restored()
    {
        await _desk.Ui;
        var path = Make();
        File.WriteAllText(path, "śmieci");
        var restore = await OpenAsync();
        Assert.Contains("uszkodzony", restore.Error);
        Assert.False(restore.HasContent);
        Assert.False(restore.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Copy_from_another_place_can_be_picked()
    {
        await _desk.Ui;
        var path = _other.File("moja kopia.zip");
        File.Move(Make(), path);
        var restore = await OpenAsync();
        Assert.Contains("nie ma jeszcze kopii", restore.Status);

        _desk.Dialogs.Files = [path];
        restore.PickFileCommand.Execute(null);
        await restore.Checking;

        Assert.StartsWith("moja kopia.zip · ", restore.Selected!.Text);
        Assert.True(restore.HasSettings);
        restore.PickFileCommand.Execute(null);
        Assert.Single(restore.Rows);
    }

    /// <summary>W jednym folderze mogą być kopie kilku komputerów. Cudza wraca tylko przez „Inny plik…”, i widać, czyja jest.</summary>
    [Theory]
    [InlineData("KOMPUTER-B", "Ta kopia jest z komputera „KOMPUTER-B”.")]
    [InlineData(null, "Ta kopia jest z innego folderu FixSparka na tym komputerze.")]
    public async Task Copy_of_someone_else_is_picked_by_hand_and_named(string? computer, string origin)
    {
        await _desk.Ui;
        using var second = new Desk(Desk.Program());
        var settings = new AppSettings(new ConfigStore(second.Folder.Path, new FakeSecretBox("B")));
        await settings.UpdateAsync(_ => second.Settings.Current with { Person = "Ola" });
        var path = new Backups(second.Folder.Path, settings, second.Queue, second.Time, computer).Make(BackupReason.Daily, _other.Path);

        var restore = await OpenAsync(_other.Path);
        Assert.Empty(restore.Rows);
        Assert.Equal("W tym folderze są tylko kopie innych komputerów albo innego FixSparka. Wskażesz je przez „Inny plik…”.", restore.Status);

        _desk.Dialogs.Files = [path];
        restore.PickFileCommand.Execute(null);
        await restore.Checking;

        Assert.Equal(origin, restore.OriginText);
        Assert.StartsWith("Tokeny w tej kopii są z innego komputera albo konta Windows.", restore.TokensText);
        await restore.RestoreCommand.ExecuteAsync(null);
        Assert.Equal("Ola", _desk.Settings.Current.Person);

        restore.Selected = null;
        Assert.Null(restore.OriginText);
    }

    [Fact]
    public async Task Own_copy_needs_no_explanation_and_the_others_do_not_count_as_the_last()
    {
        await _desk.Ui;
        using var second = new Desk(Desk.Program());
        second.Backups.Make(BackupReason.Daily, _other.Path);
        var backup = _desk.NewSettings().Backup;
        backup.Folder = _other.Path;
        await backup.RefreshAsync();
        Assert.Equal("Nie ma jeszcze żadnej kopii tego FixSparka.", backup.Status);

        _desk.Time.Now += TimeSpan.FromDays(1);
        await backup.MakeCommand.ExecuteAsync(null);
        Assert.Equal("Ostatnia kopia: 27.12.2026 14:10.", backup.Status);
        var restore = await OpenAsync(_other.Path);
        Assert.Single(restore.Rows);
        Assert.Null(restore.OriginText);
    }

    [Fact]
    public async Task Place_of_the_previous_state_is_told_when_the_folder_is_gone()
    {
        await _desk.Ui;
        var path = _other.File("kopia.zip");
        File.Move(Make(), path);
        await _desk.Settings.UpdateAsync(config => config with { BackupFolder = Path.Combine(path, "x") });
        var restore = await OpenAsync();
        _desk.Dialogs.Files = [path];
        restore.PickFileCommand.Execute(null);
        await restore.Checking;

        await restore.RestoreCommand.ExecuteAsync(null);

        var question = Assert.Single(_desk.Dialogs.Questions);
        Assert.Contains($"W „{Path.Combine(path, "x")}” nie da się teraz zapisać, więc poprzedni stan jest w kopii „{Assert.Single(_desk.Backups.ListOwn(_desk.Backups.DefaultFolder)).Path}”.", question);
    }

    [Fact]
    public async Task Restoring_closes_the_settings_which_show_the_old_state()
    {
        await _desk.Ui;
        await _desk.Queue.AddAsync(Sample.Report("a1"), [], default);
        Make();
        _desk.Queue.Remove("a1");
        await _desk.Settings.UpdateAsync(config => config with { Person = "Ola" });
        var settings = _desk.NewSettings();
        var isClosed = false;
        settings.CloseRequested += () => isClosed = true;
        var isRestoreClosed = false;
        _desk.Dialogs.OnRestore = restore =>
        {
            restore.CloseRequested += () => isRestoreClosed = true;
            var work = UseAsync();
            _desk.Ui.PumpUntil(() => work.IsCompleted);

            async Task UseAsync()
            {
                await restore.StartAsync();
                await restore.Checking;
                restore.WithWaiting = true;
                await restore.RestoreCommand.ExecuteAsync(null);
            }
        };

        await settings.Backup.RestoreCommand.ExecuteAsync(null);

        Assert.True(isClosed);
        Assert.True(isRestoreClosed);
        Assert.Equal("Jan", _desk.Settings.Current.Person);
        var question = Assert.Single(_desk.Dialogs.Questions);
        Assert.StartsWith("Przywrócono z kopii\n", question);
        Assert.Contains("Wróciły ustawienia.", question);
        Assert.Contains("Do kolejki wróciło zgłoszeń: 1. FixSpark najpierw sprawdzi, czy nie ma ich już na GitHubie.", question);
    }

    [Fact]
    public async Task Unsaved_settings_are_asked_about_before_restoring()
    {
        await _desk.Ui;
        Make();
        var settings = _desk.NewSettings();
        settings.Person = "Ola";
        await settings.Backup.RestoreCommand.ExecuteAsync(null);
        Assert.StartsWith("Porzucić niezapisane zmiany?", Assert.Single(_desk.Dialogs.Questions));
        Assert.Null(_desk.Dialogs.Restore);

        _desk.Dialogs.Answers.Enqueue("Przejdź do kopii");
        await settings.Backup.RestoreCommand.ExecuteAsync(null);
        Assert.NotNull(_desk.Dialogs.Restore);
    }

    [Fact]
    public async Task Failure_stays_in_the_window()
    {
        await _desk.Ui;
        var path = _other.File("kopia.zip");
        File.Move(Make(), path);
        await _desk.Settings.UpdateAsync(config => config with { BackupFolder = Path.Combine(path, "x") });
        Directory.Delete(_desk.Backups.DefaultFolder);
        File.WriteAllText(_desk.Backups.DefaultFolder, "");
        var restore = await OpenAsync();
        _desk.Dialogs.Files = [path];
        restore.PickFileCommand.Execute(null);
        await restore.Checking;
        var isClosed = false;
        restore.CloseRequested += () => isClosed = true;

        await restore.RestoreCommand.ExecuteAsync(null);

        Assert.Contains("nic nie zostało zmienione", restore.Error);
        Assert.False(isClosed);
        Assert.True(restore.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Restored_report_appears_among_the_sent_and_goes_out_once()
    {
        await _desk.Ui;
        await _desk.Queue.AddAsync(Sample.Report("a1") with { ProgramId = "p1" }, [], default);
        var path = Make();
        _desk.Queue.Remove("a1");
        await _desk.Backups.RestoreAsync(path, new(false, Waiting: true));

        await _desk.Sending.SendRestoredAsync();

        var pending = Assert.Single(_desk.Sending.Items);
        Assert.True(pending.CanAgree);
        Assert.Empty(_desk.GitHub.Writes);
        _desk.Dialogs.Answers.Enqueue("Wyślij mimo to");
        await _desk.Sending.AgreeCommand.ExecuteAsync(pending);
        Assert.True(Assert.Single(_desk.Sending.Items).IsDone);
        Assert.Single(_desk.GitHub.Issues);
        await _desk.Sending.SendRestoredAsync();
        Assert.Single(_desk.GitHub.Issues);
    }
}
