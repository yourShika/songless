using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>The waiting songs survive a lost connection and a restart: what's in line is kept in the Downloads folder
/// (<see cref="DownloadQueueFile"/>) and goes on at the next start.</summary>
public sealed partial class DownloadCenter
{
    private DownloadQueueFile? _queueFile;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _queueSave;
    private Task _queueWrite = Task.CompletedTask;

    /// <summary>At launch: the songs still waiting last time are in line again (they start a few seconds later).</summary>
    private void ResumeQueue()
    {
        _queueFile = new DownloadQueueFile(Store.Folder);
        var saved = _queueFile.Load();
        var added = _queue.Enqueue(saved.Songs, Store.IsDownloaded);
        if (added == 0) return;
        if (saved.PausedUntil is { } until) _queue.PauseUntil(until);
        Log.Info($"downloads: {added} songs were still waiting and go on{(_queue.PausedUntil is { } at ? $" at {at:HH:mm} UTC (bot check)" : "")}");
    }

    /// <summary>Writes the waiting and running songs a moment after a change (a big playlist changes it song by song).</summary>
    private void SaveQueue()
    {
        if (_queueSave is null)
        {
            _queueSave = _services.Dispatcher.CreateTimer();
            _queueSave.IsRepeating = false;
            _queueSave.Interval = TimeSpan.FromSeconds(1);
            _queueSave.Tick += (_, _) => WriteQueue();
        }
        // Not put off again while one is due: songs finishing quickly one after the other still get saved.
        if (!_queueSave.IsRunning) _queueSave.Start();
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
        if (_queueFile is not { } file) return;
        _queueSave?.Stop();
        var pause = _savedPause = PausedUntil;
        List<Track> songs = [.. _queue.Running.Concat(_queue.Waiting).Where(j => !j.Smart).Select(j => j.Track)];
        _queueWrite = _queueWrite.ContinueWith(_ =>
        {
            // First the list of saved songs: one that left the line must be in it, should the app be ended in between.
            FlushStore();
            try
            {
                file.Save(songs, pause);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Info($"downloads: couldn't save the waiting songs ({e.GetType().Name})");
            }
        }, TaskScheduler.Default);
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
