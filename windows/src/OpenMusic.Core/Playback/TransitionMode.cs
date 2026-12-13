namespace OpenMusic.Core;

/// <summary>What happens between two songs, as one choice (Settings › Transitions; iOS <c>TransitionMode</c>). It isn't saved
/// itself: it's read from, and writes, the two settings that were always there (Flow, and the crossfade's length), so older
/// versions, backups and the iPhone app keep understanding them.</summary>
public enum TransitionMode { None, Crossfade, Flow }

public static class TransitionModes
{
    /// <summary>The crossfade's length when it's picked for the first time.</summary>
    public const double DefaultCrossfade = 6;

    /// <summary>Flow takes the crossfade's place while it's on; a crossfade under a second is none.</summary>
    public static TransitionMode Of(bool flow, double crossfadeSeconds) =>
        flow ? TransitionMode.Flow : crossfadeSeconds >= 1 ? TransitionMode.Crossfade : TransitionMode.None;

    /// <summary>The two settings once this is picked.</summary>
    /// <param name="crossfadeSeconds">The length set now.</param>
    /// <param name="last">The one used before it was turned off (0: never).</param>
    public static (bool Flow, double CrossfadeSeconds) Settings(this TransitionMode mode, double crossfadeSeconds, double last) => mode switch
    {
        TransitionMode.Crossfade => (false, crossfadeSeconds >= 1 ? crossfadeSeconds : last >= 1 ? last : DefaultCrossfade),
        // The crossfade's length stays for when Flow is turned off again.
        TransitionMode.Flow => (true, crossfadeSeconds),
        _ => (false, 0),
    };
}
