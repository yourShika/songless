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

    /// <summary>The file is older than what another device wrote since, or has no time at all: the PC it is restored on
    /// fills these playlists, and the next background look may.</summary>
    [Fact]
    public void ARestoredBackupsPlaylistsAreFilledHere()
    {
        const long now = 1_800_000_000_000;
        var rules = new SmartRules { Rules = [new SmartRule { Kind = "downloaded" }], Filled = now - 5 * 86_400_000L };
        var mine = new Dictionary<string, long> { ["old"] = 7, ["mix:a"] = now - 9 * 86_400_000L };
        Assert.True(SmartLibrary.IsFilledElsewhere(rules, mine["mix:a"], now));
        var write = SmartLibrary.TakeOver([("mix:a", rules), ("mix:b", rules with { Filled = null })], mine, now);
        Assert.False(SmartLibrary.IsFilledElsewhere(rules, mine["mix:a"], now));
        Assert.True(SmartLibrary.Writes(rules, ["x"], [], SmartLibrary.Liked.Whole, mine["mix:a"], SmartLibrary.Look.Background, now));
        var (id, undated) = Assert.Single(write);
        Assert.Equal(("mix:b", (long?)now), (id, undated.Filled));
        Assert.True(SmartLibrary.IsKeeper(undated, mine["mix:b"]));
        Assert.Equal(7, mine["old"]);
    }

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
        var rules = SmartRules.Of(SmartOrder.Random, 10, SmartRule.Of(SmartKind.Liked)) with { Filled = 5 };
        const long day = 86_400_000;
        bool Writes(string found, string here, SmartLibrary.Look look, long? mine = null, SmartLibrary.Liked liked = SmartLibrary.Liked.Whole, SmartRules? other = null, long now = 10) =>
            SmartLibrary.Writes(other ?? rules, [.. found.Select(c => $"{c}")], [.. here.Select(c => $"{c}")], liked, mine, look, now);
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
        Assert.True(Writes("", "ab", SmartLibrary.Look.Edited, liked: SmartLibrary.Liked.Part));
        // The liked songs aren't read yet.
        Assert.False(Writes("a", "ab", SmartLibrary.Look.Opened, mine: 5, liked: SmartLibrary.Liked.Part));
        Assert.False(Writes("a", "ab", SmartLibrary.Look.Background, mine: 5, liked: SmartLibrary.Liked.Part));
        // Every service was signed out: what was liked is still liked.
        foreach (var look in new[] { SmartLibrary.Look.Opened, SmartLibrary.Look.Background })
        {
            Assert.False(Writes("", "ab", look, mine: 5, liked: SmartLibrary.Liked.None));
            Assert.False(Writes("a", "ab", look, mine: 5, liked: SmartLibrary.Liked.None));
        }
        // Other rules choose from the liked songs too. Who never signed in goes without them, another device doesn't.
        var artist = SmartRules.Of(SmartOrder.Random, 10, SmartRule.Of(SmartKind.Artist) with { Text = "A" }) with { Filled = 5 };
        Assert.False(Writes("a", "ab", SmartLibrary.Look.Opened, mine: 5, liked: SmartLibrary.Liked.Part, other: artist));
        Assert.True(Writes("a", "ab", SmartLibrary.Look.Background, mine: 5, liked: SmartLibrary.Liked.None, other: artist));
        Assert.False(Writes("a", "ab", SmartLibrary.Look.Opened, liked: SmartLibrary.Liked.None, other: artist));
        Assert.True(Writes("a", "ab", SmartLibrary.Look.Opened, liked: SmartLibrary.Liked.None, other: artist, now: 15 * day));
        Assert.True(Writes("a", "ab", SmartLibrary.Look.Opened, other: artist));
        // Songs that were played are known without them.
        var played = SmartRules.Of(SmartOrder.MostPlayed, 10, SmartRule.Of(SmartKind.Played)) with { Filled = 5 };
        Assert.True(Writes("a", "ab", SmartLibrary.Look.Opened, liked: SmartLibrary.Liked.Part, other: played));
        Assert.False(Writes("a", "ab", SmartLibrary.Look.Opened, liked: SmartLibrary.Liked.Part, other: played with { Rules = [SmartRule.Of(SmartKind.Played) with { Not = true }] }));
        Assert.False(Writes("a", "ab", SmartLibrary.Look.Opened, liked: SmartLibrary.Liked.Part, other: played with { All = false }));
        // Downloads, measured tempos and the day a song was first seen are each device's own: opening doesn't write over the other one's.
        foreach (var own in new[]
        {
            SmartRules.Of(SmartOrder.Random, 10, SmartRule.Of(SmartKind.Downloaded)), SmartRules.Of(SmartOrder.Random, 10, SmartRule.Of(SmartKind.Added) with { Days = 30 }),
            SmartRules.Of(SmartOrder.Random, 10, SmartRule.Of(SmartKind.Tempo) with { From = 100 }), SmartRules.Of(SmartOrder.Newest, 10, SmartRule.Of(SmartKind.Artist) with { Text = "A" }),
            SmartRules.Of(SmartOrder.Tempo, 10, SmartRule.Of(SmartKind.Played)),
        })
        {
            var filled = own with { Filled = 5 };
            Assert.False(Writes("a", "ab", SmartLibrary.Look.Opened, mine: 4, other: filled));
            Assert.True(Writes("a", "ab", SmartLibrary.Look.Opened, mine: 5, other: filled));
            Assert.True(Writes("a", "ab", SmartLibrary.Look.Edited, other: filled));
            Assert.False(Writes("a", "ab", SmartLibrary.Look.Opened, other: filled, now: 14 * day));
            Assert.True(Writes("a", "ab", SmartLibrary.Look.Opened, other: filled, now: 15 * day));
            Assert.False(Writes("a", "ab", SmartLibrary.Look.Background, other: filled, now: 15 * day));
            Assert.True(Writes("a", "ab", SmartLibrary.Look.Opened, other: own)); // nobody ever filled it
            Assert.True(SmartLibrary.IsFilledElsewhere(filled, 4, 10) && !SmartLibrary.IsFilledElsewhere(filled, 5, 10) && !SmartLibrary.IsFilledElsewhere(filled, 4, 15 * day));
        }
        Assert.False(SmartLibrary.IsFilledElsewhere(played, 4, 10));
        // Rules of a later version.
        Assert.False(Writes("a", "ab", SmartLibrary.Look.Edited, other: rules with { Order = "weather" }));
    }

    [Fact]
    public void WhatIsKnownOfTheLikedSongs()
    {
        const long day = 86_400;
        Assert.Equal(SmartLibrary.Liked.Whole, SmartLibrary.LikedKnown([true, true], [], 100 * day));
        Assert.Equal(SmartLibrary.Liked.Part, SmartLibrary.LikedKnown([true, false], [], 100 * day));
        Assert.Equal(SmartLibrary.Liked.None, SmartLibrary.LikedKnown([], [], 100 * day));
        // Signed out: its songs are missing for a month, then the listener goes without them.
        Assert.Equal(SmartLibrary.Liked.Part, SmartLibrary.LikedKnown([], [99 * day], 100 * day));
        Assert.Equal(SmartLibrary.Liked.Part, SmartLibrary.LikedKnown([true], [71 * day], 100 * day));
        Assert.Equal(SmartLibrary.Liked.Whole, SmartLibrary.LikedKnown([true], [70 * day], 100 * day));
        Assert.Equal(SmartLibrary.Liked.None, SmartLibrary.LikedKnown([], [1], 100 * day));
    }

    /// <summary>"A year ago" finds only played songs, so the liked ones change nothing, unless it is turned around.</summary>
    [Fact]
    public void AYearAgoDoesNotWaitForTheLikedSongs()
    {
        var rule = new SmartRule { Kind = "yearAgo", Days = 3 };
        Assert.False(SmartLibrary.NeedsLiked(new SmartRules { Rules = [rule] }));
        Assert.True(SmartLibrary.NeedsLiked(new SmartRules { Rules = [rule with { Not = true }] }));
        Assert.True(SmartLibrary.NeedsLiked(new SmartRules { Rules = [rule, new SmartRule { Kind = "liked" }] }));
        Assert.True(SmartLibrary.NeedsLiked(new SmartRules { Rules = [rule, new SmartRule { Kind = "artist", Text = "A" }], All = false }));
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
