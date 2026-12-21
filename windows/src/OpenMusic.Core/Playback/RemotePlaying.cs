namespace OpenMusic.Core;

/// <summary>
/// Whether another device plays, also while it loads a song it will play: until that one sounds, the device says it isn't
/// playing, exactly as when somebody paused it. A device of today says so (<c>loading</c>, hub/PROTOCOL.md), and only that
/// counts: one that stands paused at the next song (the sleep timer's "after this song") doesn't load. From an older app or
/// through an older hub it is guessed: a pause leaves the song as it is, so a device that moved on to another song in the same
/// moment is still playing. Either way for as long as loading may take, at most. Whatever shows or controls another device's
/// playback goes by <see cref="Plays"/>: its label and Play/Pause button, Space and the media keys, where a picked song plays.
/// The iPhone's <c>RemotePlaying</c> (SonglessLogic) is the same.
/// </summary>
public sealed class RemotePlaying
{
    public static readonly TimeSpan LongestLoad = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, (bool Plays, string? Song, DateTimeOffset? LoadsSince, bool Paused)> _seen = [];

    /// <summary>What a device says now; <paramref name="song"/>: the one it stands at, null for none; <paramref name="loading"/>:
    /// whether it loads that one to play it, null when it doesn't say (an older app or hub).</summary>
    public void See(string device, bool plays, string? song, DateTimeOffset now, bool? loading = null)
    {
        _seen.TryGetValue(device, out var last);
        var moved = song is not null && song != last.Song;
        // Told to pause: the load it said before it heard that is over, until it says something else.
        var paused = loading == true && last.Paused && !moved;
        var loads = plays || song is null ? null
            : loading is { } says ? (says && !paused ? (moved ? now : last.LoadsSince ?? now) : null)
            : moved && (last.Plays || Within(last.LoadsSince, now)) ? now
            : last.LoadsSince;
        _seen[device] = (plays, song, loads, paused);
    }

    /// <summary>It was told to pause: what it says next is a pause, whatever song it stands at.</summary>
    public void Pause(string device)
    {
        if (_seen.TryGetValue(device, out var last)) _seen[device] = (false, last.Song, null, true);
    }

    public bool Loads(string device, DateTimeOffset now) => _seen.TryGetValue(device, out var last) && Within(last.LoadsSince, now);

    /// <summary>Whether the device plays: it says so, or it loads its next song.</summary>
    public bool Plays(string device, bool says, DateTimeOffset now) => says || Loads(device, now);

    /// <summary>When the first load seen now is no longer taken for one (then what shows it is told again); null when none
    /// loads.</summary>
    public DateTimeOffset? NextEnd(DateTimeOffset now) =>
        _seen.Values.Select(v => v.LoadsSince).OfType<DateTimeOffset>().Where(since => Within(since, now)).Select(since => since + LongestLoad)
            .Order().Cast<DateTimeOffset?>().FirstOrDefault();

    private static bool Within(DateTimeOffset? since, DateTimeOffset now) => since is { } from && now - from < LongestLoad;
}
