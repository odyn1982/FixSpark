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

        Assert.True(Assert.Single(_desk.Sending.Items).IsDone);
        Assert.Single(_desk.GitHub.Issues);
        await _desk.Sending.SendRestoredAsync();
        Assert.Single(_desk.GitHub.Issues);
    }
}
