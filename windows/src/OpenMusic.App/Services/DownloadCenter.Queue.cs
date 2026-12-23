using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>The waiting songs survive a lost connection and a restart: what's in line is kept in the Downloads folder
/// (<see cref="DownloadQueueFile"/>) and goes on at the next start.</summary>
public sealed partial class DownloadCenter
{
    private DownloadLine? _line;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _queueSave;
    private Task _queueWrite = Task.CompletedTask;
    /// <summary>The list of saved songs or the waiting ones couldn't be written.</summary>
    private readonly RefusedWrites _refused = new();

    /// <summary>At launch: the songs still waiting last time are in line again (they start a few seconds later).</summary>
    private void ResumeQueue()
    {
        _line = new DownloadLine(Store, new DownloadQueueFile(Store.Folder));
        var saved = _line.Read()[0];
        if (_line.NamesSaved) SaveQueue();
        var added = _queue.Enqueue(saved.Songs, Store.IsDownloaded);
        if (added == 0) return;
        if (saved.PausedUntil is { } until) _queue.PauseUntil(until);
        Log.Info($"downloads: {added} songs were still waiting and go on{(_queue.PausedUntil is { } at ? $" at {at:HH:mm} UTC (bot check)" : "")}");
    }

    /// <summary>Writes the waiting and running songs a moment after a change (a big playlist changes it song by song).</summary>
    private void SaveQueue() => WriteQueueIn(TimeSpan.FromSeconds(1));

    private void WriteQueueIn(TimeSpan wait)
    {
        if (_queueSave is null)
        {
            _queueSave = _services.Dispatcher.CreateTimer();
            _queueSave.IsRepeating = false;
            _queueSave.Tick += (_, _) => WriteQueue();
        }
        // Not put off again while one is due: songs finishing quickly one after the other still get saved.
        if (_queueSave.IsRunning && _queueSave.Interval <= wait) return;
        _queueSave.Stop();
        _queueSave.Interval = wait;
        _queueSave.Start();
    }

    /// <summary>The pause as last written.</summary>
    private DateTimeOffset? _savedPause;

    /// <summary>The app closes: the waiting songs as they are now are on the disk before it's gone.</summary>
    public static void Flush()
    {
        if (_shared is not { } center) return;
        if (center._queueSave is { IsRunning: true }) center.WriteQueue();
        center._queueWrite.Wait(TimeSpan.FromSeconds(3));
        center.FlushStore();
    }

    private void WriteQueue()
    {
        if (_line is not { } line) return;
        _queueSave?.Stop();
        var pause = _savedPause = PausedUntil;
        List<Track> songs = [.. _queue.Running.Concat(_queue.Waiting).Where(j => !j.Smart).Select(j => j.Track)];
        var itself = Smart.Ids;
        // First the list of saved songs: one that left the line must be in it, should the app be ended in between.
        _queueWrite = _queueWrite.ContinueWith(_ => DiskSaid(line.Write([songs], pause, itself)), TaskScheduler.Default);
    }

    /// <summary>What the disk refused, null when everything is on it. Then it is tried again after a minute, with the next
    /// change and when Songless closes, and the listener is told once. Any thread.</summary>
    private void DiskSaid(Exception? refused)
    {
        if (refused is not null) Log.Info($"downloads: couldn't save the lists of songs ({refused.GetType().Name}, 0x{refused.HResult:X8})");
        _services.Dispatcher.TryEnqueue(() =>
        {
            if (refused is null)
            {
                _refused.Wrote();
                return;
            }
            WriteQueueIn(RefusedWrites.Again);
            // A virus scanner may hold a file for a moment: only a full disk is told at the first try.
            var isSure = _refused.IsRefused || refused.HResult == unchecked((int)0x80070070);
            var shell = isSure && !WindowSight.Away ? ShellPage.Current : null;
            if (!_refused.Refused(isSeen: shell is not null)) return;
            // Windows' own words for it, in its language and without the path.
            var why = refused.HResult >> 16 == unchecked((int)0xFFFF8007) ? new System.ComponentModel.Win32Exception(refused.HResult & 0xFFFF).Message : refused.Message;
            shell?.ShowNotice(Strings.F("Couldn't save {0}. {1}", DownloadStore.IndexFileName, why), InfoBarSeverity.Warning);
        });
    }

    /// <summary>What couldn't be written stays noted: the next change writes it.</summary>
    private void FlushStore()
    {
        try
        {
            Store.Flush();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"downloads: couldn't save the list of songs ({e.GetType().Name})");
        }
    }

    /// <summary>The PC is offline, so that's why the song failed, whatever the error says (Windows may know it only
    /// after the transfer broke off).</summary>
    private bool LostConnection(Exception e) => (!IsOnline || !Connected()) && DownloadQueue.MayBeOffline(e);
}
