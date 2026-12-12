using OpenMusic.App.Services;

namespace OpenMusic.App.ViewModels;

/// <summary>Marks the rows whose song is on this PC (and, offline, the ones that can't play) or liked, across every list
/// on screen, and keeps them marked as songs are saved, removed or liked. Rows of pages that went away are dropped.</summary>
public static class SongMarks
{
    private static readonly List<WeakReference<IReadOnlyList<TrackRow>>> Lists = [];
    private static bool _attached;
    private static bool _due;

    public static void Track(IReadOnlyList<TrackRow> rows)
    {
        Attach();
        Lists.RemoveAll(w => !w.TryGetTarget(out _));
        if (!Lists.Any(w => w.TryGetTarget(out var known) && ReferenceEquals(known, rows)))
            Lists.Add(new WeakReference<IReadOnlyList<TrackRow>>(rows));
        Mark(rows);
    }

    /// <summary>Rows added to a list already tracked (a playlist's later pages).</summary>
    public static void Mark(IEnumerable<TrackRow> rows)
    {
        var center = DownloadCenter.Shared;
        foreach (var row in rows)
        {
            row.IsDownloaded = center.IsDownloaded(row.Track);
            row.IsOutOfReach = !center.IsOnline && !row.IsDownloaded;
            row.IsLiked = LikedSongs.IsLiked(row.Track);
        }
    }

    private static void Attach()
    {
        if (_attached) return;
        _attached = true;
        // Not DownloadCenter.Changed: that comes several times a second while something downloads.
        DownloadCenter.Shared.Store.Changed += () => App.Services.Dispatcher.TryEnqueue(Update);
        DownloadCenter.Shared.OnlineChanged += Update;
        LikedSongs.Changed += Update;
    }

    /// <summary>Marks every list anew, once for several changes in a row.</summary>
    private static void Update()
    {
        if (_due) return;
        _due = App.Services.Dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _due = false;
            Lists.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var weak in Lists.ToList())
                if (weak.TryGetTarget(out var rows)) Mark(rows);
        });
    }
}
