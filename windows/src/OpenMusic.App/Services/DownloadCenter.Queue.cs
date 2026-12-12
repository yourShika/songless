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
        var added = _queue.Enqueue(_queueFile.Load(), Store.IsDownloaded);
        if (added > 0) Log.Info($"downloads: {added} songs were still waiting and go on");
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

    private void WriteQueue()
    {
        if (_queueFile is not { } file) return;
        List<Track> songs = [.. _queue.Running.Select(j => j.Track), .. _queue.Waiting.Select(j => j.Track)];
        _queueWrite = _queueWrite.ContinueWith(_ =>
        {
            try
            {
                file.Save(songs);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Info($"downloads: couldn't save the waiting songs ({e.GetType().Name})");
            }
        }, TaskScheduler.Default);
    }

    /// <summary>The PC is offline, so that's why the song failed, whatever the error says (Windows may know it only
    /// after the transfer broke off). A full or write-protected disk and an unplayable song are something else.</summary>
    private bool LostConnection(Exception e) =>
        (!IsOnline || !Connected()) && e.HResult != unchecked((int)0x80070070)
        && e is not (UnauthorizedAccessException or FileNotFoundException or ProviderException { Kind: ProviderErrorKind.Unplayable });
}
