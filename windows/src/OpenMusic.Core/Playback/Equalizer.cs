using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/OpenMusicCore/Playback/Equalizer.swift: the ten bands, the presets, the settings and their packed
// form, the filters. The render side is the app's (Services/EqualizerEffect.cs runs EqualizerProcessor in
// MediaPlayer's audio pipeline).

/// <summary>The equalizer's presets, with the iPhone's gains.</summary>
public enum EqualizerPreset
{
    Flat,
    BassBoost,
    BassReducer,
    TrebleBoost,
    TrebleReducer,
    Vocal,
    Loudness,
    Rock,
    Pop,
    Electronic,
    HipHop,
    Acoustic,
    Classical,
    Jazz,
    LateNight,
    SmallSpeakers,
}

public static class EqualizerPresets
{
    public static readonly EqualizerPreset[] All = Enum.GetValues<EqualizerPreset>();

    /// <summary>The iPhone's raw value (its settings and this app's).</summary>
    public static string RawValue(this EqualizerPreset preset) => preset switch
    {
        EqualizerPreset.Flat => "flat",
        EqualizerPreset.BassBoost => "bassBoost",
        EqualizerPreset.BassReducer => "bassReducer",
        EqualizerPreset.TrebleBoost => "trebleBoost",
        EqualizerPreset.TrebleReducer => "trebleReducer",
        EqualizerPreset.Vocal => "vocal",
        EqualizerPreset.Loudness => "loudness",
        EqualizerPreset.Rock => "rock",
        EqualizerPreset.Pop => "pop",
        EqualizerPreset.Electronic => "electronic",
        EqualizerPreset.HipHop => "hipHop",
        EqualizerPreset.Acoustic => "acoustic",
        EqualizerPreset.Classical => "classical",
        EqualizerPreset.Jazz => "jazz",
        EqualizerPreset.LateNight => "lateNight",
        _ => "smallSpeakers",
    };

    public static EqualizerPreset? Parse(string? raw) => raw is null ? null : All.Cast<EqualizerPreset?>().FirstOrDefault(p => p!.Value.RawValue() == raw);

    /// <summary>dB per band, <see cref="Equalizer.Frequencies"/> in order (a new array each time).</summary>
    public static double[] Gains(this EqualizerPreset preset) => preset switch
    {
        EqualizerPreset.Flat => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        EqualizerPreset.BassBoost => [6, 5.5, 4.5, 2.5, 1, 0, 0, 0, 0, 0],
        EqualizerPreset.BassReducer => [-6, -5.5, -4.5, -2.5, -1, 0, 0, 0, 0, 0],
        EqualizerPreset.TrebleBoost => [0, 0, 0, 0, 0, 1, 2.5, 4, 5, 6],
        EqualizerPreset.TrebleReducer => [0, 0, 0, 0, 0, -1, -2.5, -4, -5, -6],
        EqualizerPreset.Vocal => [-2, -2, -1, 0.5, 2, 3.5, 3.5, 2, 0.5, -1],
        EqualizerPreset.Loudness => [5, 4, 2, 0, -1, -1, 0, 1.5, 3.5, 4.5],
        EqualizerPreset.Rock => [4.5, 3.5, 2, 0.5, -1, -1, 0.5, 2, 3.5, 4],
        EqualizerPreset.Pop => [-1, 0, 1.5, 3, 3.5, 2.5, 1, 0, -0.5, -1],
        EqualizerPreset.Electronic => [5, 4.5, 2, 0, -1.5, 1, 0.5, 1.5, 4, 4.5],
        EqualizerPreset.HipHop => [5, 4.5, 2, 3, -1, -1, 1, -0.5, 2, 3],
        EqualizerPreset.Acoustic => [3.5, 3, 2.5, 1, 1.5, 1.5, 3, 3.5, 3, 2],
        EqualizerPreset.Classical => [4, 3, 2.5, 2, -1, -1, 0, 2, 3, 3.5],
        EqualizerPreset.Jazz => [3, 2, 1, 2, -1.5, -1.5, 0, 1, 2.5, 3],
        EqualizerPreset.LateNight => [-3, -2, 0, 1.5, 2, 2, 1.5, 0.5, -1, -2],
        _ => [-6, -4, 2, 4, 2.5, 1, 1, 2, 1, 0],
    };
}

/// <summary>The equalizer's fixed shape: ten bands from 32 Hz to 16 kHz, ±12 dB in half-dB steps.</summary>
public static class Equalizer
{
    public static readonly double[] Frequencies = [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    public const int BandCount = 10;
    public const double MinGain = -12, MaxGain = 12, Step = 0.5;

    /// <summary>A gain as a band takes it: in range, on a half-dB step (halves round away from zero, as Swift's
    /// <c>rounded()</c>); not a number is 0.</summary>
    public static double Clamp(double gain) =>
        double.IsNaN(gain) ? 0 : Math.Clamp(Math.Round(gain * 2, MidpointRounding.AwayFromZero) / 2, MinGain, MaxGain);

    /// <summary>The whole signal goes down by most of the highest boost first (0.7 of it), so boosts don't clip.</summary>
    public static double Preamp(IReadOnlyList<double> gains)
    {
        var highest = 0.0;
        foreach (var g in gains) highest = Math.Max(highest, g);
        return Math.Pow(10, -highest * 0.7 / 20);
    }

    /// <summary>The filter shape of a band: the lowest a low shelf, the highest a high shelf, the rest peaks.</summary>
    public static BiquadShape Shape(int band) => band == 0 ? BiquadShape.LowShelf : band == BandCount - 1 ? BiquadShape.HighShelf : BiquadShape.Peak;

    /// <summary>The band's label under its slider: "32", "1k", "16k".</summary>
    public static string Label(double hz) => hz >= 1000 ? $"{(int)(hz / 1000)}k" : $"{(int)hz}";

    /// <summary>
    /// The settings as one word for the audio thread (the iPhone's EQTap): ten gains in half-dB steps, 6 bits each,
    /// offset by 32, and the on bit (63).
    /// </summary>
    public static ulong Pack(bool on, IReadOnlyList<double> gains)
    {
        var bits = on ? 1UL << 63 : 0;
        for (var i = 0; i < Math.Min(BandCount, gains.Count); i++)
        {
            var step = (ulong)Math.Clamp((int)Math.Round(gains[i] * 2, MidpointRounding.AwayFromZero) + 32, 0, 63);
            bits |= step << (i * 6);
        }
        return bits;
    }

    public static bool IsOn(ulong bits) => (bits & (1UL << 63)) != 0;

    public static double Gain(ulong bits, int band) => ((int)((bits >> (band * 6)) & 63) - 32) / 2.0;

    /// <summary>The packed word of a flat, switched-on equalizer: every band at 0 dB.</summary>
    public static readonly ulong FlatOn = Pack(true, new double[BandCount]);
}

/// <summary>
/// The equalizer as this PC keeps it (in settings.json under "equalizer"): on or off, the ten gains, and the preset
/// they came from (its raw value; null once a band moves by hand: "Custom").
/// </summary>
public sealed class EqualizerSettings
{
    [JsonPropertyName("on")] public bool IsOn { get; set; }
    [JsonPropertyName("gains")] public double[] Gains { get; set; } = EqualizerPreset.Flat.Gains();
    [JsonPropertyName("preset")] public string? Preset { get; set; } = EqualizerPreset.Flat.RawValue();

    [JsonIgnore] public EqualizerPreset? CurrentPreset => EqualizerPresets.Parse(Preset);

    /// <summary>A preset picked by the listener: it's meant to be heard, so the equalizer goes on with it (where this
    /// device has one). Reset uses <see cref="Apply"/>, which leaves the switch alone.</summary>
    public void Pick(EqualizerPreset preset, bool available = true)
    {
        Apply(preset);
        if (available) IsOn = true;
    }

    public void Apply(EqualizerPreset preset)
    {
        Gains = preset.Gains();
        Preset = preset.RawValue();
    }

    /// <summary>Moves one band (clamped, on a half-dB step); the preset is the one these gains now match, if any.</summary>
    public void Set(int band, double gain)
    {
        if (band < 0 || band >= Equalizer.BandCount) return;
        Normalize();
        Gains[band] = Equalizer.Clamp(gain);
        Preset = Matching(Gains)?.RawValue();
    }

    /// <summary>Makes what was read from disk usable: ten gains in range and on half-dB steps (else flat), and a known
    /// preset or none.</summary>
    public EqualizerSettings Normalize()
    {
        if (Gains is not { Length: Equalizer.BandCount })
        {
            Gains = EqualizerPreset.Flat.Gains();
            Preset = EqualizerPreset.Flat.RawValue();
        }
        for (var i = 0; i < Gains.Length; i++) Gains[i] = Equalizer.Clamp(Gains[i]);
        if (Preset is not null && EqualizerPresets.Parse(Preset) is null) Preset = Matching(Gains)?.RawValue();
        return this;
    }

    public ulong Pack() => Equalizer.Pack(IsOn, Gains);

    public static EqualizerPreset? Matching(IReadOnlyList<double> gains) =>
        EqualizerPresets.All.Cast<EqualizerPreset?>().FirstOrDefault(p => p!.Value.Gains().SequenceEqual(gains));
}

public enum BiquadShape { Peak, LowShelf, HighShelf }

/// <summary>
/// One second-order filter (transposed direct form II), with the RBJ cookbook's peaking and shelving shapes (shelves
/// with slope 1), as the iPhone's <c>Biquad</c>.
/// </summary>
public partial struct Biquad
{
    public double B0, B1, B2, A1, A2;
    public double Z1, Z2;

    public static Biquad Identity => new() { B0 = 1 };

    /// <summary>The filter for a band; a gain under 0.01 dB is the identity.</summary>
    public static Biquad Make(BiquadShape shape, double frequency, double gain, double sampleRate, double q = 1.1)
    {
        if (Math.Abs(gain) < 0.01) return Identity;
        var a = Math.Pow(10, gain / 40);
        var w0 = 2 * Math.PI * Math.Min(frequency, sampleRate * 0.45) / sampleRate;
        var (cw, sw) = (Math.Cos(w0), Math.Sin(w0));
        double b0, b1, b2, a0, a1, a2;
        switch (shape)
        {
            case BiquadShape.Peak:
                var alpha = sw / (2 * q);
                (b0, b1, b2) = (1 + alpha * a, -2 * cw, 1 - alpha * a);
                (a0, a1, a2) = (1 + alpha / a, -2 * cw, 1 - alpha / a);
                break;
            case BiquadShape.LowShelf:
            {
                var beta = 2 * Math.Sqrt(a) * (sw / 2 * Math.Sqrt(2));
                (b0, b1, b2) = (a * ((a + 1) - (a - 1) * cw + beta), 2 * a * ((a - 1) - (a + 1) * cw), a * ((a + 1) - (a - 1) * cw - beta));
                (a0, a1, a2) = ((a + 1) + (a - 1) * cw + beta, -2 * ((a - 1) + (a + 1) * cw), (a + 1) + (a - 1) * cw - beta);
                break;
            }
            default:
            {
                var beta = 2 * Math.Sqrt(a) * (sw / 2 * Math.Sqrt(2));
                (b0, b1, b2) = (a * ((a + 1) + (a - 1) * cw + beta), -2 * a * ((a - 1) + (a + 1) * cw), a * ((a + 1) + (a - 1) * cw - beta));
                (a0, a1, a2) = ((a + 1) - (a - 1) * cw + beta, 2 * ((a - 1) - (a + 1) * cw), (a + 1) - (a - 1) * cw - beta);
                break;
            }
        }
        return new Biquad { B0 = b0 / a0, B1 = b1 / a0, B2 = b2 / a0, A1 = a1 / a0, A2 = a2 / a0 };
    }

    /// <summary>New coefficients, the state kept (a change without a click).</summary>
    public void Retune(BiquadShape shape, double frequency, double gain, double sampleRate)
    {
        var (z1, z2) = (Z1, Z2);
        this = Make(shape, frequency, gain, sampleRate);
        (Z1, Z2) = (z1, z2);
    }

    public double Run(double x)
    {
        var y = B0 * x + Z1;
        Z1 = B1 * x - A1 * y + Z2;
        Z2 = B2 * x - A2 * y;
        return y;
    }

    /// <summary>Snaps a dying state to zero (denormals are slow).</summary>
    public void Flush()
    {
        if (Math.Abs(Z1) < 1e-20) Z1 = 0;
        if (Math.Abs(Z2) < 1e-20) Z2 = 0;
    }

    /// <summary>The gain in dB at <paramref name="frequency"/>: |H(e^jw)|.</summary>
    public readonly double ResponseDb(double frequency, double sampleRate)
    {
        var w = 2 * Math.PI * frequency / sampleRate;
        var (c1, s1, c2, s2) = (Math.Cos(w), Math.Sin(w), Math.Cos(2 * w), Math.Sin(2 * w));
        var (nr, ni) = (B0 + B1 * c1 + B2 * c2, -(B1 * s1 + B2 * s2));
        var (dr, di) = (1 + A1 * c1 + A2 * c2, -(A1 * s1 + A2 * s2));
        return 10 * Math.Log10((nr * nr + ni * ni) / (dr * dr + di * di));
    }
}

/// <summary>
/// The equalizer for one audio stream (interleaved float samples, any number of channels): ten filters a channel.
/// Each block picks up the settings word (<see cref="Equalizer.Pack"/>). Changes glide instead of jumping: each band
/// moves at most <see cref="GlideDbPerChunk"/> every <see cref="Chunk"/> frames (12 dB in about 30 ms), the preamp
/// follows sample by sample, and switching on or off crossfades between the dry and the equalized signal over
/// <see cref="FadeSeconds"/>. Off (once the fade is done), or on and flat, a block is left untouched: bit for bit what
/// came in.
/// </summary>
public sealed class EqualizerProcessor
{
    public const int Chunk = 32;
    public const double GlideDbPerChunk = 0.25;
    public const double FadeSeconds = 0.02;

    private readonly Biquad[] _filters;
    private readonly double[] _gains = new double[Equalizer.BandCount];
    private double _preamp = 1;
    /// <summary>0 = dry (bypassed), 1 = fully equalized.</summary>
    private double _wet;
    private readonly double _fadeStep;

    public double SampleRate { get; }
    public int Channels { get; }

    public EqualizerProcessor(double sampleRate, int channels)
    {
        SampleRate = sampleRate > 0 ? sampleRate : 44100;
        Channels = Math.Max(1, channels);
        _filters = new Biquad[Channels * Equalizer.BandCount];
        Array.Fill(_filters, Biquad.Identity);
        _fadeStep = Chunk / (FadeSeconds * SampleRate);
    }

    /// <summary>Whether a block with these settings would change anything (false: leave the audio as it is). Off, once
    /// faded out, nothing does; on and flat, once the bands got there, neither.</summary>
    public bool WouldProcess(ulong bits) => Equalizer.IsOn(bits) ? !(IsFlat(bits) && IsSettledFlat()) : _wet > 0;

    private static bool IsFlat(ulong bits) => (bits & ~(1UL << 63)) == (Equalizer.FlatOn & ~(1UL << 63));

    private bool IsSettledFlat()
    {
        foreach (var g in _gains) if (g != 0) return false;
        return true;
    }

    /// <summary>Equalizes <paramref name="samples"/> (interleaved, <see cref="Channels"/> a frame) in place. Returns false
    /// when it left them untouched.</summary>
    public bool Process(Span<float> samples, ulong bits)
    {
        if (!WouldProcess(bits)) return false;
        var on = Equalizer.IsOn(bits);
        // Switching on: start at the target gains with fresh filters; the fade from the dry signal hides their start.
        if (_wet == 0) Settle(bits);
        var channels = Channels;
        var frames = samples.Length / channels;
        for (var start = 0; start < frames; start += Chunk)
        {
            var count = Math.Min(Chunk, frames - start);
            var fromPreamp = _preamp;
            var fromWet = _wet;
            Glide(bits);
            _wet = on ? Math.Min(1, _wet + _fadeStep) : Math.Max(0, _wet - _fadeStep);
            Run(samples.Slice(start * channels, count * channels), count, fromPreamp, _preamp, fromWet, _wet);
        }
        for (var i = 0; i < _filters.Length; i++) _filters[i].Flush();
        return true;
    }

    /// <summary>Forgets the filters' memory (a seek: the next samples don't follow the last ones).</summary>
    public void Reset()
    {
        for (var i = 0; i < _filters.Length; i++) (_filters[i].Z1, _filters[i].Z2) = (0, 0);
    }

    /// <summary>The band gains the filters are at now (for tests).</summary>
    public IReadOnlyList<double> CurrentGains => _gains;

    private void Settle(ulong bits)
    {
        for (var band = 0; band < Equalizer.BandCount; band++) _gains[band] = Equalizer.Gain(bits, band);
        for (var c = 0; c < Channels; c++)
            for (var band = 0; band < Equalizer.BandCount; band++)
                _filters[c * Equalizer.BandCount + band] = Biquad.Make(Equalizer.Shape(band), Equalizer.Frequencies[band], _gains[band], SampleRate);
        _preamp = Equalizer.Preamp(_gains);
    }

    /// <summary>Moves each band a step toward its target and retunes the ones that moved.</summary>
    private void Glide(ulong bits)
    {
        var moved = false;
        for (var band = 0; band < Equalizer.BandCount; band++)
        {
            var target = Equalizer.Gain(bits, band);
            var current = _gains[band];
            if (current == target) continue;
            var next = Math.Abs(target - current) <= GlideDbPerChunk ? target : current + Math.Sign(target - current) * GlideDbPerChunk;
            _gains[band] = next;
            moved = true;
            for (var c = 0; c < Channels; c++)
                _filters[c * Equalizer.BandCount + band].Retune(Equalizer.Shape(band), Equalizer.Frequencies[band], next, SampleRate);
        }
        if (moved) _preamp = Equalizer.Preamp(_gains);
    }

    private void Run(Span<float> block, int frames, double fromPreamp, double toPreamp, double fromWet, double toWet)
    {
        var channels = Channels;
        var filters = _filters.AsSpan();
        for (var f = 0; f < frames; f++)
        {
            var t = (f + 1) / (double)frames;
            var preamp = fromPreamp + (toPreamp - fromPreamp) * t;
            var wet = fromWet + (toWet - fromWet) * t;
            for (var c = 0; c < channels; c++)
            {
                ref var sample = ref block[f * channels + c];
                double x = sample;
                var y = x * preamp;
                var bank = filters.Slice(c * Equalizer.BandCount, Equalizer.BandCount);
                for (var band = 0; band < bank.Length; band++) y = bank[band].Run(y);
                sample = (float)(wet >= 1 ? y : x + (y - x) * wet);
            }
        }
    }
}
