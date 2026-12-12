namespace OpenMusic.Core.Tests;

/// <summary>Skip Silence: where sound starts and ends, and what of it is cut.</summary>
public class SilenceTests
{
    private const int Rate = 11025;

    private static float[] Song(double silentStart, double sound, double quietEnd)
    {
        var samples = new float[(int)((silentStart + sound + quietEnd) * Rate)];
        var from = (int)(silentStart * Rate);
        var to = (int)((silentStart + sound) * Rate);
        for (var i = from; i < to; i++) samples[i] = 0.3f * MathF.Sin(i * 0.1f);
        return samples;
    }

    [Fact]
    public void FindsTheFirstAndLastSound()
    {
        var (first, last, total) = Silence.Measure(Song(5, 20, 3), Rate);
        Assert.InRange(first!.Value, 4.95, 5.05);
        Assert.InRange(last!.Value, 24.95, 25.06);
        Assert.InRange(total, 27.99, 28.01);
    }

    [Fact]
    public void SilentThroughoutHasNoSound()
    {
        var (first, last, _) = Silence.Measure(new float[Rate * 3], Rate);
        Assert.Null(first);
        Assert.Null(last);
    }

    [Fact]
    public void SkipsALongSilentStartOnly()
    {
        Assert.Equal(4.95, new SilenceInfo(5, null).IntroSkip!.Value, 3);
        Assert.Null(new SilenceInfo(0.3, null).IntroSkip);
    }

    [Fact]
    public void CutsAQuietEndingInTheLastFifth()
    {
        Assert.Equal(190.05, new SilenceInfo(0, 10).EndTime(200)!.Value, 3);
        // Too short a quiet, or quiet that starts too early (a quiet song), stays.
        Assert.Null(new SilenceInfo(0, 1).EndTime(200));
        Assert.Null(new SilenceInfo(0, 80).EndTime(200));
        Assert.Null(new SilenceInfo(0, null).EndTime(200));
    }
}
