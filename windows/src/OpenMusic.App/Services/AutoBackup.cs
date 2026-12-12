using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Pages;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>
/// A backup every week into a folder the listener picked, off until switched on (iOS AutoBackup.swift). Songless looks a
/// minute after it starts and every hour from then on; the file is encoded and written off the UI thread. What is due and
/// which old files go is <see cref="AutoBackupPlan"/>. UI thread only.
/// </summary>
public static class AutoBackup
{
    private static DispatcherQueueTimer? _timer;
    private static string? _told;

    /// <summary>Why the last attempt made no file, as the page shows it (null: nothing wrong).</summary>
    public static string? Problem { get; private set; }
    public static bool IsRunning { get; private set; }
    public static event Action? Changed;

    private static AppSettings.Data Values => App.Services.Settings.Values;

    public static DateTimeOffset? Last => Values.AutoBackupLast > 0 ? DateTimeOffset.FromUnixTimeSeconds(Values.AutoBackupLast) : null;

    /// <summary>Called once, when the shell is there.</summary>
    public static void Start(DispatcherQueue queue)
    {
        if (App.Services.Options.IsDemo || _timer is not null) return;
        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMinutes(1);
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(1);
            _ = RunIfDueAsync();
        };
        _timer.Start();
    }

    public static void AnswerOffer()
    {
        Values.AutoBackupOffered = true;
        App.Services.Settings.Save();
        Changed?.Invoke();
    }

    public static void TurnOff()
    {
        Values.AutoBackup = false;
        Problem = null;
        App.Services.Settings.Save();
        Changed?.Invoke();
    }

    /// <summary>Turns it on into <paramref name="folder"/>. A newly chosen folder gets its first backup at once; switching
    /// back on only makes one when it is due.</summary>
    public static Task TurnOnAsync(string folder)
    {
        var isNew = !string.Equals(folder, Values.AutoBackupFolder, StringComparison.OrdinalIgnoreCase) || Problem is not null;
        Values.AutoBackup = true;
        Values.AutoBackupFolder = folder;
        Values.AutoBackupOffered = true;
        App.Services.Settings.Save();
        Changed?.Invoke();
        return isNew ? RunAsync() : RunIfDueAsync();
    }

    public static Task RunIfDueAsync() =>
        Values.AutoBackup && AutoBackupPlan.IsDue(Last, DateTimeOffset.Now) ? RunAsync() : Task.CompletedTask;

    public static async Task RunAsync()
    {
        var folder = Values.AutoBackupFolder;
        if (IsRunning || folder.Length == 0) return;
        IsRunning = true;
        string? problem = null;
        try
        {
            Changed?.Invoke();
            // Copies: the lists go on changing while the file is made.
            var backup = await SettingsPage.MakeBackupAsync();
            backup = backup with { Playlists = [.. backup.Playlists], History = [.. backup.History], Plays = [.. backup.Plays] };
            var now = DateTimeOffset.Now;
            string[] before = [.. Values.AutoBackupWritten];
            var (path, written) = await Task.Run(() => AutoBackupPlan.Write(folder, backup.Encode(), now, before));
            Values.AutoBackupWritten = [.. written];
            Values.AutoBackupLast = now.ToUnixTimeSeconds();
            App.Services.Settings.Save();
            Log.Info($"backup: automatic backup saved as {Path.GetFileName(path)}");
        }
        catch (DirectoryNotFoundException)
        {
            problem = Strings.T("The backup folder is gone. Choose a folder again.");
        }
        catch (Exception e)
        {
            // Whatever it is, it is a backup that wasn't made: the page says so and the next one is tried again.
            if (e is not (IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)) Log.Error("automatic backup", e);
            problem = Strings.F("The last backup couldn't be saved. {0}", e.Message);
        }
        finally
        {
            IsRunning = false;
        }
        Problem = problem;
        if (problem is null) _told = null;
        Changed?.Invoke();
        if (problem is null || problem == _told) return;
        _told = problem;
        Log.Error($"backup: automatic backup failed: {problem}");
        ShellPage.Current?.ShowNotice($"{Strings.T("Automatic backup didn't work")}. {problem}", InfoBarSeverity.Warning);
    }
}
