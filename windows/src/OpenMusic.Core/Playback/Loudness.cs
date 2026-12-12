namespace OpenMusic.Core;

// Port of the Sound Check rules of Sources/OpenMusicCore/Playback/AVPlaybackEngine.swift.

/// <summary>Sound Check: how far a song is turned down or up from the loudness its service reports
/// (<see cref="PlayableStream.LoudnessDb"/>, dB above YouTube's reference level).</summary>
public static class Loudness
{
    public const double MaxCutDb = 12;
    public const double MaxBoostDb = 6;

    /// <summary>The gain for a song <paramref name="db"/> above the reference: 1 when the loudness isn't known.</summary>
    public static double Gain(double? db)
    {
        if (db is not { } loudness || !double.IsFinite(loudness)) return 1;
        return Math.Pow(10, Math.Clamp(-loudness, -MaxCutDb, MaxBoostDb) / 20);
    }

    /// <summary>A player's volume (0…1): the listener's, the song's gain with Sound Check on, and the fade it is in. A
    /// quiet song is raised only as far as the listener's volume leaves room.</summary>
    public static double PlayerVolume(double volume, double? db, bool soundCheck, double fade = 1) =>
        Math.Clamp(volume * (soundCheck ? Gain(db) : 1) * fade, 0, 1);
}
