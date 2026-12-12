namespace OpenMusic.Core;

/// <summary>
/// Karaoke's experimental "Reduce Vocals" (iOS <c>VocalReduction</c>, VocalFilter.swift): lowers what sits in the middle
/// of the stereo picture between about 200 Hz and 6 kHz, where lead vocals live, and keeps the bass, the highs and
/// everything panned to the sides. The amount is one shared word the audio threads read (<see cref="Amount"/>); the app's
/// audio effect runs a <see cref="VocalReductionProcessor"/> per stream.
/// </summary>
public static class VocalReduction
{
    private static int _bits;

    /// <summary>0...1; 0 is off (the processors step aside once their gain is back at 1).</summary>
    public static float Amount
    {
        get => BitConverter.Int32BitsToSingle(Volatile.Read(ref _bits));
        set
        {
            var clamped = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
            if (clamped == Amount) return;
            Volatile.Write(ref _bits, BitConverter.SingleToInt32Bits(clamped));
            Changed?.Invoke();
        }
    }

    /// <summary>The amount moved (raised on the thread that set it).</summary>
    public static event Action? Changed;
}

/// <summary>
/// The crossover's nine biquads (Swift <c>VocalCrossover</c>): Linkwitz-Riley crossovers (two Butterworth biquads each)
/// at 200 Hz and 6 kHz split the mid signal into low, mid and high; the low band passes the 6 kHz allpass, so the three
/// sum to an allpass (flat).
/// </summary>
public sealed class VocalCrossover
{
    public const double LowEdge = 200;
    public const double HighEdge = 6000;

    private Biquad _low1, _low2, _lowAllPass, _rest1, _rest2, _mid1, _mid2, _high1, _high2;

    public VocalCrossover(double sampleRate)
    {
        _low1 = _low2 = Biquad.Pass(PassKind.LowPass, LowEdge, sampleRate);
        _lowAllPass = Biquad.Pass(PassKind.AllPass, HighEdge, sampleRate);
        _rest1 = _rest2 = Biquad.Pass(PassKind.HighPass, LowEdge, sampleRate);
        _mid1 = _mid2 = Biquad.Pass(PassKind.LowPass, HighEdge, sampleRate);
        _high1 = _high2 = Biquad.Pass(PassKind.HighPass, HighEdge, sampleRate);
    }

    /// <summary>M' for one sample of M, with the mid band at <paramref name="gain"/>.</summary>
    public double Run(double m, double gain)
    {
        var low = _lowAllPass.Run(_low2.Run(_low1.Run(m)));
        var rest = _rest2.Run(_rest1.Run(m));
        var mid = _mid2.Run(_mid1.Run(rest));
        var high = _high2.Run(_high1.Run(rest));
        return low + gain * mid + high;
    }

    public void Flush()
    {
        _low1.Flush(); _low2.Flush(); _lowAllPass.Flush(); _rest1.Flush(); _rest2.Flush();
        _mid1.Flush(); _mid2.Flush(); _high1.Flush(); _high2.Flush();
    }

    public void Reset()
    {
        _low1.Z1 = _low1.Z2 = _low2.Z1 = _low2.Z2 = _lowAllPass.Z1 = _lowAllPass.Z2 = 0;
        _rest1.Z1 = _rest1.Z2 = _rest2.Z1 = _rest2.Z2 = 0;
        _mid1.Z1 = _mid1.Z2 = _mid2.Z1 = _mid2.Z2 = 0;
        _high1.Z1 = _high1.Z2 = _high2.Z1 = _high2.Z2 = 0;
    }
}

/// <summary>
/// One stereo stream's vocal filter (Swift <c>VocalTapState</c>): M = (L+R)/2, S = (L−R)/2, M' = low + g·mid + high with
/// g = (1 − amount)², L' = M' + S, R' = M' − S, then a soft knee at 0.9 so the allpass's peaks of a loud master don't clip.
/// The gain moves in a straight line across a block (no zipper noise while the slider moves). Interleaved float samples;
/// anything but two channels passes through.
/// </summary>
public sealed class VocalReductionProcessor
{
    private readonly VocalCrossover _crossover;
    private double _gain = 1;

    public int Channels { get; }

    public VocalReductionProcessor(double sampleRate, int channels)
    {
        Channels = channels;
        _crossover = new VocalCrossover(sampleRate > 0 ? sampleRate : 44100);
    }

    /// <summary>The mid band's gain for an amount: (1 − amount)², so the slider's middle is already clearly quieter.</summary>
    public static double Gain(double amount)
    {
        var keep = 1 - Math.Clamp(amount, 0, 1);
        return keep * keep;
    }

    /// <summary>Whether a block would be changed at this amount (false: leave it alone, bit for bit).</summary>
    public bool WouldProcess(float amount) => Channels == 2 && (Gain(amount) < 0.9999 || _gain < 0.9999);

    /// <summary>Filters <paramref name="samples"/> (interleaved stereo) in place; false when it left them untouched.</summary>
    public bool Process(Span<float> samples, float amount)
    {
        if (!WouldProcess(amount)) return false;
        var frames = samples.Length / 2;
        if (frames == 0) return false;
        var target = Gain(amount);
        var start = _gain;
        var step = (target - start) / frames;
        var x = _crossover;
        for (var i = 0; i < frames; i++)
        {
            double l = samples[2 * i], r = samples[2 * i + 1];
            var mid = x.Run((l + r) * 0.5, start + step * (i + 1));
            var side = (l - r) * 0.5;
            samples[2 * i] = Limit((float)(mid + side));
            samples[2 * i + 1] = Limit((float)(mid - side));
        }
        x.Flush();
        _gain = target;
        return true;
    }

    /// <summary>A seek: the next samples don't follow the last ones.</summary>
    public void Reset() => _crossover.Reset();

    /// <summary>Untouched below 0.9; above, a tanh curve toward 1.</summary>
    public static float Limit(float v)
    {
        var a = Math.Abs(v);
        if (a <= 0.9f) return v;
        return (v < 0 ? -1 : 1) * (0.9f + 0.1f * MathF.Tanh((a - 0.9f) / 0.1f));
    }
}
