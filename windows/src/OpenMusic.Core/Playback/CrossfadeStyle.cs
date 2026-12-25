using System.Globalization;

namespace OpenMusic.Core;

// Port of Sources/OpenMusicCore/Playback/CrossfadeStyle.swift.

/// <summary>How two songs blend into each other during a crossfade.</summary>
public enum CrossfadeCurve
{
    /// <summary>Equal power: the loudness stays even through the whole overlap.</summary>
    Smooth,
    /// <summary>Straight lines: a slight dip in the middle, like a DJ fader.</summary>
    Linear,
    /// <summary>Slow start and end, quick middle: the new song arrives gently, then takes over.</summary>
    Gentle,
    /// <summary>The first song fades out, then the next fades in: no overlap, no gap.</summary>
    Dip,
}

public static class CrossfadeCurves
{
    public static readonly CrossfadeCurve[] All = [CrossfadeCurve.Smooth, CrossfadeCurve.Linear, CrossfadeCurve.Gentle, CrossfadeCurve.Dip];

    /// <summary>The iPhone's raw value (settings and backups).</summary>
    public static string RawValue(this CrossfadeCurve curve) => curve switch
    {
        CrossfadeCurve.Linear => "linear",
        CrossfadeCurve.Gentle => "gentle",
        CrossfadeCurve.Dip => "dip",
        _ => "smooth",
    };

    public static CrossfadeCurve Parse(string? raw) => raw switch
    {
        "linear" => CrossfadeCurve.Linear,
        "gentle" => CrossfadeCurve.Gentle,
        "dip" => CrossfadeCurve.Dip,
        _ => CrossfadeCurve.Smooth,
    };

    /// <summary>Volume of the incoming and the outgoing song at <paramref name="p"/> (0…1) through the overlap.</summary>
    public static (double Incoming, double Outgoing) Gains(this CrossfadeCurve curve, double p)
    {
        p = Math.Clamp(p, 0, 1);
        switch (curve)
        {
            case CrossfadeCurve.Linear:
                return (p, 1 - p);
            case CrossfadeCurve.Gentle:
                var s = 0.5 - 0.5 * Math.Cos(p * Math.PI);
                return (s, 1 - s);
            case CrossfadeCurve.Dip:
                return (Math.Max(0, 2 * p - 1), Math.Max(0, 1 - 2 * p));
            default:
                return (Math.Sin(p * Math.PI / 2), Math.Cos(p * Math.PI / 2));
        }
    }
}

/// <summary>Crossfade details beyond its length.</summary>
/// <param name="SkipSilence">Songs start where their sound does and end where a long quiet ending starts.</param>
public sealed record CrossfadeStyle(CrossfadeCurve Curve = CrossfadeCurve.Smooth, bool GaplessAlbums = true, bool FadeOnPause = false, bool SkipSilence = false)
{
    /// <summary>The two run on into each other as the record was made (live albums, DJ mixes): an album that plays in its
    /// order (<paramref name="inOrder"/>), or two songs that follow each other on it. Two songs of one album that met in
    /// a mix or a shuffled queue are two songs like any others. Never Repeat One's song followed by itself
    /// (<paramref name="repeating"/>): it goes into its own start with the transition, as into a next song. The same song
    /// queued twice in a row is two songs of the album like any others. From the album's end back to its front (one started
    /// further down, Repeat All) nothing runs on: that is a lower number on the same disc, or an earlier disc.</summary>
    public bool KeepsTogether(Track current, Track next, bool inOrder, bool repeating = false) =>
        GaplessAlbums && !repeating && current.Album?.Id is { } album && album == next.Album?.Id && current.Provider == next.Provider
        && (inOrder ? !GoesBack(current, next) : current.TrackNumber is { } number && next.TrackNumber == number + 1);

    /// <summary>Without numbers nobody knows.</summary>
    private static bool GoesBack(Track current, Track next) =>
        DiscOf(current) is { } disc && DiscOf(next) is { } other && disc != other ? other < disc : next.TrackNumber < current.TrackNumber;

    /// <summary>Only Spotify tells it.</summary>
    private static int? DiscOf(Track track) => track.Extra.TryGetValue("disc", out var text) && int.TryParse(text, CultureInfo.InvariantCulture, out var disc) ? disc : null;

    /// <summary>The next song gets a crossfade from <paramref name="current"/>: not where the album runs on
    /// (<see cref="KeepsTogether"/>), and only for songs long enough to hold two fades.</summary>
    public bool Blends(Track current, Track next, double seconds, double? duration, bool inOrder, bool repeating = false)
    {
        if (seconds <= 0) return false;
        if (duration is not { } d || d <= seconds * 2) return false;
        return !KeepsTogether(current, next, inOrder, repeating);
    }
}
