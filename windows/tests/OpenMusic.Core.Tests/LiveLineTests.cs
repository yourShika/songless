namespace OpenMusic.Core.Tests;

/// <summary>The sung line for the media controls (LiveLineTests.swift checks the same).</summary>
public class LiveLineTests
{
    [Fact]
    public void TheLineSungNow()
    {
        var lyrics = new Lyrics([new LyricLine(5, "first"), new LyricLine(9, " "), new LyricLine(12, "third")]);
        Assert.Null(lyrics.LiveLine(2));
        Assert.Equal("first", lyrics.LiveLine(4.8));
        Assert.Equal("♪", lyrics.LiveLine(10));
        Assert.Equal("third", lyrics.LiveLine(60));
        Assert.Null(new Lyrics([new LyricLine(null, "unsynced")]).LiveLine(10));
    }
}
