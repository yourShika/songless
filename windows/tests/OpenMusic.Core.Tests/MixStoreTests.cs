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
}
