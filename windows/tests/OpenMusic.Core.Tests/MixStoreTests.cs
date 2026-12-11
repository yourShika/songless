using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Songless playlists and the backup file: the iPhone's JSON in, the same JSON out.</summary>
public class MixStoreTests
{
    // What the iPhone writes (JSONEncoder: .iso8601 dates, sortedKeys, a SettingValue enum per setting).
    private const string IPhoneBackup = """
    {
      "created" : "2026-11-30T18:04:11Z",
      "history" : [
        {
          "playedAt" : "2026-11-30T17:58:02Z",
          "track" : { "artists" : [ { "id" : "a1", "name" : "Olivia Rodrigo" } ], "duration" : 210, "isExplicit" : false, "isPlayable" : true, "provider" : "spotify", "providerID" : "sp1", "title" : "the cure" }
        }
      ],
      "playlists" : [
        {
          "created" : "2026-11-01T10:00:00Z",
          "id" : "6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162",
          "title" : "Mixed",
          "tracks" : [
            { "artists" : [ { "name" : "A" } ], "isExplicit" : false, "isPlayable" : true, "provider" : "youtubeMusic", "providerID" : "yt1", "title" : "One" },
            { "artists" : [ { "name" : "B" } ], "isExplicit" : false, "isPlayable" : true, "provider" : "soundcloud", "providerID" : "sc1", "title" : "Two" }
          ],
          "updated" : "2026-11-02T10:00:00Z"
        }
      ],
      "settings" : {
        "playback.autoplay" : { "bool" : { "_0" : true } },
        "playback.crossfadeCurve" : { "text" : { "_0" : "gentle" } },
        "playback.crossfadeSeconds" : { "number" : { "_0" : 6 } }
      },
      "version" : 1
    }
    """;

    [Fact]
    public void ReadsAnIPhoneBackup()
    {
        var backup = SonglessBackup.Decode(IPhoneBackup);
        var mix = Assert.Single(backup.Playlists);
        Assert.Equal("Mixed", mix.Title);
        Assert.Equal([ProviderId.YouTubeMusic, ProviderId.SoundCloud], mix.Tracks.Select(t => t.Provider));
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero), mix.Updated);
        Assert.Equal(ProviderId.Spotify, Assert.Single(backup.History).Track.Provider);
        Assert.Equal(true, backup.Settings["playback.autoplay"]);
        Assert.Equal("gentle", backup.Settings["playback.crossfadeCurve"]);
        Assert.Equal(6.0, backup.Settings["playback.crossfadeSeconds"]);
    }

    [Fact]
    public void WritesWhatItReads()
    {
        var backup = SonglessBackup.Decode(IPhoneBackup);
        var again = SonglessBackup.Decode(backup.Encode());
        Assert.Equal(backup.Playlists[0].Id, again.Playlists[0].Id);
        Assert.Equal(backup.Playlists[0].Tracks.Select(t => t.Id), again.Playlists[0].Tracks.Select(t => t.Id));
        Assert.Equal(backup.Settings.OrderBy(p => p.Key), again.Settings.OrderBy(p => p.Key));
        var json = backup.Encode();
        Assert.Contains("\"id\": \"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162\"", json); // uppercase, as Swift's UUID writes it
        Assert.Contains("\"created\": \"2026-11-30T18:04:11Z\"", json);              // ISO 8601, whole seconds
        Assert.Contains("\"bool\": {", json);
    }

    [Fact]
    public void AddsOnlyNewSongsAndSaves()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mixes-{Guid.NewGuid():N}.json");
        try
        {
            var store = new MixStore(path);
            var tracks = MakeTracks(3);
            var mix = store.Create("  Road  ", tracks.Take(2));
            Assert.Equal("Road", mix.Title);
            Assert.Equal(1, store.Add(tracks, mix.Id));
            store.Move(mix.Id, 2, 0);
            var reopened = new MixStore(path);
            Assert.Equal([tracks[2].Id, tracks[0].Id, tracks[1].Id], reopened.Get(mix.Id)!.Tracks.Select(t => t.Id));
            store.Remove(tracks[0], mix.Id);
            Assert.Equal(2, new MixStore(path).Get(mix.Id)!.Tracks.Count);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void RestoreMergesById()
    {
        var store = new MixStore(null);
        var mine = store.Create("Mine");
        var backup = SonglessBackup.Decode(IPhoneBackup);
        store.Restore(backup.Playlists);
        store.Restore(backup.Playlists);
        Assert.Equal(2, store.All.Count);
        Assert.NotNull(store.Get(mine.Id));
    }

    [Fact]
    public void EditPinAndTheJsonOfTheIPhone()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mixes-{Guid.NewGuid():N}.json");
        try
        {
            var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
            var store = new MixStore(path, () => now);
            var a = store.Create("A");
            now = now.AddMinutes(1);
            var b = store.Create("B");
            now = now.AddMinutes(1);
            var c = store.Create("C");
            Assert.Equal(["C", "B", "A"], store.Sorted.Select(m => m.Title));

            // Pinned first, in the order pinned; the rest newest first.
            now = now.AddMinutes(1);
            store.SetPinned(a.Id, true);
            store.SetPinned(b.Id, true); // the same second: still after A
            Assert.Equal(["A", "B", "C"], store.Sorted.Select(m => m.Title));
            Assert.True(store.Get(b.Id)!.Pinned > store.Get(a.Id)!.Pinned);
            store.SetPinned(a.Id, false);
            Assert.Equal("B", store.Sorted[0].Title);

            byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xD9];
            store.Edit(c.Id, "  C two ", "  late nights  ", jpeg);
            var edited = store.Get(c.Id)!;
            Assert.Equal("C two", edited.Title);
            Assert.Equal("late nights", edited.About);
            Assert.Equal(jpeg, edited.Cover);
            store.Edit(c.Id, "", "", null); // an empty name keeps the name; null keeps the cover; empty words clear them
            Assert.Equal("C two", store.Get(c.Id)!.Title);
            Assert.Null(store.Get(c.Id)!.About);
            Assert.Equal(jpeg, store.Get(c.Id)!.Cover);
            store.Edit(c.Id, "C two", "again", []);
            Assert.Null(store.Get(c.Id)!.Cover);
            store.Edit(c.Id, "C two", "again", jpeg);

            // On disk as the iPhone writes it: base64 cover, ISO 8601 pin, nothing for unset fields.
            var json = File.ReadAllText(path);
            Assert.Contains("\"cover\": \"/9j/2Q==\"", json);
            Assert.Contains("\"about\": \"again\"", json);
            Assert.Contains("\"pinned\": \"2026-12-01T10:03:01Z\"", json);
            var reopened = new MixStore(path);
            Assert.Equal(store.Sorted.Select(m => m.Id), reopened.Sorted.Select(m => m.Id));
            Assert.Equal(jpeg, reopened.Get(c.Id)!.Cover);
            Assert.Equal("again", reopened.Get(c.Id)!.About);
            Assert.Equal(store.Get(b.Id)!.Pinned, reopened.Get(b.Id)!.Pinned);
            Assert.Null(reopened.Get(a.Id)!.Pinned);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bak");
            File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "mixes-removed.json"));
        }
    }

    [Fact]
    public void ReadsAnIPhoneMixWithCoverAboutAndPin()
    {
        // MixStore.swift's JSONEncoder (.iso8601): Data as base64, the optional keys only when set.
        const string json = """
        [
          {
            "about" : "Sunday mornings",
            "cover" : "/9j/2Q==",
            "created" : "2026-11-01T10:00:00Z",
            "id" : "6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162",
            "pinned" : "2026-11-03T08:30:00Z",
            "title" : "Slow",
            "tracks" : [],
            "updated" : "2026-11-03T08:30:00Z"
          },
          { "created" : "2026-11-01T10:00:00Z", "id" : "0C9B8A7F-6E5D-4C3B-2A19-08F7E6D5C4B3", "title" : "Plain", "tracks" : [], "updated" : "2026-11-02T10:00:00Z" }
        ]
        """;
        var mixes = MixStore.Decode(json);
        Assert.Equal("Sunday mornings", mixes[0].About);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, mixes[0].Cover);
        Assert.Equal(new DateTimeOffset(2026, 11, 3, 8, 30, 0, TimeSpan.Zero), mixes[0].Pinned);
        Assert.Null(mixes[1].About);
        Assert.Null(mixes[1].Cover);
        Assert.Null(mixes[1].Pinned);
        var again = MixStore.Decode(MixStore.Encode(mixes));
        Assert.Equal(mixes[0].Cover, again[0].Cover);
        Assert.Equal(mixes[0].Pinned, again[0].Pinned);
        Assert.DoesNotContain("pinned", MixStore.Encode([mixes[1]]));
    }
}
