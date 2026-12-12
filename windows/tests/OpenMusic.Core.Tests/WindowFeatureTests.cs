using OpenMusic.Core.Support;
using Xunit;

namespace OpenMusic.Core.Tests;

public class PaneWidthTests
{
    [Theory]
    [InlineData(null, 360, 900, 360)] // never dragged: as always
    [InlineData(null, 300, 100, 300)] // also where there is little room
    [InlineData(500.0, 360, 900, 500)]
    [InlineData(500.0, 360, 430, 430)] // the page keeps its room
    [InlineData(500.0, 300, 200, 300)] // never less than without a choice
    [InlineData(290.0, 360, 900, 290)] // narrower on purpose
    [InlineData(290.0, 360, 200, 290)]
    [InlineData(9000.0, 360, 5000, 720)]
    [InlineData(1.0, 360, 900, 280)]
    [InlineData(double.NaN, 360, 900, 360)]
    public void Fits(double? chosen, double standard, double room, double width) =>
        Assert.Equal(width, PaneWidth.For(chosen, standard, room));

    [Fact]
    public void RemembersWholePixels() => Assert.Equal(412, PaneWidth.Keep(411.6));
}

public class FuzzyMatchTests
{
    private static readonly string[] Names =
    [
        "New Playlist", "Now Playing", "Playing Next", "Equalizer", "Crossfade", "Full-Screen Lyrics", "Lyrics", "Nächster Song",
        "Einstellungen", "Überspringen", "Don't Stop Me Now", "Głośność", "Straße", "Late Night Drive", "Next Song",
    ];

    private static string? Best(string typed) =>
        Names.Select(n => (n, s: FuzzyMatch.Score(typed, n))).Where(x => x.s is not null).OrderByDescending(x => x.s).Select(x => x.n).FirstOrDefault();

    [Theory]
    [InlineData("lyrics", "Lyrics")] // the whole name before one that only holds it
    [InlineData("new p", "New Playlist")]
    [InlineData("np", "Now Playing")] // the shorter of two
    [InlineData("lnd", "Late Night Drive")]
    [InlineData("equlizer", "Equalizer")] // a letter left out
    [InlineData("xfade", null)]
    [InlineData("fade", "Crossfade")]
    [InlineData("nachster", "Nächster Song")]
    [InlineData("uber", "Überspringen")]
    [InlineData("glosnosc", "Głośność")]
    [InlineData("strasse", "Straße")]
    [InlineData("dont stop", "Don't Stop Me Now")]
    [InlineData("drive late", "Late Night Drive")] // in any order
    [InlineData("SONG NEXT", "Next Song")]
    [InlineData("zzz", null)]
    public void Finds(string typed, string? name) => Assert.Equal(name, Best(typed));

    [Fact]
    public void DetailsCountLess()
    {
        Assert.True(FuzzyMatch.Score("golden", "Golden", "Various") > FuzzyMatch.Score("golden", "Other", "Golden"));
        Assert.NotNull(FuzzyMatch.Score("harry golden", "Golden", "Harry Styles"));
        Assert.Null(FuzzyMatch.Score("hrry", "Golden", "Harry Styles")); // not with letters left out
    }

    [Fact]
    public void NothingTypedFitsEverything() => Assert.Equal(0, FuzzyMatch.Score("  ", "Golden"));
}
