using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>A year's Recap mixed anew each time it opens, and the year offered on Home (RecapMixTests.swift checks the
/// same).</summary>
public class RecapMixTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static DateTimeOffset At(int y, int m, int d, int h = 12)
    {
        var local = new DateTime(y, m, d, h, 0, 0);
        return new DateTimeOffset(local, Berlin.GetUtcOffset(local));
    }

    private static PlayLog.Play Play(string id, string artist, int m, int d, int h = 12) => new()
    {
        Track = new Track { ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = "Song " + id, Artists = [new ArtistRef { Name = artist }], Duration = 180 },
        At = At(2025, m, d, h), Seconds = 180,
    };

    /// <summary>f first; a six times, b five times on other days; c four times on one day.</summary>
    private static List<PlayLog.Play> Log()
    {
        List<PlayLog.Play> log = [Play("f", "Foxtrot", 1, 2)];
        log.AddRange(Enumerable.Range(1, 6).Select(i => Play("a", "Alpha", i + 1, 10)));
        log.AddRange(Enumerable.Range(1, 5).Select(i => Play("b", "Beta", i + 1, 20)));
        log.AddRange(Enumerable.Range(0, 4).Select(i => Play("c", "Gamma", 3, 5, 10 + i)));
        log.AddRange([Play("d", "Delta", 8, 1), Play("d", "Delta", 9, 1), Play("e", "Echo", 10, 1), Play("g", "Golf", 11, 1), Play("h", "Hotel", 12, 1)]);
        return [.. log.OrderBy(p => p.At)];
    }

    private static RecapNumbers Numbers() => new(RecapSpan.Year(2025), Log(), Berlin);

    [Fact]
    public void TheYearKnowsItsFirstSongAndTheSongOnRepeat()
    {
        var numbers = Numbers();
        Assert.Equal("f", numbers.FirstSong?.ProviderID);
        Assert.Equal("c", numbers.OnRepeat?.Track.ProviderID);
        Assert.Equal(4, numbers.OnRepeat?.Plays);
        Assert.Equal(new DateOnly(2025, 3, 5), numbers.OnRepeat?.Day);
        Assert.Null(new RecapNumbers(RecapSpan.Year(2025), [.. Log().Where(p => p.Track.ProviderID != "c")], Berlin).OnRepeat);
    }

    [Fact]
    public void EveryPageOnceInAnotherOrder()
    {
        var numbers = Numbers();
        var orders = new HashSet<string>();
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var mix = new RecapMix(numbers, seed);
            Assert.Equal([RecapPage.Intro, RecapPage.Minutes], mix.Pages.Take(2));
            Assert.Equal(RecapPage.Summary, mix.Pages[^1]);
            Assert.Equal(numbers.Pages.Concat([RecapPage.FirstSong, RecapPage.OnRepeat]).Order(), mix.Pages.Order());
            foreach (var (top, list) in new[] { (RecapPage.TopArtist, RecapPage.Artists), (RecapPage.TopSong, RecapPage.Songs) })
                Assert.Equal(1, Math.Abs(mix.Pages.ToList().IndexOf(top) - mix.Pages.ToList().IndexOf(list)));
            Assert.Equal(Enumerable.Range(0, 6), mix.Palettes.Order());
            Assert.Equal(mix.Pages.Count, mix.Variants.Count);
            orders.Add(string.Join(",", mix.Pages));
            var again = new RecapMix(numbers, seed);
            Assert.Equal(mix.Pages, again.Pages);
            Assert.Equal(mix.Songs.Select(s => s?.Id), again.Songs.Select(s => s?.Id));
            Assert.Equal(mix.Palettes, again.Palettes);
        }
        Assert.True(orders.Count >= 5);
    }

    [Fact]
    public void EachPagePlaysItsSong()
    {
        var numbers = Numbers();
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var mix = new RecapMix(numbers, seed);
            string? Song(RecapPage page) => mix.Songs[mix.Pages.ToList().IndexOf(page)]?.ProviderID;
            Assert.Equal("a", Song(RecapPage.TopSong));
            Assert.Equal("a", Song(RecapPage.TopArtist));
            Assert.Equal("f", Song(RecapPage.FirstSong));
            Assert.Equal("c", Song(RecapPage.OnRepeat));
            Assert.Equal("a", Song(RecapPage.Summary));
            Assert.Contains(Song(RecapPage.Songs), new[] { "b", "c", "d", "e" });
            Assert.DoesNotContain(null, mix.Songs);
        }
        // A song a snippet can't play from isn't one.
        var without = new RecapMix(numbers, 3, playable: t => t.ProviderID != "c");
        Assert.DoesNotContain(without.Songs, s => s?.ProviderID == "c");
        Assert.DoesNotContain(null, without.Songs);
    }

    [Fact]
    public void HomeOffersTheYearInDecemberOnly()
    {
        var log = Log();
        foreach (var now in new[] { new DateTime(2025, 12, 1, 0, 0, 0), new DateTime(2025, 12, 16, 9, 0, 0), new DateTime(2025, 12, 31, 23, 59, 59) })
            Assert.Equal(RecapSpan.Year(2025), RecapSpan.DueYear(log, [], new DateTimeOffset(now, TimeSpan.FromHours(1)), Berlin));
        foreach (var now in new[] { new DateTime(2025, 11, 30, 23, 59, 59), new DateTime(2026, 1, 1, 0, 0, 0), new DateTime(2026, 1, 20, 9, 0, 0) })
            Assert.Null(RecapSpan.DueYear(log, [], new DateTimeOffset(now, TimeSpan.FromHours(1)), Berlin));
        Assert.Null(RecapSpan.DueYear(log, ["2025"], At(2025, 12, 16, 9), Berlin));
        Assert.Null(RecapSpan.DueYear(log.Take(9).ToList(), [], At(2025, 12, 16, 9), Berlin));
    }
}
