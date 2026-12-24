namespace OpenMusic.Core;

// Port of Sources/OpenMusicCore/Playback/Flow/FlowWaveform.swift: a song's start and end drawn as waveforms in the
// transition editor.

/// <summary>A stretch of a song as a waveform: per short bin the loudest sample of the whole sound and of its bass, its
/// mids and its highs (0…1, against the loudest bin of the stretch).</summary>
public sealed class FlowWaveform
{
    /// <summary>Song time of the first bin, and each bin's length.</summary>
    public required double Start { get; init; }
    public required double Bin { get; init; }
    public required float[] Full { get; init; }
    public required float[] Low { get; init; }
    public required float[] Mid { get; init; }
    public required float[] High { get; init; }

    public double End => Start + Full.Length * Bin;

    /// <summary>The loudest value of <paramref name="values"/> (one of the bands) between two song times (0 outside).</summary>
    public float Peak(float[] values, double a, double b)
    {
        var i = Math.Max(0, (int)Math.Floor((a - Start) / Bin));
        var j = Math.Min(values.Length - 1, (int)Math.Ceiling((b - Start) / Bin));
        if (i > j || i >= values.Length || j < 0) return 0;
        var m = 0f;
        for (var k = i; k <= j; k++) if (values[k] > m) m = values[k];
        return m;
    }

    /// <summary>Splits mono <paramref name="samples"/> at <paramref name="rate"/> Hz, starting at song time
    /// <paramref name="start"/>, into bass (&lt; 200 Hz), highs (&gt; 2 kHz) and the rest, each one's peak per bin.</summary>
    /// <param name="scaled">Against the loudest bin of this stretch. Off: as measured, to go beside other stretches of the song
    /// (<see cref="SongWaveform"/>).</param>
    public static FlowWaveform? Make(ReadOnlySpan<float> samples, double rate, double start, double bin = 0.02, bool scaled = true)
    {
        var size = Math.Max(1, (int)(rate * bin));
        var bins = samples.Length / size;
        if (bins <= 4) return null;
        Biquad lp1 = Biquad.Pass(PassKind.LowPass, 200, rate), lp2 = lp1;
        Biquad hp1 = Biquad.Pass(PassKind.HighPass, 2000, rate), hp2 = hp1;
        float[] full = new float[bins], low = new float[bins], mid = new float[bins], high = new float[bins];
        var index = 0;
        for (var b = 0; b < bins; b++)
        {
            float f = 0, l = 0, m = 0, h = 0;
            for (var n = 0; n < size; n++)
            {
                double x = samples[index++];
                var bass = lp2.Run(lp1.Run(x));
                var top = hp2.Run(hp1.Run(x));
                f = Math.Max(f, (float)Math.Abs(x));
                l = Math.Max(l, (float)Math.Abs(bass));
                h = Math.Max(h, (float)Math.Abs(top));
                m = Math.Max(m, (float)Math.Abs(x - bass - top));
            }
            full[b] = f; low[b] = l; mid[b] = m; high[b] = h;
            lp1.Flush(); lp2.Flush(); hp1.Flush(); hp2.Flush();
        }
        var loudest = scaled ? Math.Max(0.0001f, full.Max()) : 1;
        float[] Scaled(float[] v) => [.. v.Select(x => Math.Min(1, x / loudest))];
        return new FlowWaveform { Start = start, Bin = (double)size / rate, Full = Scaled(full), Low = Scaled(low), Mid = Scaled(mid), High = Scaled(high) };
    }
}

/// <summary>A song's start and end as waveforms.</summary>
public sealed record FlowWaveforms(FlowWaveform? Intro, FlowWaveform? Tail)
{
    /// <summary>From decoded audio: a whole song's first 45 s and last 60 s, or a stream's two pieces.</summary>
    public static FlowWaveforms? From(FlowAudio audio)
    {
        var rate = FlowAnalyzer.Rate;
        switch (audio)
        {
            case FlowAudio.Whole w:
            {
                var s = w.Samples;
                var introCount = Math.Min(s.Length, (int)(FlowAnalyzer.IntroPiece * rate));
                var tailCount = Math.Min(s.Length, (int)(FlowAnalyzer.TailPiece * rate));
                return new FlowWaveforms(
                    FlowWaveform.Make(s.AsSpan(0, introCount), rate, 0),
                    FlowWaveform.Make(s.AsSpan(s.Length - tailCount), rate, (s.Length - tailCount) / rate));
            }
            case FlowAudio.Pieces p:
            {
                var intro = FlowWaveform.Make(p.Intro, rate, 0);
                var tail = p.Tail is { } t && p.TailStart is { } ts ? FlowWaveform.Make(t, rate, ts) : intro;
                return new FlowWaveforms(intro, tail);
            }
            default:
                return null;
        }
    }

    /// <summary>The same as measured, for the whole song's waveform: all of a file, in pieces.</summary>
    internal static FlowWaveform?[] Raw(FlowAudio audio)
    {
        var rate = FlowAnalyzer.Rate;
        if (audio is FlowAudio.Pieces p)
            return [FlowWaveform.Make(p.Intro, rate, 0, scaled: false), p.Tail is { } t && p.TailStart is { } ts ? FlowWaveform.Make(t, rate, ts, scaled: false) : null];
        if (audio is not FlowAudio.Whole { Samples: var s }) return [];
        var size = (int)(SongWaveform.Piece * rate);
        var count = (s.Length + size - 1) / size;
        // A long song's first and last minute are looked at closely as well: most transitions are there.
        return [.. Enumerable.Range(0, count).Select(i =>
            FlowWaveform.Make(s.AsSpan(i * size, Math.Min(size, s.Length - i * size)), rate, i * SongWaveform.Piece, i == 0 || i >= count - 2 ? 0.02 : SongWaveform.BinOf(s.Length / rate), scaled: false))];
    }
}
