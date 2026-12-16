namespace OpenMusic.Core.Tests;

/// <summary>Key and energy from Flow's measurements (SongTraitsTests.swift checks the same).</summary>
public class SongTraitsTests
{
    private static readonly double[] Major = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
    private static readonly double[] Minor = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];

    private static double[] Chroma(int tonic, bool minor) => [.. Enumerable.Range(0, 12).Select(i => (minor ? Minor : Major)[((i - tonic) % 12 + 12) % 12])];

    private static string? Named(double[] chroma) => SongTraits.Key(chroma) is { } key ? SongTraits.Camelot(key) : null;

    [Fact]
    public void NamesTheKeyOnTheWheel()
    {
        Assert.Equal("8B", Named(Chroma(0, false)));
        Assert.Equal("8A", Named(Chroma(9, true)));
        Assert.Equal("9B", Named(Chroma(7, false)));
        Assert.Equal("1B", Named(Chroma(11, false)));
        Assert.Equal("7A", Named(Chroma(2, true)));
        Assert.Null(Named(Enumerable.Repeat(1.0, 12).ToArray()));
        Assert.Null(Named(new double[12]));
    }

    [Fact]
    public void ReadsAndFitsCamelotKeys()
    {
        Assert.Equal(7, SongTraits.KeyOfCamelot(" 8 a "));
        Assert.Equal(23, SongTraits.KeyOfCamelot("12B"));
        Assert.Null(SongTraits.KeyOfCamelot("13A"));
        Assert.Null(SongTraits.KeyOfCamelot("B"));
        var eight = SongTraits.KeyOfCamelot("8A")!.Value;
        Assert.Equal(["7A", "8A", "8B", "9A"], Enumerable.Range(0, 24).Where(k => SongTraits.Fits(eight, k)).Select(SongTraits.Camelot).Order(StringComparer.Ordinal));
        Assert.True(SongTraits.Fits(SongTraits.KeyOfCamelot("12A")!.Value, SongTraits.KeyOfCamelot("1A")!.Value));
        for (var key = 0; key < 24; key++)
        {
            var (note, minor) = SongTraits.Tonic(key);
            Assert.Equal(key, SongTraits.Wheel(note, minor));
        }
    }

    [Fact]
    public void KeyAndEnergyOfAMeasurement()
    {
        var notes = Chroma(9, true).Select(v => (byte)(v / 6.33 * 255)).ToArray();
        BeatGrid Grid(double bpm, float level, byte top) => new()
        {
            Bpm = bpm, Confidence = 0.9, Energy = Enumerable.Repeat(level, 16).ToArray(),
            Bands = [.. Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 120, 90, top })], Chroma = notes,
        };
        var fast = new FlowInfo { Intro = Grid(172, 0.3f, 150), Tail = Grid(172, 0.3f, 150), Length = 200, Loudness = 5 };
        var calm = new FlowInfo { Intro = Grid(72, 0.05f, 10), Tail = Grid(72, 0.05f, 10), Length = 200, Loudness = -8 };
        Assert.Equal("8A", SongTraits.Key(fast) is { } key ? SongTraits.Camelot(key) : null);
        var (high, low) = (SongTraits.Energy(fast)!.Value, SongTraits.Energy(calm)!.Value);
        Assert.True(high >= 80 && low <= 20, $"{high} {low}");
        Assert.Null(SongTraits.Energy(new FlowInfo()));
    }
}
