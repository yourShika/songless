using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>What smart playlists choose from. Swift twin: SmartLibraryTests.swift.</summary>
public class SmartLibraryTests
{
    private static Track Song(string id, ProviderId service = ProviderId.Spotify, IReadOnlyDictionary<string, string>? extra = null) => new()
    {
        ProviderID = id, Provider = service, Title = "Song " + id, Artists = [new ArtistRef { Name = "A", Id = "artist" }], Extra = extra ?? new Dictionary<string, string>(),
    };

    private static PlayLog.Play Play(Track track, long at) => new() { Track = track, At = DateTimeOffset.FromUnixTimeSeconds(at), Seconds = 60 };

    [Fact]
    public void TheFirstLookIsNoNews()
    {
        var dates = new SongDates();
        Assert.True(dates.Look("liked", ["a", "b"], now: 1000));
        Assert.True(dates.Look("mix:1", ["b", "c"], now: 1000, since: 500));
        Assert.Null(dates.Date("a"));
        Assert.Null(dates.Date("b"));
        Assert.Equal(500, dates.Date("c"));
        Assert.False(dates.Look("liked", ["a"], now: 2000));
        Assert.True(dates.Look("liked", ["a", "d"], now: 2000));
        Assert.Equal(2000, dates.Date("d"));
        var again = SongDates.FromJson(dates.ToJson());
        Assert.Equal(2000, again.Date("d"));
        Assert.False(again.Look("mix:1", ["c"], now: 3000));
        Assert.Null(SongDates.FromJson("{").Date("d"));
        Assert.Null(SongDates.FromJson("""{"added":null}""").Date("d"));
        again.Forget(new HashSet<string> { "d" }, over: 10);
        Assert.Equal(500, again.Date("c"));
        again.Forget(new HashSet<string> { "d" }, over: 2);
        Assert.Null(again.Date("c"));
        Assert.Equal(2000, again.Date("d"));
    }

    [Fact]
    public void EverythingKnownAboutASongComesTogether()
    {
        var dates = new SongDates();
        dates.Look("liked", [], now: 0);
        dates.Look("liked", ["spotify:1"], now: 900);
        var standIn = Song("yt", ProviderId.YouTubeMusic, new Dictionary<string, string> { ["substituteFor"] = "spotify:1" });
        var songs = SmartLibrary.Songs([Play(Song("2"), 50), Play(standIn, 70), Play(Song("1"), 60)], [Song("1")], [Song("3")], [(Song("3"), 400), (Song("1"), 700)],
            dates, id => id == "spotify:3" ? 120 : null);
        Assert.Equal(["spotify:1", "spotify:3", "spotify:2"], songs.Select(s => s.Track.Id));
        Assert.True(songs[0] is { IsLiked: true, IsDownloaded: true, Added: 700, Bpm: null });
        Assert.Equal([60, 70], songs[0].Plays);
        Assert.True(songs[1] is { IsLiked: false, IsDownloaded: true, Added: 400, Bpm: 120, Plays.Count: 0 });
        Assert.True(songs[2] is { IsLiked: false, IsDownloaded: false, Added: null });
        Assert.Null(SmartLibrary.Chosen(standIn).Artists[0].Id);
        Assert.Equal(Song("1").Id, SmartLibrary.Chosen(standIn).Id);
        Assert.Same(songs[1].Track, SmartLibrary.Chosen(songs[1].Track));
    }

    [Fact]
    public void WhoWritesWhatWasFound()
    {
        var rules = SmartRules.Of(SmartOrder.Newest, 10, SmartRule.Of(SmartKind.Liked)) with { Filled = 5 };
        bool Writes(string found, string here, SmartLibrary.Look look, long? mine = null, bool whole = true, SmartRules? other = null) =>
            SmartLibrary.Writes(other ?? rules, [.. found.Select(c => $"{c}")], [.. here.Select(c => $"{c}")], whole, mine, look);
        // The same songs are never written again.
        Assert.False(Writes("ab", "ab", SmartLibrary.Look.Edited, mine: 5));
        Assert.True(Writes("ba", "ab", SmartLibrary.Look.Opened));
        // In the background only the device that filled it last.
        Assert.False(Writes("ba", "ab", SmartLibrary.Look.Background));
        Assert.False(Writes("ba", "ab", SmartLibrary.Look.Background, mine: 4));
        Assert.True(Writes("ba", "ab", SmartLibrary.Look.Background, mine: 5));
        // Nothing found: only who filled it empties it, or the listener who changed the rules.
        Assert.False(Writes("", "ab", SmartLibrary.Look.Opened, mine: 4));
        Assert.True(Writes("", "ab", SmartLibrary.Look.Opened, mine: 5));
        Assert.True(Writes("", "ab", SmartLibrary.Look.Edited, whole: false));
        // The liked songs aren't read yet.
        Assert.False(Writes("a", "ab", SmartLibrary.Look.Opened, mine: 5, whole: false));
        // Rules of a later version.
        Assert.False(Writes("a", "ab", SmartLibrary.Look.Edited, other: rules with { Order = "weather" }));
    }

    [Fact]
    public void PlaylistsThatFillThemselvesStayWhereTheyAre()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1000);
        var store = new MixStore(null, clock: () => now);
        var smart = store.Create("Smart").Id;
        now = now.AddHours(1);
        store.Create("Normal");
        now = now.AddHours(1);
        store.SetTracks(smart, [Song("1")]);
        Assert.Equal(["Smart", "Normal"], store.Sorted.Select(m => m.Title));
        store.FillsItself = id => id == smart;
        Assert.Equal(["Normal", "Smart"], store.Sorted.Select(m => m.Title));
    }
}
