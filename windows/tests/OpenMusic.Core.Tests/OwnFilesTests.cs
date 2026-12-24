using System.Text.Json.Nodes;
using OpenMusic.Core.Discord;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>The listener's own files in the rest of the app: the player, downloads, links, playlist files, backups, Discord and
/// Convert Playlist (docs/own-files.md).</summary>
public class OwnFilesTests
{
    /// <summary>A file as playlists and the queue hold it, with its match's picture.</summary>
    private static Track Own(string id, string? title = null) => new()
    {
        ProviderID = id, Provider = ProviderId.Local, Title = title ?? "Testton " + id, Artists = [new ArtistRef(null, "Testkünstler")], Album = new AlbumRef(null, "Testalbum"), Duration = 200,
        Artwork = new Artwork([.. OwnCover.Of(id).Images, new ArtworkImage(new Uri("https://i.ytimg.com/vi/x/hqdefault.jpg"))]),
    };

    private static readonly Track Match = new()
    {
        ProviderID = "m1", Provider = ProviderId.YouTubeMusic, Title = "Testton (Official Audio)", Artists = [new ArtistRef("UC1", "Testkünstler")], Duration = 201,
        Artwork = new Artwork([new ArtworkImage(new Uri("https://i.ytimg.com/vi/m1/hqdefault.jpg"))]),
    };

    // MARK: Downloads

    [Fact]
    public void OwnFilesDontCountAsDownloads()
    {
        var cases = MixMergeTests.Fixture("own-downloads");
        Assert.True(cases["lists"]!.AsArray().Count >= 6);
        foreach (var c in cases["lists"]!.AsArray())
        {
            var states = c!["songs"]!.AsArray().Select((s, i) => (Song: new Track { ProviderID = $"{i}", Provider = ProviderIdExtensions.Parse((string)s![0]!)!.Value, Title = "T" }, State: (string)s[1]!)).ToList();
            string State(Track song) => states.First(s => s.Song.Id == song.Id).State;
            var row = CollectionDownloads.Of(states.Select(s => s.Song), t => State(t) == "saved", t => State(t) == "waiting");
            var expect = c["expect"]!;
            // (that only failed ones are left is the download center's to say)
            var state = row.Total == 0 ? null : row.IsComplete ? "downloaded" : row.IsDownloading ? "downloading" : (string?)expect["state"] == "onlyFailuresLeft" ? "onlyFailuresLeft" : "open";
            Assert.True((string?)expect["state"] == state, $"{c["name"]}: {state}");
            if (state is not null) Assert.Equal(((int)expect["done"]!, (int)expect["count"]!), (row.Done, row.Total));
        }
        foreach (var c in cases["queue"]!.AsArray())
        {
            var songs = c!["songs"]!.AsArray().Select(s => (string)s!).Select(id => new Track
            {
                ProviderID = id[(id.IndexOf(':') + 1)..], Provider = ProviderIdExtensions.Parse(id[..id.IndexOf(':')])!.Value, Title = "T",
                Extra = (string?)c["standsFor"]?[id] is { } original ? new Dictionary<string, string> { ["substituteFor"] = original } : [],
            });
            Assert.True(c["expect"]!.AsArray().Select(s => (string)s!).SequenceEqual(CollectionDownloads.Downloadable(songs).Select(s => s.Id)), (string)c["name"]!);
        }
    }

    // MARK: Out of the app

    [Fact]
    public void AFileHasNoPageAndSharesItsMatch()
    {
        var own = Own("a");
        Assert.Null(WebLinks.For(MediaItem.Of(own)));
        Assert.Null(WebLinks.OfPlaying(own));
        Assert.All(new[] { ProviderId.Local }, p => Assert.Null(WebLinks.For(MediaItem.Of(new Album { Provider = p, ProviderID = "x", Title = "T" }))));
        var mix = new Mix { Id = Guid.NewGuid(), Title = "Meine", Tracks = [own] };
        Assert.DoesNotContain("http", MixSharing.ShareText(mix), StringComparison.Ordinal);
        Assert.Contains("m1", MixSharing.ShareText(mix, _ => Match), StringComparison.Ordinal);
    }

    [Fact]
    public void APlaylistFileHasTheMatchOrOnlyTheName()
    {
        var (own, matched) = (PlaylistFileEntry.Of(Own("a"), null), PlaylistFileEntry.Of(Own("a"), Match));
        Assert.Equal(("Testton a", "Testkünstler", "", ""), (own.Title, own.Artist, own.Link, own.Service));
        Assert.Equal(PlaylistFileEntry.Of(Match), matched);
        // A service's song is itself, whatever is said beside it.
        Assert.Equal(PlaylistFileEntry.Of(Match), PlaylistFileEntry.Of(Match, Own("a")));
        foreach (var text in new[] { PlaylistFiles.WriteM3U8("P", [own]), PlaylistFiles.WriteCsv([own]) })
        {
            Assert.DoesNotContain("local", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("songless-own", text, StringComparison.Ordinal);
            Assert.Contains("Testton a", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ASonglessFileWithSomebodysOwnFileIsReadWithoutIt()
    {
        var file = SharedPlaylist.Of(new Mix { Id = Guid.NewGuid(), Title = "T", Tracks = [Match, MakeTracks(1, provider: ProviderId.Spotify)[0]] }, new FlowSettings());
        var text = System.Text.Encoding.UTF8.GetString(file.Encode(DateTimeOffset.UnixEpoch));
        Assert.Equal(2, SharedPlaylist.Read(System.Text.Encoding.UTF8.GetBytes(text)).Tracks.Count);
        var foreign = SharedPlaylist.Read(System.Text.Encoding.UTF8.GetBytes(text.Replace("youtubeMusic", "local", StringComparison.Ordinal)));
        Assert.Equal("spotify:t0", Assert.Single(foreign.Tracks).Id);
        Assert.Equal(1, foreign.Skipped);
    }

    [Fact]
    public void TheBackupKeepsTheSwitch()
    {
        Assert.True(new BackupState().OwnLookup);
        var state = new BackupState();
        BackupSettings.Read(BackupSettings.Write(new BackupState { OwnLookup = false }), state);
        Assert.False(state.OwnLookup);
        // A backup from before leaves it as it is.
        var older = BackupSettings.Write(new BackupState());
        older.Remove("own.lookup");
        BackupSettings.Read(older, state);
        Assert.False(state.OwnLookup);
    }

    // MARK: Discord

    private sealed class Playing : INowPlayingSource
    {
        public NowPlayingSnapshot? Current { get; set; }
        public event Action? Changed { add { } remove { } }
    }

    private sealed class Profile : IDiscordStatus
    {
        public DiscordSong? Last { get; private set; }
        public void Pump() { }
        public void Show(DiscordSong song, Action<string?> done) => (Last, _) = (song, 0);
        public void Clear() { }
        public void Dispose() { }
    }

    [Fact]
    public void DiscordShowsTheMatchOrOnlyTheName()
    {
        DiscordSong Shown(Track track, Track? match)
        {
            var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
            var profile = new Profile();
            var status = new DiscordStatus(new Playing { Current = new NowPlayingSnapshot { Track = track, Duration = 200, IsPlaying = true, Rate = 1 } }, _ => { })
            {
                Clock = () => now, MatchOf = song => song.Id == "local:a" ? match : null,
            };
            status.Start(() => profile);
            status.Soon(now: true);
            for (var i = 0; i < 20; i++)
            {
                now = now.AddSeconds(0.5);
                status.Tick();
            }
            return profile.Last!;
        }
        Assert.Equal(("Testton a", "Testkünstler", null, null, null), Shown(Own("a"), null) is var bare ? (bare.Title, bare.Artist, bare.Album, bare.Cover, bare.Link) : default);
        foreach (var playing in new[] { Own("a"), OwnShare.StandIn(Own("a"), new OwnMatch(Match, false, 1))! })
        {
            var song = Shown(playing, Match);
            Assert.Equal(("Testton", "https://i.ytimg.com/vi/m1/hqdefault.jpg"), (song.Title, song.Cover));
            Assert.Contains("m1", song.Link, StringComparison.Ordinal);
        }
        // As before for a service's song.
        Assert.Equal(("Testton", "https://i.ytimg.com/vi/m1/hqdefault.jpg"), Shown(Match, null) is var plain ? (plain.Title, plain.Cover) : default);
    }

    // MARK: Convert Playlist

    [Fact]
    public async Task ConvertTakesTheMatch()
    {
        var target = new FakeProvider { SearchResult = new SearchResults { Tracks = [Match with { ProviderID = "found", Title = "Testton b", Duration = 200 }] } };
        var memory = new ConvertMemory(null);
        var session = new ConvertSession("Mine", "mix:x", [Own("a"), Own("b")], target, memory, new ConvertJobs(null)) { MatchOf = song => song.Id == "local:a" ? Match : null };
        await session.MatchAsync();
        Assert.Equal(["youtubeMusic:m1", "youtubeMusic:found"], session.Included.Select(t => t.Id));
        Assert.Equal(1, target.Searches);
        // Another match later counts; what was looked for is remembered.
        session.Remember();
        Assert.Null(memory.Choice(Own("a"), ProviderId.YouTubeMusic));
        Assert.NotNull(memory.Choice(Own("b"), ProviderId.YouTubeMusic));
    }

    // MARK: The player

    private static (PlayerController Player, FakeProvider YouTube, FakeProvider Spotify) Make(params string[] matched)
    {
        var player = new PlayerController();
        var youtube = new FakeProvider();
        var spotify = new FakeProvider(ProviderId.Spotify);
        player.Register(youtube);
        player.Register(spotify);
        player.Register(new OwnFilesProvider(youtube.Engine));
        player.MatchOf = song => matched.Contains(song.Id) ? Match : null;
        return (player, youtube, spotify);
    }

    [Fact]
    public void AFilePlaysOnTheServicesEngine() => OnMain(async () =>
    {
        var (player, youtube, _) = Make();
        player.Play([Own("a"), MakeTracks(1)[0], Own("b")]);
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Playing && youtube.Engine.LastPrepared.Id == "youtubeMusic:t0"));
        Assert.Equal("local:a", youtube.Engine.Loads[0].TrackId);
        player.Next();
        // Prepared too, so that Flow and a crossfade go into it.
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "local:b"));
        Assert.Equal(0, youtube.Searches);
    });

    [Fact]
    public void AFileThatIsGonePlaysItsMatchAtOnce() => OnMain(async () =>
    {
        var (player, youtube, _) = Make("local:a", "local:b");
        // As the apps set it.
        player.PlaysElsewhere = song => song.IsOwn && OwnShare.PlaysElsewhere(isHere: false, new OwnMatch(player.MatchOf!(song), false, 1));
        Task<Track?> Copy(Track song) => Task.FromResult(OwnShare.StandIn(song, new OwnMatch(player.MatchOf!(song), false, 1)));
        player.Substitute = (song, _) => Copy(song);
        player.StandInAhead = (song, _) => Copy(song);
        player.Play([Own("a"), MakeTracks(1)[0], Own("b")]);
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Playing));
        Assert.Equal((Match.Id, "Testton a", "local:a"), (player.Current!.Id, player.Current.Title, player.Current.Extra["substituteFor"]));
        Assert.Equal(["youtubeMusic:m1"], youtube.Engine.Loads.Select(l => l.TrackId));
        player.Next();
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "youtubeMusic:m1"));
        Assert.Equal(0, youtube.Searches);
    });

    [Fact]
    public void ARadioStartsFromTheMatch() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make("local:a");
        youtube.RadioResult = [Match, .. MakeTracks(3, prefix: "r")];
        await player.PlayRadioAsync(Own("a"));
        Assert.Equal(["youtubeMusic:m1"], youtube.RadioCalls);
        Assert.Equal(["local:a", "youtubeMusic:r0", "youtubeMusic:r1", "youtubeMusic:r2"], player.Queue.Select(e => e.Track.Id));
        // What other devices get to see is the match's.
        Assert.Equal(PlaybackContext.Radio("Testton a", "m1", ProviderId.YouTubeMusic), player.CurrentContext);
        Assert.Empty(spotify.RadioCalls);
        // Without one the song plays by itself.
        await player.PlayRadioAsync(Own("b"));
        Assert.Equal(["local:b"], player.Queue.Select(e => e.Track.Id));
        Assert.Single(youtube.RadioCalls);
    });

    [Fact]
    public void AutoplayGoesOnFromTheMatchOrTheLastSongOfAService() => OnMain(async () =>
    {
        var (player, youtube, _) = Make("local:a");
        player.OnAutoplayWithoutMatch = _ => Assert.Fail("there is something to start from");
        player.Autoplay = true;
        youtube.RadioResult = MakeTracks(3, prefix: "r");
        player.Play([Own("a")]);
        Assert.True(await WaitUntil(() => player.Queue.Count(e => e.IsAutoplay) == 3));
        Assert.Equal(["youtubeMusic:m1"], youtube.RadioCalls);

        youtube.RadioCalls.Clear();
        player.Play([MakeTracks(1, prefix: "s")[0], Own("b"), Own("c")]);
        Assert.True(await WaitUntil(() => youtube.RadioCalls.Count > 0 || player.CurrentIndex == 0 && player.State == PlaybackState.Playing));
        player.Next();
        Assert.True(await WaitUntil(() => player.Queue.Any(e => e.IsAutoplay)));
        Assert.Equal(["youtubeMusic:s0"], youtube.RadioCalls);
    });

    [Fact]
    public void WithoutAnyMatchAutoplayEndsAndSaysSoOnce() => OnMain(async () =>
    {
        var (player, youtube, _) = Make();
        var told = new List<string>();
        player.OnAutoplayWithoutMatch = song => told.Add(song.Id);
        player.Autoplay = true;
        player.Play([Own("a"), Own("b")]);
        await player.SettleAsync();
        Assert.Empty(told);
        player.Next();
        await player.SettleAsync();
        Assert.Empty(told);
        youtube.Engine.OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Ended));
        Assert.Equal(["local:b"], told);
        Assert.Empty(youtube.RadioCalls);
        // Without Autoplay the end is simply the end.
        told.Clear();
        player.Autoplay = false;
        player.Play([Own("a")]);
        await player.SettleAsync();
        youtube.Engine.OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Ended));
        Assert.Empty(told);
    });

    [Fact]
    public async Task ThePlayersProviderCanDoNothingElse()
    {
        var own = new OwnFilesProvider(new FakeEngine());
        Assert.Equal((ProviderId.Local, ProviderCapabilities.Playback), (own.Id, own.Capabilities));
        Assert.False(own.AuthStatus.IsSignedIn);
        foreach (var ask in new Func<Task>[]
        {
            () => own.SearchAsync("x", SearchScope.Songs), () => own.RadioAsync(Own("a")), () => own.RadioAsync("a"), () => own.LyricsAsync(Own("a")), () => own.TrackAsync("a"),
            () => own.SetLikedAsync(Own("a"), true), () => own.LibraryAsync(LibraryKind.Playlists, null), () => own.AlbumAsync("a"),
        })
            Assert.Equal(ProviderErrorKind.NotSupported, (await Assert.ThrowsAsync<ProviderException>(ask)).Kind);
    }

    [Fact]
    public void AFileOrAnAndroidAddressIsLocal()
    {
        Assert.True(new PlayableStream(new Uri("file:///X:/Test/1.mp3")).IsLocal);
        Assert.True(new PlayableStream(new Uri("content://com.android.externalstorage.documents/tree/x")).IsLocal);
        Assert.False(new PlayableStream(new Uri("https://example.com/1.mp3")).IsLocal);
    }

    [Fact]
    public void YourFilesAreFoundAfterThePlaylists()
    {
        var mix = new Mix { Id = Guid.NewGuid(), Title = "Meine", Tracks = [Own("a")] };
        var found = YourMusicResults.Search("testton", [mix], [], [], [], own: [Own("a"), Own("b")]);
        Assert.Equal(["local:a", "local:b"], found.Tracks.Select(t => t.Id));
        Assert.Equal(["local:a"], YourMusicResults.Search("testton", [mix], [], [], []).Tracks.Select(t => t.Id));
    }
}
