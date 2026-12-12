using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>Smart Downloads use the same line as every download, one song at a time behind all others.</summary>
public sealed partial class DownloadCenter
{
    public SmartDownloader Smart { get; }

    internal bool IsLoadingSmart => _queue.Smart is not null;

    internal void StartSmart(Track track)
    {
        if (!_queue.EnqueueSmart(track)) return;
        Pump();
        Raise();
    }

    /// <summary>Stops the song that is being saved by itself; it may come again later.</summary>
    internal void DropSmart(bool onlyWaiting = false)
    {
        if (_queue.Smart is not { } job || (onlyWaiting && _active.ContainsKey(job.Id))) return;
        if (_active.Remove(job.Id, out var active)) active.Cts.Cancel();
        _queue.Cancel(job.Id);
        Pump();
        Raise();
    }
}
