namespace OpenMusic.Core;

/// <summary>
/// Whether another device plays, also while it loads its next song: until that one sounds, the device says it isn't playing,
/// exactly as when somebody paused it. A pause leaves the song as it is; a device that moved on to another song in the same
/// moment is still playing, for as long as loading may take. Whatever shows or controls another device's playback goes by
/// <see cref="Plays"/>: its label and Play/Pause button, Space and the media keys, where a picked song plays. The iPhone's
/// <c>RemotePlaying</c> (SonglessLogic) is the same.
/// </summary>
public sealed class RemotePlaying
{
    public static readonly TimeSpan LongestLoad = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, (bool Plays, string? Song, DateTimeOffset? LoadsSince)> _seen = [];

    /// <summary>What a device says now; <paramref name="song"/>: the one it stands at, null for none.</summary>
    public void See(string device, bool plays, string? song, DateTimeOffset now)
    {
        _seen.TryGetValue(device, out var last);
        var moved = song is not null && song != last.Song;
        var loads = plays || song is null ? null
            : moved && (last.Plays || Within(last.LoadsSince, now)) ? now
            : last.LoadsSince;
        _seen[device] = (plays, song, loads);
    }

    /// <summary>It was told to pause: what it says next is a pause, whatever song it stands at.</summary>
    public void Pause(string device)
    {
        if (_seen.TryGetValue(device, out var last)) _seen[device] = (false, last.Song, null);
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
