using System.Net;
using OpenMusic.Core.Support;
using OpenMusic.Providers.SoundCloud;

namespace OpenMusic.Core.Tests;

public class LoopedUploadTests
{
    /// <summary>A song's loudness: verses and choruses of its own, the same for the same seed.</summary>
    private static double[] Song(int seed, int count)
    {
        var random = new Random(seed);
        var level = 60.0;
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            if (i % 23 == 0) level = 30 + random.NextDouble() * 90;
            return level + random.NextDouble() * 25;
        })];
    }

    private static List<int> Waveform(double[] song, double passes) =>
        [.. Enumerable.Range(0, 1800).Select(i => (int)Math.Round(song[(int)(i * passes / 1800 * song.Length) % song.Length]))];

    [Theory]
    [InlineData(5, 640.026, 128.0)]
    [InlineData(4, 675.396, 168.8)]
    [InlineData(2, 601, 300.5)]
    public void ASongUploadedSeveralTimesInOneFileIsFound(int passes, double length, double pass)
    {
        var found = LoopedUploads.PassOf(Waveform(Song(passes, 5000), passes), length);
        Assert.NotNull(found);
        Assert.Equal(pass, found.Value, 0.1);
    }

    [Fact]
    public void ASetAndSilenceAndShortSongsPlayThrough()
    {
        Assert.Null(LoopedUploads.PassOf(Waveform(Song(1, 5000), 1), 3600));
        Assert.Null(LoopedUploads.PassOf([.. Enumerable.Repeat(0, 1800)], 700));
        Assert.Null(LoopedUploads.PassOf([.. Enumerable.Repeat(120, 1800)], 700));
        Assert.Null(LoopedUploads.PassOf(Waveform(Song(1, 5000), 4), 400));
    }

    [Theory]
    [InlineData("On Me", 640, true)]
    [InlineData("On Me", 128, false)]
    [InlineData("On Me (1 hour)", 3600, false)]
    [InlineData("Sponsor 10h", 3600, false)]
    [InlineData("Rain sounds LOOP", 900, false)]
    [InlineData("Jolie Jolie [10 minut]", 614, false)]
    public void WhoWritesItInTheTitleMeansTheRepeats(string title, double length, bool may) => Assert.Equal(may, LoopedUploads.MayLoop(length, title));

    [Fact]
    public void WhatWasFoundIsKept()
    {
        var file = Path.Combine(Path.GetTempPath(), $"looped-{Guid.NewGuid():N}.json");
        try
        {
            var store = new LoopedUploads(file);
            store.Put("soundcloud:1", 128);
            store.Put("soundcloud:2", null);
            store.IsPrivate = () => true;
            store.Put("soundcloud:3", 99);
            Assert.Equal(99, store.Pass("soundcloud:3"));
            var again = new LoopedUploads(file);
            Assert.Equal(128, again.Pass("soundcloud:1"));
            Assert.Null(again.Pass("soundcloud:2"));
            Assert.True(again.Knows("soundcloud:2"));
            Assert.False(again.Knows("soundcloud:3"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task ASoundCloudSongIsAsLongAsOnePass()
    {
        var id = "99887766";
        var http = new FakeHttp
        {
            Respond = r => r.Path.EndsWith(".json", StringComparison.Ordinal)
                ? FakeHttp.Json($$"""{"width":1800,"height":140,"samples":[{{string.Join(',', Waveform(Song(9, 5000), 5))}}]}""")
                : FakeHttp.Status(HttpStatusCode.NotFound),
        };
        var song = new SCTrack(id) { Title = "On Me", Duration = 640_026, FullDuration = 640_026, WaveformUrl = "https://wave.sndcdn.com/abc_m.png" };
        Assert.Equal(640.026, SCMap.Track(song)!.Duration);
        using var loops = new LoopCheck(http, null);
        await loops.NowAsync(song, CancellationToken.None);
        Assert.Equal(128.005, SCMap.Track(song)!.Duration!.Value, 0.01);
        await loops.NowAsync(song, CancellationToken.None);
        Assert.Single(http.Requests);
    }
}
