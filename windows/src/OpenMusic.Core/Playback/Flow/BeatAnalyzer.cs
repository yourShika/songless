namespace OpenMusic.Core;

/// <summary>
/// Finds the beat in mono PCM (port of Sources/SonglessLogic/Flow/BeatAnalyzer.swift; keep the numbers the same). Onsets in
/// 24 bands, the tempo whose half beats, beats, bars and groups of bars all repeat, then tempo and phase fine-tuned
/// together so a comb of beats lands on the onsets across the whole piece (a 0.05 % tempo error would drift 20 ms over a
/// minute, which a beat-matched mix would let you hear), and the beat of four on which the kick, the harmony and the
/// arrangement change. Worked out on 573 songs whose beats were set by hand (2026-12-14): the tempo is right (or half or
/// double) in 99 of 100 (before in 89); the first beat of the bar in 79, before in 68, and in 90 of 100 where
/// <see cref="BeatGrid.BarSure"/> is 0.7 or more.
/// </summary>
public static class BeatAnalyzer
{
    public const double MinConfidence = 0.3;
    /// <summary>Raise it when the same song's beat comes out elsewhere, on both apps together. What an older one measured still
    /// counts (<see cref="FlowInfo.IsCurrent"/>). 3 (2026-12-24): a beat isn't taken half a beat off any more
    /// (<see cref="OffBeat"/>).</summary>
    public const int Version = 3;
    /// <summary>Onset curve resolution: 128 samples at 11 025 Hz, 11.6 ms.</summary>
    internal const int Hop = 128;
    internal const double MinBpm = 70.0;
    internal const double MaxBpm = 180.0;
    private const int Window = 512, Bands = 24, NoteWindow = 4096, NoteHop = 512;

    /// <summary>How much each repeat counts for a tempo: the lag in beats and its weight.</summary>
    private static readonly (double Beats, double Weight)[] Repeats = [(0.5, 1.4), (1, 1), (2, 0.2), (3, 0.3), (4, 0.6), (6, 0.1), (16, 0.2)];

    public static BeatGrid? Analyze(ReadOnlySpan<float> samples, double sampleRate, double startTime = 0) => Measure(samples, sampleRate, startTime).Grid;

    /// <summary>The beat, and what analyzer 2 found where that is something else (<see cref="FlowInfo.IntroBefore"/>).</summary>
    public static (BeatGrid? Grid, BeatGrid? Before) Measure(ReadOnlySpan<float> samples, double sampleRate, double startTime = 0)
    {
        var fps = sampleRate / Hop;
        var frames = samples.Length / Hop;
        if (frames <= (int)(fps * 8)) return default;
        var spectrum = new Spectrum(samples, frames, sampleRate);
        var onset = new double[frames];
        double sum = 0;
        for (var f = 0; f < frames; f++)
        {
            double s = 0;
            for (var b = 0; b < Bands; b++) s += spectrum.Flux[f * Bands + b];
            onset[f] = s;
            sum += s;
        }
        var mean = sum / frames;
        if (!(mean > 1e-6)) return default;

        // 1. The tempo.
        var repeats = Repeat(spectrum.Flux, frames, (int)(fps * 14));
        double Peak(double lag)
        {
            int at = (int)Math.Round(lag, MidpointRounding.AwayFromZero), width = Math.Max(1, (int)(lag * 0.012));
            var high = double.NegativeInfinity;
            for (var i = Math.Max(1, at - width); i <= Math.Min(repeats.Length - 2, at + width); i++) high = Math.Max(high, repeats[i]);
            return double.IsNegativeInfinity(high) ? 0 : high;
        }
        double coarse = 0, coarseScore = double.NegativeInfinity;
        for (var k = 0; ; k++)
        {
            var bpm = MinBpm * Math.Exp(k * 0.004);
            if (bpm >= MaxBpm) break;
            var lag = 60 * fps / bpm;
            double score = 0;
            foreach (var (beats, weight) in Repeats)
                if (lag * beats < repeats.Length - 3) score += weight * Peak(lag * beats);
            var octaves = Math.Log2(bpm / 120);
            score *= Math.Exp(-octaves * octaves / (2 * 0.8 * 0.8));
            if (score > coarseScore) (coarseScore, coarse) = (score, lag);
        }
        if (!(coarseScore > 0)) return default;

        // 2. Fine tempo and phase.
        double Comb(double period, double phase)
        {
            double s = 0;
            var n = 0;
            for (var x = phase; x < frames - 1; x += period)
            {
                var i = (int)x;
                var f = x - i;
                s += onset[i] * (1 - f) + onset[i + 1] * f;
                n++;
            }
            return n > 0 ? s / n : 0;
        }
        var best = (Period: coarse, Phase: 0.0, Score: double.NegativeInfinity);
        for (var k = -30; k <= 30; k++)
        {
            var period = coarse * (1 + k * 0.0005);
            for (var phase = 0.0; phase < period; phase += 0.5)
            {
                var s = Comb(period, phase);
                if (s > best.Score) best = (period, phase, s);
            }
        }
        var around = best;
        for (var k = -8; k <= 8; k++)
            for (var j = -15; j <= 15; j++)
            {
                double period = around.Period * (1 + k * 0.0001), phase = around.Phase + j * 0.1;
                if (phase < 0) continue;
                var s = Comb(period, phase);
                if (s > best.Score) best = (period, phase, s);
            }
        // A loud hat or a bass between the beats can take the place of the kick: then the beat is halfway.
        double Kick(double phase)
        {
            double s = 0;
            var n = 0;
            for (var x = phase; x < frames; x += best.Period, n++)
                for (var b = 0; b < 4; b++) s += spectrum.Flux[(int)x * Bands + b];
            return s / Math.Max(1, n);
        }
        var between = best.Phase + best.Period / 2 * (best.Phase < best.Period / 2 ? 1 : -1);
        var halfway = (Phase: between, Score: double.NegativeInfinity);
        for (var j = -30; j <= 30; j++)
            if (between + j * 0.1 is >= 0 and var phase && Comb(best.Period, phase) is var s && s > halfway.Score) halfway = (phase, s);
        var isKick = Kick(between) > 2 * Kick(best.Phase);
        var isOff = OffBeat.IsOff(spectrum.Log, frames, best.Phase, best.Period, best.Score / Math.Max(halfway.Score, mean * 0.1), isKick);
        // How far the beats stand out from what lies between them, and how well a bar repeats: noise and beatless music stay
        // near 0 on both. Of the strongest onsets, also where the beat was found halfway between them: they are as steady.
        double Confidence(double score) => Math.Clamp((score / mean - 1.5) / 1.5, 0, 1) * Math.Clamp((Peak(best.Period * 4) - 0.04) / 0.12, 0, 1);

        // 3. Loudness per beat, 4. bars, and the notes.
        var notes = new Notes(samples, sampleRate);
        var grid = Grid(samples, sampleRate, startTime, spectrum, notes, frames, isOff ? halfway.Phase : best.Phase, best.Period, Confidence(best.Score));
        if (!isOff && !isKick) return (grid, null);
        // The kick alone decided then, and how clear the beat is was read off where it was found.
        var before = Grid(samples, sampleRate, startTime, spectrum, notes, frames, isKick ? halfway.Phase : best.Phase, best.Period, Confidence(isKick ? halfway.Score : best.Score));
        return (grid, before == grid ? null : before);
    }

    /// <summary>The grid with a beat at <paramref name="beat"/> (in frames): its loudness and its bars.</summary>
    private static BeatGrid? Grid(ReadOnlySpan<float> samples, double sampleRate, double startTime, Spectrum spectrum, Notes notes, int frames,
        double beat, double period, double confidence)
    {
        var fps = sampleRate / Hop;
        var count = (int)((frames - beat) / period);
        if (count < 8) return null;
        int FrameOf(int index) => Math.Min(frames, (int)Math.Round(beat + index * period, MidpointRounding.AwayFromZero));

        // All of it, and bass, middle and top.
        var energy = new float[count];
        var bands = new byte[count * 3];
        for (var b = 0; b < count; b++)
        {
            int lo = FrameOf(b), hi = Math.Max(lo + 1, FrameOf(b + 1));
            double all = 0;
            for (var i = lo * Hop; i < Math.Min(samples.Length, hi * Hop); i++) all += (double)samples[i] * samples[i];
            energy[b] = (float)Math.Sqrt(all / ((hi - lo) * Hop));
            for (var part = 0; part < 3; part++)
            {
                double power = 0;
                for (var f = lo; f < Math.Min(frames, hi); f++) power += spectrum.Power[f * 3 + part];
                bands[b * 3 + part] = Level(Math.Sqrt(power / (hi - lo)));
            }
        }

        var (barPhase, barSure) = Bars(spectrum, notes, frames, count, FrameOf);
        return new BeatGrid
        {
            Bpm = 60 * fps / period, FirstBeat = startTime + beat / fps, BarPhase = barPhase, Confidence = confidence, Energy = energy,
            Bands = bands, Chroma = notes.Chroma(), BarSure = barSure,
        };
    }

    /// <summary>A loudness (RMS, 0…1) as a byte that keeps the detail of quiet ones.</summary>
    internal static byte Level(double rms) => (byte)Math.Round(Math.Sqrt(Math.Clamp(rms, 0, 1)) * 255, MidpointRounding.AwayFromZero);

    /// <summary>Which beat of four starts a bar, and how sure that is (0.25…1): there the kick hits hardest, the harmony
    /// changes, parts come and go, and the bass is full.</summary>
    private static (int Phase, double Sure) Bars(Spectrum spectrum, Notes notes, int frames, int count, Func<int, int> frameOf)
    {
        // The sound of each beat by band, and its notes.
        var sound = new double[count][];
        var chords = new double[count][];
        var kick = new double[count];
        for (var b = 0; b < count; b++)
        {
            int lo = Math.Min(frames - 1, frameOf(b)), hi = Math.Max(lo + 1, frameOf(b + 1));
            sound[b] = new double[Bands];
            for (var f = lo; f < hi; f++)
                for (var k = 0; k < Bands; k++) sound[b][k] += spectrum.Log[f * Bands + k];
            for (var k = 0; k < Bands; k++) sound[b][k] /= hi - lo;
            chords[b] = notes.Between(lo * Hop, hi * Hop);
            for (var f = Math.Max(0, lo - 1); f < Math.Min(frames, lo + 3); f++)
                kick[b] = Math.Max(kick[b], spectrum.Flux[f * Bands] + spectrum.Flux[f * Bands + 1] + spectrum.Flux[f * Bands + 2] + spectrum.Flux[f * Bands + 3]);
        }
        double[] Change(double[][] x, int width, bool notes)
        {
            var change = new double[count];
            for (var b = width; b <= count - width; b++)
            {
                double s = 0, uu = 0, vv = 0, uv = 0;
                for (var k = 0; k < x[0].Length; k++)
                {
                    double u = 0, v = 0;
                    for (var i = 0; i < width; i++)
                    {
                        u += x[b - 1 - i][k];
                        v += x[b + i][k];
                    }
                    u /= width;
                    v /= width;
                    (uu, vv, uv) = (uu + u * u, vv + v * v, uv + u * v);
                    s += Math.Max(0, v - u);
                }
                change[b] = notes ? 1 - uv / (Math.Sqrt(uu) * Math.Sqrt(vv) + 1e-9) : s / x[0].Length;
            }
            return change;
        }
        var score = new double[4];
        // x: something about each beat. It counts for the bar that starts on it, or `after` beats before it.
        void Add(double[] x, double weight, int after = 0)
        {
            double mean = 0, squares = 0;
            foreach (var v in x) mean += v;
            mean /= count;
            foreach (var v in x) squares += (v - mean) * (v - mean);
            var spread = Math.Sqrt(squares / count) + 1e-9;
            for (var phase = 0; phase < 4; phase++)
            {
                double s = 0;
                var n = 0;
                for (var b = phase; b < count; b += 4, n++) s += x[b];
                score[(phase - after + 4) % 4] += weight * (s / n - mean) / spread;
            }
        }
        Add(kick, 1.57);
        // Not on the beats after the first: a kick there is one that is on every beat, or the third.
        Add(kick, -0.39, after: 1);
        Add(kick, -0.84, after: 2);
        foreach (var width in new[] { 1, 2, 4 })
        {
            var chord = Change(chords, width, true);
            Add(chord, 1.16);
            Add(chord, -0.93, after: 1);
        }
        Add(Change(sound, 2, false), 1.2);
        Add(Change(sound, 4, false), 2.4);
        Add(Change(sound, 8, false), 1.2);
        double[] bass = new double[count], top = new double[count];
        for (var b = 0; b < count; b++)
        {
            for (var k = 0; k < 4; k++) bass[b] += sound[b][k] / 4;
            for (var k = 8; k < Bands; k++) top[b] += sound[b][k] / (Bands - 8);
        }
        Add(bass, 1.28);
        Add(bass, -1.13, after: 1);
        Add(top, -1.28);
        var best = 0;
        for (var i = 1; i < 4; i++)
            if (score[i] > score[best]) best = i;
        double all = 0;
        foreach (var s in score) all += Math.Exp(s - score[best]);
        return (best, Math.Round(1 / all, 3));
    }

    /// <summary>How alike the onsets are to themselves <c>lag</c> frames later, all bands together, 1 for lag 0.</summary>
    private static double[] Repeat(float[] flux, int frames, int lags)
    {
        lags = Math.Min(lags, frames / 2);
        var size = 1;
        while (size < frames + lags) size <<= 1;
        var fourier = new Fourier(size);
        double[] re = new double[size], im = new double[size], power = new double[size];
        // Two bands at once: one as the real, one as the imaginary part.
        for (var band = 0; band < Bands; band += 2)
        {
            Array.Clear(re);
            Array.Clear(im);
            double meanA = 0, meanB = 0;
            for (var f = 0; f < frames; f++)
            {
                meanA += flux[f * Bands + band];
                meanB += flux[f * Bands + band + 1];
            }
            meanA /= frames;
            meanB /= frames;
            for (var f = 0; f < frames; f++)
            {
                re[f] = flux[f * Bands + band] - meanA;
                im[f] = flux[f * Bands + band + 1] - meanB;
            }
            fourier.Run(re, im);
            for (var i = 0; i < size; i++)
            {
                // |A|² + |B|² of the two real signals.
                var j = (size - i) & (size - 1);
                power[i] += (re[i] * re[i] + im[i] * im[i] + re[j] * re[j] + im[j] * im[j]) / 2;
            }
        }
        Array.Clear(im);
        Array.Copy(power, re, size);
        fourier.Run(re, im);
        var result = new double[lags];
        var first = re[0] / frames + 1e-12;
        for (var lag = 0; lag < lags; lag++) result[lag] = re[lag] / (frames - lag) / first;
        return result;
    }

    /// <summary>The sound every 128 samples: its loudness in 24 bands (log), how much each rose, and the power of bass,
    /// middle and top.</summary>
    private sealed class Spectrum
    {
        public readonly float[] Log, Flux, Power;

        public Spectrum(ReadOnlySpan<float> x, int frames, double rate)
        {
            Log = new float[frames * Bands];
            Flux = new float[frames * Bands];
            Power = new float[frames * 3];
            var fourier = new Fourier(Window);
            var shape = Fourier.Hann(Window);
            const int bins = Window / 2 + 1;
            var weights = MelBands(rate, bins);
            double[] re = new double[Window], im = new double[Window], size = new double[bins];
            // 2 for both halves of the spectrum, the window's own power (3/8 of its length) taken out.
            const double scale = 2.0 / (Window * (Window * 0.375));
            for (var f = 0; f < frames; f++)
            {
                var from = f * Hop - Window / 2;
                for (var i = 0; i < Window; i++)
                {
                    var at = from + i;
                    re[i] = at >= 0 && at < x.Length ? x[at] * shape[i] : 0;
                    im[i] = 0;
                }
                fourier.Run(re, im);
                for (var i = 0; i < bins; i++)
                {
                    var power = re[i] * re[i] + im[i] * im[i];
                    size[i] = Math.Sqrt(power);
                    var hz = i * rate / Window;
                    Power[f * 3 + (hz < 150 ? 0 : hz < 2000 ? 1 : 2)] += (float)(power * scale);
                }
                for (var b = 0; b < Bands; b++)
                {
                    double e = 0;
                    foreach (var (bin, weight) in weights[b]) e += size[bin] * weight;
                    Log[f * Bands + b] = (float)double.LogP1(e * 10);
                }
            }
            for (var f = 1; f < frames - 1; f++)
                for (var b = 0; b < Bands; b++) Flux[f * Bands + b] = Math.Max(0, Log[(f + 1) * Bands + b] - Log[(f - 1) * Bands + b]);
        }

        private static (int Bin, double Weight)[][] MelBands(double rate, int bins)
        {
            static double Mel(double hz) => 2595 * Math.Log10(1 + hz / 700);
            static double Hz(double mel) => 700 * (Math.Pow(10, mel / 2595) - 1);
            double low = Mel(30), high = Mel(5200);
            var edges = new double[Bands + 2];
            for (var i = 0; i < edges.Length; i++) edges[i] = Hz(low + (high - low) * i / (edges.Length - 1));
            var result = new (int, double)[Bands][];
            for (var b = 0; b < Bands; b++)
            {
                double a = edges[b], m = edges[b + 1], c = edges[b + 2], sum = 0;
                var band = new List<(int Bin, double Weight)>();
                var nearest = 0;
                for (var i = 0; i < bins; i++)
                {
                    var hz = i * rate / Window;
                    if (Math.Abs(hz - m) < Math.Abs(nearest * rate / Window - m)) nearest = i;
                    var w = Math.Min((hz - a) / (m - a), (c - hz) / (c - m));
                    if (w > 0) (_, sum) = (Add(band, i, w), sum + w);
                }
                if (band.Count == 0) (_, sum) = (Add(band, nearest, 1), 1);
                result[b] = [.. band.Select(x => (x.Bin, x.Weight / sum))];
            }
            return result;

            static bool Add(List<(int, double)> to, int bin, double weight)
            {
                to.Add((bin, weight));
                return true;
            }
        }
    }

    /// <summary>Which notes sound, every 512 samples.</summary>
    private sealed class Notes
    {
        private readonly double[][] _chords;
        private readonly double[] _all = new double[12];

        public Notes(ReadOnlySpan<float> x, double rate)
        {
            var fourier = new Fourier(NoteWindow);
            var shape = Fourier.Hann(NoteWindow);
            const int bins = NoteWindow / 2 + 1;
            var step = rate / NoteWindow;
            int first = (int)(110 / step) + 1, last = Math.Min(bins - 2, (int)(1800 / step));
            int peakFirst = (int)(100 / step), peakLast = Math.Min(bins - 2, (int)(2000 / step));
            double[] re = new double[NoteWindow], im = new double[NoteWindow], size = new double[bins];
            _chords = new double[x.Length / NoteHop + 1][];
            var peaks = new List<(double Note, double Weight)>();
            for (var f = 0; f < _chords.Length; f++)
            {
                var from = f * NoteHop - NoteWindow / 2;
                for (var i = 0; i < NoteWindow; i++)
                {
                    var at = from + i;
                    re[i] = at >= 0 && at < x.Length ? x[at] * shape[i] : 0;
                    im[i] = 0;
                }
                fourier.Run(re, im);
                double loudest = 0;
                for (var i = 0; i < bins; i++) loudest = Math.Max(loudest, size[i] = Math.Sqrt(re[i] * re[i] + im[i] * im[i]));
                var chord = _chords[f] = new double[12];
                for (var i = first; i <= last; i++)
                {
                    var note = Note(i * step);
                    var below = (int)Math.Floor(note);
                    var part = note - below;
                    var level = double.LogP1(size[i] * 3);
                    chord[below % 12] += level * (1 - part);
                    chord[(below + 1) % 12] += level * part;
                }
                if (f % 4 != 0 || !(loudest > 1e-6)) continue;
                for (var i = peakFirst; i < peakLast; i++)
                {
                    if (!(size[i] > loudest * 0.03) || !(size[i] > size[i - 1]) || size[i] < size[i + 1]) continue;
                    double a = Math.Log(size[i - 1] + 1e-9), b = Math.Log(size[i] + 1e-9), c = Math.Log(size[i + 1] + 1e-9);
                    var bend = Math.Clamp(0.5 * (a - c) / (a - 2 * b + c - 1e-12), -0.5, 0.5);
                    peaks.Add((Note((i + bend) * step), Math.Sqrt(size[i] / loudest)));
                }
            }
            // How far the song is tuned from 440 Hz (a song played faster or slower), then each peak to its note.
            double x1 = 0, y1 = 0;
            foreach (var (note, weight) in peaks)
            {
                x1 += weight * Math.Cos(2 * Math.PI * note);
                y1 += weight * Math.Sin(2 * Math.PI * note);
            }
            var tuned = Math.Atan2(y1, x1) / (2 * Math.PI);
            foreach (var (note, weight) in peaks) _all[(int)Math.Round(note - tuned, MidpointRounding.AwayFromZero) % 12] += weight;
        }

        /// <summary>As MIDI counts them: 60 is the C in the middle.</summary>
        private static double Note(double hz) => 69 + 12 * Math.Log2(hz / 440);

        public byte[]? Chroma()
        {
            var most = _all.Max();
            return most > 0 ? [.. _all.Select(x => (byte)Math.Round(x / most * 255, MidpointRounding.AwayFromZero))] : null;
        }

        /// <summary>The notes between two samples, together as long as 1.</summary>
        public double[] Between(int from, int to)
        {
            var sum = new double[12];
            int lo = Math.Min(_chords.Length - 1, from / NoteHop), hi = Math.Min(_chords.Length, Math.Max(lo + 1, to / NoteHop));
            for (var f = lo; f < hi; f++)
                for (var i = 0; i < 12; i++) sum[i] += _chords[f][i];
            var length = Math.Sqrt(sum.Sum(x => x * x)) + 1e-9;
            for (var i = 0; i < 12; i++) sum[i] /= length;
            return sum;
        }
    }

    /// <summary>A Fourier transform of a power of two of samples, in place.</summary>
    private sealed class Fourier
    {
        private readonly int _size;
        private readonly double[] _cos, _sin;
        private readonly int[] _order;

        public Fourier(int size)
        {
            _size = size;
            (_cos, _sin, _order) = (new double[size / 2], new double[size / 2], new int[size]);
            for (var i = 0; i < size / 2; i++) (_sin[i], _cos[i]) = Math.SinCos(-2 * Math.PI * i / size);
            for (int i = 1, j = 0; i < size; i++)
            {
                var bit = size >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                _order[i] = j;
            }
        }

        public static double[] Hann(int size)
        {
            var w = new double[size];
            for (var i = 0; i < size; i++) w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / size);
            return w;
        }

        public void Run(double[] re, double[] im)
        {
            for (var i = 0; i < _size; i++)
            {
                var j = _order[i];
                if (i >= j) continue;
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
            for (var half = 1; half < _size; half <<= 1)
            {
                var step = _size / (half * 2);
                for (var start = 0; start < _size; start += half * 2)
                    for (int k = 0, t = 0; k < half; k++, t += step)
                    {
                        int a = start + k, b = a + half;
                        double x = re[b] * _cos[t] - im[b] * _sin[t], y = re[b] * _sin[t] + im[b] * _cos[t];
                        (re[b], im[b]) = (re[a] - x, im[a] - y);
                        (re[a], im[a]) = (re[a] + x, im[a] + y);
                    }
            }
        }
    }
}
