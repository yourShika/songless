namespace Songless.Hub.Protocol;

/// <summary>
/// The listening session goes with the listener (hub/PROTOCOL.md 9a): a device that doesn't play takes over, paused, what
/// was heard last on another one, so that Play there goes on where it stopped. <see cref="PlaybackState.PlayedAt"/> says
/// when a device was last used for playback. SonglessHubKit has the same rules (HubSessionFollow).
/// </summary>
public static class SessionFollow
{
    /// <summary>After a pause, the device that was controlled from here stays the one Play goes to for this long.</summary>
    public const long HoldsMs = 5 * 60_000;

    /// <summary>The device whose paused session goes on here, or null: while one plays (here or elsewhere), and while
    /// nobody was used later than this device.</summary>
    /// <param name="mine">What this device has loaded; null when nothing is.</param>
    /// <param name="playedAt">When it was last used here; null when that isn't known.</param>
    public static string? Source(PlaybackState? mine, long? playedAt, IEnumerable<KeyValuePair<string, PlaybackState>> others)
    {
        if (mine?.IsPlaying == true) return null;
        string? best = null;
        var latest = playedAt ?? 0;
        foreach (var (id, state) in others)
        {
            if (state.Track is null) continue;
            if (state.IsPlaying) return null;
            if (state.PlayedAt is not { } at) continue;
            if (at < latest || (at == latest && (best is null || string.CompareOrdinal(id, best) >= 0))) continue;
            (best, latest) = (id, at);
        }
        return best;
    }

    /// <summary>Whether a paused device is still shown as the one controlled from here.</summary>
    /// <param name="since">When it was last controlled or picked here.</param>
    public static bool Holds(PlaybackState state, long since, long now) =>
        state.IsPlaying || now - Math.Max(since, state.PlayedAt ?? 0) < HoldsMs;

    /// <summary>Where the window of another device's queue lies in this one's: the place of the song that is current there.
    /// Null when this queue doesn't hold it as it is, and the window takes its place.</summary>
    public static int? Place(IReadOnlyList<string> queue, IReadOnlyList<string> window, int index)
    {
        if (window.Count == 0 || index < 0 || index >= window.Count) return null;
        for (var at = 0; at + window.Count <= queue.Count; at++)
        {
            var same = true;
            for (var i = 0; same && i < window.Count; i++) same = queue[at + i] == window[i];
            if (same) return at + index;
        }
        return null;
    }
}

/// <summary>When this device was last used for playback: to play, pause, seek, pick a song, or change the queue. What the
/// app does by itself (putting the queue back at launch, taking a session over) doesn't count.</summary>
public sealed class SessionClock(long? playedAt = null)
{
    private string? _song;
    private string? _queue;
    private long _positionMs;

    /// <summary>Hub time (Unix ms); null: not known.</summary>
    public long? PlayedAt { get; private set; } = playedAt;

    /// <summary>What is loaded now. True when <see cref="PlayedAt"/> moved on.</summary>
    /// <param name="queue">The listener's own songs of the queue, without those the radio added.</param>
    public bool Seen(string song, string queue, long positionMs, bool isPlaying, long now)
    {
        // Put back at launch: the time it was left counts.
        var same = _song is null || (_song == song && _queue == queue && Math.Abs(_positionMs - positionMs) < 1500);
        // A pause after playing changes the song's name for this.
        (_song, _queue, _positionMs) = (isPlaying ? song + "|" : song, queue, positionMs);
        if (same && !isPlaying) return false;
        PlayedAt = now;
        return true;
    }

    /// <summary>The session of another device goes on here: it was used when that one was.</summary>
    public void Took(string song, string queue, long positionMs, long playedAt) =>
        (_song, _queue, _positionMs, PlayedAt) = (song, queue, positionMs, playedAt);

    /// <summary>Nothing is loaded. When something was, the listener emptied the queue, which counts too. True when
    /// <see cref="PlayedAt"/> moved on.</summary>
    public bool Cleared(long now)
    {
        var had = _song is { Length: > 0 };
        (_song, _queue, _positionMs) = ("", "", 0);
        if (had) PlayedAt = now;
        return had;
    }
}
