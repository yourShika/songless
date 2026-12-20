namespace OpenMusic.Core;

/// <summary>
/// Whether another device plays, also while it loads its next song: until that one sounds, the device says it isn't playing,
/// exactly as when somebody paused it. A pause leaves the song as it is; a device that moved on to another song in the same
/// moment is still playing, for as long as loading may take.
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

    private static bool Within(DateTimeOffset? since, DateTimeOffset now) => since is { } from && now - from < LongestLoad;
}
