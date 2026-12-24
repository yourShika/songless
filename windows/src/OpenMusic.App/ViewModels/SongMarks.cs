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
        var own = App.Services.Own;
        foreach (var row in rows)
        {
            if (row.Track.IsOwn)
            {
                var known = own.MarkOf(row.Track);
                row.OwnMark = known ?? OwnFiles.Mark.None;
                row.IsOutOfReach = known is { } mark && (mark.From is null || !center.IsOnline && !(own.MatchOf(row.Track) is { } match && center.IsDownloaded(match)));
                continue;
            }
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
        App.Services.Own.Changed += UpdateOwn;
    }

    private static long _ownAt;

    /// <summary>Songs come in several times a second while files are read, and that changes no mark: once every few seconds
    /// will do. The end of the reading is told too.</summary>
    private static void UpdateOwn()
    {
        if (App.Services.Own.Reading is not null && Environment.TickCount64 - _ownAt < 3000) return;
        _ownAt = Environment.TickCount64;
        Update();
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
