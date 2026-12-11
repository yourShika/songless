using System.Text.Json;

namespace OpenMusic.Core.Tests;

/// <summary>The equalizer: the iPhone's presets and steps, the settings' form on disk, the filters' shapes, and the
/// processor (bypass bit for bit, measured gains at 44.1 and 48 kHz, stereo, no clicks).</summary>
public class EqualizerTests
{
    // MARK: Presets and settings

    [Fact]
    public void PresetsAreTheIPhones()
    {
        Assert.Equal(16, EqualizerPresets.All.Length);
        string[] raw = ["flat", "bassBoost", "bassReducer", "trebleBoost", "trebleReducer", "vocal", "loudness", "rock", "pop",
            "electronic", "hipHop", "acoustic", "classical", "jazz", "lateNight", "smallSpeakers"];
        Assert.Equal(raw, EqualizerPresets.All.Select(p => p.RawValue()));
        foreach (var preset in EqualizerPresets.All)
        {
            Assert.Equal(preset, EqualizerPresets.Parse(preset.RawValue()));
            Assert.Equal(Equalizer.BandCount, preset.Gains().Length);
            Assert.All(preset.Gains(), g => Assert.Equal(g, Equalizer.Clamp(g)));
        }
        Assert.Null(EqualizerPresets.Parse("loud"));
        Assert.Null(EqualizerPresets.Parse(null));
        Assert.Equal([5, 4.5, 2, 3, -1, -1, 1, -0.5, 2, 3], EqualizerPreset.HipHop.Gains());
        Assert.Equal([-6, -4, 2, 4, 2.5, 1, 1, 2, 1, 0], EqualizerPreset.SmallSpeakers.Gains());
        Assert.Equal([-2, -2, -1, 0.5, 2, 3.5, 3.5, 2, 0.5, -1], EqualizerPreset.Vocal.Gains());
        Assert.Equal([32.0, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000], Equalizer.Frequencies);
        Assert.Equal(["32", "64", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"], Equalizer.Frequencies.Select(Equalizer.Label));
    }

    [Theory]
    [InlineData(3.26, 3.5)]
    [InlineData(3.24, 3.0)]
    [InlineData(0.25, 0.5)]
    [InlineData(-0.25, -0.5)]
    [InlineData(-0.2, 0)]
    [InlineData(12.4, 12)]
    [InlineData(40, 12)]
    [InlineData(-13, -12)]
    [InlineData(double.NaN, 0)]
    public void GainsStayInRangeOnHalfDbSteps(double gain, double expected) => Assert.Equal(expected, Equalizer.Clamp(gain));

    [Fact]
    public void MovingABandLeavesThePresetUnlessTheGainsStillMatchOne()
    {
        var eq = new EqualizerSettings();
        Assert.Equal(EqualizerPreset.Flat, eq.CurrentPreset);
        Assert.False(eq.IsOn);
        eq.Set(0, 6.2);
        Assert.Equal(6, eq.Gains[0]);
        Assert.Null(eq.CurrentPreset);
        Assert.Null(eq.Preset);

        eq.Apply(EqualizerPreset.BassBoost);
        Assert.Equal(EqualizerPreset.BassBoost, eq.CurrentPreset);
        eq.Set(1, 5.6); // 5.5 after rounding: still Bass Booster
        Assert.Equal(EqualizerPreset.BassBoost, eq.CurrentPreset);
        eq.Set(9, 0.5);
        Assert.Null(eq.CurrentPreset);
        eq.Set(9, 0);
        Assert.Equal(EqualizerPreset.BassBoost, eq.CurrentPreset);
        eq.Set(10, 3);
        eq.Set(-1, 3);
        Assert.Equal(EqualizerPreset.BassBoost.Gains(), eq.Gains);

        // A preset's gains are a copy: moving a band doesn't change the preset.
        eq.Set(0, -12);
        Assert.Equal(6, EqualizerPreset.BassBoost.Gains()[0]);
    }

    [Fact]
    public void SettingsRoundTripThroughJson()
    {
        var eq = new EqualizerSettings { IsOn = true };
        eq.Apply(EqualizerPreset.Jazz);
        eq.Set(4, -3.5);
        var json = JsonSerializer.Serialize(eq);
        Assert.Contains("\"on\":true", json);
        Assert.Contains("\"gains\":[3,2,1,2,-3.5,-1.5,0,1,2.5,3]", json);
        Assert.Contains("\"preset\":null", json);
        var back = JsonSerializer.Deserialize<EqualizerSettings>(json)!.Normalize();
        Assert.True(back.IsOn);
        Assert.Equal(eq.Gains, back.Gains);
        Assert.Null(back.CurrentPreset);

        var rock = new EqualizerSettings();
        rock.Apply(EqualizerPreset.Rock);
        var rockBack = JsonSerializer.Deserialize<EqualizerSettings>(JsonSerializer.Serialize(rock))!.Normalize();
        Assert.Equal(EqualizerPreset.Rock, rockBack.CurrentPreset);
        Assert.False(rockBack.IsOn);
    }

    [Fact]
    public void WhatIsReadFromDiskIsMadeUsable()
    {
        var short_ = JsonSerializer.Deserialize<EqualizerSettings>("""{"on":true,"gains":[1,2,3],"preset":"rock"}""")!.Normalize();
        Assert.Equal(EqualizerPreset.Flat.Gains(), short_.Gains);
        Assert.Equal(EqualizerPreset.Flat, short_.CurrentPreset);
        Assert.True(short_.IsOn);

        var wild = JsonSerializer.Deserialize<EqualizerSettings>("""{"gains":[30,-30,0.3,0,0,0,0,0,0,0],"preset":"nonsense"}""")!.Normalize();
        Assert.Equal([12, -12, 0.5, 0, 0, 0, 0, 0, 0, 0], wild.Gains);
        Assert.Null(wild.Preset);

        var presetByGains = JsonSerializer.Deserialize<EqualizerSettings>("""{"gains":[3,2,1,2,-1.5,-1.5,0,1,2.5,3],"preset":"gone"}""")!.Normalize();
        Assert.Equal(EqualizerPreset.Jazz, presetByGains.CurrentPreset);

        var empty = JsonSerializer.Deserialize<EqualizerSettings>("{}")!.Normalize();
        Assert.False(empty.IsOn);
        Assert.Equal(EqualizerPreset.Flat, empty.CurrentPreset);
    }

    [Fact]
    public void PackedWordCarriesEveryPresetAndTheSwitch()
    {
        foreach (var preset in EqualizerPresets.All)
        {
            foreach (var on in new[] { false, true })
            {
                var bits = Equalizer.Pack(on, preset.Gains());
                Assert.Equal(on, Equalizer.IsOn(bits));
                Assert.Equal(preset.Gains(), Enumerable.Range(0, Equalizer.BandCount).Select(b => Equalizer.Gain(bits, b)));
            }
        }
        var extremes = Equalizer.Pack(true, [-12, 12, -0.5, 0.5, 0, 0, 0, 0, 0, 0]);
        Assert.Equal(-12, Equalizer.Gain(extremes, 0));
        Assert.Equal(12, Equalizer.Gain(extremes, 1));
        Assert.Equal(-0.5, Equalizer.Gain(extremes, 2));
        Assert.Equal(Equalizer.FlatOn, new EqualizerSettings { IsOn = true }.Pack());
    }

    [Fact]
    public void PreampTakesDownMostOfTheHighestBoost()
    {
        Assert.Equal(1, Equalizer.Preamp(EqualizerPreset.Flat.Gains()));
        Assert.Equal(1, Equalizer.Preamp(EqualizerPreset.BassReducer.Gains()));
        Assert.Equal(Math.Pow(10, -6 * 0.7 / 20), Equalizer.Preamp(EqualizerPreset.BassBoost.Gains()), 12);
        Assert.Equal(-8.4, 20 * Math.Log10(Equalizer.Preamp([0, 0, 0, 0, 12, 0, 0, 0, 0, -12])), 9);
    }

    // MARK: Filters

    [Fact]
    public void ZeroGainIsTheIdentity()
    {
        var f = Biquad.Make(BiquadShape.Peak, 1000, 0.004, 48000);
        Assert.Equal((1.0, 0.0, 0.0, 0.0, 0.0), (f.B0, f.B1, f.B2, f.A1, f.A2));
        Assert.Equal(0.123, f.Run(0.123));
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void EachBandHasItsGainWhereItShould(double rate)
    {
        foreach (var gain in new[] { -12.0, -3.5, 6, 12 })
        {
            for (var band = 1; band < Equalizer.BandCount - 1; band++)
            {
                var f = Biquad.Make(BiquadShape.Peak, Equalizer.Frequencies[band], gain, rate);
                Assert.Equal(gain, f.ResponseDb(Equalizer.Frequencies[band], rate), 6);
                Assert.True(Math.Abs(f.ResponseDb(Equalizer.Frequencies[band] / 8, rate)) < Math.Abs(gain) * 0.1, "a peak stays near its band");
            }
            var low = Biquad.Make(BiquadShape.LowShelf, 32, gain, rate);
            Assert.Equal(gain, low.ResponseDb(1, rate), 0.05);
            Assert.Equal(gain / 2, low.ResponseDb(32, rate), 0.01);
            Assert.Equal(0, low.ResponseDb(1000, rate), 0.05);
            var high = Biquad.Make(BiquadShape.HighShelf, 16000, gain, rate);
            Assert.Equal(gain, high.ResponseDb(rate / 2, rate), 6);
            Assert.Equal(0, high.ResponseDb(1000, rate), 0.05);
        }
        Assert.Equal(BiquadShape.LowShelf, Equalizer.Shape(0));
        Assert.Equal(BiquadShape.Peak, Equalizer.Shape(5));
        Assert.Equal(BiquadShape.HighShelf, Equalizer.Shape(9));
    }

    [Fact]
    public void BandsAboveTheRateMoveDownInsteadOfFolding()
    {
        // 16 kHz at 22.05 kHz is above Nyquist: the shelf sits at 0.45 of the rate instead.
        var f = Biquad.Make(BiquadShape.HighShelf, 16000, 6, 22050);
        Assert.Equal(6, f.ResponseDb(11025, 22050), 6);
        Assert.Equal(3, f.ResponseDb(22050 * 0.45, 22050), 0.01);
    }

    [Fact]
    public void RetuningKeepsTheState()
    {
        var f = Biquad.Make(BiquadShape.Peak, 1000, 6, 48000);
        for (var i = 0; i < 10; i++) f.Run(Math.Sin(i));
        var (z1, z2) = (f.Z1, f.Z2);
        f.Retune(BiquadShape.Peak, 1000, 6.5, 48000);
        Assert.Equal((z1, z2), (f.Z1, f.Z2));
        Assert.Equal(Biquad.Make(BiquadShape.Peak, 1000, 6.5, 48000).B0, f.B0);
    }

    // MARK: Processor

    [Fact]
    public void OffIsUntouchedBitForBit()
    {
        var eq = new EqualizerProcessor(48000, 2);
        var samples = Noise(4800 * 2, 1);
        var copy = samples.ToArray();
        Assert.False(eq.Process(samples, Equalizer.Pack(false, EqualizerPreset.Rock.Gains())));
        Assert.Equal(copy, samples);
        Assert.False(eq.WouldProcess(Equalizer.Pack(false, EqualizerPreset.Rock.Gains())));
        // On and flat changes nothing either.
        Assert.False(eq.Process(samples, Equalizer.FlatOn));
        Assert.Equal(copy, samples);
    }

    [Fact]
    public void SwitchedOffItFadesOutThenLeavesTheAudioAlone()
    {
        var eq = new EqualizerProcessor(48000, 2);
        var bits = Equalizer.Pack(true, EqualizerPreset.Rock.Gains());
        Assert.True(eq.Process(Sine(1000, 48000, 0.5, 4800, 2), bits));
        var off = bits & ~(1UL << 63);
        Assert.True(eq.WouldProcess(off)); // still fading out
        Assert.True(eq.Process(Sine(1000, 48000, 0.5, 4800, 2), off)); // 100 ms: the 20 ms fade ends
        var samples = Noise(960 * 2, 7);
        var copy = samples.ToArray();
        Assert.False(eq.Process(samples, off));
        Assert.Equal(copy, samples);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void OneKilohertzUpSixIsSixMinusThePreamp(double rate)
    {
        var gains = new double[Equalizer.BandCount];
        gains[5] = 6;
        var bits = Equalizer.Pack(true, gains);
        // +6 dB at 1 kHz, all of it but 0.7 × 6 taken down first: +1.8 dB.
        Assert.Equal(6 - 4.2, MeasureDb(rate, 1000, bits), 0.05);
        // 100 Hz is far from the 1 kHz band: only the preamp, -4.2 dB (and a little of the peak's skirt).
        Assert.Equal(-4.2, MeasureDb(rate, 100, bits), 0.15);
    }

    [Theory]
    [InlineData(EqualizerPreset.BassBoost, 32, 44100)]
    [InlineData(EqualizerPreset.BassBoost, 1000, 48000)]
    [InlineData(EqualizerPreset.TrebleBoost, 8000, 48000)]
    [InlineData(EqualizerPreset.Vocal, 1500, 44100)]
    [InlineData(EqualizerPreset.SmallSpeakers, 40, 48000)]
    [InlineData(EqualizerPreset.Rock, 16000, 44100)]
    public void MeasuredGainIsTheFiltersResponsePlusThePreamp(EqualizerPreset preset, double hz, double rate)
    {
        var gains = preset.Gains();
        var expected = 20 * Math.Log10(Equalizer.Preamp(gains));
        for (var band = 0; band < Equalizer.BandCount; band++)
            expected += Biquad.Make(Equalizer.Shape(band), Equalizer.Frequencies[band], gains[band], rate).ResponseDb(hz, rate);
        Assert.Equal(expected, MeasureDb(rate, hz, Equalizer.Pack(true, gains)), 0.05);
    }

    [Fact]
    public void ChannelsAreEqualizedEachOnItsOwn()
    {
        var gains = new double[Equalizer.BandCount];
        gains[5] = 12; // 1 kHz up 12 dB
        var bits = Equalizer.Pack(true, gains);
        var eq = new EqualizerProcessor(48000, 2);
        var left = Sine(1000, 48000, 0.25, 48000, 1);
        var samples = new float[left.Length * 2];
        for (var i = 0; i < left.Length; i++) samples[2 * i] = left[i]; // right: silence
        eq.Process(samples, bits);
        var l = Enumerable.Range(0, left.Length).Select(i => samples[2 * i]).Skip(24000).ToArray();
        var r = Enumerable.Range(0, left.Length).Select(i => samples[2 * i + 1]).ToArray();
        Assert.All(r, s => Assert.Equal(0f, s));
        Assert.Equal(12 - 8.4, 20 * Math.Log10(Rms(l) / Rms(left.Skip(24000).ToArray())), 0.05);
    }

    [Fact]
    public void ChangesGlideWithoutClicks()
    {
        const double rate = 48000;
        var eq = new EqualizerProcessor(rate, 1);
        var tone = Sine(1000, rate, 0.5, (int)rate * 2, 1);
        // The steepest a 1 kHz sine can move per sample at full level (0.5 up 12 dB minus the preamp): anything
        // much steeper is a click.
        var limit = 0.5 * Math.Pow(10, (12 - 8.4) / 20) * 2 * Math.PI * 1000 / rate * 1.15;
        var schedule = new (int At, ulong Bits)[]
        {
            (0, Equalizer.FlatOn),
            (4800, Equalizer.Pack(true, [0, 0, 0, 0, 0, 12, 0, 0, 0, 0])), // a jump of 12 dB at once
            (24000, Equalizer.Pack(false, [0, 0, 0, 0, 0, 12, 0, 0, 0, 0])), // switched off
            (36000, Equalizer.Pack(true, EqualizerPreset.TrebleReducer.Gains())), // on again, another preset
            (60000, Equalizer.Pack(true, [0, 0, 0, 0, 0, -12, 0, 0, 0, 0])),
        };
        var output = tone.ToArray();
        var block = 441; // MediaPlayer hands over about 10 ms at a time
        for (var start = 0; start < output.Length; start += block)
        {
            var bits = schedule.Last(s => s.At <= start).Bits;
            eq.Process(output.AsSpan(start, Math.Min(block, output.Length - start)), bits);
        }
        var steepest = 0.0;
        for (var i = 1; i < output.Length; i++) steepest = Math.Max(steepest, Math.Abs(output[i] - output[i - 1]));
        Assert.True(steepest < limit, $"steepest step {steepest:F4}, limit {limit:F4}");
        Assert.Equal(-12, eq.CurrentGains[5]); // the last change arrived
    }

    [Fact]
    public void GainsGlideToTheirTargetQuickly()
    {
        var eq = new EqualizerProcessor(48000, 2);
        eq.Process(new float[64], Equalizer.FlatOn); // on and flat: nothing to do
        var bits = Equalizer.Pack(true, EqualizerPreset.Classical.Gains());
        eq.Process(new float[2 * 16], bits); // switching on: straight to the target
        Assert.Equal(EqualizerPreset.Classical.Gains(), eq.CurrentGains);
        var next = Equalizer.Pack(true, EqualizerPreset.BassReducer.Gains());
        eq.Process(new float[2 * EqualizerProcessor.Chunk], next);
        Assert.Equal(4 - EqualizerProcessor.GlideDbPerChunk, eq.CurrentGains[0]);
        eq.Process(new float[2 * 48000 / 20], next); // 50 ms
        Assert.Equal(EqualizerPreset.BassReducer.Gains(), eq.CurrentGains);
    }

    [Theory]
    [InlineData(8000)]
    [InlineData(22050)]
    [InlineData(96000)]
    [InlineData(192000)]
    public void StaysStableAtAnyRate(double rate)
    {
        var eq = new EqualizerProcessor(rate, 6);
        var samples = Noise((int)rate / 10 * 6, 3);
        foreach (var preset in EqualizerPresets.All)
        {
            eq.Process(samples, Equalizer.Pack(true, preset.Gains()));
            Assert.All(samples, s => Assert.True(float.IsFinite(s) && Math.Abs(s) < 8));
        }
        eq.Reset();
    }

    // MARK: Helpers

    private static double MeasureDb(double rate, double hz, ulong bits)
    {
        var eq = new EqualizerProcessor(rate, 2);
        var input = Sine(hz, rate, 0.25, (int)rate, 2);
        var output = input.ToArray();
        for (var start = 0; start < output.Length; start += 882)
            eq.Process(output.AsSpan(start, Math.Min(882, output.Length - start)), bits);
        // The second half: the filters have settled.
        var half = output.Length / 2;
        return 20 * Math.Log10(Rms(output[half..]) / Rms(input[half..]));
    }

    private static float[] Sine(double hz, double rate, double amplitude, int frames, int channels)
    {
        var samples = new float[frames * channels];
        for (var i = 0; i < frames; i++)
            for (var c = 0; c < channels; c++) samples[i * channels + c] = (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / rate));
        return samples;
    }

    private static float[] Noise(int count, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, count).Select(_ => (float)(random.NextDouble() - 0.5)).ToArray();
    }

    private static double Rms(float[] samples) => Math.Sqrt(samples.Sum(s => (double)s * s) / samples.Length);
}
