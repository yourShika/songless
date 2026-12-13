namespace OpenMusic.Core.Tests;

/// <summary>The values are the standard's own (EBU Tech 3341): a 1 kHz tone at −23 dBFS on both speakers is −23 LUFS.</summary>
public class LoudnessMeterTests
{
    private static float[] Tone(double dbfs, double seconds, int rate, int channels = 2, double hz = 1000)
    {
        var peak = Math.Pow(10, dbfs / 20);
        var samples = new float[(int)(seconds * rate) * channels];
        for (var i = 0; i < samples.Length; i++) samples[i] = (float)(peak * Math.Sin(2 * Math.PI * hz * (i / channels) / rate));
        return samples;
    }

    private static double? Measure(int rate, int channels, params float[][] parts)
    {
        var meter = new LoudnessMeter(rate, channels);
        foreach (var part in parts)
            foreach (var chunk in part.Chunk(channels * 1777)) meter.Add(chunk);
        return meter.Result();
    }

    [Theory]
    [InlineData(48_000, 2, -23, -9)]
    [InlineData(24_000, 2, -23, -9)]
    [InlineData(44_100, 1, -23, -9)]
    [InlineData(24_000, 2, -8, 6)]
    public void AToneIsAsLoudAsTheStandardSays(int rate, int channels, double dbfs, double expected) =>
        Assert.InRange(Measure(rate, channels, Tone(dbfs, 20, rate, channels))!.Value, expected - 0.1, expected + 0.1);

    [Fact]
    public void QuietPassagesDoNotCount()
    {
        const int rate = 24_000;
        // The standard's third case: 10 s at −36, 60 s at −23, 10 s at −36 are −23 LUFS.
        Assert.InRange(Measure(rate, 2, Tone(-36, 10, rate), Tone(-23, 60, rate), Tone(-36, 10, rate))!.Value, -9.1, -8.9);
        Assert.InRange(Measure(rate, 2, new float[rate * 20], Tone(-23, 20, rate))!.Value, -9.1, -8.9);
    }

    [Fact]
    public void NothingHeardHasNoLoudness()
    {
        Assert.Null(Measure(24_000, 2, new float[24_000 * 4]));
        Assert.Null(Measure(24_000, 2, Tone(-10, 0.3, 24_000)));
        Assert.Equal(1, Loudness.Gain(Measure(24_000, 2, [])));
    }
}
