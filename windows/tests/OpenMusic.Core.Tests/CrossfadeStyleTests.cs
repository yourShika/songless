using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Port of the crossfade curve checks: the ends meet, raw values round-trip, albums stay gapless.</summary>
public class CrossfadeStyleTests
{
    [Theory]
    [InlineData(CrossfadeCurve.Smooth)]
    [InlineData(CrossfadeCurve.Linear)]
    [InlineData(CrossfadeCurve.Gentle)]
    [InlineData(CrossfadeCurve.Dip)]
    public void CurvesStartWithTheOldSongAndEndWithTheNew(CrossfadeCurve curve)
    {
        Assert.Equal((0, 1), curve.Gains(0), new Close());
        Assert.Equal((1, 0), curve.Gains(1), new Close());
        Assert.Equal(curve, CrossfadeCurves.Parse(curve.RawValue()));
    }

    [Fact]
    public void SmoothKeepsThePowerEven()
    {
        var (a, b) = CrossfadeCurve.Smooth.Gains(0.37);
        Assert.Equal(1, a * a + b * b, 6);
        Assert.Equal((0, 0), CrossfadeCurve.Dip.Gains(0.5), new Close());
    }

    [Fact]
    public void SameAlbumIsGaplessUnlessTurnedOff()
    {
        var tracks = MakeTracks(2);
        var album = new AlbumRef { Id = "al", Title = "Album" };
        var (one, two) = (tracks[0] with { Album = album }, tracks[1] with { Album = album });
        Assert.False(new CrossfadeStyle().Blends(one, two, 6, 200, inOrder: true));
        // Met in a mix, or the album is shuffled: two songs like any others, unless they follow each other on it.
        Assert.True(new CrossfadeStyle().Blends(one, two, 6, 200, inOrder: false));
        Assert.False(new CrossfadeStyle().Blends(one with { TrackNumber = 3 }, two with { TrackNumber = 4 }, 6, 200, inOrder: false));
        Assert.True(new CrossfadeStyle().Blends(one with { TrackNumber = 4 }, two with { TrackNumber = 3 }, 6, 200, inOrder: false));
        Assert.True(new CrossfadeStyle(GaplessAlbums: false).Blends(one, two, 6, 200, true));
        Assert.False(new CrossfadeStyle(GaplessAlbums: false).Blends(one, two, 6, 10, true)); // too short for two fades
        Assert.False(new CrossfadeStyle(GaplessAlbums: false).Blends(one, two, 0, 200, true));
    }

    private sealed class Close : IEqualityComparer<(double, double)>
    {
        public bool Equals((double, double) x, (double, double) y) => Math.Abs(x.Item1 - y.Item1) < 1e-9 && Math.Abs(x.Item2 - y.Item2) < 1e-9;
        public int GetHashCode((double, double) obj) => 0;
    }
}
