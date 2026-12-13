using System.Text;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

public sealed partial class AppModel
{
    private Backups? _backups;
    public Backups Backups => _backups ??= new Backups(this);
}

/// <summary>The backup file (BackupService.swift, docs/backup.md), the same on every device, and the weekly one into a
/// folder the listener picked (AutoBackup.swift). That one is made while Songless is in use, when the app is opened or
/// left; what is due and which old files go is <see cref="AutoBackupPlan"/>. UI thread only.</summary>
public sealed class Backups(AppModel model)
{
    private const string Json = "application/json";
    private MobileSettings Settings => model.Settings;

    /// <summary>The listening histories read in from other services, as the backup's text, and back.</summary>
    public Func<Task<string?>>? WriteImports { get; set; }
    public Func<string?, Task>? ReadImports { get; set; }

    // MARK: The file

    /// <summary>Everything as it is now. The lists are copies, so the file can be written off the UI thread.</summary>
    public async Task<SonglessBackup> MakeAsync()
    {
        var imports = WriteImports is null ? null : await WriteImports();
        return new SonglessBackup
        {
            Playlists = [.. model.Mixes.All],
            History = [.. model.Player.RecentlyPlayed],
            Plays = [.. model.PlayLog.Plays],
            PlayImports = imports,
            Settings = BackupParts.Write(model),
            Shared = model.SharedRecords.Backup(),
        };
    }

    private async Task<byte[]> EncodeAsync()
    {
        var backup = await MakeAsync();
        return await Task.Run(() => Encoding.UTF8.GetBytes(backup.Encode()));
    }

    private static string Name => $"Songless Backup {DateTime.Now:yyyy-MM-dd}.json";

    /// <summary>Asks where to, and saves. False when the listener went back.</summary>
    public async Task<bool> SaveAsync() => await Platform.Current.SaveDocumentAsync(Name, Json, await EncodeAsync());

    /// <summary>Hands the file to another app: a cloud service, a mail, the PC.</summary>
    public async Task ShareAsync()
    {
        var data = await EncodeAsync();
        var path = Path.Combine(Platform.Current.ShareDirectory, Name);
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Platform.Current.ShareDirectory);
            foreach (var old in Directory.GetFiles(Platform.Current.ShareDirectory, "Songless Backup *.json")) File.Delete(old);
            File.WriteAllBytes(path, data);
        });
        Platform.Current.ShareFile(path, L.T("Songless Backup"), Json);
    }

    /// <summary>The backup in a file the listener picks; null when they went back. Throws <see cref="JsonException"/> when it
    /// isn't one.</summary>
    public static async Task<SonglessBackup?> PickAsync()
    {
        // Not every app that stores the file remembers that it is JSON.
        var picked = await Platform.Current.PickFileAsync(false, Json, "text/plain", "application/octet-stream");
        if (picked.Count == 0) return null;
        try
        {
            return await Task.Run(() => Read(File.ReadAllText(picked[0])));
        }
        finally
        {
            Platform.Current.ForgetPicked();
        }
    }

    public static SonglessBackup Read(string text)
    {
        try
        {
            return SonglessBackup.Decode(text);
        }
        // JSON, but with something else where the backup has its parts.
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or KeyNotFoundException)
        {
            throw new JsonException(e.Message, e);
        }
    }

    /// <summary>Playlists replace the ones with the same id and join the rest, history and plays join (none twice), the
    /// settings are taken over at once.</summary>
    public void Restore(SonglessBackup backup)
    {
        model.Mixes.Restore(backup.Playlists);
        model.Player.MergeHistory(backup.History);
        var plays = model.PlayLog.Restore(backup.Plays);
        var shared = model.SharedRecords.Restore(backup.Shared);
        model.SharedRecords.Flush();
        if (backup.PlayImports is not null) _ = RestoreImportsAsync(backup.PlayImports);
        BackupParts.Read(model, backup.Settings);
        model.Flush();
        Log.Info($"backup: restored {backup.Playlists.Count} playlists, {backup.History.Count} history entries, {plays} new plays, {shared} shared records, {backup.Settings.Count} settings (version {backup.Version})");
    }

    private async Task RestoreImportsAsync(string text)
    {
        try { if (ReadImports is not null) await ReadImports(text); }
        catch (Exception e) { Log.Error("backup: imported histories", e); }
    }

    // MARK: Every week

    private bool _ready;
    /// <summary>The problem the listener was told about.</summary>
    private string? _told;

    public bool IsOn => Settings.AutoBackup;
    public bool HasFolder => Settings.BackupFolder is not null;
    /// <summary>Why the last attempt made no file; null when nothing is wrong.</summary>
    public string? Problem { get; private set; }
    public bool IsRunning { get; private set; }
    public event Action? Changed;

    /// <summary>The queue and History are there: before that a backup would miss them.</summary>
    public void Start()
    {
        _ready = !model.IsDemo;
        RunIfDue();
    }

    public void AnswerOffer()
    {
        Settings.BackupOffered = true;
        Keep();
    }

    public void TurnOff()
    {
        Settings.AutoBackup = false;
        Problem = null;
        Keep();
    }

    /// <summary>On again, into the folder picked before.</summary>
    public void TurnOn()
    {
        Settings.AutoBackup = Settings.BackupOffered = true;
        Keep();
        RunIfDue();
    }

    /// <summary>Asks for the folder, turns the weekly backup on and makes the first one.</summary>
    public async Task ChooseFolderAsync()
    {
        if (await Platform.Current.PickFolderAsync() is not { } folder) return;
        (Settings.BackupFolder, Settings.BackupFolderName) = (folder.Key, folder.Name);
        Settings.AutoBackup = Settings.BackupOffered = true;
        Keep();
        await RunAsync();
    }

    private void Keep()
    {
        Settings.Save();
        Changed?.Invoke();
    }

    /// <summary>The app was opened, or is left.</summary>
    public void RunIfDue()
    {
        if (_ready && IsOn && HasFolder && AutoBackupPlan.IsDue(Settings.LastBackup, DateTimeOffset.Now)) _ = RunAsync();
    }

    public async Task RunAsync()
    {
        if (IsRunning || Settings.BackupFolder is not { } key) return;
        IsRunning = true;
        Changed?.Invoke();
        string? problem = null;
        try
        {
            var folder = await Platform.Current.OpenFolderAsync(key) ?? throw new DirectoryNotFoundException();
            var data = await EncodeAsync();
            // Android may stop the app while it writes: what it left then isn't a backup.
            if (Settings.BackupBegun is { } half)
            {
                try { await folder.DeleteAsync(half); } catch (Exception e) { Log.Error("half a backup", e); }
            }
            var now = DateTimeOffset.Now;
            Settings.BackupBegun = AutoBackupPlan.FileName(AutoBackupSource.Android, now);
            Settings.Flush();
            var name = await folder.WriteAsync(Settings.BackupBegun, data);
            Settings.BackupBegun = null;
            Settings.LastBackup = now;
            var old = await ThinOutAsync(folder, [.. Settings.BackupsWritten, name]);
            Settings.BackupsWritten = [.. AutoBackupPlan.Remembered(Settings.BackupsWritten, name, old)];
            Settings.Save();
            Log.Info("backup: automatic backup saved");
        }
        catch (DirectoryNotFoundException e)
        {
            Log.Error("backup folder", e);
            problem = L.T("The backup folder is gone. Choose a folder again.");
        }
        catch (Exception e)
        {
            // Whatever it is, no backup was made: the page says so, and the next time it is tried again.
            Log.Error("automatic backup", e);
            problem = L.F("The last backup couldn't be saved. %@", e.Message);
        }
        IsRunning = false;
        Problem = problem;
        Changed?.Invoke();
        if (problem is not null && problem != _told) model.Show(L.T("Automatic backup didn't work"), "exclamationmark.triangle.fill");
        _told = problem;
    }

    /// <summary>Takes out the oldest files of this phone's. One that can't go stays; the backup was made all the same.</summary>
    private static async Task<IReadOnlyList<string>> ThinOutAsync(IPickedFolder folder, string[] written)
    {
        var gone = new List<string>();
        try
        {
            foreach (var old in AutoBackupPlan.Surplus(await folder.NamesAsync(), AutoBackupSource.Android, written))
            {
                await folder.DeleteAsync(old);
                gone.Add(old);
            }
        }
        catch (Exception e) { Log.Error("old backups", e); }
        return gone;
    }
}
