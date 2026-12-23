using OpenMusic.Providers.YouTube;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>A song a service can't play plays another service's copy in its place (iOS PlayerController.substitute),
/// and SongMatcher picks that copy.</summary>
public class StandInTests
{
    private static (PlayerController, FakeProvider, FakeProvider) Make()
    {
        var player = new PlayerController();
        var youtube = new FakeProvider();
        var spotify = new FakeProvider(ProviderId.Spotify);
        player.Register(youtube);
        player.Register(spotify);
        return (player, youtube, spotify);
    }

    private static Track StandIn(Track original) => new()
    {
        ProviderID = "yt-" + original.ProviderID, Provider = ProviderId.YouTubeMusic, Title = original.Title, Artists = original.Artists,
        Duration = original.Duration, Extra = new Dictionary<string, string> { ["substituteFor"] = original.Id, ["substituteFrom"] = "spotify" },
    };

    [Fact]
    public void FailedSongPlaysItsStandInAtTheSamePlace() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(3, provider: ProviderId.Spotify);
        spotify.Engine.FailingIds = [tracks[0].Id];
        var asked = new List<string>();
        player.Substitute = (track, error) =>
        {
            asked.Add(track.Id);
            return Task.FromResult<Track?>(StandIn(track));
        };
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Provider == ProviderId.YouTubeMusic && player.State == PlaybackState.Playing));
        Assert.Equal(0, player.CurrentIndex);
        Assert.Equal("youtubeMusic:yt-t0", player.Current?.Id);
        Assert.Equal([tracks[0].Id], asked);
        Assert.Single(youtube.Engine.Loads);
        // The rest of the queue stays Spotify's.
        Assert.Equal(ProviderId.Spotify, player.Queue[1].Track.Provider);
    });

    [Fact]
    public void TheNextSongsStandInIsPreparedAhead() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(3, provider: ProviderId.Spotify);
        spotify.Engine.FailingIds = [tracks[0].Id];
        var substituted = new List<string>();
        player.Substitute = (track, _) =>
        {
            substituted.Add(track.Id);
            return Task.FromResult<Track?>(StandIn(track));
        };
        var askedAhead = new List<(string Next, string Current)>();
        player.StandInAhead = (next, current) =>
        {
            askedAhead.Add((next.Id, current.Id));
            // As the app does: only while the current song plays from its stand-in.
            return Task.FromResult(current.Extra.ContainsKey("substituteFor") ? StandIn(next) : null);
        };
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Provider == ProviderId.YouTubeMusic && player.State == PlaybackState.Playing));
        // The next entry holds its stand-in, and the playing engine prepares that (so Flow can blend into it).
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "youtubeMusic:yt-t1"));
        Assert.Equal("youtubeMusic:yt-t1", player.Queue[1].Track.Id);
        Assert.Contains((tracks[1].Id, "youtubeMusic:yt-t0"), askedAhead);
        // At the end the controller loads the very song the engine handed over; Spotify isn't tried for it.
        youtube.Engine.Finish();
        Assert.True(await WaitUntil(() => player.CurrentIndex == 1 && player.State == PlaybackState.Playing));
        Assert.Equal("youtubeMusic:yt-t1", youtube.Engine.LastLoad?.TrackId);
        Assert.DoesNotContain(spotify.Engine.Loads, l => l.TrackId == tracks[1].Id);
        Assert.Equal([tracks[0].Id], substituted);
        // And the one after it the same way, each entry asked once.
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "youtubeMusic:yt-t2"));
        Assert.Single(askedAhead, a => a.Next == tracks[2].Id);
    });

    [Fact]
    public void AServiceThatOnlyShowsSongsIsNeverAsked() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(3, provider: ProviderId.Spotify);
        var substituted = new List<string>();
        var failed = new List<string>();
        player.Substitute = (track, _) =>
        {
            substituted.Add(track.Id);
            return Task.FromResult<Track?>(track.Id == tracks[2].Id ? null : StandIn(track));
        };
        player.PlaysElsewhere = track => track.Provider == ProviderId.Spotify;
        player.OnLoadFailure = f => failed.Add(f.Track.Id);
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Id == "youtubeMusic:yt-t0" && player.State == PlaybackState.Playing));
        Assert.Empty(spotify.Engine.Loads);
        // Skipping on: the next one the same way, the song before goes quiet first.
        player.Next();
        Assert.True(await WaitUntil(() => player.Current?.Id == "youtubeMusic:yt-t1" && player.State == PlaybackState.Playing));
        Assert.Empty(spotify.Engine.Loads);
        Assert.Equal([tracks[0].Id, tracks[1].Id], substituted);
        // One without a copy is skipped as one that can't play.
        player.Next();
        Assert.True(await WaitUntil(() => failed.Count == 1));
        Assert.Equal([tracks[2].Id], failed);
        Assert.Empty(spotify.Engine.Loads);
    });

    /// <summary>The Main Service (MainService): what it doesn't have plays from its own service, never skipped.</summary>
    [Fact]
    public void ASongTheMainServiceDoesntHavePlaysFromItsOwn() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(3, provider: ProviderId.Spotify);
        var asked = new List<(string Id, bool Elsewhere)>();
        var failed = new List<string>();
        player.Substitute = (track, error) =>
        {
            asked.Add((track.Id, error is PlaysElsewhereException));
            return Task.FromResult<Track?>(track.Id == tracks[1].Id ? null : StandIn(track));
        };
        player.PlaysElsewhere = track => track.Provider == ProviderId.Spotify;
        player.PlaysItself = _ => true;
        player.OnLoadFailure = f => failed.Add(f.Track.Id);
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Id == "youtubeMusic:yt-t0" && player.State == PlaybackState.Playing));
        player.Next();
        Assert.True(await WaitUntil(() => player.CurrentIndex == 1 && player.State == PlaybackState.Playing));
        Assert.Equal(tracks[1].Id, player.Current?.Id);
        Assert.Equal([tracks[1].Id], spotify.Engine.Loads.Select(l => l.TrackId));
        Assert.Empty(failed);
        // Back to it: it isn't looked for again.
        player.Next();
        Assert.True(await WaitUntil(() => player.CurrentIndex == 2 && player.State == PlaybackState.Playing));
        player.Jump(player.Queue[1].Uid);
        Assert.True(await WaitUntil(() => player.CurrentIndex == 1 && player.State == PlaybackState.Playing));
        Assert.Equal([(tracks[0].Id, true), (tracks[1].Id, true), (tracks[2].Id, true)], asked);
        // Until another service is chosen.
        player.SourcesChanged();
        player.Jump(player.Queue[1].Uid);
        Assert.True(await WaitUntil(() => asked.Count == 4 && player.State == PlaybackState.Playing));
    });

    /// <summary>SoundCloud and YouTube Music play through one engine: a song set to play from the other one is matched ahead
    /// all the same, or there would be no transition into it.</summary>
    [Fact]
    public void ACopyOnTheSameEngineIsPreparedAhead() => OnMain(async () =>
    {
        var player = new PlayerController();
        var youtube = new FakeProvider();
        var soundCloud = new FakeProvider(ProviderId.SoundCloud, youtube.Engine);
        player.Register(youtube);
        player.Register(soundCloud);
        var songs = MakeTracks(4, provider: ProviderId.SoundCloud);
        var ahead = new List<string>();
        Task<Track?> Copy(Track track) => Task.FromResult<Track?>(track.Id == songs[2].Id ? null : StandIn(track));
        player.Substitute = (track, _) => Copy(track);
        player.PlaysElsewhere = track => track.Provider == ProviderId.SoundCloud;
        player.PlaysItself = _ => true;
        player.StandInAhead = (next, _) =>
        {
            ahead.Add(next.Id);
            return Copy(next);
        };
        player.Play(songs);
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "youtubeMusic:yt-t1"));
        Assert.Equal("youtubeMusic:yt-t0", player.Current?.Id);
        // The one without a copy is prepared as it is.
        player.Next();
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == songs[2].Id));
        player.Next();
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "youtubeMusic:yt-t3"));
        Assert.Equal(songs[2].Id, player.Current?.Id);
        Assert.Equal([songs[1].Id, songs[2].Id, songs[3].Id], ahead);
    });

    [Fact]
    public void AMainServicesCopyThatCantPlayGivesItsPlaceBack() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(2, provider: ProviderId.Spotify);
        youtube.Engine.FailingIds = ["youtubeMusic:yt-t0"];
        var failed = new List<string>();
        var asked = 0;
        player.Substitute = (track, _) =>
        {
            asked++;
            return Task.FromResult<Track?>(StandIn(track));
        };
        player.PlaysElsewhere = track => track.Provider == ProviderId.Spotify;
        player.PlaysItself = _ => true;
        player.OnLoadFailure = f => failed.Add(f.Track.Id);
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Id == tracks[0].Id && player.State == PlaybackState.Playing));
        Assert.Equal([tracks[0].Id], spotify.Engine.Loads.Select(l => l.TrackId));
        Assert.Equal((0, 1), (player.CurrentIndex, asked));
        Assert.Empty(failed);
        // Neither plays: skipped, not back and forth.
        spotify.Engine.FailingIds = [tracks[1].Id];
        youtube.Engine.FailingIds = ["youtubeMusic:yt-t1"];
        player.Next();
        Assert.True(await WaitUntil(() => failed.Count == 1));
        Assert.Equal(3, asked);
    });

    /// <summary>All Services again (or another main one): the songs that wait are their own again, what plays goes on.</summary>
    [Fact]
    public void AnotherChoiceGivesTheWaitingSongsBack() => OnMain(async () =>
    {
        var player = new PlayerController();
        var youtube = new FakeProvider();
        player.Register(youtube);
        player.Register(new FakeProvider(ProviderId.SoundCloud, youtube.Engine));
        var songs = MakeTracks(3, provider: ProviderId.SoundCloud);
        var elsewhere = true;
        player.Substitute = (track, _) => Task.FromResult<Track?>(StandIn(track));
        player.StandInAhead = (next, _) => Task.FromResult<Track?>(StandIn(next));
        player.PlaysElsewhere = track => elsewhere && track.Provider == ProviderId.SoundCloud;
        player.PlaysItself = _ => true;
        player.Play(songs);
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "youtubeMusic:yt-t1"));
        player.Next();
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "youtubeMusic:yt-t2"));
        elsewhere = false;
        player.SourcesChanged();
        Assert.Equal([songs[0].Id, "youtubeMusic:yt-t1", songs[2].Id], player.Queue.Select(e => e.Track.Id));
        Assert.Equal(songs[2].Id, youtube.Engine.LastPrepared.Id);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>The saved queue keeps what a copy plays for: after a restart the song comes back as before it.</summary>
    [Fact]
    public void ACopyKnowsItsSongAfterARestart() => OnMain(async () =>
    {
        var scheduler = new ManualScheduler();
        var store = new QueueStore(Path.Combine(Path.GetTempPath(), "songless-tests", Guid.NewGuid().ToString("N"), "queue.json"));
        var songs = MakeTracks(3, provider: ProviderId.SoundCloud);
        PlayerController Start(FakeProvider youtube, Func<bool> elsewhere)
        {
            var player = new PlayerController(scheduler) { Autoplay = false };
            player.Register(youtube);
            player.Register(new FakeProvider(ProviderId.SoundCloud, youtube.Engine));
            player.Substitute = (track, _) => Task.FromResult<Track?>(StandIn(track));
            player.StandInAhead = (next, _) => Task.FromResult<Track?>(StandIn(next));
            player.PlaysElsewhere = track => elsewhere() && track.Provider == ProviderId.SoundCloud;
            player.PlaysItself = _ => true;
            return player;
        }
        var before = new FakeProvider();
        var player = Start(before, () => true);
        player.Play(songs);
        Assert.True(await WaitUntil(() => before.Engine.LastPrepared.Id == "youtubeMusic:yt-t1"));
        Assert.Equal([songs[0].Id, songs[1].Id, null], player.Queue.Select(e => e.PlaysFor?.Id));
        await new QueuePersistence(player, store, scheduler).FlushAsync();
        // Only where there is something to say: other versions know the rest as it is.
        var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(store.Path)).RootElement.GetProperty("queue").EnumerateArray().ToList();
        Assert.Equal([true, true, false], saved.Select(e => e.TryGetProperty("playsFor", out _)));

        // All Services after the restart: what waits is itself again.
        var on = true;
        var again = Start(new FakeProvider(), () => on);
        Assert.True(await new QueuePersistence(again, store, scheduler).RestoreAsync());
        Assert.Equal(["youtubeMusic:yt-t0", "youtubeMusic:yt-t1", songs[2].Id], again.Queue.Select(e => e.Track.Id));
        on = false;
        again.SourcesChanged();
        Assert.Equal(["youtubeMusic:yt-t0", songs[1].Id, songs[2].Id], again.Queue.Select(e => e.Track.Id));
        Assert.Equal([songs[0].Id, null, null], again.Queue.Select(e => e.PlaysFor?.Id));

        // A copy that can't play gives its place back instead of being skipped.
        var youtube = new FakeProvider();
        youtube.Engine.FailingIds = ["youtubeMusic:yt-t0"];
        var third = Start(youtube, () => true);
        var failed = 0;
        third.OnLoadFailure = _ => failed++;
        Assert.True(await new QueuePersistence(third, store, scheduler).RestoreAsync());
        third.Resume();
        Assert.True(await WaitUntil(() => third.State == PlaybackState.Playing));
        Assert.Equal((0, songs[0].Id, 0), (third.CurrentIndex, third.Current?.Id, failed));
    });

    /// <summary>The other service couldn't be asked ahead of time: that isn't "no copy", so the song is looked for again when
    /// its turn comes.</summary>
    [Fact]
    public void AFailedLookAheadIsNotNoCopy() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(2, provider: ProviderId.Spotify);
        var ahead = 0;
        player.Substitute = (track, _) => Task.FromResult<Track?>(StandIn(track));
        player.StandInAhead = (_, _) =>
        {
            ahead++;
            return Task.FromException<Track?>(new HttpRequestException("no answer"));
        };
        player.PlaysElsewhere = track => track.Provider == ProviderId.Spotify;
        player.PlaysItself = _ => true;
        player.Play(tracks);
        Assert.True(await WaitUntil(() => ahead == 1 && player.State == PlaybackState.Playing));
        player.Next();
        Assert.True(await WaitUntil(() => player.Current?.Id == "youtubeMusic:yt-t1" && player.State == PlaybackState.Playing));
        Assert.Empty(spotify.Engine.Loads);
    });

    [Fact]
    public void AutoplayLeavesOutAnotherCopyOfASongInTheQueue() => OnMain(async () =>
    {
        var (player, youtube, _) = Make();
        var tracks = MakeTracks(2, provider: ProviderId.Spotify);
        youtube.RadioResult = [.. MakeTracks(4, prefix: "t").Select(t => t with { ProviderID = "r-" + t.ProviderID })];
        player.Autoplay = true;
        player.Play([tracks[0], .. MakeTracks(1, prefix: "seed")]);
        Assert.True(await WaitUntil(() => player.Queue.Any(e => e.IsAutoplay)));
        Assert.Equal(["r-t1", "r-t2", "r-t3"], player.Queue.Where(e => e.IsAutoplay).Select(e => e.Track.ProviderID));
    });

    [Fact]
    public void NoStandInAheadLeavesTheEntryAlone() => OnMain(async () =>
    {
        var (player, youtube, _) = Make();
        var mixed = new List<Track> { MakeTracks(1)[0], MakeTracks(2, provider: ProviderId.Spotify)[1] };
        var asked = 0;
        player.StandInAhead = (_, _) =>
        {
            asked++;
            return Task.FromResult<Track?>(null);
        };
        player.Play(mixed);
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Playing && asked == 1));
        Assert.Equal(mixed[1].Id, player.Queue[1].Track.Id);
        Assert.Null(youtube.Engine.LastPrepared.Id);
        // Asked once, not on every queue change.
        player.Volume = 0.5f;
        player.Seek(10);
        Assert.Equal(1, asked);
    });

    [Fact]
    public void NoStandInSkipsAsBefore() => OnMain(async () =>
    {
        var (player, _, spotify) = Make();
        var tracks = MakeTracks(3, provider: ProviderId.Spotify);
        spotify.Engine.FailingIds = [tracks[0].Id];
        var failed = new List<string>();
        player.Substitute = (_, _) => Task.FromResult<Track?>(null);
        player.OnLoadFailure = f => failed.Add(f.Track.Id);
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Id == tracks[1].Id && player.State == PlaybackState.Playing));
        Assert.Equal([tracks[0].Id], failed);
    });

    [Fact]
    public void AFailingStandInIsNotAskedAgain() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(2, provider: ProviderId.Spotify);
        spotify.Engine.FailingIds = [tracks[0].Id];
        youtube.Engine.FailingIds = ["youtubeMusic:yt-t0"];
        var asked = 0;
        player.Substitute = (track, _) =>
        {
            asked++;
            return Task.FromResult<Track?>(StandIn(track));
        };
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.CurrentIndex == 1 && player.State == PlaybackState.Playing));
        // t0 → stand-in (failed, not asked again) → skipped to t1, which plays.
        Assert.Equal(1, asked);
        Assert.Equal(tracks[1].Id, player.Current?.Id);
    });

    private static Track Song(string title, string artist, double? duration, ProviderId provider = ProviderId.YouTubeMusic) => new()
    {
        ProviderID = title + artist, Provider = provider, Title = title, Artists = [new ArtistRef(null, artist)], Duration = duration,
    };

    [Fact]
    public void MatcherWantsTitleAndArtist()
    {
        var target = Song("Krzyż", "Kaśka Sochacka", 200, ProviderId.Spotify);
        var right = Song("Krzyz (Official Video)", "Kaska Sochacka", 202);
        var otherArtist = Song("Krzyż", "Someone Else", 200);
        var longer = Song("Krzyż", "Kaśka Sochacka", 260);
        Assert.Equal("krzyz", SongMatcher.Normalize("Krzyż (Official Video)"));
        Assert.Equal("song", SongMatcher.Normalize("Song feat. Guest"));
        Assert.Same(right, SongMatcher.Best([otherArtist, longer, right], target, 10));
        Assert.Null(SongMatcher.Best([otherArtist], target, 10));
        // Same title and artist but a minute longer: 4 + 3 - 3 = 4, below the minimum.
        Assert.Null(SongMatcher.Best([longer], target, 10));
    }
}
