namespace OpenMusic.Core.Tests;

/// <summary>Flow Experimental with the kinds of songs that come one after another: made-up ones (nobody's recording), each
/// measured as the analyzer would and also played as sound, through the plan and its effects. The same pairs are named
/// cases in Fixtures/flow-composer.json, so the iPhone plans them alike.</summary>
public class FlowCombinationTests
{
    private const int Rate = 44100;
    /// <summary>Where the first song ends (s).</summary>
    private const double End = 180;

    /// <summary>Some beats and how loud their bass, middle and top are (RMS).</summary>
    private readonly record struct Part(int Beats, double Bass, double Middle, double Top)
    {
        public static Part operator *(Part part, double by) => part with { Bass = part.Bass * by, Middle = part.Middle * by, Top = part.Top * by };
    }

    private static Part Band(int beats) => new(beats, 0.2, 0.18, 0.07);
    private static Part Beat(int beats) => new(beats, 0.24, 0.05, 0.07);
    private static Part Soft(int beats) => new(beats, 0.03, 0.09, 0.03);
    private static Part Air(int beats) => new(beats, 0, 0.12, 0.03);
    private static Part Hush(int beats) => new(beats, 0, 0.03, 0.01);

    private const double NoBeat = 0.05, Loose = 0.2, Sure = 0.95;

    private static BeatGrid Grid(double bpm, double first, double sure, int key, Part[] parts)
    {
        var beats = parts.SelectMany(p => Enumerable.Repeat(p, p.Beats)).ToArray();
        byte[] scale = [255, 20, 160, 20, 220, 150, 20, 240, 20, 160, 20, 120];
        return new BeatGrid
        {
            Bpm = bpm, FirstBeat = first, Confidence = sure, BarSure = sure > 0.3 ? 0.9 : 0.3,
            Energy = [.. beats.Select(p => (float)Math.Round(Math.Sqrt(p.Bass * p.Bass + p.Middle * p.Middle + p.Top * p.Top), 3))],
            Bands = [.. beats.SelectMany(p => new[] { BeatAnalyzer.Level(p.Bass), BeatAnalyzer.Level(p.Middle), BeatAnalyzer.Level(p.Top) })],
            Chroma = [.. Enumerable.Range(0, 12).Select(i => scale[(i - key + 12) % 12])],
        };
    }

    /// <summary>A song by its last minute, its last beat at the end.</summary>
    private static FlowInfo From(double bpm, double sure, int key, (double, double)[]? sung, params Part[] parts) => new()
    {
        Tail = Grid(bpm, Math.Round(End - parts.Sum(p => p.Beats) * 60 / bpm, 3), sure, key, parts), Length = End, Sung = Lines(sung),
    };

    /// <summary>A song by its beginning.</summary>
    private static FlowInfo Into(double bpm, double sure, int key, (double, double)[]? sung, params Part[] parts) => new()
    {
        Intro = Grid(bpm, 0.2, sure, key, parts), Lead = 0.2, Length = 200, Sung = Lines(sung),
    };

    private static SungLine[]? Lines((double, double)[]? sung) => sung?.Select(l => new SungLine(l.Item1, l.Item2)).ToArray();

    internal static readonly (string Name, FlowInfo A, FlowInfo B)[] Pairs =
    [
        ("Pop into pop", From(118, Sure, 0, [(150, 160), (164, 172)], Band(104), Soft(8)), Into(121, Sure, 7, [(9, 14)], Soft(16), Band(72))),
        ("Pop into rock", From(118, Sure, 0, null, Band(112)), Into(141, Sure, 2, null, Band(96) * 1.2)),
        ("Rock into metal", From(141, Sure, 4, null, Band(136)), Into(174, Sure, 4, null, Band(120) * 1.3)),
        ("Metal into acoustic", From(174, Sure, 4, null, Band(168) * 1.3), Into(92, Sure, 7, null, Air(64) * 0.6)),
        ("EDM into EDM", From(126, Sure, 9, null, Band(88), Beat(32)), Into(128, Sure, 4, null, Beat(32), Band(64))),
        ("EDM into pop", From(128, Sure, 9, null, Band(96), Beat(32)), Into(104, Sure, 0, [(8, 13)], Soft(8), Band(64))),
        ("Techno into techno", From(132, Sure, 5, null, Beat(128)), Into(133, Sure, 5, null, Beat(96))),
        ("Hip-hop into hip-hop", From(88, Sure, 1, null, Band(84)), Into(92, Sure, 6, null, Soft(8), Band(60))),
        ("Rap into calm singing", From(90, Sure, 1, [(140, 150), (152, 163), (165, 176)], Band(88)), Into(72, Sure, 3, [(4, 9), (11, 16)], Air(56) * 0.7)),
        ("Classical into pop", From(84, NoBeat, 2, null, Air(40), Soft(24), Hush(16)), Into(120, Sure, 0, null, Band(88))),
        ("Piano into piano", From(76, Loose, 0, null, Air(56), Hush(12)), Into(80, Loose, 5, null, Hush(8), Air(52))),
        ("Ambient into ambient", From(60, NoBeat, 0, null, Air(60)), Into(66, NoBeat, 7, null, Air(48) * 0.8)),
        ("Instrumental into a voice", From(110, Sure, 3, null, Band(108)), Into(112, Sure, 3, [(0.5, 5), (6, 11)], Soft(16), Band(64))),
        ("A voice into a voice", From(110, Sure, 3, [(150, 158), (160, 168), (170, 178)], Band(108)), Into(113, Sure, 10, [(1, 6), (7, 12)], Band(80))),
        ("Very loud into very quiet", From(128, Sure, 0, null, Band(124) * 1.4), Into(100, Sure, 0, null, Band(72) * 0.12)),
        ("Slow into fast", From(70, Sure, 0, null, Band(68)), Into(174, Sure, 2, null, Band(124))),
        ("An abrupt end into a voice at once", From(120, Sure, 0, [(160, 169), (171, 179.8)], Band(118)), Into(97, Sure, 6, [(0.2, 5), (6, 12)], Band(68))),
        ("A long outro into a long intro", From(122, Sure, 0, null, Band(56), Soft(32), Hush(32)), Into(124, Sure, 7, null, Hush(32), Soft(32), Band(28))),
        ("Live into studio", From(126, Loose, 7, null, Band(92), new Part(28, 0.01, 0.05, 0.08)), Into(118, Sure, 0, null, Band(84))),
        ("Keys that clash", From(120, Sure, 0, null, Band(118)), Into(121, Sure, 6, null, Band(88))),
        ("No beat to be found", From(97, NoBeat, 0, null, Band(94)), Into(133, NoBeat, 1, null, Band(96))),
        ("A tempo that changes", From(117, 0.25, 0, null, Band(80), Soft(32)) with { Intro = Grid(98, 0.2, Sure, 0, [Band(72)]) },
            Into(118, 0.4, 0, null, Soft(16), Band(72)) with { Tail = Grid(133, 150, Sure, 0, [Band(100)]) }),
        ("A loud song with a quiet ending into calm music", From(150, Sure, 0, null, Band(112), Hush(36)), Into(60, NoBeat, 0, null, Air(48))),
    ];

    public static TheoryData<string> Names() => [.. Pairs.Select(p => p.Name)];

    /// <summary>One song's sound between two moments of it: a bass, a chord and a top as loud as its beats say.</summary>
    private static float[] Sound(BeatGrid grid, double from, double pace, double seconds, bool ends, double[] notes)
    {
        var bands = grid.Bands!;
        double Level(int beat, int band)
        {
            if (beat < 0 || ends && beat >= grid.Energy.Length) return 0;
            var x = bands[Math.Min(beat, grid.Energy.Length - 1) * 3 + band] / 255.0;
            return x * x;
        }
        var y = new float[(int)(seconds * Rate) * 2];
        for (var f = 0; f < y.Length / 2; f++)
        {
            double t = (double)f / Rate, at = (from + t * pace - grid.FirstBeat) / grid.Period, sum = 0;
            var beat = (int)Math.Floor(at);
            // From one beat's loudness to the next one's within an eighth of it.
            var part = Math.Clamp((at - beat) * 8, 0, 1);
            part = part * part * (3 - 2 * part);
            for (var band = 0; band < 3; band++)
            {
                var level = Level(beat - 1, band) * (1 - part) + Level(beat, band) * part;
                if (level > 0) sum += level * Math.Sqrt(2) * Math.Sin(2 * Math.PI * notes[band] * t);
            }
            y[f * 2] = y[f * 2 + 1] = (float)sum;
        }
        return y;
    }

    private static float[] Played(float[] x, double from, double pace, Func<double, FlowFX> mix)
    {
        var y = (float[])x.Clone();
        var processor = new FlowProcessor(Rate, 2);
        for (var f = 0; f < y.Length / 2; f += 1024) processor.Process(y.AsSpan(f * 2, Math.Min(1024, y.Length / 2 - f) * 2), from + (double)f / Rate * pace, mix);
        return y;
    }

    /// <summary>The loudness (dB) of each fifth of a second, over <paramref name="window"/> seconds.</summary>
    private static double[] Levels(float[] x, double window)
    {
        int step = Rate / 5, wide = (int)(window * Rate), count = Math.Max(0, (x.Length / 2 - wide) / step + 1);
        var sums = new double[x.Length / 2 + 1];
        for (var f = 0; f < x.Length / 2; f++) sums[f + 1] = sums[f] + (double)x[f * 2] * x[f * 2];
        return [.. Enumerable.Range(0, count).Select(i => 10 * Math.Log10(Math.Max(1e-9, (sums[i * step + wide] - sums[i * step]) / wide)))];
    }

    private static float[] Low(float[] x)
    {
        var filter = Biquad.Pass(PassKind.LowPass, 90, Rate);
        var again = filter;
        var y = new float[x.Length];
        for (var f = 0; f < x.Length / 2; f++) y[f * 2] = y[f * 2 + 1] = (float)again.Run(filter.Run(x[f * 2]));
        return y;
    }

    private static double Bend(float[] x, int i) => Math.Abs(x[i] - 2 * x[i - 2] + x[i - 4]);

    [Theory]
    [MemberData(nameof(Names))]
    public void TheyGoTogether(string name)
    {
        var (_, a, b) = Pairs.Single(p => p.Name == name);
        var plan = FlowPlanner.Plan(a, b, End, new TransitionChoice(), taste: new FlowTaste())!;
        const double Before = 4, After = 6;
        double seconds = Before + plan.Length + After, fromA = plan.OutStart - Before, fromB = plan.InStart - Before * plan.Rate;
        double[] notesA = [55, 330, 7000], notesB = [65.4, 392, 8100];
        // (the next one is heard from its place on, as its player starts it there)
        var rawA = Sound(a.Tail!, fromA, 1, seconds, true, notesA);
        var rawB = Sound(b.Intro!, fromB, plan.Rate, seconds, false, notesB);
        var outA = Played(rawA, fromA, 1, plan.AtA);
        var outB = Played(rawB, fromB, plan.Rate, s => plan.AtB(s));
        var mix = outA.Zip(outB, (x, y) => x + y).ToArray();

        // No hole: never much quieter than both songs are around it, unless both are at that moment.
        double[] together = Levels(mix, 1), aloneA = Levels(rawA, 1), aloneB = Levels(rawB, 1);
        double before = together[(int)((Before - 1.5) * 5)], after = together[^1], hole = 0;
        for (var i = 0; i < together.Length; i++) hole = Math.Max(hole, Math.Min(Math.Min(before, after), Math.Max(aloneA[i], aloneB[i])) - together[i]);
        // No peak over the louder song, no click that isn't in one of them.
        double peak = 20 * Math.Log10(mix.Max(Math.Abs) / Math.Max(rawA.Max(Math.Abs), rawB.Max(Math.Abs)));
        double click = 0, usual = 0;
        for (var i = 4; i < mix.Length; i++) (click, usual) = (Math.Max(click, Bend(mix, i)), Math.Max(usual, Bend(rawA, i) + Bend(rawB, i)));
        // One bass at a time: how long both are there, less than 6 dB apart and less than 6 dB under how they are alone.
        double[] bassA = Levels(Low(outA), 0.2), bassB = Levels(Low(outB), 0.2), wholeA = Levels(Low(rawA), 0.2), wholeB = Levels(Low(rawB), 0.2);
        var both = Enumerable.Range(0, bassA.Length).Count(i => Math.Min(wholeA[i], wholeB[i]) > -30 && Math.Abs(bassA[i] - bassB[i]) < 6 && bassA[i] > wholeA[i] - 6 && bassB[i] > wholeB[i] - 6) / 5.0;
        var said = $"{name}: {plan.Score!.Blend} {plan.Length:F1} s, hole {hole:F1} dB, peak {peak:F1} dB, click {click / usual:F2}, both basses {both:F1} s, {string.Join(" ", plan.Reasons)}";
        if (Environment.GetEnvironmentVariable("SONGLESS_SAY") is { Length: > 0 } file) lock (Pairs) File.AppendAllText(file, said + "\n");
        Assert.True(hole < 5, said);
        // (two songs as loud as each other come to 3 dB more at the most while they change places)
        Assert.True(peak < 3.2, said);
        Assert.True(click <= usual * 1.02, said);
        Assert.True(both <= 1, said);
        // Neutral afterwards: the next song sample for sample, the last one gone.
        var end = (int)((Before + plan.Length + 1.6) * Rate) * 2;
        Assert.Equal(rawB[end..], outB[end..]);
        Assert.True(outA[end..].Max(Math.Abs) < 1e-5, said);
        // Different tempos aren't forced onto one beat, nor what nobody could count.
        if (plan.Style == TransitionStyle.Blend) Assert.True(a.Tail!.IsTrusted && b.Intro!.IsTrusted && Math.Abs(plan.Rate - 1) <= FlowPlanner.MaxBend, said);
        else Assert.Equal(1, plan.Rate);
    }
}
