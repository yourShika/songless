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
    /// <summary>The next song gets a crossfade from <paramref name="current"/>: not between two songs of one album when
    /// <see cref="GaplessAlbums"/> is on (live albums, DJ mixes), and only for songs long enough to hold two fades.</summary>
    public bool Blends(Track current, Track next, double seconds, double? duration)
    {
        if (seconds <= 0) return false;
        if (duration is not { } d || d <= seconds * 2) return false;
        if (GaplessAlbums && current.Album?.Id is { } a && a == next.Album?.Id && current.Provider == next.Provider) return false;
        return true;
    }
}
