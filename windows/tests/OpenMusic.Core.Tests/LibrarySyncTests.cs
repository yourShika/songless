using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Songless playlists and plays on the hub: MixStore's remote and removal rules, the play log's merge rules,
/// and the record shapes the iPhone reads and writes (HubLibrarySync.swift, hub/PROTOCOL.md 7a).</summary>
public class LibrarySyncTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_765_396_795);

    private sealed class Clock
    {
        public DateTimeOffset Now { get; set; } = T0;
    }

    private static Mix MixAt(Guid id, DateTimeOffset updated, string title = "Road Trip") =>
        new() { Id = id, Title = title, Tracks = MakeTracks(2), Created = updated, Updated = updated };

    private static Track Brightside => new()
    {
        ProviderID = "4uLU6hMCjMI75M1A2tKUQC",
        Provider = ProviderId.Spotify,
        Title = "Mr. Brightside",
        Artists = [new ArtistRef("0C0XlULifJtAgn6ZNCW2eu", "The Killers")],
        Album = new AlbumRef("alb1", "Hot Fuss"),
        Duration = 222.075,
        Artwork = Artwork.FromUrl(new Uri("https://i.scdn.co/image/abc")),
        Extra = new Dictionary<string, string> { ["uri"] = "spotify:track:4uLU6hMCjMI75M1A2tKUQC", ["stream"] = new string('x', 300) },
    };

    private const string BrightsideJson =
        """{"id":"4uLU6hMCjMI75M1A2tKUQC","provider":"spotify","title":"Mr. Brightside","artists":[{"name":"The Killers","id":"0C0XlULifJtAgn6ZNCW2eu"}],"album":{"title":"Hot Fuss","id":"alb1"},"artworkUrl":"https://i.scdn.co/image/abc","durationMs":222075,"extra":{"uri":"spotify:track:4uLU6hMCjMI75M1A2tKUQC"}}""";

    // MARK: MixStore

    [Fact]
    public void NewerRemotePlaylistsReplaceOlderOnesAndDontCountAsLocalChanges()
    {
        var store = new MixStore(null);
        var local = 0;
        store.LocalChanged += () => local++;
        var id = Guid.NewGuid();
        Assert.True(store.ApplyRemote(MixAt(id, T0, "One")));
        Assert.False(store.ApplyRemote(MixAt(id, T0, "Same time")));
        Assert.False(store.ApplyRemote(MixAt(id, T0.AddSeconds(-5), "Older")));
        Assert.True(store.ApplyRemote(MixAt(id, T0.AddSeconds(5), "Newer")));
        Assert.Equal("Newer", store.Get(id)!.Title);
        Assert.Equal(0, local);
        store.Rename(id, "Mine");
        Assert.Equal(1, local);
    }

    [Fact]
    public void ARemovalBeatsOlderVersionsButNotNewerOnes()
    {
        // Removals older than a month are dropped, so the store's clock is set near them.
        var store = new MixStore(null, () => T0);
        var id = Guid.NewGuid();
        store.ApplyRemote(MixAt(id, T0));
        // Changed here after the other device deleted it: it stays.
        Assert.False(store.RemoveRemote(id, T0.AddSeconds(-1)));
        Assert.NotNull(store.Get(id));
        // Deleted after the last change (a tie counts as deleted, as on the hub).
        Assert.True(store.RemoveRemote(id, T0));
        Assert.Null(store.Get(id));
        Assert.Equal(T0, store.Removed[id]);
        // A version from before the removal doesn't come back; a newer one does.
        Assert.False(store.ApplyRemote(MixAt(id, T0)));
        Assert.True(store.ApplyRemote(MixAt(id, T0.AddSeconds(1))));
        Assert.False(store.Removed.ContainsKey(id));
    }

    [Fact]
    public void DeleteLeavesARemovalAndUndoComesBackNewer()
    {
        var clock = new Clock();
        var store = new MixStore(null, () => clock.Now);
        var mix = store.Create("Road");
        var local = 0;
        store.LocalChanged += () => local++;
        var deleted = store.Delete(mix.Id);
        Assert.NotNull(deleted);
        Assert.Equal(1, local);
        // Same second as the creation: the removal still comes after the playlist's version.
        Assert.Equal(mix.Updated.AddSeconds(1), store.Removed[mix.Id]);
        store.Reinsert(deleted.Value.Mix, deleted.Value.Index);
        var back = store.Get(mix.Id)!;
        Assert.True(back.Updated > mix.Updated);
        Assert.False(store.Removed.ContainsKey(mix.Id));
        Assert.Equal(2, local);
    }

    [Fact]
    public void EditsInTheSameSecondStillMoveTheVersionOn()
    {
        var clock = new Clock();
        var store = new MixStore(null, () => clock.Now);
        var id = Guid.NewGuid();
        store.ApplyRemote(MixAt(id, T0));
        store.Rename(id, "Mine");
        Assert.Equal(T0.AddSeconds(1), store.Get(id)!.Updated);
    }

    [Fact]
    public void RemovalsAreSavedBesideMixesJsonForAMonth()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"mixes-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "mixes.json");
        try
        {
            var clock = new Clock { Now = DateTimeOffset.UtcNow };
            var store = new MixStore(path, () => clock.Now);
            var old = store.Create("Old");
            var keep = store.Create("Keep");
            store.Delete(old.Id);
            store.Delete(keep.Id);
            Assert.Equal(2, new MixStore(path, () => clock.Now).Removed.Count);
            Assert.Contains(old.Id.ToString().ToUpperInvariant(), File.ReadAllText(Path.Combine(directory, "mixes-removed.json")));
            // mixes.json stays the iPhone's list of playlists.
            Assert.IsType<JsonArray>(JsonNode.Parse(File.ReadAllText(path)));

            clock.Now += TimeSpan.FromDays(31);
            var later = new MixStore(path, () => clock.Now);
            later.Create("New");
            later.Delete(later.All[0].Id);
            var removed = new MixStore(path, () => clock.Now).Removed;
            Assert.Single(removed);
            Assert.False(removed.ContainsKey(old.Id));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // MARK: PlayLog

    [Fact]
    public void ThePlayLogCountsASongOnceWithin90Seconds()
    {
        var log = new PlayLog(null);
        var local = 0;
        log.LocalChanged += () => local++;
        var track = Brightside;
        log.Record(new PlayedTrack(track, T0));
        log.Record(new PlayedTrack(track, T0.AddSeconds(89)));
        log.Record(new PlayedTrack(track, T0.AddSeconds(-89)));
        Assert.Single(log.Plays);
        log.Record(new PlayedTrack(track, T0.AddSeconds(90)));
        log.Merge([new PlayedTrack(track, T0.AddMinutes(-10)), new PlayedTrack(MakeTracks(1)[0], T0.AddMinutes(1))]);
        Assert.Equal(4, log.Plays.Count);
        Assert.Equal(3, local);
        Assert.Equal(log.Plays.OrderBy(p => p.At).Select(p => p.At), log.Plays.Select(p => p.At)); // oldest first
        var play = log.Plays[1];
        Assert.Equal(222.075, play.Seconds);
        Assert.Empty(play.Track.Extra);
        Assert.Equal(200, log.Plays.Single(p => p.Track.Provider == ProviderId.YouTubeMusic).Seconds);
    }

    [Fact]
    public void ThePlayLogTakesLengthsAsTheIPhoneDoes()
    {
        var log = new PlayLog(null);
        var tracks = MakeTracks(3);
        log.Merge([
            new PlayedTrack(tracks[0] with { Duration = 1200 }, T0),
            new PlayedTrack(tracks[1] with { Duration = null }, T0),
            new PlayedTrack(tracks[2] with { Extra = new Dictionary<string, string> { ["substituteFor"] = "spotify:x", ["setVideoId"] = "s" } }, T0),
        ]);
        Assert.Equal([600.0, 180, 200], log.Plays.Select(p => p.Seconds));
        Assert.Equal(["substituteFor"], log.Plays[2].Track.Extra.Keys);
    }

    [Fact]
    public void RemotePlaysAreSyncedAndDontCountTwice()
    {
        var log = new PlayLog(null);
        var local = 0;
        log.LocalChanged += () => local++;
        log.Record(new PlayedTrack(Brightside, T0));
        Assert.Single(log.Unsynced);
        log.MergeRemote([
            new PlayLog.Play { Track = Brightside, At = T0.AddSeconds(30), Seconds = 222 },         // the same play, from the hub
            new PlayLog.Play { Track = Brightside, At = T0.AddHours(-1), Seconds = 222 },
        ]);
        Assert.Equal(2, log.Plays.Count);
        Assert.Equal(1, local);
        Assert.True(log.Plays[0].Synced);
        Assert.Equal(log.Plays[1].Id, Assert.Single(log.Unsynced).Id);
        log.MarkSynced([log.Plays[1].Id]);
        Assert.Empty(log.Unsynced);
    }

    [Fact]
    public void HistoryRemovalTakesThePlaysOutOfTheLog() => OnMain(() =>
    {
        var player = new PlayerController();
        var provider = new MockProvider(ProviderId.YouTubeMusic);
        player.Register(provider);
        var log = new PlayLog(null);
        player.OnHistoryMerged = log.Merge;
        var tracks = provider.SampleTracks(3);
        player.MergeHistory(tracks.Select((t, i) => new PlayedTrack(t, T0.AddMinutes(-i))));
        Assert.Equal(3, log.Plays.Count);
        // As HistoryPage does it: Remove takes the plays out too.
        log.Forget(player.RecentlyPlayed.Where(p => p.Track.Id == tracks[1].Id).ToList());
        player.RemoveFromHistory([tracks[1].Id]);
        Assert.Equal(2, log.Plays.Count);
        var before = player.RecentlyPlayed.ToList();
        var plays = log.Plays.ToList();
        // History Only: the statistics stay.
        player.ClearHistory();
        Assert.Equal(2, log.Plays.Count);
        player.MergeHistory(before);
        Assert.Equal(2, log.Plays.Count);
        // History and Statistics: the list coming back alone doesn't count the plays again, their Undo does.
        player.ClearHistory();
        log.ForgetAll();
        Assert.Empty(log.Plays);
        player.MergeHistory(before);
        Assert.Empty(log.Plays);
        Assert.Equal(2, log.Restore(plays));
        Assert.Equal(2, log.Plays.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public void ThePlayLogFileIsTheIPhones()
    {
        var path = Path.Combine(Path.GetTempPath(), $"play-log-{Guid.NewGuid():N}.json");
        try
        {
            // JSONEncoder defaults: `at` in seconds since 2001.
            File.WriteAllText(path, """
            [{"track":{"artists":[{"name":"A"}],"isExplicit":false,"isPlayable":true,"provider":"youtubeMusic","providerID":"yt1","title":"One"},"at":786700000.5,"seconds":180,"synced":true},
             {"track":{"artists":[{"name":"B"}],"isExplicit":false,"isPlayable":true,"provider":"spotify","providerID":"sp1","title":"Two"},"at":786600000,"seconds":200}]
            """);
            var log = new PlayLog(path);
            Assert.Equal(["spotify:sp1", "youtubeMusic:yt1"], log.Plays.Select(p => p.Track.Id)); // sorted, oldest first
            Assert.Equal(new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(786_600_000), log.Plays[0].At);
            Assert.Equal("spotify:sp1", Assert.Single(log.Unsynced).Track.Id);
            log.MarkSynced([log.Plays[0].Id]);
            var again = new PlayLog(path);
            Assert.Empty(again.Unsynced);
            var json = File.ReadAllText(path);
            Assert.Contains("\"at\":786600000", json);
            Assert.Contains("\"providerID\":\"sp1\"", json);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    // MARK: Record shapes

    [Fact]
    public void AMixRecordHasTheIPhonesShape()
    {
        var mix = new Mix
        {
            Id = Guid.Parse("6a1f3c2e-0b7d-4e59-9c4a-1d2e3f405162"),
            Title = "Road Trip",
            Tracks = [Brightside],
            Created = DateTimeOffset.FromUnixTimeMilliseconds(1_765_000_000_250),
            Updated = T0,
        };
        var record = SharedRecords.ForMix(mix);
        Assert.Equal("mix", record.Collection);
        Assert.Equal("6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162", record.Id);
        Assert.Equal(1_765_396_795_000, record.UpdatedAt);
        Assert.False(record.Deleted);
        Assert.Equal($$"""{"title":"Road Trip","tracks":[{{BrightsideJson}}],"created":1765000000250,"updated":1765396795000}""", record.Data!.ToJsonString());

        var removal = SharedRecords.Removal(mix.Id, T0.AddMilliseconds(700));
        Assert.Equal(new SharedRecord("mix", "6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162", 1_765_396_795_000, true), removal);
    }

    [Fact]
    public void APlayRecordHasTheIPhonesShape()
    {
        var log = new PlayLog(null);
        log.Record(new PlayedTrack(Brightside, T0.AddMilliseconds(600)));
        var record = SharedRecords.ForPlay(log.Plays[0]);
        Assert.Equal("play", record.Collection);
        Assert.Equal("spotify:4uLU6hMCjMI75M1A2tKUQC@1765396795", record.Id);
        Assert.Equal(1_765_396_795_000, record.UpdatedAt);
        // The log keeps only "substituteFor" of extra.
        Assert.Equal(
            """{"track":{"id":"4uLU6hMCjMI75M1A2tKUQC","provider":"spotify","title":"Mr. Brightside","artists":[{"name":"The Killers","id":"0C0XlULifJtAgn6ZNCW2eu"}],"album":{"title":"Hot Fuss","id":"alb1"},"artworkUrl":"https://i.scdn.co/image/abc","durationMs":222075},"at":1765396795000,"seconds":222.075}""",
            record.Data!.ToJsonString());
    }

    [Fact]
    public void ReadsTheIPhonesRecords()
    {
        // As HubLibrarySync.swift sends them (keys in any order, a lowercase id from some other client).
        var mix = SharedRecords.MixFrom(Guid.Parse("6a1f3c2e-0b7d-4e59-9c4a-1d2e3f405162"), JsonNode.Parse($$"""
            {"created":1765000000250,"title":"Road Trip","updated":1765396795000,"tracks":[{{BrightsideJson}},{"id":"x","provider":"tidal","title":"Unknown service","artists":[]}]}
            """));
        Assert.NotNull(mix);
        Assert.Equal("Road Trip", mix.Title);
        Assert.Equal(T0, mix.Updated);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_765_000_000_250), mix.Created);
        var track = Assert.Single(mix.Tracks);
        Assert.Equal("spotify:4uLU6hMCjMI75M1A2tKUQC", track.Id);
        Assert.Equal(222.075, track.Duration);
        Assert.Equal("Hot Fuss", track.Album!.Title);
        Assert.Equal("https://i.scdn.co/image/abc", track.Artwork!.Url(600)!.ToString());
        Assert.Equal("spotify:track:4uLU6hMCjMI75M1A2tKUQC", track.Extra["uri"]);
        Assert.Equal(BrightsideJson, SharedRecords.TrackNode(track).ToJsonString());

        var play = SharedRecords.PlayFrom(JsonNode.Parse($$"""{"seconds":180.5,"at":1765396795000,"track":{{BrightsideJson}}}"""));
        Assert.NotNull(play);
        Assert.Equal(T0, play.At);
        Assert.Equal(180.5, play.Seconds);
        Assert.True(play.Synced);
        Assert.Equal("spotify:4uLU6hMCjMI75M1A2tKUQC@1765396795", play.Id);
        Assert.Null(SharedRecords.PlayFrom(JsonNode.Parse("""{"at":1,"seconds":1,"track":{"id":"x","provider":"tidal","title":"t","artists":[]}}""")));
    }

    // MARK: LibrarySync

    [Fact]
    public void SyncAppliesRecordsAndSendsOnlyWhatTheHubLacks()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"library-{Guid.NewGuid():N}");
        var state = Path.Combine(directory, LibrarySync.StateFileName("hub-1"));
        try
        {
            var mixes = new MixStore(null, () => T0.AddSeconds(10));
            var log = new PlayLog(null);
            var sync = new LibrarySync(mixes, log, state);
            var remote = Guid.NewGuid();
            var gone = Guid.NewGuid();
            mixes.ApplyRemote(MixAt(gone, T0.AddSeconds(-100)));
            var mine = mixes.Create("Mine");

            sync.Apply([
                SharedRecords.ForMix(MixAt(remote, T0)) with { Id = remote.ToString() },     // lowercase id
                SharedRecords.Removal(gone, T0),
                SharedRecords.ForPlay(new PlayLog.Play { Track = Brightside, At = T0, Seconds = 222 }),
                new SharedRecord("settings", "x", 1, Data: new JsonObject()),                // a kind this version doesn't know
            ]);
            sync.SetRevision(3);
            Assert.NotNull(mixes.Get(remote));
            Assert.Null(mixes.Get(gone));
            Assert.Equal(T0.ToUnixTimeSeconds(), sync.Known[SharedRecords.MixId(remote)]);
            Assert.True(Assert.Single(log.Plays).Synced);

            // Only "Mine" goes out: the others came from the hub.
            var batch = Assert.Single(sync.PendingMixes(out var tooBig));
            Assert.Empty(tooBig);
            Assert.Equal(SharedRecords.MixId(mine.Id), Assert.Single(batch).Id);
            sync.Sent(batch);
            Assert.Empty(sync.PendingMixes(out _));

            // A deletion here goes out as a removal.
            mixes.Delete(mine.Id);
            var removal = Assert.Single(Assert.Single(sync.PendingMixes(out _)));
            Assert.True(removal.Deleted);
            sync.Sent([removal]);

            // Plays in puts of 400.
            log.Merge(Enumerable.Range(0, 450).Select(i => new PlayedTrack(Brightside, T0.AddMinutes(10 + i * 2))));
            var plays = sync.PendingPlays();
            Assert.Equal([400, 50], plays.Select(b => b.Count));
            sync.Sent(plays[0]);
            Assert.Equal(50, log.Unsynced.Count);

            // The state is kept per hub.
            var reopened = new LibrarySync(mixes, log, state);
            Assert.Equal(3, reopened.Revision);
            Assert.Empty(reopened.PendingMixes(out _));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BigPlaylistsGoInSmallerPuts()
    {
        var mixes = new MixStore(null);
        var sync = new LibrarySync(mixes, new PlayLog(null), null);
        for (var i = 0; i < 25; i++) mixes.Create($"Small {i}", MakeTracks(2, $"s{i}_"));
        for (var i = 0; i < 3; i++) mixes.Create($"Big {i}", MakeTracks(1500, $"b{i}_"));
        var batches = sync.PendingMixes(out var tooBig);
        Assert.Empty(tooBig);
        Assert.Equal(28, batches.Sum(b => b.Count));
        Assert.All(batches, b => Assert.InRange(b.Count, 1, LibrarySync.MixesPerPut));
        Assert.All(batches.Where(b => b.Count > 1), b => Assert.True(b.Sum(r => r.Data!.ToJsonString().Length) <= LibrarySync.BytesPerPut));

        // Too large for one record: in parts. Too large even for that: left out, by name, and the others still go.
        var huge = mixes.Create("Huge", MakeTracks(5000, "h"));
        mixes.Create("Monster", [MakeTracks(1, "m")[0] with { Title = new string('x', 600_000) }]);
        batches = sync.PendingMixes(out tooBig);
        Assert.Equal(["Monster"], tooBig);
        var sent = batches.SelectMany(b => b).ToList();
        Assert.True(sent.Count(r => r.Collection == MixRecords.PartCollection) >= 2);
        Assert.Contains(sent, r => r.Collection == "mix" && r.Id == SharedRecords.MixId(huge.Id));
        Assert.Equal(29, sent.Count(r => r.Collection == "mix"));
    }

    [Fact]
    public void StateFileNamesAreSafe()
    {
        Assert.Equal("library-hub_1-A.json", LibrarySync.StateFileName("hub_1-A"));
        Assert.Matches("^library-[0-9a-f]{24}\\.json$", LibrarySync.StateFileName("../x:y"));
    }

    // MARK: Cover, description, pin (N11)

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0xFF, 0xD9];

    [Fact]
    public void AMixRecordCarriesCoverAboutAndPinAndBack()
    {
        var mix = MixAt(Guid.Parse("6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162"), T0) with
        {
            About = "For the long drive home",
            Cover = Jpeg,
            Pinned = T0.AddSeconds(-60),
        };
        var record = SharedRecords.ForMix(mix);
        var data = (JsonObject)record.Data!;
        Assert.Equal("For the long drive home", data["about"]!.GetValue<string>());
        // Swift's JSONEncoder writes Data as base64 text; the pin as Unix ms.
        Assert.Equal(Convert.ToBase64String(Jpeg), data["cover"]!.GetValue<string>());
        Assert.Equal(T0.AddSeconds(-60).ToUnixTimeMilliseconds(), data["pinned"]!.GetValue<long>());

        // Through the wire as text, the way the hub hands it to the other device.
        var back = SharedRecords.MixFrom(mix.Id, JsonNode.Parse(data.ToJsonString()), record.UpdatedAt);
        Assert.NotNull(back);
        Assert.Equal(mix.About, back.About);
        Assert.Equal(Jpeg, back.Cover);
        Assert.Equal(mix.Pinned, back.Pinned);
        Assert.Equal(mix.Updated, back.Updated);
    }

    [Fact]
    public void AMixRecordWithoutTheNewFieldsStillParsesAndLeavesThemOut()
    {
        var plain = MixAt(Guid.NewGuid(), T0);
        var data = (JsonObject)SharedRecords.ForMix(plain).Data!;
        Assert.False(data.ContainsKey("about"));
        Assert.False(data.ContainsKey("cover"));
        Assert.False(data.ContainsKey("pinned"));

        // An older iPhone's record: just title, tracks and dates.
        var old = SharedRecords.MixFrom(Guid.NewGuid(), JsonNode.Parse($$"""
            {"created":1765000000250,"title":"Road Trip","updated":1765396795000,"tracks":[{{BrightsideJson}}]}
            """));
        Assert.NotNull(old);
        Assert.Null(old.About);
        Assert.Null(old.Cover);
        Assert.Null(old.Pinned);
        // A broken cover is dropped, not an error.
        var broken = SharedRecords.MixFrom(Guid.NewGuid(), JsonNode.Parse("""{"title":"X","tracks":[],"cover":"not base64!","about":""}"""));
        Assert.NotNull(broken);
        Assert.Null(broken.Cover);
        Assert.Null(broken.About);
    }

    [Fact]
    public void ACoverMadeOnThePhoneSurvivesARoundTripThroughThePc()
    {
        // The phone's version arrives, the PC renames it and sends it back: cover, words and pin go with it.
        var store = new MixStore(null, () => T0.AddSeconds(30));
        var id = Guid.NewGuid();
        var fromPhone = SharedRecords.MixFrom(id, JsonNode.Parse($$"""
            {"created":1765000000000,"title":"Phone","updated":1765396795000,"tracks":[],"about":"Made on the phone","cover":"{{Convert.ToBase64String(Jpeg)}}","pinned":1765396700000}
            """))!;
        Assert.True(store.ApplyRemote(fromPhone));
        store.Rename(id, "Renamed on the PC");
        var data = (JsonObject)SharedRecords.ForMix(store.Get(id)!).Data!;
        Assert.Equal("Renamed on the PC", data["title"]!.GetValue<string>());
        Assert.Equal("Made on the phone", data["about"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(Jpeg), data["cover"]!.GetValue<string>());
        Assert.Equal(1_765_396_700_000, data["pinned"]!.GetValue<long>());
    }
}
