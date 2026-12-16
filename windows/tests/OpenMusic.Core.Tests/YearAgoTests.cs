using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>A Year Ago Today: that day's songs, or the days around it (YearAgoTests.swift checks the same).</summary>
public class YearAgoTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static PlayLog.Play Play(string id, int y, int m, int d, int h = 12)
    {
        var local = new DateTime(y, m, d, h, 0, 0);
        return new PlayLog.Play
        {
            Track = new Track { ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = "Song " + id, Artists = [new ArtistRef { Name = "Artist" }], Duration = 180 },
            At = new DateTimeOffset(local, Berlin.GetUtcOffset(local)), Seconds = 180,
        };
    }

    private static DateTimeOffset Now => new(new DateTime(2026, 12, 16, 9, 0, 0), Berlin.GetUtcOffset(new DateTime(2026, 12, 16)));

    [Fact]
    public void ThatDaysSongsMostPlayedFirst()
    {
        List<PlayLog.Play> log = [Play("a", 2025, 12, 16, 8), Play("b", 2025, 12, 16, 10), Play("b", 2025, 12, 16, 11), Play("c", 2025, 12, 16, 23),
            Play("x", 2025, 12, 15, 23), Play("y", 2025, 12, 17, 0), Play("z", 2026, 12, 16)];
        var day = YearAgo.Songs(log, Now, Berlin);
        Assert.Equal(["b", "a", "c"], day!.Songs.Select(s => s.ProviderID));
        Assert.False(day.Around);
    }

    [Fact]
    public void FewThatDayTakesTheDaysAround()
    {
        List<PlayLog.Play> log = [Play("a", 2025, 12, 16), Play("b", 2025, 12, 14), Play("c", 2025, 12, 19), Play("far", 2025, 12, 1)];
        var day = YearAgo.Songs(log, Now, Berlin);
        Assert.Equal(["a", "b", "c"], day!.Songs.Select(s => s.ProviderID).Order());
        Assert.True(day.Around);
        Assert.Null(YearAgo.Songs([Play("far", 2025, 12, 1)], Now, Berlin));
    }
}
