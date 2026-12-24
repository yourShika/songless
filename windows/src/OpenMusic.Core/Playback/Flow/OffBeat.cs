namespace OpenMusic.Core;

/// <summary>
/// Is a grid half a beat off (port of Sources/SonglessLogic/Flow/OffBeat.swift; keep the numbers the same)? A bass between
/// the kicks, as in hard dance, or an open hat can have as strong an onset as the kick, so strength alone doesn't tell.
/// Seven comparisons between the grid and the places halfway are added up, each limited so that none decides by itself: how
/// strong the onsets are, how different every other beat sounds (kick and clap take turns on the beat, not between), how
/// far the thump and the top have faded before the next half beat, how hard the low end hits, how much the sound changes
/// there, and how much every other hit of the treble differs. Checked on 841 starts and ends of songs whose beats a neural
/// tracker had found (2026-12-24), each judged by weights found without it: 79 were half a beat off with the rule before
/// (twice the kick halfway), 28 are with this one, and no right one was moved (before 2). In 201 pieces from the middle of
/// songs 17 were, 9 are; in 381 more, chosen after the weights were set, 33 were, 11 are.
/// </summary>
internal static class OffBeat
{
    private const int Bands = 24;
    /// <summary>The first band of the top and of the treble, and how many parts a beat is looked at in.</summary>
    private const int Top = 14, Treble = 18, Steps = 16;

    /// <summary>The most each comparison counts, and its weight.</summary>
    private static readonly double[] Most = [0.7, 0.4, 1.2, 0.5, 2.2, 0.3, 1.2];
    private static readonly double[] Weight = [4.5, 4.7, 2, 3.7, 2.9, 6.7, 4.4];
    /// <summary>Moving a right grid is worse than leaving a wrong one, so only well below 0. With more than twice the kick
    /// halfway it is moved unless the rest speaks as clearly for the grid: at half the tempo of drum and bass the grid is on
    /// the snare, and little but the kick tells (in the songs checked, a right one had more than 4.5, a wrong one less
    /// than 0.2).</summary>
    private const double Limit = -2.5, LimitByKick = 2.5;

    /// <param name="log">The loudness of each band and frame (ln(1 + 10·size)).</param>
    /// <param name="phase">The grid's first beat, in frames.</param>
    /// <param name="onsets">How strong the onsets on the grid are against the strongest ones around halfway.</param>
    /// <param name="kick">Whether the kick halfway is more than twice as strong.</param>
    public static bool IsOff(float[] log, int frames, double phase, double period, double onsets, bool kick) =>
        Sure(log, frames, phase, period, onsets) < (kick ? LimitByKick : Limit);

    /// <summary>How sure the grid is right: above 0 it is, below it is rather half a beat off. 0: too short to tell
    /// (the kick alone decides, as it did before 3).</summary>
    internal static double Sure(float[] log, int frames, double phase, double period, double onsets)
    {
        var terms = Terms(log, frames, phase, period, onsets);
        double sure = 0;
        for (var i = 0; i < terms.Length; i++) sure += Weight[i] * Math.Clamp(terms[i], -Most[i], Most[i]);
        return sure;
    }

    /// <summary>What speaks for the grid (above 0) and for half a beat over (below). Empty: too short to tell.</summary>
    private static double[] Terms(float[] log, int frames, double phase, double period, double onsets)
    {
        var between = phase + period / 2 * (phase < period / 2 ? 1 : -1);
        var beats = (int)((frames - 1 - Math.Max(phase, between)) / period);
        if (beats < 16) return [];

        // The sound of two beats, all of them laid over each other: the band of the thump (around 160 Hz) and the top's.
        const int around = 2 * Steps, columns = 1 + Bands - Top;
        var laid = new double[around * columns];
        var count = new int[around];
        for (var f = (int)Math.Ceiling(phase); f < frames; f++)
        {
            var step = (int)Math.Floor((f - phase) / period * Steps + 0.5) % around;
            count[step]++;
            laid[step * columns] += log[f * Bands + 1];
            for (var b = Top; b < Bands; b++) laid[step * columns + 1 + b - Top] += log[f * Bands + b];
        }
        double[] thump = new double[around], top = new double[around];
        for (var step = 0; step < around; step++)
        {
            for (var c = 0; c < columns; c++) laid[step * columns + c] /= Math.Max(1, count[step]);
            thump[step] = laid[step * columns];
            for (var c = 1; c < columns; c++) top[step] += laid[step * columns + c] / (columns - 1);
        }
        // How far a sound falls from its hit to the steps from `rest` to the next half beat.
        double Fades(double[] x, int from, int rest)
        {
            double At(int i) => (x[from + i] + x[(from + i + Steps) % around]) / 2;
            double low = 0;
            for (var i = rest; i < Steps / 2; i++) low += At(i);
            return Math.Max(Math.Max(At(0), At(1)), At(2)) - low / (Steps / 2 - rest);
        }
        // How different the top of every other beat is.
        double Differs(int from)
        {
            double s = 0;
            for (var c = 1; c < columns; c++)
            {
                double d = 0;
                for (var i = from; i < from + 5; i++) d += laid[i * columns + c] - laid[(i + Steps) % around * columns + c];
                s += Math.Abs(d / 5);
            }
            return s / (columns - 1);
        }

        // Every beat by itself: how far the power of the low end and of the treble rises there, and the sound until the next.
        double[] low = new double[frames], treble = new double[frames];
        for (var f = 0; f < frames; f++)
        {
            double Power(int band)
            {
                var size = double.ExpM1(log[f * Bands + band]) / 10;
                return size * size;
            }
            low[f] = (Power(0) + Power(1)) / 2;
            for (var b = Treble; b < Bands; b++) treble[f] += Power(b) / (Bands - Treble);
        }
        int FrameOf(double start, int beat) => (int)Math.Floor(start + beat * period + 0.5);
        double[] Hits(double[] x, double start)
        {
            var hits = new double[beats];
            for (var k = 0; k < beats; k++)
            {
                var at = FrameOf(start, k);
                for (var f = Math.Max(1, at - 2); f <= Math.Min(frames - 2, at + 3); f++) hits[k] = Math.Max(hits[k], x[f + 1] - x[f - 1]);
            }
            return hits;
        }
        static double Mean(double[] x)
        {
            double s = 0;
            foreach (var v in x) s += v;
            return s / x.Length;
        }
        // How far every other hit differs, over eight beats at a time.
        static double Turns(double[] hits)
        {
            double all = 0, s = 0;
            for (var k = 0; k < hits.Length; k++)
            {
                s += k % 2 == 0 ? hits[k] : -hits[k];
                if (k >= 8) s -= k % 2 == 0 ? hits[k - 8] : -hits[k - 8];
                if (k >= 7) all += Math.Abs(s);
            }
            return all / (hits.Length - 7) / 8;
        }
        // How much the whole sound changes there, for the tenth of the beats where it changes most.
        double Changes(double start)
        {
            var sound = new double[beats * Bands];
            for (var k = 0; k < beats; k++)
            {
                int from = FrameOf(start, k), to = Math.Min(frames, FrameOf(start, k + 1));
                for (var f = from; f < to; f++)
                    for (var b = 0; b < Bands; b++) sound[k * Bands + b] += log[f * Bands + b];
                for (var b = 0; b < Bands; b++) sound[k * Bands + b] /= to - from;
            }
            var change = new double[beats - 1];
            for (var k = 1; k < beats; k++)
                for (var b = 0; b < Bands; b++) change[k - 1] += Math.Abs(sound[k * Bands + b] - sound[(k - 1) * Bands + b]) / Bands;
            Array.Sort(change);
            var most = Math.Max(1, change.Length / 10);
            return Mean(change[^most..]);
        }
        static double Ratio(double a, double b)
        {
            var some = (a + b) / 40 + 1e-12;
            return Math.Log((a + some) / (b + some));
        }
        double[] here = Hits(treble, phase), there = Hits(treble, between);
        return
        [
            Math.Log(Math.Max(onsets, 1e-3)),
            Differs(0) - Differs(Steps / 2),
            Fades(thump, 0, 4) - Fades(thump, Steps / 2, 4),
            Fades(top, 0, 5) - Fades(top, Steps / 2, 5),
            Ratio(Mean(Hits(low, phase)), Mean(Hits(low, between))),
            Ratio(Changes(phase), Changes(between)),
            (Turns(here) - Turns(there)) / ((Mean(here) + Mean(there)) / 2 + 1e-12),
        ];
    }
}
