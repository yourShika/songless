namespace OpenMusic.Core.Tests;

public class PitchShiftTests
{
    private const int Rate = 48000;

    private static float[] Tone(double hz, double seconds, int channels = 2)
    {
        var x = new float[(int)(Rate * seconds) * channels];
        for (var i = 0; i < x.Length; i++) x[i] = (float)(0.3 * Math.Sin(2 * Math.PI * hz * (i / channels) / Rate));
        return x;
    }

    /// <summary>The strength of one frequency in the last second, 1 for a tone as loud as <see cref="Tone"/>'s.</summary>
    private static double Level(float[] x, double hz, int channels = 2)
    {
        double re = 0, im = 0;
        var from = x.Length / channels - Rate;
        for (var i = 0; i < Rate; i++)
        {
            var w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Rate);
            var p = 2 * Math.PI * hz * i / Rate;
            re += w * x[(from + i) * channels] * Math.Cos(p);
            im += w * x[(from + i) * channels] * Math.Sin(p);
        }
        return 4 * Math.Sqrt(re * re + im * im) / Rate / 0.3;
    }

    private static void Run(PitchProcessor pitch, float[] x, double factor, int block = 960)
    {
        for (var i = 0; i < x.Length; i += block) pitch.Process(x.AsSpan(i, Math.Min(block, x.Length - i)), factor);
    }

    [Fact]
    public void FactorOneLeavesTheSoundAlone()
    {
        var pitch = new PitchProcessor(Rate, 2);
        var x = Tone(440, 0.2);
        var before = x.ToArray();
        Assert.False(pitch.WouldProcess(1));
        Assert.False(pitch.Process(x, 1));
        Assert.Equal(before, x);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.8)]
    [InlineData(1.25)]
    [InlineData(2)]
    public void ATonePlaysAtTheFactor(double factor)
    {
        foreach (var hz in new[] { 220.0, 1000 })
        {
            var x = Tone(hz, 3);
            Run(new PitchProcessor(Rate, 2), x, factor);
            Assert.InRange(Level(x, hz * factor), 0.85, 1.1);
            Assert.True(Level(x, hz) < 0.05, $"{hz} Hz is still there at ×{factor}: {Level(x, hz)}");
            // No clicks: nothing louder than the tone.
            Assert.True(x.Max(MathF.Abs) < 0.36);
        }
    }

    [Fact]
    public void ItFadesOutWhenSwitchedOffAndThenLeavesTheSoundAlone()
    {
        var pitch = new PitchProcessor(Rate, 1);
        var x = Tone(500, 1, channels: 1);
        Run(pitch, x, 0.7);
        var y = Tone(500, 0.1, channels: 1);
        Run(pitch, y, 1);
        Assert.False(pitch.WouldProcess(1));
        for (var i = 1; i < y.Length; i++) Assert.True(MathF.Abs(y[i] - y[i - 1]) < 0.05, $"a click at {i}");
    }
}
