using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>Settings › Backup (BackupPage.swift, AutoBackup.swift).</summary>
public sealed partial class SettingsSheet
{
    private string? _backupNote;

    private Control BackupRow() => Tile(L.T("Backup"), "externaldrive.fill", Look.Tint("orange"), null, () => ToBackup());

    public SettingsSheet ToBackup()
    {
        _backupNote = null;
        Open(L.T("Backup"), Backup);
        return this;
    }

    private void Backup(Stack into)
    {
        Section(into, null, L.F("A backup holds your playlists (%lld), your listening history and your settings, in one file you can keep wherever you like. It also opens in Songless on an iPhone or a PC. Sign-ins aren't in it: after restoring on a new phone, sign in to the services again.", Model.Mixes.All.Count),
            Tile(L.T("Save Backup…"), "square.and.arrow.down", Look.Tint("orange"), null, () => Working(async () => { if (await Model.Backups.SaveAsync()) Note(L.T("Backup saved.")); })),
            Tile(L.T("Share Backup…"), "square.and.arrow.up", Look.Tint("green"), null, () => Working(Model.Backups.ShareAsync)),
            Tile(L.T("Restore from Backup…"), "arrow.uturn.backward", Look.Tint("blue"), null, () => Working(RestoreBackupAsync)));
        if (_backupNote is { } note) Section(into, null, null, Words(note));
        // Its parts change while the page is open: when a backup is made, and when Android's picker closes.
        var weekly = new Stack();
        void Again()
        {
            weekly.Children.Clear();
            Weekly(weekly);
        }
        Again();
        into.Children.Add(weekly.While(() => Model.Backups.Changed += Again, () => Model.Backups.Changed -= Again));
    }

    private void Note(string text)
    {
        _backupNote = text;
        if (_pages[^1].Title == L.T("Backup")) Write();
    }

    private async void Working(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (JsonException e)
        {
            Log.Error("backup file", e);
            Note(L.T("That file isn't a Songless backup."));
        }
        catch (Exception e)
        {
            Log.Error("backup", e);
            Note(e.Message);
        }
    }

    /// <summary>Reads the file, then asks before anything changes.</summary>
    private async Task RestoreBackupAsync()
    {
        if (await Backups.PickAsync() is { } backup) AskRestore(backup);
    }

    public void AskRestore(SonglessBackup backup) => Ask.Show(L.T("Restore this backup?"),
        string.Join("\n\n", [L.F("From %@, with your settings. Playlists: %lld. Songs in History: %lld. Playlists that are in it and on this phone are replaced by the backup's.",
            backup.Created.ToLocalTime().ToString("g", L.Culture), backup.Playlists.Count, backup.History.Count), .. LeftOut(backup)]),
        (L.T("Restore"), true, () =>
        {
            Model.Backups.Restore(backup);
            // In the backup's language, when that changed.
            _pages[^1] = (L.T("Backup"), Backup);
            Note(L.F("Restored %lld playlists, your history and your settings.", backup.Playlists.Count));
        }), (L.T("Cancel"), false, null));

    /// What of the file can't be read and stays out (audit 2026-12-20, BUG-27): said, not skipped without a word.
    private static IEnumerable<string> LeftOut(SonglessBackup backup)
    {
        if (backup.UnreadablePlaylists > 0)
            yield return backup.UnreadablePlaylists == 1 ? L.T("1 playlist in the file can't be read and is left out.") : L.F("%lld playlists in the file can't be read and are left out.", backup.UnreadablePlaylists);
        if (backup.UnreadableSongs > 0)
            yield return backup.UnreadableSongs == 1 ? L.T("1 song in the file can't be used and is left out.") : L.F("%lld songs in the file can't be used and are left out.", backup.UnreadableSongs);
    }

    // MARK: Every week

    private void Weekly(Stack into)
    {
        var (backups, s) = (Model.Backups, Model.Settings);
        void Choose() => Working(backups.ChooseFolderAsync);
        if (!s.BackupOffered && !backups.IsOn)
            Section(into, null, null, Ui.Row(12, Ui.Icon("clock.arrow.circlepath", 24, Look.Accent), Ui.Column(4, Ui.Text(L.T("Back up every week by itself?"), Style.Headline, lines: 2),
                    Ui.Text(L.T("Pick a folder. Songless saves a backup there once a week."), Style.Subheadline, Look.Secondary, lines: 4)).Grow()).Pad(16, 14, 16, 14),
                Link(L.T("Choose Folder…"), Choose), Link(L.T("Not Now"), backups.AnswerOffer));
        List<Control?> rows =
        [
            Switch(L.T("Back Up Every Week"), backups.IsOn, on =>
            {
                if (!on) backups.TurnOff();
                else if (backups.HasFolder) backups.TurnOn();
                // Without a folder it asks for one first; going back leaves it off.
                else { Write(); Choose(); }
            }),
        ];
        if (backups.IsOn)
        {
            if (backups.Problem is { } problem) rows.Add(Ui.Row(10, Ui.Icon("exclamationmark.triangle.fill", 20, Look.Solid(Look.Tint("orange"))), Ui.Text(problem, Style.Body, Look.Solid(Look.Tint("orange")), lines: 6).Grow()).Pad(16, 12, 16, 12));
            rows.Add(Opens(L.T("Folder"), s.BackupFolderName, Choose));
            rows.Add(Fact(L.T("Last Backup"), Ui.Text(backups.IsRunning ? L.T("Saving…") : s.LastBackup?.ToLocalTime().ToString("g", L.Culture) ?? L.T("None yet"), Style.Body, Look.Secondary)));
            var now = Link(L.T("Back Up Now"), () => _ = backups.RunAsync());
            now.IsEnabled = !backups.IsRunning;
            now.Opacity = now.IsEnabled ? 1 : 0.4;
            rows.Add(now);
        }
        Section(into, L.T("Automatic Backup"), L.F("Once a week, when you open or leave Songless. The folder keeps the last %lld backups of this phone, older ones are deleted.", AutoBackupPlan.Keep), [.. rows]);
    }
}
