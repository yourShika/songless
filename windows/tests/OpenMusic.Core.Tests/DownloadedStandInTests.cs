using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>A song that plays as another service's copy is kept under its own id, with the copy as its audio.</summary>
public sealed class DownloadedStandInTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "openmusic-standin-" + Guid.NewGuid().ToString("N"));

    public DownloadedStandInTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly Track Original = new()
    {
        ProviderID = "sp1", Provider = ProviderId.Spotify, Title = "Song", Artists = [new ArtistRef("artist", "Sample Artist")],
        Extra = new Dictionary<string, string> { ["webURL"] = "https://open.spotify.com/track/sp1" },
    };

    private static readonly Track StandIn = new()
    {
        ProviderID = "yt1", Provider = ProviderId.YouTubeMusic, Title = "Song", Artists = [new ArtistRef("channel", "Sample Artist")],
        Extra = new Dictionary<string, string>
        {
            ["substituteFor"] = "spotify:sp1", ["substituteFrom"] = "spotify", ["webURL"] = "https://open.spotify.com/track/sp1", ["videoType"] = "song",
        },
    };

    private DownloadedSong Made(Track track, string file, int minute = 0, Track? source = null)
    {
        File.WriteAllBytes(Path.Combine(_folder, file), new byte[100]);
        return new DownloadedSong { Track = track, Source = source, File = file, Bytes = 100, Date = DateTimeOffset.UnixEpoch.AddMinutes(minute), LoudnessDb = -3 };
    }

    /// <summary>The index as an older version wrote it.</summary>
    private void WriteIndex(params DownloadedSong[] songs) => File.WriteAllText(Path.Combine(_folder, DownloadStore.IndexFileName), DownloadStore.Encode(songs));

    [Fact]
    public void AStandInIsQueuedAsTheSongItStandsInFor()
    {
        var queue = new DownloadQueue();
        Assert.Equal(1, queue.Enqueue([StandIn, Original]));
        var job = queue.TakeNext()!;
        Assert.Equal(("spotify:sp1", "spotify:sp1", "youtubeMusic:yt1"), (job.Id, job.Track.Id, job.Source!.Id));
        Assert.Null(Assert.Single(job.Track.Artists).Id);
        Assert.Equal("https://open.spotify.com/track/sp1", job.Track.Extra["webURL"]);
        // The copy as the recording it is.
        Assert.Equal(["videoType"], job.Source.Extra.Keys);
        Assert.Null(new DownloadQueue.Job(Original).Source);
        Assert.Same(Original, new DownloadQueue.Job(Original).Track);
        // Asked for again from its download (the file was damaged): still the same copy.
        var saved = new DownloadedSong { Track = job.Track, Source = job.Source, File = "a.m4a" };
        Assert.Equal(["videoType"], new DownloadQueue.Job(saved.PlayableTrack).Source!.Extra.Keys);
        // A service this app doesn't know: it could never be found again.
        Assert.Equal(0, queue.Enqueue([StandIn with { Extra = new Dictionary<string, string> { ["substituteFor"] = "someday:1" } }]));
    }

    /// <summary>Another version was picked since the copy was saved: that one plays with a connection, the saved one without. (Swift:
    /// StandInTests.swift, the same cases.)</summary>
    [Fact]
    public void TheVersionPickedSincePlaysInsteadOfTheSavedOne()
    {
        var saved = new DownloadedSong { Track = Original, Source = StandIn, File = "a.m4a" };
        Assert.True(saved.MakesWayFor(StandIn with { ProviderID = "yt2" }, online: true));
        Assert.False(saved.MakesWayFor(StandIn with { ProviderID = "yt2" }, online: false));
        Assert.False(saved.MakesWayFor(StandIn, online: true));
        Assert.False(saved.MakesWayFor(null, online: true));
    }

    [Fact]
    public void TheCopyIsStillKnownAfterARestart()
    {
        var queue = new DownloadQueue();
        queue.Enqueue([StandIn]);
        Assert.Null(new DownloadLine(new DownloadStore(_folder), new DownloadQueueFile(_folder)).Write([[.. queue.Waiting.Select(j => j.Asked)]], null, []));

        var next = new DownloadQueue();
        next.Enqueue(new DownloadLine(new DownloadStore(_folder), new DownloadQueueFile(_folder)).Read()[0].Songs);
        var job = Assert.Single(next.Waiting);
        Assert.Equal(("spotify:sp1", "youtubeMusic:yt1"), (job.Track.Id, job.Source!.Id));
    }

    [Fact]
    public void ASavedStandInIsFoundPlayedAndRemoved()
    {
        var store = new DownloadStore(_folder);
        store.Save(Made(StandIn, "spotify_sp1.m4a"));
        Assert.True(store.IsDownloaded(StandIn));
        Assert.True(store.IsDownloaded(Original));
        Assert.Equal("youtubeMusic:yt1", store.Get("spotify:sp1")!.PlayableTrack.Id);
        Assert.Equal("spotify:sp1", Assert.Single(new DownloadStore(_folder).All).Id);
        Assert.True(store.Remove(DownloadStore.SongId(StandIn)));
        Assert.False(File.Exists(Path.Combine(_folder, "spotify_sp1.m4a")));
    }

    /// <summary>(Swift: LibraryTests.swift, the same cases.)</summary>
    [Fact]
    public void WhatPlaysForAnOwnFileIsFoundUnderItsMatch()
    {
        var store = new DownloadStore(_folder);
        store.Save(Made(StandIn, "spotify_sp1.m4a"));
        var saved = store.Get("spotify:sp1")!;
        var file = new Track
        {
            ProviderID = "3f0a", Provider = ProviderId.Local, Title = "My Title", Artists = [new ArtistRef(null, "Me")],
            Extra = new Dictionary<string, string> { [OwnShare.LinkKey] = "spotify:sp1" },
        };
        Assert.Equal("local:3f0a", DownloadStore.SongId(file));
        Assert.False(store.IsDownloaded(file));
        // The saved YouTube copy of its match plays for it, and keeps standing in for the file.
        var stand = OwnShare.StandIn(file, saved.PlayableTrack, saved.Track);
        Assert.Equal(("youtubeMusic:yt1", "My Title", "local:3f0a"), (stand.Id, stand.Title, stand.Extra["substituteFor"]));
        Assert.True(OwnShare.IsOwnOrFor(stand));
        Assert.Equal("spotify:sp1", DownloadStore.SongId(stand));
        Assert.True(store.IsDownloaded(stand));
        // The match itself stands in.
        Assert.Equal("spotify:sp1", DownloadStore.SongId(OwnShare.StandIn(file, saved.Track, saved.Track)));
        // One from before the match's id was kept: found under its own.
        Assert.Equal("youtubeMusic:yt2", DownloadStore.SongId(OwnShare.StandIn(file, new OwnMatch(StandIn with { ProviderID = "yt2", Extra = new Dictionary<string, string>() }, false, 0))!));
    }

    /// <summary>Saved under the copy's id before: found again after the next start, and written back. The files stay.</summary>
    [Fact]
    public void OldEntriesAreRepaired()
    {
        var other = new Track { ProviderID = "yt2", Provider = ProviderId.YouTubeMusic, Title = "Other" };
        WriteIndex(Made(StandIn, "spotify_sp1.m4a"), Made(other, "youtubeMusic_yt2.m4a"));
        Assert.Contains("substituteFor", File.ReadAllText(Path.Combine(_folder, DownloadStore.IndexFileName)));

        var store = new DownloadStore(_folder, gathers: TimeSpan.FromMinutes(5));
        Assert.Equal(["spotify:sp1", "youtubeMusic:yt2"], store.All.Select(s => s.Id).Order());
        var song = store.Get("spotify:sp1")!;
        Assert.Equal(("youtubeMusic:yt1", "spotify_sp1.m4a", 100L, -3.0), (song.Source!.Id, song.File, song.Bytes, song.LoudnessDb));
        Assert.Null(store.Problem);
        var written = DownloadStore.Decode(File.ReadAllText(Path.Combine(_folder, DownloadStore.IndexFileName)));
        Assert.Equal(["spotify:sp1", "youtubeMusic:yt2"], written.Select(s => s.Id).Order());
        Assert.Equal(2, Directory.GetFiles(_folder, "*.m4a").Length);
    }

    /// <summary>Saved under both ids: the later one is the song's, and no file goes.</summary>
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void TheLaterOfTwoIsKept(int asItself, int asCopy)
    {
        var match = new Track { ProviderID = "yt9", Provider = ProviderId.YouTubeMusic, Title = "Song" };
        WriteIndex(Made(Original, "spotify_sp1.m4a", asItself, match), Made(StandIn, "spotify_sp1.webm", asCopy));
        var song = Assert.Single(new DownloadStore(_folder).All);
        Assert.Equal(asCopy > asItself ? ("youtubeMusic:yt1", "spotify_sp1.webm") : ("youtubeMusic:yt9", "spotify_sp1.m4a"), (song.Source!.Id, song.File));
        Assert.True(File.Exists(Path.Combine(_folder, "spotify_sp1.m4a")));
        Assert.True(File.Exists(Path.Combine(_folder, "spotify_sp1.webm")));
    }

    /// <summary>The listener's download wasn't found, so Smart Downloads saved the song once more: it stays the listener's, and
    /// doesn't go when they need the space.</summary>
    [Fact]
    public void TheListenersOwnIsntSmartDownloadsNow()
    {
        WriteIndex(Made(StandIn, "spotify_sp1.m4a", 1), Made(Original, "spotify_sp1.m4a", 2, StandIn), Made(Original with { ProviderID = "sp2" }, "spotify_sp2.m4a", 3, StandIn));
        var record = new SmartDownloads.Record { Songs = ["spotify:sp1", "spotify:sp2"] };
        Assert.True(record.Claim(new DownloadStore(_folder).Repaired));
        Assert.Equal(["spotify:sp2"], record.Songs);
        // Once: from then on the index is right.
        Assert.Empty(new DownloadStore(_folder).Repaired);
    }

    /// <summary>The waiting list named it as saved, under the wrong id.</summary>
    [Fact]
    public void WhatTheIndexLackedIsRepairedToo()
    {
        new DownloadQueueFile(_folder).Save([], here: [Made(StandIn, "spotify_sp1.m4a")]);
        var store = new DownloadStore(_folder);
        var waiting = new DownloadLine(store, new DownloadQueueFile(_folder)).Read()[0].Songs;
        Assert.Equal("spotify:sp1", Assert.Single(store.All).Id);
        Assert.Equal(0, new DownloadQueue().Enqueue(waiting, store.IsDownloaded));
    }
}
