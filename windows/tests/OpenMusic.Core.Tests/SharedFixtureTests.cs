using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>The files the iPhone saves, read by the Windows port: the same fixtures the Swift tests read
/// (Tests/SonglessLogicTests/Fixtures, linked into Fixtures/swift) with the same expectations, so both stay in step.</summary>
public class SharedFixtureTests
{
    private static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", name + ".json");

    private static DateTimeOffset Utc(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void ThePlayLogReadsAsOnTheIPhone()
    {
        var log = new PlayLog(PathOf("play-log"));
        Assert.Null(log.LoadError);
        var plays = log.Plays;
        Assert.Equal(5, plays.Count);
        Assert.Equal([true, null, false], plays.Take(3).Select(p => p.Synced));
        Assert.Equal(Utc("2026-03-14T20:00:00Z"), plays[1].At);
        Assert.Equal("youtubeMusic:a@1773518400", plays[1].Id);
        Assert.Equal("spotify:c1", plays[4].Track.Extra["substituteFor"]);
    }

    [Fact]
    public void YearStatisticsMatchTheIPhones()
    {
        var plays = new PlayLog(PathOf("play-log")).Plays;
        var stats = ListeningStats.Year(2026, plays, TimeZoneInfo.Utc, DayOfWeek.Monday);
        Assert.Equal((4, 19, 3, 2), (stats.Plays, stats.Minutes, stats.Songs, stats.Artists));
        Assert.Equal(["a", "b", "c"], stats.TopSongs.Select(s => s.Track.ProviderID));
        Assert.Equal(2, stats.TopSongs[0].Plays);
        var top = stats.TopArtists[0];
        Assert.Equal(("Artist X", 3, 16, ProviderId.YouTubeMusic), (top.Name, top.Plays, top.Minutes, top.Provider));
        Assert.Equal("https://example.com/alpha.jpg", top.Artwork?.Images[0].Url.ToString());
        Assert.Equal([(ProviderId.YouTubeMusic, 16), (ProviderId.Spotify, 3)], stats.Services);
        Assert.Equal((1, 2, 1), (stats.Hours[20], stats.Hours[9], stats.Hours[23]));
        Assert.Equal([0, 1, 0, 0, 0, 1, 2], stats.Weekdays);
        Assert.Equal((new DateTime(2026, 3, 17), 10), (stats.BusiestDay?.Date, stats.BusiestDay?.Minutes));
        Assert.Equal(2, stats.Streak);
        Assert.Equal(Utc("2026-03-14T20:00:00Z"), stats.FirstPlay?.At);
        Assert.Equal(2, stats.Discoveries);
        Assert.Equal(19, stats.Months[2]);
        Assert.True(ListeningStats.Year(2024, plays, TimeZoneInfo.Utc, DayOfWeek.Monday).IsEmpty);
    }

    [Fact]
    public void ThePlaylistsFileReadsAsOnTheIPhone()
    {
        var mixes = MixStore.Decode(File.ReadAllText(PathOf("mixes")));
        Assert.Equal(2, mixes.Count);
        var gym = mixes[0];
        Assert.Equal(Guid.Parse("5B3C9A40-1F7E-4C1A-9D2B-0A6E2F1C7D11"), gym.Id);
        Assert.Equal([ProviderId.YouTubeMusic, ProviderId.Spotify, ProviderId.SoundCloud], gym.Tracks.Select(t => t.Provider));
        Assert.Equal((Utc("2026-03-01T10:00:00Z"), Utc("2026-03-10T08:30:00Z")), (gym.Created, gym.Updated));
        Assert.Equal("Made on the phone", gym.About);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, gym.Cover!.Take(3).ToArray());
        Assert.Equal(Utc("2026-03-02T12:00:00Z"), gym.Pinned);
        Assert.True(mixes[1] is { About: null, Cover: null, Pinned: null });
        // Saved again: the same dates as text, and it reads back the same.
        var again = MixStore.Encode(mixes);
        Assert.Contains("\"2026-03-10T08:30:00Z\"", again);
        Assert.Equal(mixes.Select(m => (m.Id, m.Title, m.Updated, m.Tracks.Count)), MixStore.Decode(again).Select(m => (m.Id, m.Title, m.Updated, m.Tracks.Count)));
    }

    [Fact]
    public void TheDownloadsIndexReadsAsOnTheIPhone()
    {
        var songs = DownloadStore.Decode(File.ReadAllText(PathOf("downloads-index"))).ToDictionary(s => s.Id);
        Assert.Equal(["spotify:sp1", "youtubeMusic:gone", "youtubeMusic:yt2"], songs.Keys.Order());
        var saved = songs["spotify:sp1"];
        Assert.Equal((4_200_000L, "spotify-sp1.m4a", 203.0), (saved.Bytes, saved.File, saved.Duration));
        Assert.Equal(ProviderId.YouTubeMusic, saved.Source?.Provider);
        Assert.Equal("youtubeMusic-yt2.mp4", songs["youtubeMusic:yt2"].CanvasFile);
        // A Spotify song plays from its saved YouTube copy, standing in for it.
        var playable = saved.PlayableTrack;
        Assert.Equal((ProviderId.YouTubeMusic, "yt1", "Saved From Spotify"), (playable.Provider, playable.ProviderID, playable.Title));
        Assert.Equal(("spotify:sp1", "spotify", "1"), (playable.Extra["substituteFor"], playable.Extra["substituteFrom"], playable.Extra["downloaded"]));
        Assert.Equal("youtubeMusic:yt2", songs["youtubeMusic:yt2"].PlayableTrack.Id);
    }
}

/// <summary>Hub library records from another device that are odd or broken: read what can be read, never throw.</summary>
public class HubRecordTests
{
    [Fact]
    public void ASongFromAServiceThisAppDoesntKnowIsLeftOut()
    {
        Assert.Null(SharedRecords.TrackFrom(JsonNode.Parse("""{"id":"x","provider":"tidal","title":"T","artists":[]}""")));
        Assert.Null(SharedRecords.TrackFrom(JsonNode.Parse("""{"id":"","provider":"spotify","title":"T"}""")));
        Assert.Null(SharedRecords.TrackFrom(JsonNode.Parse("[1,2]")));
        var mix = SharedRecords.MixFrom(Guid.NewGuid(), JsonNode.Parse("""
            {"title":"Mixed","updated":1773518400000,"tracks":[
              {"id":"a","provider":"spotify","title":"A"},
              {"id":"b","provider":"tidal","title":"B"},
              "not a song"]}
            """));
        Assert.Equal(["a"], mix!.Tracks.Select(t => t.ProviderID));
        // No created date: the change's.
        Assert.Equal(mix.Updated, mix.Created);
    }

    [Fact]
    public void NumbersAreReadInEitherForm()
    {
        var track = SharedRecords.TrackFrom(JsonNode.Parse("""
            {"id":"a","provider":"youtubeMusic","title":"A","durationMs":201500.0,"artists":[{"name":"X"},{"id":"no-name"}],
             "album":{"id":"al"},"artworkUrl":"not a url","extra":{"k":"v","n":5}}
            """))!;
        Assert.Equal(201.5, track.Duration);
        Assert.Equal(["X"], track.Artists.Select(a => a.Name));
        Assert.Null(track.Album); // no title
        Assert.Null(track.Artwork);
        Assert.Equal(("k", "v"), Assert.Single(track.Extra) is var e ? (e.Key, e.Value) : default);
        var play = SharedRecords.PlayFrom(JsonNode.Parse("""{"track":{"id":"a","provider":"spotify","title":"A"},"at":1773518400000.0}"""))!;
        Assert.Equal(180, play.Seconds); // unknown length: three minutes
        Assert.True(play.Synced);
        Assert.Null(SharedRecords.PlayFrom(JsonNode.Parse("""{"track":{"id":"a","provider":"spotify","title":"A"}}""")));
    }

    [Fact]
    public void WhatIsSentLeavesOutLongValuesAndLocalArtwork()
    {
        var track = new Track
        {
            ProviderID = "a", Provider = ProviderId.YouTubeMusic, Title = "A", Artists = [],
            Duration = 0.0005, Artwork = Artwork.FromUrl(new Uri("file:///C:/covers/a.jpg")),
            Extra = new Dictionary<string, string> { ["z"] = "1", ["a"] = "2", ["long"] = new string('x', 257) },
        };
        var node = SharedRecords.TrackNode(track);
        Assert.Equal("""{"id":"a","provider":"youtubeMusic","title":"A","artists":[],"durationMs":1,"extra":{"a":"2","z":"1"}}""", node.ToJsonString());
    }

    [Fact]
    public void RecordsWithBrokenIdsOrDataAreSkipped()
    {
        var mixes = new MixStore(null);
        var log = new PlayLog(null);
        var sync = new LibrarySync(mixes, log, null);
        sync.Apply([
            new SharedRecord(SharedRecords.MixCollection, "not-a-guid", 1000, Data: JsonNode.Parse("""{"title":"X"}""")),
            new SharedRecord(SharedRecords.MixCollection, Guid.NewGuid().ToString(), 2000, Data: JsonNode.Parse("""{"no":"title"}""")),
            new SharedRecord(SharedRecords.PlayCollection, "p", 3000, Data: JsonNode.Parse("[]")),
            new SharedRecord(SharedRecords.PlayCollection, "q", 4000, Deleted: true),
        ]);
        Assert.Empty(mixes.All);
        Assert.Empty(log.Plays);
        // The broken playlist's version is still noted, so it isn't asked for again.
        Assert.Single(sync.Known);
    }
}
