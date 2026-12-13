namespace OpenMusic.Core;

/// <summary>
/// Optional engine feature: starting at an exact moment and staying on time, for playing in sync with other devices.
/// Engines that drive another app (Spotify) can't, so their songs don't play in sync.
/// </summary>
public interface ITimedPlaybackEngine : IPlaybackEngine
{
    /// <summary>While it plays in sync every song plays whole and as it is: no crossfade, Flow, Skip Silence or fades, and
    /// the next song doesn't start by itself.</summary>
    bool InTime { get; set; }

    /// <summary>The loaded song silent at another place. False when the engine has no song any more, null when something
    /// else was asked of it meanwhile.</summary>
    Task<bool?> CueAsync(double seconds);

    /// <summary>The loaded song, cued at <paramref name="seconds"/>, is heard from there in <paramref name="inSeconds"/>.</summary>
    void PlayAt(double seconds, double inSeconds);

    /// <summary>Where the song is right now, null while it doesn't move.</summary>
    double? PreciseTime { get; }

    /// <summary>Hops this far ahead in the song (below 0: back) while it plays, with no more than a moment's gap.</summary>
    void Nudge(double seconds);
}
