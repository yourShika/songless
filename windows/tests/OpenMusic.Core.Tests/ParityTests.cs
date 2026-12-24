using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>The iPhone features ported for parity: service links, songless:// commands, SoundCloud stand-ins and
/// their memory, History forgetting, sharing a Songless playlist.</summary>
public class ParityTests
{
    private static Track Song(string title, string artist, double? duration = 200, ProviderId provider = ProviderId.YouTubeMusic, string id = "x",
        string? uploaderId = null, Dictionary<string, string>? extra = null) => new()
    {
        ProviderID = id, Provider = provider, Title = title, Duration = duration,
        Artists = uploaderId is null ? [new ArtistRef(null, artist)] : [new ArtistRef(uploaderId, artist)],
        Extra = extra ?? new Dictionary<string, string>(),
    };

    // MARK: ServiceLink

    [Theory]
    [InlineData("https://open.spotify.com/track/4uLU6hMCjMI75M1A2tKUQC?si=abc", ServiceLink.Kind.Track, ProviderId.Spotify, "4uLU6hMCjMI75M1A2tKUQC")]
    [InlineData("https://open.spotify.com/intl-de/album/1A2B3c", ServiceLink.Kind.Album, ProviderId.Spotify, "1A2B3c")]
    [InlineData("spotify:playlist:37i9dQZF1DXcBWIGoYBM5M", ServiceLink.Kind.Playlist, ProviderId.Spotify, "37i9dQZF1DXcBWIGoYBM5M")]
    [InlineData("https://open.spotify.com/artist/0OdUWJ0sBjDrqHygGUXeCF", ServiceLink.Kind.Artist, ProviderId.Spotify, "0OdUWJ0sBjDrqHygGUXeCF")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", ServiceLink.Kind.Track, ProviderId.YouTubeMusic, "dQw4w9WgXcQ")]
    [InlineData("https://music.youtube.com/watch?v=dQw4w9WgXcQ&list=RDAMVM", ServiceLink.Kind.Track, ProviderId.YouTubeMusic, "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/playlist?list=PLabc", ServiceLink.Kind.Playlist, ProviderId.YouTubeMusic, "PLabc")]
    [InlineData("https://music.youtube.com/browse/MPREb_xyz", ServiceLink.Kind.Album, ProviderId.YouTubeMusic, "MPREb_xyz")]
    [InlineData("https://music.youtube.com/browse/VLPLabc", ServiceLink.Kind.Playlist, ProviderId.YouTubeMusic, "PLabc")]
    [InlineData("https://music.youtube.com/channel/UC123", ServiceLink.Kind.Artist, ProviderId.YouTubeMusic, "UC123")]
    [InlineData("https://www.youtube.com/shorts/abc123", ServiceLink.Kind.Track, ProviderId.YouTubeMusic, "abc123")]
    public void ServiceLinksParse(string text, ServiceLink.Kind kind, ProviderId service, string id)
    {
        var link = Assert.IsType<ServiceLink.Item>(ServiceLink.Find(text));
        Assert.Equal(new ServiceLink.Item(kind, service, id), link);
    }

    [Fact]
    public void ServiceLinkIsFoundInsideAMessage()
    {
        var link = ServiceLink.Find("Listen to this! \"https://open.spotify.com/track/abc123\" so good");
        Assert.Equal(new ServiceLink.Item(ServiceLink.Kind.Track, ProviderId.Spotify, "abc123"), link);
    }

    [Fact]
    public void SoundCloudAndShortLinks()
    {
        var page = Assert.IsType<ServiceLink.SoundCloudPage>(ServiceLink.Find("https://m.soundcloud.com/artist/song?in=x"));
        Assert.Equal("https://soundcloud.com/artist/song", page.Url.AbsoluteUri);
        Assert.Equal(ProviderId.SoundCloud, page.Provider);
        Assert.Null(ServiceLink.Find("https://soundcloud.com/discover"));
        var short1 = Assert.IsType<ServiceLink.Short>(ServiceLink.Find("https://spotify.link/AbC"));
        Assert.Equal(ProviderId.Spotify, short1.Provider);
        Assert.Equal(ProviderId.SoundCloud, Assert.IsType<ServiceLink.Short>(ServiceLink.Find("https://on.soundcloud.com/x")).Provider);
    }

    [Theory]
    [InlineData("daft punk")]
    [InlineData("https://example.com/track/1")]
    [InlineData("spotify:show:abc")]
    [InlineData("https://open.spotify.com/track/ab-c")]
    [InlineData("")]
    public void NonLinksAreNotServiceLinks(string text) => Assert.Null(ServiceLink.Find(text));

    // MARK: songless:// commands

    [Theory]
    [InlineData("songless://toggle", SonglessCommand.Transport.Toggle)]
    [InlineData("songless://playpause", SonglessCommand.Transport.Toggle)]
    [InlineData("songless://play", SonglessCommand.Transport.Play)]
    [InlineData("songless://pause", SonglessCommand.Transport.Pause)]
    [InlineData("songless://next", SonglessCommand.Transport.Next)]
    [InlineData("SONGLESS://previous", SonglessCommand.Transport.Previous)]
    [InlineData("songless://back", SonglessCommand.Transport.Previous)]
    [InlineData("openmusic://next", SonglessCommand.Transport.Next)]
    public void TransportCommandsParse(string link, SonglessCommand.Transport action) =>
        Assert.Equal(new SonglessCommand.Control(action), SonglessCommand.Parse(new Uri(link)));

    [Fact]
    public void PlaylistLikeAndOpenCommandsParse()
    {
        Assert.IsType<SonglessCommand.Like>(SonglessCommand.Parse(new Uri("songless://like")));
        Assert.Equal(new SonglessCommand.PlayPlaylist("Road Trip", true), SonglessCommand.Parse(new Uri("songless://playlist?name=Road%20Trip&shuffle=1")));
        Assert.Equal(new SonglessCommand.PlayPlaylist("Chill", false), SonglessCommand.Parse(new Uri("songless://playlist?name=Chill")));
        var open = Assert.IsType<SonglessCommand.Open>(SonglessCommand.Parse(new Uri("songless://open?url=https%3A%2F%2Fopen.spotify.com%2Ftrack%2Fabc")));
        Assert.Equal(new ServiceLink.Item(ServiceLink.Kind.Track, ProviderId.Spotify, "abc"), open.Link);
        // Unencoded: the link's own query splits off, the song id stays.
        open = Assert.IsType<SonglessCommand.Open>(SonglessCommand.Parse(new Uri("songless://open?url=https://music.youtube.com/watch?v=abc&list=x")));
        Assert.Equal(new ServiceLink.Item(ServiceLink.Kind.Track, ProviderId.YouTubeMusic, "abc"), open.Link);
    }

    [Theory]
    [InlineData("songless://pair?hub=x&code=1")]
    [InlineData("songless://signin-callback?code=1")]
    [InlineData("songless://open?url=nothing")]
    [InlineData("https://next")]
    public void OtherLinksAreNoCommands(string link) => Assert.Null(SonglessCommand.Parse(new Uri(link)));

    [Fact]
    public void PlaylistNamesMatchExactlyFirstThenByPart()
    {
        string[] titles = ["Road Trip Classics", "road trip", "Chill"];
        Assert.Equal(1, SonglessCommand.MatchPlaylist(titles, "Road Trip"));
        Assert.Equal(0, SonglessCommand.MatchPlaylist(titles, "classics"));
        Assert.Equal(-1, SonglessCommand.MatchPlaylist(titles, "Gym"));
        Assert.Equal(-1, SonglessCommand.MatchPlaylist(titles, ""));
    }

    // MARK: SoundCloud stand-in

    [Fact]
    public void StandInQueriesTryTheArtistFromAnUploadTitle()
    {
        var song = Song("RAZEGOD - Goodnight (Official Video)", "scroll忍");
        var queries = SoundCloudStandIn.Queries(song);
        Assert.Equal("scroll忍 RAZEGOD - Goodnight (Official Video)", queries[0]);
        Assert.Contains("RAZEGOD Goodnight", queries);
        Assert.Contains("Goodnight", queries);
        Assert.Equal("Song", SoundCloudStandIn.BareTitle("Song (feat. X)"));
        Assert.Equal("Song (Remix)", SoundCloudStandIn.BareTitle("Song (Remix) feat. Y"));
    }

    [Fact]
    public void StandInTakesASureFullCopyAndLeavesPreviewsAndOtherVersions()
    {
        var song = Song("Blinding Lights", "The Weeknd", 200);
        var preview = Song("Blinding Lights", "The Weeknd", 200, ProviderId.SoundCloud, "p", "u1", new() { ["policy"] = "SNIP" });
        var remix = Song("Blinding Lights (Remix)", "The Weeknd", 201, ProviderId.SoundCloud, "r", "u1");
        var longer = Song("Blinding Lights", "The Weeknd", 260, ProviderId.SoundCloud, "l", "u1");
        var fan = Song("The Weeknd - Blinding Lights [Free DL]", "some fan", 202, ProviderId.SoundCloud, "f", "u2");
        var own = Song("Blinding Lights", "The Weeknd", 201, ProviderId.SoundCloud, "o", "u3");
        Assert.Null(SoundCloudStandIn.Best([preview, remix, longer], song));
        var best = SoundCloudStandIn.Best([preview, remix, longer, fan, own], song);
        Assert.NotNull(best);
        Assert.Equal("o", best!.Track.ProviderID);
        Assert.Contains("own upload", best.How);
        Assert.Equal("f", SoundCloudStandIn.Best([fan, remix], song)!.Track.ProviderID);
    }

    [Fact]
    public void StandInIsMarkedAsTheOriginal()
    {
        var song = Song("Blinding Lights", "The Weeknd", 200, id: "vid1") with { Album = new AlbumRef("a", "After Hours") };
        var hit = Song("blinding lights (free dl)", "The Weeknd", 203, ProviderId.SoundCloud, "sc1", "u1");
        var marked = SoundCloudStandIn.Mark(hit, song);
        Assert.Equal(ProviderId.SoundCloud, marked.Provider);
        Assert.Equal("sc1", marked.ProviderID);
        Assert.Equal("Blinding Lights", marked.Title);
        Assert.Equal("youtubeMusic:vid1", marked.Extra["substituteFor"]);
        Assert.Equal("youtubeMusic", marked.Extra["substituteFrom"]);
        Assert.Equal("u1", marked.Artists[0].Id);
        Assert.Null(marked.Album!.Id);
    }

    [Fact]
    public void StandInMemoryLastsAWeek()
    {
        var path = Path.Combine(Path.GetTempPath(), "songless-standin-" + Guid.NewGuid() + ".json");
        try
        {
            var now = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            var memory = new SoundCloudStandIn.Memory(path, () => now);
            Assert.Null(memory.Remembered("youtubeMusic:a"));
            memory.Remember(Song("A", "B", provider: ProviderId.SoundCloud, id: "9"), "youtubeMusic:a");
            // A new instance reads the file.
            var again = new SoundCloudStandIn.Memory(path, () => now.AddDays(6));
            Assert.Equal("9", again.Remembered("youtubeMusic:a")!.Track!.ProviderID);
            var later = new SoundCloudStandIn.Memory(path, () => now.AddDays(7.1));
            Assert.Null(later.Remembered("youtubeMusic:a"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>"No copy" holds half an hour and isn't written down: a song looked for at the wrong moment isn't lost for a
    /// week.</summary>
    [Fact]
    public void NoStandInIsForgottenSoon()
    {
        var folder = Directory.CreateTempSubdirectory("songless-standin-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "soundcloud-standins-2.json"), "{}");
            SoundCloudStandIn.MemoryIn(folder).Remember(Song("A", "B", provider: ProviderId.SoundCloud, id: "9"), "youtubeMusic:a");
            Assert.Equal([SoundCloudStandIn.MemoryFile], Directory.GetFiles(folder).Select(Path.GetFileName));

            var now = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            var memory = new SoundCloudStandIn.Memory(Path.Combine(folder, SoundCloudStandIn.MemoryFile), () => now);
            memory.Remember(null, "youtubeMusic:none");
            memory.Remember(null, "youtubeMusic:other");
            now = now.AddMinutes(29);
            Assert.Null(memory.Remembered("youtubeMusic:none")!.Track);
            memory.ForgetNone("youtubeMusic:none");
            Assert.Null(memory.Remembered("youtubeMusic:none"));
            Assert.NotNull(memory.Remembered("youtubeMusic:other"));
            now = now.AddMinutes(1);
            Assert.Null(memory.Remembered("youtubeMusic:other"));
            Assert.DoesNotContain("other", File.ReadAllText(Path.Combine(folder, SoundCloudStandIn.MemoryFile)), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void FindAsyncSearchesAndRemembers() => T.OnMain(async () =>
    {
        var soundcloud = new FakeProvider(ProviderId.SoundCloud);
        var song = Song("Midnight City", "M83", 244, id: "v1");
        soundcloud.SearchResult = new SearchResults { Tracks = [Song("Midnight City", "M83", 243, ProviderId.SoundCloud, "sc", "u1")] };
        var memory = new SoundCloudStandIn.Memory(null);
        var found = await SoundCloudStandIn.FindAsync(soundcloud, song, memory);
        Assert.Equal("sc", found!.ProviderID);
        var searches = soundcloud.Searches;
        soundcloud.SearchResult = new SearchResults();
        Assert.Equal("sc", (await SoundCloudStandIn.FindAsync(soundcloud, song, memory))!.ProviderID);
        Assert.Equal(searches, soundcloud.Searches);
    });

    [Fact]
    public void AFailedSoundCloudSearchIsNotNoCopy() => T.OnMain(async () =>
    {
        var silent = new FakeProvider(ProviderId.SoundCloud) { RefuseSearches = 100 };
        var song = Song("Midnight City", "M83", 244, id: "v1");
        var memory = new SoundCloudStandIn.Memory(null);
        Assert.Null(await SoundCloudStandIn.FindAsync(silent, song, memory));
        await Assert.ThrowsAsync<ProviderException>(() => SoundCloudStandIn.FindAsync(silent, song, memory, throwFailed: true));
        Assert.Null(memory.Remembered(song.Id));
        silent.RefuseSearches = 0;
        Assert.Null(await SoundCloudStandIn.FindAsync(silent, song, memory, throwFailed: true));
        Assert.NotNull(memory.Remembered(song.Id));
    });

    [Theory]
    [InlineData("Sign in to confirm you're not a bot", YouTubeRefusal.BotCheck)]
    [InlineData("Sign in to confirm your age. This video may be inappropriate for some users.", YouTubeRefusal.AgeRestricted)]
    [InlineData("Video unavailable", YouTubeRefusal.Unavailable)]
    [InlineData("This video has been removed by the uploader", YouTubeRefusal.Unavailable)]
    public void YouTubeRefusalsAreRead(string message, YouTubeRefusal refusal) => Assert.Equal(refusal, YouTubeRefusals.From(message));

    [Fact]
    public void NetworkErrorsAreNoRefusal() => Assert.Null(YouTubeRefusals.From("The request timed out."));

    // MARK: History

    [Fact]
    public void ForgottenPlaysStayOutOfHistory()
    {
        var t0 = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var song = Song("A", "B", provider: ProviderId.Spotify, id: "s1");
        var other = Song("C", "D", provider: ProviderId.Spotify, id: "s2");
        var forgetting = new HistoryForgetting();
        forgetting.Forget([new PlayedTrack { Track = song, PlayedAt = t0 }]);
        Assert.True(forgetting.IsForgotten(new PlayedTrack { Track = song, PlayedAt = t0.AddMinutes(4) }));
        Assert.True(forgetting.IsForgotten(new PlayedTrack { Track = song, PlayedAt = t0.AddDays(-1) }));
        Assert.False(forgetting.IsForgotten(new PlayedTrack { Track = song, PlayedAt = t0.AddMinutes(30) }));
        Assert.False(forgetting.IsForgotten(new PlayedTrack { Track = other, PlayedAt = t0 }));
        forgetting.ForgetAll(t0.AddHours(1));
        Assert.True(forgetting.IsForgotten(new PlayedTrack { Track = other, PlayedAt = t0.AddMinutes(59) }));
        Assert.False(forgetting.IsForgotten(new PlayedTrack { Track = other, PlayedAt = t0.AddMinutes(61) }));
    }

    // MARK: Sharing and queues

    [Fact]
    public void MixSharesAsTitleAndSongsWithLinks()
    {
        var mix = new Mix
        {
            Id = Guid.NewGuid(), Title = "Road Trip",
            Tracks = [Song("A", "B", id: "vid"), Song("Lonely", "", provider: ProviderId.Spotify, id: "sp") with { Artists = [] }],
        };
        var lines = MixSharing.ShareText(mix).Split('\n');
        Assert.Equal("Road Trip", lines[0]);
        Assert.Equal("", lines[1]);
        Assert.StartsWith("A — B https://", lines[2]);
        Assert.Contains("vid", lines[2]);
        Assert.StartsWith("Lonely https://open.spotify.com/track/sp", lines[3]);
    }

    [Fact]
    public void QueueTitleNamesItsSource()
    {
        var now = DateTimeOffset.UnixEpoch;
        string Title(PlaybackContext? c) => MixSharing.QueueTitle(c, now, t => t + " Queue", _ => "Queue of today");
        Assert.Equal("Abbey Road Queue", Title(new PlaybackContext(PlaybackContextKind.Album, "Abbey Road", "x")));
        Assert.Equal("Queue of today", Title(new PlaybackContext(PlaybackContextKind.Autoplay, "Autoplay", "x")));
        Assert.Equal("Queue of today", Title(null));
    }

    [Fact]
    public void CollectionDownloadsCount()
    {
        var tracks = new[] { Song("a", "x", id: "1"), Song("b", "x", id: "2"), Song("c", "x", id: "3") with { IsPlayable = false }, Song("d", "x", id: "4") };
        var state = CollectionDownloads.Of(tracks, t => t.ProviderID == "1", t => t.ProviderID == "2");
        Assert.Equal(new CollectionDownloads(1, 1, 3), state);
        Assert.False(state.IsComplete);
        Assert.True(state.IsDownloading);
        Assert.Equal("mix:" + Guid.Empty.ToString().ToUpperInvariant(), KeptCollection.Of(new Mix { Id = Guid.Empty, Title = "m" }).Id);
    }

    // MARK: Links on the command line, Spotify wake

    [Fact]
    public void LinksAreFoundOnACommandLine()
    {
        Assert.Equal("songless://next", SonglessCommand.FindLink("--jump x \"songless://next\"")!.OriginalString);
        var quoted = SonglessCommand.FindLink("\"songless://playlist?name=Road Trip&shuffle=1\"");
        Assert.Equal(new SonglessCommand.PlayPlaylist("Road Trip", true), SonglessCommand.Parse(quoted!));
        Assert.Null(SonglessCommand.FindLink("--demo --size 800x600"));
        Assert.True(SonglessCommand.Parse(new Uri("songless://next"))!.StaysInBackground);
        Assert.True(SonglessCommand.Parse(new Uri("songless://like"))!.StaysInBackground);
        Assert.False(SonglessCommand.Parse(new Uri("songless://playlist?name=x"))!.StaysInBackground);
    }

    [Fact]
    public void SpotifyWakesOnlyWhenNothingCanPlay()
    {
        var here = "MYPC";
        var phone = new OpenMusic.Providers.Spotify.SpotifyConnectEngine.Device("1", "Phone", "Smartphone", false);
        var pc = new OpenMusic.Providers.Spotify.SpotifyConnectEngine.Device("2", "mypc", "Computer", false);
        var activeSpeaker = new OpenMusic.Providers.Spotify.SpotifyConnectEngine.Device("3", "Kitchen", "Speaker", true);
        Assert.True(OpenMusic.Providers.Spotify.SpotifyConnectEngine.NeedsWake([], here));
        Assert.True(OpenMusic.Providers.Spotify.SpotifyConnectEngine.NeedsWake([phone], here));
        Assert.False(OpenMusic.Providers.Spotify.SpotifyConnectEngine.NeedsWake([phone, pc], here));
        Assert.False(OpenMusic.Providers.Spotify.SpotifyConnectEngine.NeedsWake([phone, activeSpeaker], here));
        Assert.Equal("2", OpenMusic.Providers.Spotify.SpotifyConnectEngine.Pick([activeSpeaker, phone, pc], here)!.Id);
        Assert.Equal("3", OpenMusic.Providers.Spotify.SpotifyConnectEngine.Pick([phone, activeSpeaker], here)!.Id);
        Assert.Null(OpenMusic.Providers.Spotify.SpotifyConnectEngine.Pick([], here));
    }

    [Fact]
    public void DownloadsKeepTheirCanvasClip()
    {
        var song = new DownloadedSong { Track = Song("Clip", "Artist", id: "c1"), File = "youtubeMusic_c1.m4a", Bytes = 5, Date = DateTimeOffset.UnixEpoch, CanvasFile = "youtubeMusic_c1-canvas.mp4" };
        var back = DownloadStore.Decode(DownloadStore.Encode([song])).Single();
        Assert.Equal("youtubeMusic_c1-canvas.mp4", back.CanvasFile);
        var plain = DownloadStore.Decode(DownloadStore.Encode([song with { CanvasFile = null }])).Single();
        Assert.Null(plain.CanvasFile);
        Assert.DoesNotContain("canvasFile", DownloadStore.Encode([song with { CanvasFile = null }]));
    }

    /// <summary>Sound Check works with the file too; older downloads have no loudness and stay as they are.</summary>
    [Fact]
    public void DownloadsKeepTheirLoudness()
    {
        var song = new DownloadedSong { Track = Song("Loud", "Artist", id: "l1"), File = "youtubeMusic_l1.m4a", Bytes = 5, Date = DateTimeOffset.UnixEpoch, LoudnessDb = 6.25 };
        var json = DownloadStore.Encode([song]);
        Assert.Contains("\"loudnessDB\": 6.25", json);
        Assert.Equal(6.25, DownloadStore.Decode(json).Single().LoudnessDb);
        var old = DownloadStore.Encode([song with { LoudnessDb = null }]);
        Assert.DoesNotContain("loudnessDB", old);
        Assert.Null(DownloadStore.Decode(old).Single().LoudnessDb);
    }

    /// <summary>"From your iPhone" is still there after a restart; older downloads don't say.</summary>
    [Fact]
    public void DownloadsKeepWhichDeviceTheyCameFrom()
    {
        var song = new DownloadedSong { Track = Song("Given", "Artist", id: "g1"), File = "youtubeMusic_g1.m4a", Bytes = 5, Date = DateTimeOffset.UnixEpoch, FromDevice = "iphone" };
        var json = DownloadStore.Encode([song]);
        Assert.Contains("\"fromDevice\": \"iphone\"", json);
        Assert.Equal("iphone", DownloadStore.Decode(json).Single().FromDevice);
        var old = DownloadStore.Encode([song with { FromDevice = null }]);
        Assert.DoesNotContain("fromDevice", old);
        Assert.Null(DownloadStore.Decode(old).Single().FromDevice);
    }
}
