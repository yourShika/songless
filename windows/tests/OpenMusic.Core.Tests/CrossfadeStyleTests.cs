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

    /// <summary>An album started further down goes on at its front after its last song: nothing runs on there.</summary>
    [Theory]
    [InlineData(12, null, 1, null, false)]
    [InlineData(12, null, 2, null, false)]
    [InlineData(4, null, 6, null, true)] // a song in between was skipped
    [InlineData(4, null, 4, null, true)] // queued twice
    [InlineData(12, "1", 1, "1", false)]
    [InlineData(12, "1", 1, "2", true)] // the next disc
    [InlineData(3, "2", 5, "1", false)]
    [InlineData(12, null, 1, "2", false)]
    [InlineData(null, null, 1, null, true)] // nobody knows
    [InlineData(12, null, null, null, true)]
    [InlineData(null, "2", null, "1", false)]
    public void BackAtTheAlbumsFrontTheTransitionPlays(int? number, string? disc, int? nextNumber, string? nextDisc, bool together)
    {
        var album = new AlbumRef { Id = "al", Title = "Album" };
        Track Song(string id, int? n, string? d) => MakeTracks(1, id)[0] with { Album = album, TrackNumber = n, Extra = d is null ? [] : new Dictionary<string, string> { ["disc"] = d } };
        var (one, two) = (Song("a", number, disc), Song("b", nextNumber, nextDisc));
        Assert.Equal(together, new CrossfadeStyle().KeepsTogether(one, two, inOrder: true));
        Assert.Equal(!together, new CrossfadeStyle().Blends(one, two, 6, 200, inOrder: true));
    }

    private sealed class Close : IEqualityComparer<(double, double)>
    {
        public bool Equals((double, double) x, (double, double) y) => Math.Abs(x.Item1 - y.Item1) < 1e-9 && Math.Abs(x.Item2 - y.Item2) < 1e-9;
        public int GetHashCode((double, double) obj) => 0;
    }
}
