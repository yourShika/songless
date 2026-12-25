using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.ViewModels;

/// <summary>Marks the rows whose song is playing (<see cref="TrackRow.IsCurrent"/>) across every list on screen, keeps
/// them marked as the song changes, and gives rows the real length once a stream reports one (KnownLengths.Learned).
/// A list with a source of its own marks only what was started there (<see cref="PlaybackContext.Marks"/>).
/// Lists register their rows; rows of pages that went away are dropped.</summary>
public static class NowPlayingMarker
{
    private static readonly List<(WeakReference<IReadOnlyList<TrackRow>> Rows, PlaybackContext? Page)> Lists = [];
    private static QueueEntry? _current;
    private static bool _playing;
    private static bool _attached;

    /// <param name="page">What the list plays from; null for one that marks its song wherever it plays from.</param>
    public static void Track(IReadOnlyList<TrackRow> rows, PlaybackContext? page)
    {
        Attach();
        // A recycled shelf view tracks the same model's rows again, and a page may learn later what it plays from: each list
        // is registered once.
        Lists.RemoveAll(l => !l.Rows.TryGetTarget(out var known) || ReferenceEquals(known, rows));
        Lists.Add((new WeakReference<IReadOnlyList<TrackRow>>(rows), page));
        Mark(rows, page);
    }

    /// <summary>Rows added to a list already tracked (a playlist's later pages).</summary>
    public static void Mark(IEnumerable<TrackRow> rows, PlaybackContext? page)
    {
        var lengths = App.Services.Player.KnownLengths;
        foreach (var row in rows)
        {
            MarkRow(row, page);
            if (lengths.Length(row.Track.Id) is not null) row.ApplyKnownLength(lengths);
        }
    }

    private static void MarkRow(TrackRow row, PlaybackContext? page)
    {
        row.IsCurrent = _current?.IsRow(row.Track, page) == true;
        row.IsPlaying = row.IsCurrent && _playing;
    }

    private static void Attach()
    {
        if (_attached) return;
        _attached = true;
        var player = App.Services.Player;
        _current = player.CurrentEntry;
        _playing = player.IsPlaying;
        player.KnownLengths.Learned += (trackId, seconds) =>
        {
            Lists.RemoveAll(l => !l.Rows.TryGetTarget(out _));
            foreach (var list in Lists)
            {
                if (!list.Rows.TryGetTarget(out var rows)) continue;
                foreach (var row in rows)
                    if (row.Track.Id == trackId) row.ApplyKnownLength(player.KnownLengths);
            }
        };
        player.AddChangeHandler(change =>
        {
            if (change is not (PlayerChange.Track or PlayerChange.State)) return;
            // The same song from another list is another place to mark.
            var now = player.CurrentEntry;
            if (now?.Track.Chosen().Id == _current?.Track.Chosen().Id && now?.Context == _current?.Context && player.IsPlaying == _playing) return;
            _current = now;
            _playing = player.IsPlaying;
            Lists.RemoveAll(l => !l.Rows.TryGetTarget(out _));
            foreach (var (weak, page) in Lists)
            {
                if (!weak.TryGetTarget(out var rows)) continue;
                foreach (var row in rows) MarkRow(row, page);
            }
        });
    }
}
