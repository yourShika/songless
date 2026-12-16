namespace OpenMusic.Core;

/// <summary>A song's key and its energy, from what Flow measured of its start and its end (the beat grids): for smart
/// playlists ("Running, 160 to 175 BPM", "Calm", "8A and what goes with it"). Port of
/// Sources/SonglessLogic/Flow/SongTraits.swift.</summary>
public static class SongTraits
{
    // How much each note belongs to a major and a minor key, tonic first (Krumhansl and Kessler).
    private static readonly double[] Major = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
    private static readonly double[] Minor = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];
    /// <summary>Below this the notes fit no key well enough to name one.</summary>
    private const double Sure = 0.5;

    /// <summary>The key as its place on the Camelot wheel: 0…11 are 1A…12A (minor), 12…23 are 1B…12B (major). Null when no
    /// key stands out.</summary>
    /// <param name="chroma">How much each note sounds, C to B.</param>
    public static int? Key(IReadOnlyList<double> chroma)
    {
        if (chroma.Count != 12 || !chroma.Any(c => c > 0)) return null;
        var (bestScore, bestKey) = (double.NegativeInfinity, 0);
        for (var tonic = 0; tonic < 12; tonic++)
        {
            foreach (var (minor, profile) in new[] { (false, Major), (true, Minor) })
            {
                var t = tonic;
                var score = Correlation([.. Enumerable.Range(0, 12).Select(i => chroma[(t + i) % 12])], profile);
                if (score > bestScore) (bestScore, bestKey) = (score, Wheel(tonic, minor));
            }
        }
        return bestScore >= Sure ? bestKey : null;
    }

    /// <summary>The key of what Flow measured: the notes of the start and the end together.</summary>
    public static int? Key(FlowInfo? info)
    {
        var grids = new[] { info?.Intro?.Chroma, info?.Tail?.Chroma }.OfType<byte[]>().Where(c => c.Length == 12).ToList();
        if (grids.Count == 0) return null;
        var sum = new double[12];
        foreach (var chroma in grids) for (var i = 0; i < 12; i++) sum[i] += chroma[i] / 255.0;
        return Key(sum);
    }

    /// <summary>Its place on the wheel: the major key's number, the minor key's that of its relative major.</summary>
    internal static int Wheel(int tonic, bool minor)
    {
        var major = minor ? (tonic + 3) % 12 : tonic;
        var number = (major * 7 % 12 + 7) % 12;
        return minor ? number : 12 + number;
    }

    /// <summary>The key's tonic, 0 for C to 11 for B, and whether it is minor.</summary>
    public static (int Note, bool Minor) Tonic(int key)
    {
        var major = (key % 12 + 5) % 12 * 7 % 12;
        return key < 12 ? ((major + 9) % 12, true) : (major, false);
    }

    /// <summary>"8A".</summary>
    public static string Camelot(int key) => $"{key % 12 + 1}{(key < 12 ? 'A' : 'B')}";

    /// <summary>"8A", "8a" or " 8 A " as a key; null for anything else.</summary>
    public static int? KeyOfCamelot(string? text)
    {
        var s = new string((text ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        if (s.Length < 2 || s[^1] is not ('A' or 'B') || !int.TryParse(s[..^1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            || number is < 1 or > 12) return null;
        return (s[^1] == 'A' ? 0 : 12) + number - 1;
    }

    /// <summary>Whether two keys go together in a mix: the same, a step around the wheel, or its relative major or minor.</summary>
    public static bool Fits(int a, int b)
    {
        if (a == b || a % 12 == b % 12) return true;
        if (a < 12 != b < 12) return false;
        var step = Math.Abs(a % 12 - b % 12);
        return step is 1 or 11;
    }

    /// <summary>How much drive a song has, 0 (calm) to 100 (energetic): its tempo most, then how loud and how bright it is.
    /// A rough guess from the start and the end only; null when nothing was measured.</summary>
    public static double? Energy(FlowInfo? info)
    {
        var grids = new[] { info?.Intro, info?.Tail }.OfType<BeatGrid>().Where(g => g.Energy.Length > 0).ToList();
        if (grids.Count == 0) return null;
        static double Clamp(double x) => Math.Clamp(x, 0, 1);
        var tempo = Library.SmartLibrary.Tempo(info) is { } bpm ? Clamp((bpm - 70) / 100) : 0.5;
        double loud;
        if (info?.Loudness is { } loudness) loud = Clamp((loudness + 10) / 16);
        else
        {
            var rms = grids.SelectMany(g => g.Energy).Sum(e => (double)e) / grids.Sum(g => g.Energy.Length);
            loud = Clamp((20 * Math.Log10(Math.Max(rms, 1e-6)) + 30) / 20);
        }
        // The top's share (above 2 kHz) of the whole; around 0.4 is bright.
        double top = 0, all = 0;
        foreach (var grid in grids)
        {
            if (grid.Bands is not { } bands || bands.Length != grid.Energy.Length * 3) continue;
            for (var beat = 0; beat < grid.Energy.Length; beat++)
            {
                var level = bands[beat * 3 + 2] / 255.0;
                top += level * level;
                all += grid.Energy[beat];
            }
        }
        var bright = all > 0 ? Clamp(top / all / 0.4) : 0.5;
        return Math.Round((0.45 * tempo + 0.3 * loud + 0.25 * bright) * 100, MidpointRounding.AwayFromZero);
    }

    private static double Correlation(double[] x, double[] y)
    {
        double mx = x.Average(), my = y.Average(), sxy = 0, sxx = 0, syy = 0;
        for (var i = 0; i < 12; i++) { sxy += (x[i] - mx) * (y[i] - my); sxx += (x[i] - mx) * (x[i] - mx); syy += (y[i] - my) * (y[i] - my); }
        return sxx > 0 && syy > 0 ? sxy / Math.Sqrt(sxx * syy) : 0;
    }
}
