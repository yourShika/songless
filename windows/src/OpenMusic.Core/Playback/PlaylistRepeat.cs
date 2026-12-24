namespace OpenMusic.Core;

/// <summary>
/// Repeat All while a playlist plays: only the playlist's songs and what the listener queued play. What Autoplay and
/// Shuffle &amp; Discover picked goes, also what played already, or it would come back when the queue starts over. Port:
/// Sources/SonglessLogic/PlaylistRepeat.swift, with the same cases (Tests/SonglessLogicTests/Fixtures/playlist-repeat.json).
/// </summary>
public static class PlaylistRepeat
{
    /// <summary>What an entry is, for one that can't say it otherwise: it came from another device, or the listener made it
    /// their own (<see cref="QueueEntry.Origin"/>; also on the hub).</summary>
    public const string FromPlaylist = "playlist", Picked = "pick", Listeners = "listener";

    public enum Part
    {
        /// <summary>The listener queued or moved it: it stays, and doesn't say what plays.</summary>
        Listeners,
        /// <summary>Autoplay or Shuffle &amp; Discover brought it.</summary>
        Pick,
        Playlist,
        /// <summary>An album, a radio, a search, a single song.</summary>
        Other,
    }

    /// <summary>The listener's own playlists ("mix:…"), those of a service and the liked songs are playlists. Windows also
    /// calls Downloads, History and Other Versions one, without a service: those aren't.</summary>
    public static Part PartOf(QueueEntry entry)
    {
        if (entry.IsUserQueued || entry.Origin == Listeners) return Part.Listeners;
        if (entry.IsAutoplay || entry.IsDiscovery || entry.Origin == Picked) return Part.Pick;
        var playlist = entry.Context switch
        {
            { Kind: PlaybackContextKind.LikedSongs } => true,
            { Kind: PlaybackContextKind.Playlist } from => from.Provider is not null || from.Id?.StartsWith("mix:", StringComparison.Ordinal) == true,
            _ => entry.Origin == FromPlaylist,
        };
        return playlist ? Part.Playlist : Part.Other;
    }

    /// <summary>A playlist plays: at least half of the queue's own songs are from one, whatever the current song is.</summary>
    public static bool Plays(IEnumerable<QueueEntry> queue)
    {
        var (own, others) = (0, 0);
        foreach (var entry in queue)
        {
            var part = PartOf(entry);
            if (part == Part.Playlist) own++;
            else if (part == Part.Other) others++;
        }
        return own > 0 && own >= others;
    }

    /// <summary>How many songs at the start, given by their places in the list from before the shuffle, still stand in the
    /// list's order. 0 when that says nothing: one song, or two of many.</summary>
    public static int LeadingInOrder(IReadOnlyList<int> ranks)
    {
        var sorted = ranks.Order().ToList();
        var count = 0;
        while (count < ranks.Count && ranks[count] == sorted[count] && (count == 0 || ranks[count] > ranks[count - 1])) count++;
        return count >= 3 || (count == 2 && ranks.Count == 2) ? count : 0;
    }
}

// The player's side of it.

public sealed partial class PlayerController
{
    /// <summary>Repeat All is on and a playlist plays: nothing else is added to it.</summary>
    public bool RepeatsPlaylist => _repeatMode == RepeatMode.All && PlaylistRepeat.Plays(_queue);

    /// <summary>Shuffle &amp; Discover is chosen, but adds nothing while the playlist repeats.</summary>
    public bool DiscoverRests => ShuffleMode == ShuffleMode.Discover && RepeatsPlaylist;

    /// <summary>What <paramref name="entry"/> is to another device, which doesn't know where its songs come from.</summary>
    public static string? OriginOf(QueueEntry entry) => PlaylistRepeat.PartOf(entry) switch
    {
        PlaylistRepeat.Part.Listeners => PlaylistRepeat.Listeners,
        PlaylistRepeat.Part.Pick => PlaylistRepeat.Picked,
        PlaylistRepeat.Part.Playlist => PlaylistRepeat.FromPlaylist,
        _ => null,
    };

    /// <summary>While a playlist repeats, what Autoplay and Shuffle &amp; Discover picked leaves the queue; the current song
    /// does when the next one starts. True when the queue changed.</summary>
    private bool KeepToPlaylist()
    {
        if (LeavesQueueToOthers || _currentIndex is not { } index || index < 0 || index >= _queue.Count || !RepeatsPlaylist) return false;
        // The queue had run out and waited for Autoplay's songs: it starts over instead.
        var waited = _pendingRadioAdvance;
        if (waited is not null) CancelRadio();
        var current = _queue[index];
        var kept = _queue.Where(e => e.Uid == current.Uid || PlaylistRepeat.PartOf(e) != PlaylistRepeat.Part.Pick).ToList();
        var changed = kept.Count < _queue.Count;
        if (changed && _originalRank is { } ranks)
        {
            var left = kept.Select(e => e.Uid).ToHashSet();
            _originalRank = ranks.Where(r => left.Contains(r.Key)).ToDictionary();
        }
        var at = kept.FindIndex(e => e.Uid == current.Uid);
        // (Entries that are passed over don't come before the start.)
        if (kept.Skip(at + 1).All(e => IsPassedOver(e.Uid))) changed |= MixPlayedPart(kept, at);
        if (changed)
        {
            // Both at once: the current song never reads as another one in between.
            _currentIndex = at;
            ReplaceQueue(kept);
            Raise(nameof(CurrentIndex));
        }
        if (waited is { } plays && NextIndex(true) is { } next) Go(next, plays);
        return changed;
    }

    /// <summary>What follows when the current song is removed at the queue's end: after one that Autoplay or Shuffle &amp;
    /// Discover picked, a playlist that repeats starts over.</summary>
    private Guid? AfterPick(HashSet<Guid> removed)
    {
        if (!RepeatsPlaylist || CurrentEntry is not { } current || PlaylistRepeat.PartOf(current) != PlaylistRepeat.Part.Pick) return null;
        var left = _queue.Where(e => !removed.Contains(e.Uid)).ToList();
        return (left.Find(e => !IsPassedOver(e.Uid)) ?? left.FirstOrDefault())?.Uid;
    }

    /// <summary>Shuffle turned on in the middle of a playlist mixes only what follows. Before the queue starts over, the
    /// songs before that, still in the list's order, are mixed too. The one right before the current one stays there:
    /// Previous goes to the song just heard.</summary>
    private bool MixPlayedPart(List<QueueEntry> queue, int end)
    {
        if (!_shuffleEnabled || _originalRank is not { } ranks) return false;
        var heard = queue.FindLastIndex(Math.Max(0, end - 1), Math.Max(0, end), e => !IsPassedOver(e.Uid));
        var places = Enumerable.Range(0, end).Where(i => i != heard && PlaylistRepeat.PartOf(queue[i]) == PlaylistRepeat.Part.Playlist).ToList();
        int InOrder() => PlaylistRepeat.LeadingInOrder([.. places.Select(i => ranks.GetValueOrDefault(queue[i].Uid, -1))]);
        var count = InOrder();
        if (count == 0) return false;
        // Again when chance left them in order.
        for (var tries = 0; tries < 10 && InOrder() > 0; tries++)
        {
            var songs = places.Take(count).Select(i => queue[i]).ToList();
            ShuffleInPlace(songs);
            for (var i = 0; i < count; i++) queue[places[i]] = songs[i];
        }
        return true;
    }
}
