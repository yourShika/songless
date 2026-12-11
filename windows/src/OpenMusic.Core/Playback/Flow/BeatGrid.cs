using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/BeatGrid.swift and Sources/OpenMusicCore/Playback/Flow/BeatAnalyzer.swift. Flow: transitions that blend one song into the next like a
// mix (beats matched, bass swapped, filters swept). Plain C# (no Windows types), so the analysis and the planning test
// anywhere. Keep the numbers the same as the iPhone's.

/// <summary>Where a piece of music's beats fall: a steady tempo and the time of one beat, plus how loud each beat is.
/// Stored as the iPhone stores it (flow-beats.json).</summary>
public sealed record BeatGrid
{
    /// <summary>Beats per minute.</summary>
    [JsonPropertyName("bpm")] public double Bpm { get; init; }
    /// <summary>Time (s, in the song) of a beat, the first one in the analyzed piece.</summary>
    [JsonPropertyName("firstBeat")] public double FirstBeat { get; init; }
    /// <summary>Index of a beat that starts a bar (0…3), counted from <see cref="FirstBeat"/>.</summary>
    [JsonPropertyName("barPhase")] public int BarPhase { get; init; }
    /// <summary>How clearly the beat stands out, 0…1. Below <see cref="BeatAnalyzer.MinConfidence"/> the grid isn't trusted.</summary>
    [JsonPropertyName("confidence")] public double Confidence { get; init; }
    /// <summary>Loudness of each beat from <see cref="FirstBeat"/> on (RMS, 0…1), for finding intros and outros.</summary>
    [JsonPropertyName("energy")] public float[] Energy { get; init; } = [];

    [JsonIgnore] public double Period => 60 / Bpm;

    public double TimeOfBeat(int index) => FirstBeat + index * Period;

    /// <summary>The beat at or after <paramref name="t"/>.</summary>
    public int BeatAtOrAfter(double t) => (int)Math.Ceiling((t - FirstBeat) / Period - 0.001);

    /// <summary>The beat at or before <paramref name="t"/>.</summary>
    public int BeatAtOrBefore(double t) => (int)Math.Floor((t - FirstBeat) / Period + 0.001);

    /// <summary>The first beat of a bar at or after <paramref name="index"/>.</summary>
    public int BarStartAtOrAfter(int index)
    {
        var r = ((index - BarPhase) % 4 + 4) % 4;
        return r == 0 ? index : index + 4 - r;
    }

    /// <summary>The first beat of a bar at or before <paramref name="index"/>.</summary>
    public int BarStartAtOrBefore(int index) => index - ((index - BarPhase) % 4 + 4) % 4;

    [JsonIgnore] public bool IsTrusted => Confidence >= BeatAnalyzer.MinConfidence;

    public bool Equals(BeatGrid? other) =>
        other is not null && Bpm == other.Bpm && FirstBeat == other.FirstBeat && BarPhase == other.BarPhase
        && Confidence == other.Confidence && Energy.AsSpan().SequenceEqual(other.Energy);

    public override int GetHashCode() => HashCode.Combine(Bpm, FirstBeat, BarPhase, Confidence, Energy.Length);
}

/// <summary>
/// Finds the beat in mono PCM: an onset curve from three bands (the kick counts most), the tempo from its
/// autocorrelation, then tempo and phase fine-tuned together so a comb of beats lands on the onsets across the whole
/// piece (a 0.05 % tempo error would drift 20 ms over a minute, which a beat-matched mix would let you hear).
/// </summary>
public static class BeatAnalyzer
{
    public const double MinConfidence = 0.3;
    /// <summary>Onset curve resolution: 128 samples at 11 025 Hz, 11.6 ms.</summary>
    internal const int Hop = 128;
    internal const double MinBpm = 70.0;
    internal const double MaxBpm = 180.0;

    public static BeatGrid? Analyze(ReadOnlySpan<float> samples, double sampleRate, double startTime = 0)
    {
        var rate = sampleRate;
        var fps = rate / Hop;
        var (onset, kick, energy) = OnsetCurve(samples, rate);
        if (onset.Length <= (int)(fps * 8)) return null;

        // 1. Coarse tempo: autocorrelation of the onset curve, a mild preference for 90…150 BPM.
        int minLag = (int)(fps * 60 / MaxBpm), maxLag = (int)(fps * 60 / MinBpm) + 1;
        float sum = 0;
        foreach (var v in onset) sum += v;
        var mean = sum / onset.Length;
        var centered = new float[onset.Length];
        for (var i = 0; i < onset.Length; i++) centered[i] = onset[i] - mean;
        var acf = new double[maxLag * 4 + 2];
        var lagEnd = Math.Min(acf.Length, centered.Length / 2);
        for (var lag = minLag; lag < lagEnd; lag++)
        {
            float s = 0;
            for (var i = 0; i < centered.Length - lag; i++) s += centered[i] * centered[i + lag];
            acf[lag] = (double)s / (centered.Length - lag);
        }
        int bestLag = minLag;
        var bestScore = double.NegativeInfinity;
        for (var lag = minLag; lag <= Math.Min(maxLag, acf.Length / 4 - 1); lag++)
        {
            // The lag and its multiples (a bar's worth of beats agree with each other).
            var score = acf[lag] + 0.5 * acf[lag * 2] + 0.25 * acf[lag * 4];
            var bpm = 60 * fps / lag;
            var prior = Math.Exp(-Math.Pow(Math.Log2(bpm / 120), 2) / (2 * 0.6 * 0.6));
            if (score * prior > bestScore)
            {
                bestScore = score * prior;
                bestLag = lag;
            }
        }
        if (!(bestScore > 0)) return null;

        // 2. Fine tempo and phase: the comb of beats that collects the most onset, ±3 % around the coarse tempo.
        double coarse = bestLag;
        var best = (Period: coarse, Phase: 0.0, Score: double.NegativeInfinity);
        var scores = new List<double>(4096);
        double Comb(double period, double phase)
        {
            double s = 0;
            var n = 0;
            var x = phase;
            while (x < onset.Length - 1)
            {
                var i = (int)x;
                var f = (float)(x - i);
                s += onset[i] * (1 - f) + onset[i + 1] * f;
                n++;
                x += period;
            }
            return n > 0 ? s / n : 0;
        }
        var p0 = coarse * 0.97;
        while (p0 <= coarse * 1.03)
        {
            var phase = 0.0;
            while (phase < p0)
            {
                var s = Comb(p0, phase);
                scores.Add(s);
                if (s > best.Score) best = (p0, phase, s);
                phase += 0.5;
            }
            p0 += coarse * 0.002;
        }
        // Finer around the best (the search follows the best as it moves, as the iPhone's does).
        for (var k = -20; k <= 20; k++)
        {
            var dp = k * coarse * 0.0001;
            for (var j = -5; j <= 5; j++)
            {
                var dph = j * 0.1;
                double p = best.Period + dp, ph = best.Phase + dph;
                if (ph < 0) continue;
                var s = Comb(p, ph);
                if (s > best.Score) best = (p, ph, s);
            }
        }
        // A comb at ⅔ of the period (3/2 the tempo) that scores about as well is the real beat: the slower comb only
        // caught every other beat plus off-beats.
        (double Period, double Phase, double Score) Refine(double period)
        {
            var output = (Period: period, Phase: 0.0, Score: double.NegativeInfinity);
            for (var k = -20; k <= 20; k++)
            {
                var dp = k * period * 0.0002;
                var phase = 0.0;
                while (phase < period + dp)
                {
                    var s = Comb(period + dp, phase);
                    if (s > output.Score) output = (period + dp, phase, s);
                    phase += 0.25;
                }
            }
            return output;
        }
        var faster = Refine(best.Period * 2 / 3);
        if (60 * fps / faster.Period <= MaxBpm * 1.05 && faster.Score > best.Score * 0.92) best = faster;
        double total = 0;
        foreach (var s in scores) total += s;
        var average = total / Math.Max(1, scores.Count);
        double squares = 0;
        foreach (var s in scores) squares += (s - average) * (s - average);
        var spread = Math.Sqrt(squares / Math.Max(1, scores.Count));
        // How far the best comb stands above the others: noise and beatless music stay near 0.
        var z = (best.Score - average) / Math.Max(1e-9, spread);
        // …and how much of the onset the comb collects compared to a random one: a slow swell scores high on the first
        // but barely above 1 on this.
        var ratio = best.Score / Math.Max(1e-9, average);
        var confidence = Math.Max(0, Math.Min(1, (z - 2.5) / 5)) * Math.Max(0, Math.Min(1, (ratio - 2) / 2));

        // 3. Bars: the beat (of four) where the kick hits hardest starts a bar.
        var beats = (int)((onset.Length - best.Phase) / best.Period);
        var kickAt = new double[4];
        for (var b = 0; b < beats; b++)
        {
            var i = (int)(best.Phase + b * best.Period);
            if (i >= kick.Length) break;
            float peak = float.NegativeInfinity;
            for (var j = Math.Max(0, i - 1); j <= Math.Min(kick.Length - 1, i + 2); j++) peak = Math.Max(peak, kick[j]);
            kickAt[b % 4] += peak;
        }
        var barPhase = 0;
        for (var i = 1; i < 4; i++)
            if (kickAt[i] > kickAt[barPhase]) barPhase = i;

        // Loudness per beat.
        var perBeat = new List<float>(beats);
        for (var b = 0; b < beats; b++)
        {
            int lo = (int)(best.Phase + b * best.Period), hi = Math.Min(energy.Length, (int)(best.Phase + (b + 1) * best.Period));
            if (lo >= hi) break;
            float e = 0;
            for (var i = lo; i < hi; i++) e += energy[i];
            perBeat.Add(MathF.Sqrt(e / (hi - lo)));
        }
        var tempo = 60 * fps / best.Period;
        // Onset frames are centered on their hop; the attack lands at the hop's start.
        var first = startTime + best.Phase / fps;
        return new BeatGrid { Bpm = tempo, FirstBeat = first, BarPhase = barPhase, Confidence = confidence, Energy = [.. perBeat] };
    }

    /// <summary>The onset strength per hop (rectified rise of log band energy: low ×2, mid, high), the low band's own
    /// onset (for bars) and the mean square per hop (for loudness).</summary>
    internal static (float[] Onset, float[] Kick, float[] Energy) OnsetCurve(ReadOnlySpan<float> x, double rate)
    {
        var low1 = Biquad.Pass(PassKind.LowPass, 150, rate);
        var low2 = low1;
        var midHP = Biquad.Pass(PassKind.HighPass, 150, rate);
        var midLP = Biquad.Pass(PassKind.LowPass, 2000, rate);
        var high = Biquad.Pass(PassKind.HighPass, 2000, rate);
        var frames = x.Length / Hop;
        var onset = new float[frames];
        var kick = new float[frames];
        var energy = new float[frames];
        double prev0 = 0, prev1 = 0, prev2 = 0;
        for (var f = 0; f < frames; f++)
        {
            double e0 = 0, e1 = 0, e2 = 0, all = 0;
            for (var i = f * Hop; i < (f + 1) * Hop; i++)
            {
                double s = x[i];
                var l = low2.Run(low1.Run(s));
                var m = midLP.Run(midHP.Run(s));
                var h = high.Run(s);
                e0 += l * l;
                e1 += m * m;
                e2 += h * h;
                all += s * s;
            }
            double le0 = double.LogP1(e0 * 100), le1 = double.LogP1(e1 * 100), le2 = double.LogP1(e2 * 100);
            double r0 = Math.Max(0, le0 - prev0), r1 = Math.Max(0, le1 - prev1), r2 = Math.Max(0, le2 - prev2);
            (prev0, prev1, prev2) = (le0, le1, le2);
            onset[f] = (float)(2 * r0 + r1 + r2);
            kick[f] = (float)r0;
            energy[f] = (float)(all / Hop);
            if (f % 256 == 0)
            {
                low1.Flush();
                low2.Flush();
                midHP.Flush();
                midLP.Flush();
                high.Flush();
            }
        }
        // Local mean removed (a sustained swell isn't a beat).
        const int w = 16;
        var smoothed = new float[frames];
        float run = 0;
        for (var i = 0; i < frames; i++)
        {
            run += onset[i];
            if (i >= w) run -= onset[i - w];
            smoothed[i] = Math.Max(0, onset[i] - run / Math.Min(i + 1, w));
        }
        return (smoothed, kick, energy);
    }
}

/// <summary>The plain pass filters Flow uses (RBJ cookbook).</summary>
public enum PassKind { LowPass, HighPass, AllPass }

public partial struct Biquad
{
    /// <summary>A low-, high- or all-pass (the iPhone's Flow <c>Biquad</c>), Butterworth Q by default.</summary>
    public static Biquad Pass(PassKind kind, double frequency, double sampleRate, double q = 0.7071067811865476)
    {
        var w0 = 2 * Math.PI * Math.Min(frequency, sampleRate * 0.45) / sampleRate;
        double cw = Math.Cos(w0), alpha = Math.Sin(w0) / (2 * q);
        var a0 = 1 + alpha;
        var (b0, b1, b2) = kind switch
        {
            PassKind.LowPass => ((1 - cw) / 2, 1 - cw, (1 - cw) / 2),
            PassKind.HighPass => ((1 + cw) / 2, -(1 + cw), (1 + cw) / 2),
            _ => (1 - alpha, -2 * cw, 1 + alpha),
        };
        return new Biquad { B0 = b0 / a0, B1 = b1 / a0, B2 = b2 / a0, A1 = -2 * cw / a0, A2 = (1 - alpha) / a0 };
    }

    /// <summary>New pass coefficients, the state kept (a sweep without clicks).</summary>
    public void Retune(PassKind kind, double frequency, double sampleRate)
    {
        var (z1, z2) = (Z1, Z2);
        this = Pass(kind, frequency, sampleRate);
        (Z1, Z2) = (z1, z2);
    }
}
