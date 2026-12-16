using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Shuffle that keeps artists apart, puts what was just heard further back and lets tempos follow each other
/// (SmartShuffleTests.swift checks the same).</summary>
public class SmartShuffleTests
{
    private sealed record Song(int Id, string Artist, double? Bpm, DateTimeOffset? Played);

    private static List<Song> Order(IReadOnlyList<Song> songs, int seed, DateTimeOffset now) =>
        SmartShuffle.Order(songs, s => s.Artist, s => s.Played, s => s.Bpm, now, new Random(seed));

    [Fact]
    public void KeepsEverySongAndTheSameArtistApart()
    {
        var now = DateTimeOffset.UtcNow;
        var songs = Enumerable.Range(0, 20).Select(i => new Song(i, $"Artist {i % 4}", null, null)).ToList();
        for (var seed = 1; seed <= 30; seed++)
        {
            var shuffled = Order(songs, seed, now);
            Assert.Equal(songs.OrderBy(s => s.Id), shuffled.OrderBy(s => s.Id));
            // Never twice in a row while another one is left (only the very end may be one artist's).
            var tail = shuffled.AsEnumerable().Reverse().TakeWhile(s => s.Artist == shuffled[^1].Artist).Count();
            for (var i = 1; i < shuffled.Count - Math.Max(0, tail - 1); i++) Assert.NotEqual(shuffled[i - 1].Artist, shuffled[i].Artist);
        }
    }

    [Fact]
    public void JustHeardComesLater()
    {
        var now = DateTimeOffset.UtcNow;
        var songs = Enumerable.Range(0, 40).Select(i => new Song(i, $"A{i}", null, i < 10 ? now.AddHours(-1) : null)).ToList();
        var places = 0;
        for (var seed = 1; seed <= 40; seed++)
        {
            var shuffled = Order(songs, seed, now);
            places += Enumerable.Range(0, shuffled.Count).Where(i => shuffled[i].Id < 10).Sum();
        }
        // On average in the later part of the list (a plain shuffle: 19.5).
        Assert.True(places / 400.0 > 26, $"{places / 400.0}");
    }

    [Fact]
    public void TempoFollowsTheSongBefore()
    {
        var now = DateTimeOffset.UtcNow;
        var songs = Enumerable.Range(0, 40).Select(i => new Song(i, $"A{i}", i % 2 == 0 ? 90 : 140, null)).ToList();
        var jumps = 0;
        for (var seed = 1; seed <= 20; seed++)
        {
            var shuffled = Order(songs, seed, now);
            jumps += shuffled.Zip(shuffled.Skip(1)).Count(p => p.First.Bpm != p.Second.Bpm);
        }
        // A plain shuffle changes tempo about every second song (20 of 39); this one far less.
        Assert.True(jumps < 20 * 8, $"{jumps}");
        Assert.Equal(2, SmartShuffle.Distance(120, 61));
    }
}
