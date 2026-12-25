using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>What the player does when answers come late, songs can't play or the connection goes: the listener's last choice
/// counts, and the place in the queue is kept.</summary>
public class PlaybackReliabilityTests
{
    private static (PlayerController Player, FakeProvider Provider, ManualScheduler Clock) Make(bool autoplay = false)
    {
        var clock = new ManualScheduler();
        var player = new PlayerController(clock);
        var provider = new FakeProvider();
        player.Register(provider);
        player.Autoplay = autoplay;
        return (player, provider, clock);
    }

    private static IEnumerable<string> Ids(IEnumerable<QueueEntry> entries) => entries.Select(e => e.Track.ProviderID);

    // MARK: a late answer (B1)

    [Fact]
    public void ARadioThatAnswersLateDoesNotReplaceWhatWasChosenSince() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        provider.HoldRadio = true;
        provider.RadioResult = MakeTracks(3, "r");
        var song = player.PlayRadioAsync(MakeTracks(1, "seed")[0]);
        var list = player.PlayRadioAsync("list", ProviderId.YouTubeMusic, "List");
        var chosen = MakeTracks(2, "chosen");
        player.Play(chosen);
        provider.ReleaseRadio();
        await song;
        await list;
        await player.SettleAsync();
        Assert.Equal(["chosen0", "chosen1"], Ids(player.Queue));
        Assert.Single(provider.Engine.Loads);

        // A failure that comes late says nothing either.
        provider.RadioError = ProviderException.Network("gone");
        song = player.PlayRadioAsync(MakeTracks(1, "seed")[0]);
        list = player.PlayRadioAsync("list", ProviderId.YouTubeMusic, "List");
        player.Jump(player.Queue[1].Uid);
        provider.ReleaseRadio();
        await song;
        await list;
        Assert.Equal("chosen1", player.Current?.ProviderID);
        Assert.Null(player.LastError);
    });

    [Fact]
    public void OnlyTheLatestStartMayPlay() => OnMain(async () =>
    {
        var (player, _, _) = Make();
        player.Play(MakeTracks(3));
        var first = player.BeginStart();
        Assert.True(player.IsLatestStart(first));
        // Adding to the queue, skipping and pausing aren't another choice.
        player.PlayNext(MakeTracks(1, "n"));
        player.Next();
        player.Pause();
        Assert.True(player.IsLatestStart(first));
        player.PlayNow(MakeTracks(1, "h")[0]);
        Assert.False(player.IsLatestStart(first));
        var second = player.BeginStart();
        var third = player.BeginStart();
        Assert.Equal(third, player.LatestStart);
        Assert.False(player.IsLatestStart(second));
        Assert.True(player.IsLatestStart(third));
        await player.SettleAsync();
    });

    // MARK: while a stand-in is looked for (B2)

    private static (PlayerController, FakeProvider Youtube, FakeProvider Spotify, TaskCompletionSource<Track?> Search) SearchingForAStandIn(out List<Track> tracks)
    {
        var (player, youtube, _) = Make();
        var spotify = new FakeProvider(ProviderId.Spotify);
        player.Register(spotify);
        tracks = MakeTracks(3, provider: ProviderId.Spotify);
        spotify.Engine.FailingIds = [tracks[0].Id];
        var search = new TaskCompletionSource<Track?>();
        player.Substitute = (_, _) => search.Task;
        player.Play(tracks);
        return (player, youtube, spotify, search);
    }

    private static Track StandIn(Track original) => original with
    {
        ProviderID = "yt-" + original.ProviderID, Provider = ProviderId.YouTubeMusic,
        Extra = new Dictionary<string, string> { ["substituteFor"] = original.Id, ["substituteFrom"] = "spotify" },
    };

    [Fact]
    public void PauseAndAJumpWhileAStandInIsLookedForCount() => OnMain(async () =>
    {
        var (player, youtube, spotify, search) = SearchingForAStandIn(out var tracks);
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Loading, player.State);
        player.Seek(40);
        player.Pause();
        Assert.False(player.IsPlaying);
        // The engine that failed isn't asked for anything, and what it still says is ignored.
        Assert.Equal(0, spotify.Engine.Pauses);
        Assert.Empty(spotify.Engine.Seeks);
        spotify.Engine.FailMidTrack();
        search.SetResult(StandIn(tracks[0]));
        Assert.True(await WaitUntil(() => youtube.Engine.Loads.Count == 1 && player.State == PlaybackState.Paused));
        Assert.Equal(new FakeEngine.LoadCall("youtubeMusic:yt-t0", 40, false), youtube.Engine.LastLoad);
        Assert.Equal(0, player.CurrentIndex);
    });

    [Fact]
    public void PlayAfterPauseWhileAStandInIsLookedForPlays() => OnMain(async () =>
    {
        var (player, youtube, spotify, search) = SearchingForAStandIn(out var tracks);
        await player.SettleAsync();
        player.TogglePlayPause();
        player.TogglePlayPause();
        Assert.True(player.IsPlaying);
        Assert.Equal(0, spotify.Engine.Plays);
        search.SetResult(StandIn(tracks[0]));
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Playing));
        Assert.True(youtube.Engine.LastLoad?.Autoplay);
    });

    /// <summary>The queue as others read it (the queue file too) has the copy at once, not at the next change.</summary>
    [Fact]
    public void AStandInShowsInTheQueueAtOnce() => OnMain(async () =>
    {
        var (player, _, _, search) = SearchingForAStandIn(out var tracks);
        Assert.Equal(tracks[0].Id, player.Queue[0].Track.Id); // the view is cached now
        var raised = new List<string?>();
        player.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        search.SetResult(StandIn(tracks[0]));
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Playing));
        Assert.Equal("youtubeMusic:yt-t0", player.Queue[0].Track.Id);
        Assert.Equal("youtubeMusic:yt-t0", player.Snapshot().Queue[0].Track.Id);
        Assert.Contains(nameof(PlayerController.Queue), raised);

        // The same for the copy of the next song, found ahead of time.
        player.StandInAhead = (next, _) => Task.FromResult<Track?>(StandIn(next));
        player.RepeatMode = RepeatMode.All;
        Assert.True(await WaitUntil(() => player.Queue[1].Track.Id == "youtubeMusic:yt-t1"));
    });

    // MARK: Autoplay's radio (B3)

    [Fact]
    public void AFailedRadioIsAskedForAgainWithTheNextSongAndAtTheEnd() => OnMain(async () =>
    {
        var (player, provider, clock) = Make(autoplay: true);
        provider.RadioError = ProviderException.Network("gone");
        provider.RadioResult = MakeTracks(3, "r");
        player.Play(MakeTracks(2));
        await player.SettleAsync();
        Assert.Single(provider.RadioCalls);
        player.Next();
        await player.SettleAsync();
        Assert.Equal(2, provider.RadioCalls.Count);
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.Equal(3, provider.RadioCalls.Count);
        Assert.NotEqual(PlaybackState.Ended, player.State);
        // A moment later it works.
        provider.RadioError = null;
        clock.Advance(2);
        await player.SettleAsync();
        Assert.Equal("r0", player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    [Fact]
    public void ARadioThatKeepsFailingEndsAndCanBeTriedAgain() => OnMain(async () =>
    {
        var (player, provider, clock) = Make(autoplay: true);
        var told = 0;
        player.OnAutoplayFailed = () => told++;
        provider.RadioError = ProviderException.Network("gone");
        provider.RadioResult = MakeTracks(3, "r");
        player.Play(MakeTracks(1));
        await player.SettleAsync();
        provider.Engine.Finish();
        await player.SettleAsync();
        clock.Advance(2);
        await player.SettleAsync();
        Assert.Equal(0, told);
        clock.Advance(6);
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Ended, player.State);
        Assert.Equal(1, told);
        Assert.Equal(4, provider.RadioCalls.Count);
        Assert.Equal(0, clock.PendingCount);

        provider.RadioError = null;
        player.RetryAutoplay();
        await player.SettleAsync();
        Assert.Equal("r0", player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    [Fact]
    public void NoRadioForASongIsAnAnswer() => OnMain(async () =>
    {
        var (player, provider, clock) = Make(autoplay: true);
        player.OnAutoplayFailed = () => Assert.Fail("nothing failed");
        provider.RadioError = ProviderException.NotFound();
        player.Play(MakeTracks(1));
        await player.SettleAsync();
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Ended, player.State);
        Assert.Single(provider.RadioCalls);
        Assert.Equal(0, clock.PendingCount);
    });

    /// <summary>The queue ran out and Autoplay keeps failing: a song the listener adds meanwhile plays at once.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ASongQueuedWhileAutoplayFailsPlays(bool online, bool paused) => OnMain(async () =>
    {
        var (player, provider, clock) = Make(autoplay: true);
        player.IsOnline = () => online;
        player.OnAutoplayFailed = () => Assert.Fail("there is a next song");
        provider.RadioError = ProviderException.Network("gone");
        player.Play(MakeTracks(1));
        await player.SettleAsync();
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.Equal(!online, player.IsWaitingForConnection);
        if (paused) player.Pause();
        player.AddToQueue(MakeTracks(1, "added"));
        await player.SettleAsync();
        Assert.Equal("added0", player.Current?.ProviderID);
        Assert.Equal(paused ? PlaybackState.Paused : PlaybackState.Playing, player.State);
        Assert.False(player.IsWaitingForConnection);
        clock.Advance(60);
        await player.SettleAsync();
        Assert.Equal("added0", player.Current?.ProviderID);
        Assert.Equal(2, provider.Engine.Loads.Count);
    });

    [Fact]
    public void ASongPickedWhileAutoplayLoadsStartsOnce() => OnMain(async () =>
    {
        var (player, provider, _) = Make(autoplay: true);
        provider.HoldRadio = true;
        player.Play(MakeTracks(1));
        await WaitUntil(() => provider.RadioCalls.Count == 1);
        provider.Engine.Finish();
        player.PlayNow(MakeTracks(1, "n")[0]);
        provider.ReleaseRadio();
        await player.SettleAsync();
        Assert.Equal("n0", player.Current?.ProviderID);
        Assert.Equal(2, provider.Engine.Loads.Count);
    });

    // MARK: back at the end of the queue (B8)

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoingBackWhileAutoplayLoadsStays(bool jump) => OnMain(async () =>
    {
        var (player, provider, _) = Make(autoplay: true);
        provider.HoldRadio = true;
        provider.RadioResult = MakeTracks(3, "r");
        player.PlayUpTo(MakeTracks(2), 1);
        await WaitUntil(() => provider.RadioCalls.Count == 1);
        provider.Engine.PlayUntil(200);
        provider.Engine.Finish();
        if (jump) player.Jump(player.Queue[0].Uid);
        else player.Previous();
        var chosen = player.Current?.ProviderID;
        Assert.Equal(jump ? "t0" : "t1", chosen);
        Assert.Equal(0, player.CurrentTime);
        provider.ReleaseRadio();
        await player.SettleAsync();
        Assert.Equal(chosen, player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.Contains("r0", Ids(player.UpNext));
    });

    // MARK: a jump while the song loads (B9)

    [Fact]
    public void AJumpWhileTheSongLoadsIsWhereItStarts() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(2));
        player.Seek(30); // before the engine was asked
        await player.SettleAsync();
        Assert.Equal(30, provider.Engine.LastLoad?.StartAt);

        provider.Engine.HoldLoads = true;
        player.Next();
        await WaitUntil(() => provider.Engine.HeldCount == 1);
        player.Seek(55); // while the engine loads
        provider.Engine.ReleaseAll();
        await player.SettleAsync();
        Assert.Equal(55, provider.Engine.CurrentTime);
        Assert.Equal(55, player.CurrentTime);

        // Only for that song.
        provider.Engine.HoldLoads = false;
        player.Previous();
        player.Previous();
        await player.SettleAsync();
        Assert.Equal(new FakeEngine.LoadCall("youtubeMusic:t0", 0, true), provider.Engine.LastLoad);
    });

    // MARK: Repeat One with Skip Silence (B10)

    [Fact]
    public void RepeatOneStartsAtTheFirstSound() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(1));
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        provider.Engine.StartPosition = 4.5;
        provider.Engine.Finish();
        Assert.Equal([4.5], provider.Engine.Seeks);
        Assert.Equal(4.5, player.CurrentTime);
    });

    // MARK: offline (W6)

    private static (PlayerController, FakeProvider, ManualScheduler, Action<bool> SetOnline, List<string> Skipped) MakeOffline(params string[] downloaded)
    {
        var (player, provider, clock) = Make();
        var online = false;
        var skipped = new List<string>();
        player.IsOnline = () => online;
        player.PlaysOffline = t => downloaded.Contains(t.ProviderID);
        player.OnSkippedOffline = songs => skipped.AddRange(songs.Select(s => s.ProviderID));
        player.OnLoadFailure = _ => Assert.Fail("offline isn't the song's fault");
        provider.Engine.FailWith = ProviderException.Network("No such host is known.");
        provider.Engine.FailingIds = Enumerable.Range(0, 20).Select(i => $"youtubeMusic:t{i}").Where(id => !downloaded.Contains(id[13..])).ToHashSet();
        return (player, provider, clock, on =>
        {
            online = on;
            if (on) provider.Engine.FailingIds = [];
            player.ConnectionChanged();
        }, skipped);
    }

    [Fact]
    public void OfflineTheNextDownloadedSongPlays() => OnMain(async () =>
    {
        var (player, provider, _, _, skipped) = MakeOffline("t8");
        player.Play(MakeTracks(10));
        await player.SettleAsync();
        // Further on than the failures in a row the player allows, and nothing in between is tried.
        Assert.Equal("t8", player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.Equal(2, provider.Engine.Loads.Count);
        Assert.Equal(8, skipped.Count);
        Assert.False(player.IsWaitingForConnection);
    });

    [Fact]
    public void OfflineBackGoesToTheDownloadedSongBefore() => OnMain(async () =>
    {
        var (player, _, _, _, skipped) = MakeOffline("t0", "t3");
        player.PlayUpTo(MakeTracks(5), 3);
        await player.SettleAsync();
        player.Previous();
        await player.SettleAsync();
        Assert.Equal("t0", player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.Equal(["t1", "t2"], skipped);
    });

    [Fact]
    public void OfflineWithoutDownloadsThePlayerWaitsAndGoesOn() => OnMain(async () =>
    {
        var (player, provider, clock, setOnline, skipped) = MakeOffline();
        provider.Engine.FailingIds = [];
        player.PlayUpTo(MakeTracks(10), 3);
        await player.SettleAsync();
        provider.Engine.PlayUntil(70);
        // The buffer ran out in the middle of the song.
        provider.Engine.FailMidTrack(network: true);
        Assert.True(player.IsWaitingForConnection);
        Assert.True(player.IsPlaying);
        Assert.Equal(PlaybackState.Loading, player.State);
        Assert.Equal(3, player.CurrentIndex);
        Assert.Equal(70, player.CurrentTime);
        Assert.Empty(skipped);
        setOnline(true);
        Assert.True(player.IsWaitingForConnection);
        clock.Advance(PlayerController.ReconnectDelay);
        await player.SettleAsync();
        Assert.False(player.IsWaitingForConnection);
        Assert.Equal(new FakeEngine.LoadCall("youtubeMusic:t3", 70, true), provider.Engine.LastLoad);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    [Fact]
    public void PauseEndsTheWaitForTheConnection() => OnMain(async () =>
    {
        var (player, provider, clock, setOnline, _) = MakeOffline();
        player.Play(MakeTracks(4));
        await player.SettleAsync();
        Assert.True(player.IsWaitingForConnection);
        player.TogglePlayPause();
        Assert.False(player.IsWaitingForConnection);
        Assert.Equal(PlaybackState.Paused, player.State);
        var loads = provider.Engine.Loads.Count;
        setOnline(true);
        clock.Advance(10);
        await player.SettleAsync();
        Assert.Equal(loads, provider.Engine.Loads.Count);
        // Play starts the same song.
        player.TogglePlayPause();
        await player.SettleAsync();
        Assert.Equal("t0", player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    [Fact]
    public void ALongWaitForTheConnectionEndsPaused() => OnMain(async () =>
    {
        var (player, provider, clock, setOnline, _) = MakeOffline();
        player.Play(MakeTracks(4));
        await player.SettleAsync();
        clock.Advance(PlayerController.ConnectionWaitLimit - 1);
        Assert.True(player.IsWaitingForConnection);
        clock.Advance(1);
        Assert.False(player.IsWaitingForConnection);
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(0, player.CurrentIndex);
        setOnline(true);
        clock.Advance(10);
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(0, clock.PendingCount);
    });

    [Fact]
    public void OfflineASongCuedPausedStaysPaused() => OnMain(async () =>
    {
        var (player, provider, clock, setOnline, _) = MakeOffline();
        player.Load(MakeTracks(3).ConvertAll(t => new QueueEntry(t)), 1, 25, shuffle: false, RepeatMode.Off, autoplay: false);
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.False(player.IsWaitingForConnection);
        Assert.Equal((1, 25), (player.CurrentIndex, player.CurrentTime));
        setOnline(true);
        clock.Advance(10);
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Single(provider.Engine.Loads);
    });

    /// <summary>Windows notices a lost connection a little late: the songs it took by then get their place back.</summary>
    [Fact]
    public void ConnectionLostBeforeWindowsNoticesKeepsThePlace() => OnMain(async () =>
    {
        var (player, provider, clock) = Make();
        var online = true;
        player.IsOnline = () => online;
        player.PlayUpTo(MakeTracks(10), 2);
        await player.SettleAsync();
        provider.Engine.FailWith = ProviderException.Network("No such host is known.");
        provider.Engine.FailingIds = MakeTracks(10).Select(t => t.Id).ToHashSet();
        player.Next();
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Failed, player.State);
        // Given up after a few songs: back on the first one that failed (win-9), not on the last one tried.
        Assert.Equal(3, player.CurrentIndex);
        online = false;
        player.ConnectionChanged();
        Assert.True(player.IsWaitingForConnection);
        Assert.Equal(3, player.CurrentIndex);
        online = true;
        provider.Engine.FailingIds = [];
        player.ConnectionChanged();
        clock.Advance(PlayerController.ReconnectDelay);
        await player.SettleAsync();
        Assert.Equal("t3", player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>The connection is dead but Windows keeps saying it's there: every Play tries a few songs and gives up, and
    /// the queue stays on the first of them instead of moving on four songs each time (BUG-36, win-9).</summary>
    [Fact]
    public void ADeadConnectionWindowsDoesntNoticeKeepsTheQueueWhereItWas() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.IsOnline = () => true;
        provider.Engine.FailWith = ProviderException.Network("The operation has timed out.");
        provider.Engine.FailingIds = MakeTracks(12).Select(t => t.Id).ToHashSet();
        player.Play(MakeTracks(12), startAt: 0);
        await player.SettleAsync();
        Assert.Equal((PlaybackState.Failed, 0), (player.State, player.CurrentIndex));
        player.Resume();
        await player.SettleAsync();
        Assert.Equal((PlaybackState.Failed, 0), (player.State, player.CurrentIndex));
        player.Resume();
        await player.SettleAsync();
        Assert.Equal(0, player.CurrentIndex);
        // The connection is back: the first song plays.
        provider.Engine.FailingIds = [];
        player.Resume();
        await player.SettleAsync();
        Assert.Equal(("t0", PlaybackState.Playing), (player.Current?.ProviderID, player.State));
    });

    /// <summary>Songs that can't play for their own reason are still skipped.</summary>
    [Fact]
    public void SongsThatFailForTheirOwnReasonAreStillSkipped() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.IsOnline = () => true;
        provider.Engine.FailWith = ProviderException.Unplayable("Video unavailable");
        provider.Engine.FailingIds = MakeTracks(12).Select(t => t.Id).Take(2).ToHashSet();
        player.Play(MakeTracks(12), startAt: 0);
        await player.SettleAsync();
        Assert.Equal(("t2", PlaybackState.Playing), (player.Current?.ProviderID, player.State));
    });

    public enum Loss { Network, Http, Stall }

    /// <summary>The same when the stream of the song that plays dies first: back to it, where it was.</summary>
    [Theory]
    [InlineData(Loss.Network)]
    [InlineData(Loss.Http)]
    [InlineData(Loss.Stall)]
    public void AStreamThatDiesBeforeWindowsNoticesKeepsThePlace(Loss loss) => OnMain(async () =>
    {
        var (player, provider, clock) = Make();
        var online = true;
        player.IsOnline = () => online;
        player.PlayUpTo(MakeTracks(10), 2);
        await player.SettleAsync();
        provider.Engine.PlayUntil(70);
        provider.Engine.FailWith = loss switch
        {
            Loss.Http => new HttpRequestException("No such host is known."),
            Loss.Stall => new HttpIOException(HttpRequestError.ResponseEnded, "The server sent nothing for 15 seconds."),
            _ => ProviderException.Network("No such host is known."),
        };
        provider.Engine.FailingIds = MakeTracks(10).Select(t => t.Id).ToHashSet();
        provider.Engine.FailMidTrack(network: true);
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Failed, player.State);
        online = false;
        player.ConnectionChanged();
        Assert.True(player.IsWaitingForConnection);
        Assert.Equal((2, 70), (player.CurrentIndex, player.CurrentTime));
        online = true;
        provider.Engine.FailingIds = [];
        player.ConnectionChanged();
        clock.Advance(PlayerController.ReconnectDelay);
        await player.SettleAsync();
        Assert.Equal(new FakeEngine.LoadCall("youtubeMusic:t2", 70, true), provider.Engine.LastLoad);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>Windows notices after two songs already: back to the first one it took, not a song in between.</summary>
    [Fact]
    public void WindowsNoticesWhileSongsFail() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        var online = true;
        player.IsOnline = () => online;
        player.PlayUpTo(MakeTracks(10), 2);
        await player.SettleAsync();
        provider.Engine.PlayUntil(70);
        provider.Engine.FailWith = ProviderException.Network("gone");
        provider.Engine.FailingIds = MakeTracks(10).Select(t => t.Id).ToHashSet();
        player.OnLoadFailure = f => online = f.Track.ProviderID != "t4";
        provider.Engine.FailMidTrack(network: true);
        await player.SettleAsync();
        Assert.True(player.IsWaitingForConnection);
        Assert.Equal((2, 70), (player.CurrentIndex, player.CurrentTime));
    });

    /// <summary>Windows says there is no internet although it works (a VPN, a filter): a song that can't play for its own
    /// reason is replaced or skipped as always.</summary>
    [Fact]
    public void AWrongOfflineDoesNotHoldASongThatCantPlay() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.IsOnline = () => false;
        player.PlaysOffline = t => t.ProviderID == "t8";
        player.OnSkippedOffline = _ => Assert.Fail("not offline");
        var failures = new List<PlayerController.LoadFailure>();
        player.OnLoadFailure = failures.Add;
        var asked = 0;
        player.Substitute = (_, _) =>
        {
            asked++;
            return Task.FromResult<Track?>(null);
        };
        provider.Engine.FailingIds = ["youtubeMusic:t1"];
        provider.Engine.FailWith = ProviderException.Unplayable("Video unavailable");
        player.Play(MakeTracks(10), startAt: 1);
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Playing));
        Assert.Equal("t2", player.Current?.ProviderID);
        Assert.Equal(1, asked);
        Assert.Equal((false, true), (Assert.Single(failures).IsNetwork, failures[0].Skipped));
        Assert.False(player.IsWaitingForConnection);
    });

    /// <summary>... and a moment without an answer doesn't hold playback until Windows says something: the song is tried
    /// now and then, without telling anyone about a new song each time.</summary>
    [Fact]
    public void WhileWaitingTheSongIsTriedNowAndThen() => OnMain(async () =>
    {
        var (player, provider, clock) = Make();
        player.IsOnline = () => false;
        provider.Engine.FailWith = ProviderException.Network("timed out");
        provider.Engine.FailingIds = ["youtubeMusic:t1"];
        player.Load(MakeTracks(4).ConvertAll(t => new QueueEntry(t)), 1, 25, shuffle: false, RepeatMode.Off, autoplay: true);
        await player.SettleAsync();
        Assert.True(player.IsWaitingForConnection);
        var changes = new List<PlayerChange>();
        player.AddChangeHandler(changes.Add);
        clock.Advance(PlayerController.ConnectionRetryInterval);
        await player.SettleAsync();
        Assert.Equal(2, provider.Engine.Loads.Count);
        Assert.True(player.IsWaitingForConnection);
        Assert.True(player.IsPlaying);
        Assert.Empty(changes);

        provider.Engine.FailingIds = [];
        clock.Advance(PlayerController.ConnectionRetryInterval);
        await player.SettleAsync();
        Assert.Equal(new FakeEngine.LoadCall("youtubeMusic:t1", 25, true), provider.Engine.LastLoad);
        Assert.False(player.IsWaitingForConnection);
        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.DoesNotContain(PlayerChange.Track, changes);
        Assert.Equal(0, clock.PendingCount);
        // The next song is tried too.
        player.Next();
        await player.SettleAsync();
        Assert.Equal("t2", player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    [Fact]
    public void TriesWhileWaitingDontMakeTheWaitLonger() => OnMain(async () =>
    {
        var (player, provider, clock, _, _) = MakeOffline();
        player.Play(MakeTracks(4));
        await player.SettleAsync();
        for (var t = 0.0; t < PlayerController.ConnectionWaitLimit - 30; t += 30)
        {
            clock.Advance(30);
            await player.SettleAsync();
            Assert.True(player.IsWaitingForConnection);
        }
        Assert.InRange(provider.Engine.Loads.Count, 30, 41);
        clock.Advance(30);
        Assert.False(player.IsWaitingForConnection);
        Assert.Equal((PlaybackState.Paused, 0), (player.State, player.CurrentIndex));
        Assert.Equal(0, clock.PendingCount);
    });

    [Fact]
    public void PauseDuringATryWhileWaitingStaysPaused() => OnMain(async () =>
    {
        var (player, provider, clock, _, _) = MakeOffline();
        player.Play(MakeTracks(4));
        await player.SettleAsync();
        provider.Engine.HoldLoads = true;
        provider.Engine.FailingIds = [];
        clock.Advance(PlayerController.ConnectionRetryInterval);
        Assert.True(await WaitUntil(() => provider.Engine.HeldCount == 1));
        player.Pause();
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.False(player.IsPlaying);
        Assert.Equal(0, clock.PendingCount);
        provider.Engine.HoldLoads = false;
        player.Resume();
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.Equal(0, player.CurrentIndex);
    });

    /// <summary>Offline the copy from another service can't be looked for either: the Spotify song waits, it isn't skipped.</summary>
    [Fact]
    public void OfflineASongThatPlaysFromAnotherServiceWaits() => OnMain(async () =>
    {
        var (player, youtube, spotify, search) = SearchingForAStandIn(out var tracks);
        var online = false;
        player.IsOnline = () => online;
        player.OnLoadFailure = _ => Assert.Fail("offline isn't the song's fault");
        await player.SettleAsync();
        search.SetException(ProviderException.Network("No such host is known."));
        Assert.True(await WaitUntil(() => player.IsWaitingForConnection));
        Assert.Equal(0, player.CurrentIndex);
        player.Substitute = (t, _) => Task.FromResult<Track?>(StandIn(t));
        online = true;
        // No scheduled time passes here: Play does what the returning connection does.
        player.ConnectionChanged();
        player.Pause();
        player.Resume();
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Playing));
        Assert.Equal("youtubeMusic:yt-t0", youtube.Engine.LastLoad?.TrackId);
        Assert.Equal(0, player.CurrentIndex);
    });

    /// <summary>The notice says "skipped" only when the player goes on.</summary>
    [Fact]
    public void AFailureTellsWhetherThePlayerGoesOn() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        var skipped = new List<bool>();
        player.OnLoadFailure = f => skipped.Add(f.Skipped);
        var tracks = MakeTracks(10);
        provider.Engine.FailingIds = tracks.Select(t => t.Id).ToHashSet();
        player.Play(tracks);
        await player.SettleAsync();
        Assert.Equal([true, true, true, true, false], skipped);
        skipped.Clear();
        player.Play(tracks[0]);
        await player.SettleAsync();
        Assert.Equal([false], skipped);
    });

    public static TheoryData<Exception?, bool> Errors => new()
    {
        { ProviderException.Network("x"), true },
        { new HttpRequestException("No such host"), true },
        { new HttpRequestException("403", null, System.Net.HttpStatusCode.Forbidden), false },
        { new HttpIOException(HttpRequestError.ResponseEnded), true },
        { new IOException("dropped"), true },
        { new System.Net.Sockets.SocketException(11001), true },
        { new InvalidOperationException("x", new IOException("dropped")), true },
        { new FileNotFoundException(), false },
        { ProviderException.Unplayable("Video unavailable"), false },
        { ProviderException.Server(503, "x"), false },
        { new InvalidOperationException(), false },
        { null, false },
    };

    [Theory]
    [MemberData(nameof(Errors), DisableDiscoveryEnumeration = true)]
    public void AnAnswerIsNoNetworkError(Exception? error, bool network) => Assert.Equal(network, NetworkErrors.Is(error));

    [Fact]
    public void NextWhileWaitingWaitsWithTheNextSong() => OnMain(async () =>
    {
        var (player, _, clock, setOnline, _) = MakeOffline();
        player.Play(MakeTracks(4));
        await player.SettleAsync();
        player.Next();
        await player.SettleAsync();
        Assert.Equal(1, player.CurrentIndex);
        Assert.True(player.IsWaitingForConnection);
        setOnline(true);
        clock.Advance(PlayerController.ReconnectDelay);
        await player.SettleAsync();
        Assert.Equal("t1", player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    [Fact]
    public void OfflineAtTheEndAutoplayGoesOnWithTheConnection() => OnMain(async () =>
    {
        var (player, provider, clock, setOnline, _) = MakeOffline("t0");
        player.Autoplay = true;
        provider.RadioError = ProviderException.Network("gone");
        provider.RadioResult = MakeTracks(2, "r");
        player.Play(MakeTracks(1));
        await player.SettleAsync();
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.True(player.IsWaitingForConnection);
        provider.RadioError = null;
        setOnline(true);
        clock.Advance(PlayerController.ReconnectDelay);
        await player.SettleAsync();
        Assert.Equal("r0", player.Current?.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    [Fact]
    public void TheBotCheckStopsAfterTwoSongs() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        var tracks = MakeTracks(10);
        provider.Engine.FailingIds = tracks.Select(t => t.Id).ToHashSet();
        provider.Engine.FailWith = ProviderException.Unplayable("WEB: Sign in to confirm you’re not a bot");
        player.Play(tracks);
        await player.SettleAsync();
        Assert.Equal(PlayerController.MaxBotCheckFailures, provider.Engine.Loads.Count);
        Assert.Equal(PlaybackState.Failed, player.State);
    });

    // MARK: undo for Play Next and Add to Queue (W26)

    [Fact]
    public void QueuedSongsCanBeTakenBack() => OnMain(async () =>
    {
        var (player, _, _) = Make();
        Assert.Empty(player.AddToQueue(MakeTracks(2))); // nothing played: they start
        Assert.Equal("t0", player.Current?.ProviderID);
        var next = player.PlayNext(MakeTracks(2, "n"));
        var later = player.AddToQueue(MakeTracks(2, "q"));
        Assert.Equal(["n0", "n1", "t1", "q0", "q1"], Ids(player.UpNext));
        Assert.Equal((2, 2), (next.Count, later.Count));

        var undo = new UndoStack();
        player.Unqueue(later, undo);
        Assert.Equal(["n0", "n1", "t1"], Ids(player.UpNext));
        undo.Undo(); // taking them out is itself undone
        Assert.Equal(["n0", "n1", "t1", "q0", "q1"], Ids(player.UpNext));

        // One that plays by now stays.
        player.Next();
        player.Unqueue(next);
        Assert.Equal("n0", player.Current?.ProviderID);
        Assert.Equal(["t1", "q0", "q1"], Ids(player.UpNext));
        await player.SettleAsync();
    });

    // MARK: shuffle turned off (D3), a song picked while shuffling (D4)

    private static QueueEntry Entry(string id, bool queued = false, bool auto = false) =>
        new(MakeTracks(1)[0] with { ProviderID = id }, isAutoplay: auto, isUserQueued: queued);

    /// <summary>The queue "a b [c] d", turned back with the ranks of <paramref name="order"/>: "+x" queued by the listener,
    /// "~x" from Autoplay.</summary>
    private static string Unshuffled(string queue, string order)
    {
        var entries = new List<QueueEntry>();
        int? current = null;
        foreach (var word in queue.Split(' '))
        {
            if (word[0] == '[') current = entries.Count;
            var id = word.Trim('[', ']');
            entries.Add(Entry(id.TrimStart('+', '~'), id[0] == '+', id[0] == '~'));
        }
        var places = order.Split(' ');
        var rank = entries.Where(e => places.Contains(e.Track.ProviderID)).ToDictionary(e => e.Uid, e => Array.IndexOf(places, e.Track.ProviderID));
        var (result, at, _) = QueueOrder.Unshuffled(entries, current, rank);
        Assert.Equal(current is null ? null : entries[current.Value], at is { } i ? result[i] : null);
        return string.Join(' ', result.Select((e, i) => i == at ? $"[{e.Track.ProviderID}]" : e.Track.ProviderID));
    }

    [Theory]
    // What follows the current song in the list follows it, heard or not. What was before it there stays before it when it
    // was heard, and waits behind the list's end when it wasn't.
    [InlineData("4 1 [3] 5 2", "1 2 3 4 5", "1 [3] 4 5 2")]
    [InlineData("[3] 5 2 1 4", "1 2 3 4 5", "[3] 4 5 1 2")]
    // Songs the listener queued stay right behind it, and autoplay's last.
    [InlineData("4 [3] +x +y 5 2 1 ~a", "1 2 3 4 5", "[3] x y 4 5 1 2 a")]
    // Queued further down since the shuffle: behind the list. Queued before it, at a place passed by now: next.
    [InlineData("[3] 2 1 4 5 +x", "1 2 3 4 5", "[3] 4 5 1 2 x")]
    [InlineData("[4] 5 +x 1 3 2", "1 2 x 3 4 5", "[4] x 5 1 2 3")]
    // Queued and heard: not again.
    [InlineData("2 +x [1] 3", "1 2 x 3", "x [1] 2 3")]
    // A queued song plays (no place in the list): on behind the list's song before it.
    [InlineData("5 3 +x [+y] 1 4 2", "1 2 3 4 5", "3 x [y] 4 5 1 2")]
    [InlineData("[+y] 2 1", "1 2", "[y] 1 2")]
    // Autoplay plays: the list is through.
    [InlineData("2 3 1 ~a [~b] ~c", "1 2 3", "1 2 3 a [b] c")]
    [InlineData("2 1", "1 2", "1 2")]
    // The cases of the iPhone's QueueOrderTests.swift.
    [InlineData("5 1 [3] 4 2 0", "0 1 2 3 4 5", "1 [3] 4 5 0 2")]
    [InlineData("[2] 0 1", "0 1 2", "[2] 0 1")]
    [InlineData("2 [0] +q1 +q2 1 3 +q3 ~a1", "0 1 2 3", "[0] q1 q2 1 2 3 q3 a1")]
    [InlineData("3 +q1 d1 [1] 2 d2 0", "0 1 2 3", "q1 d1 [1] 2 3 0 d2")]
    [InlineData("2 [+q1] 0 1 3", "0 1 2 3", "2 [q1] 3 0 1")]
    [InlineData("[d1] 1 0 2", "0 1 2", "[d1] 0 1 2")]
    [InlineData("1 0 [~a2] ~a1", "0 1 a1 a2", "0 1 [a2] a1")]
    [InlineData("1 0 [~a1] ~a2", "0 1", "0 1 [a1] a2")]
    [InlineData("[0] +q1 2 1", "0 1 q1 2", "[0] q1 1 2")]
    [InlineData("+q1 [0] 2 1", "0 1 q1 2", "q1 [0] 1 2")]
    [InlineData("[4] +q2 5 +q1 1 3 2", "1 2 q1 3 4 5", "[4] q2 q1 5 1 2 3")]
    [InlineData("[2] 4 +q1 1 3", "1 2 3 q1 4", "[2] 3 q1 4 1")]
    public void TurningShuffleOffGoesOnAfterTheCurrentSong(string queue, string order, string expected) =>
        Assert.Equal(expected, Unshuffled(queue, order));

    [Fact]
    public void TurningShuffleOffContinuesInThePlaylist() => OnMain(async () =>
    {
        var (player, _, _) = Make();
        var tracks = MakeTracks(30);
        player.Play(tracks, startAt: 19, shuffled: true);
        player.Next();
        player.Next();
        player.Jump(player.Queue.First(e => e.Track.ProviderID == "t12").Uid);
        player.PlayNext(MakeTracks(1, "n"));
        var heard = Ids(player.PreviousEntries).ToHashSet();
        Assert.InRange(heard.Count, 1, 3); // fewer when chance had t12 come early
        var currents = new List<string?>();
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerController.Current)) currents.Add(player.Current?.ProviderID);
        };
        player.Shuffle = false;
        Assert.Equal("t12", player.Current?.ProviderID);
        Assert.All(currents, c => Assert.Equal("t12", c)); // no other song shows in between
        // The songs before it in the list: the ones heard stand before it, the others follow after the list's end.
        var front = tracks.Take(12).Select(t => t.ProviderID).ToLookup(heard.Contains);
        Assert.Equal(front[true], Ids(player.PreviousEntries));
        Assert.Equal(["n0", .. tracks.Skip(13).Select(t => t.ProviderID), .. front[false]], Ids(player.UpNext));
        await player.SettleAsync();
    });

    [Theory]
    [InlineData(ShuffleMode.On)]
    [InlineData(ShuffleMode.Discover)]
    public void APickedSongKeepsShuffle(ShuffleMode mode) => OnMain(async () =>
    {
        var (player, _, _) = Make();
        player.ShuffleMode = mode;
        var tracks = MakeTracks(20);
        player.Play(tracks, startAt: 7);
        Assert.Equal(mode, player.ShuffleMode);
        Assert.Equal("t7", player.Current?.ProviderID);
        Assert.Equal(19, player.UpNext.Count(e => !e.IsDiscovery));
        await player.SettleAsync();
    });

    // MARK: Sound Check (W3): the same cases as AVPlaybackEngineTests.swift

    [Theory]
    [InlineData(null, 1)]
    [InlineData(0.0, 1)]
    [InlineData(6.0, 0.501)]
    [InlineData(40.0, 0.251)]
    [InlineData(-40.0, 1.995)]
    [InlineData(double.NaN, 1)]
    public void LoudnessBecomesAGain(double? db, double gain) => Assert.Equal(gain, Loudness.Gain(db), 3);

    [Fact]
    public void ThePlayersVolumeFollowsSoundCheckTheSliderAndTheFade()
    {
        Assert.Equal(0.8, Loudness.PlayerVolume(0.8, 6, soundCheck: false), 3);
        Assert.Equal(0.401, Loudness.PlayerVolume(0.8, 6, soundCheck: true), 3);
        Assert.Equal(0.2005, Loudness.PlayerVolume(0.8, 6, soundCheck: true, fade: 0.5), 3);
        // A quiet song can't be louder than the player goes.
        Assert.Equal(1, Loudness.PlayerVolume(0.8, -6, soundCheck: true), 3);
        Assert.Equal(0.798, Loudness.PlayerVolume(0.4, -6, soundCheck: true), 3);
        Assert.Equal(0, Loudness.PlayerVolume(0, -6, soundCheck: true), 3);
    }

    // MARK: a connection that died silently (W28)

    [Fact]
    public async Task AReadThatNeverAnswersFailsAfterTheLimit()
    {
        var error = await Assert.ThrowsAnyAsync<IOException>(() => StallLimit.RunAsync(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }, CancellationToken.None, TimeSpan.FromMilliseconds(50)));
        Assert.Contains("nothing", error.Message);
        Assert.Equal(7, await StallLimit.RunAsync(_ => Task.FromResult(7), CancellationToken.None));

        // The caller's own cancellation stays one.
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StallLimit.RunAsync(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }, cts.Token));
    }

    [Fact]
    public async Task TheLimitIsForEachReadNotForAll()
    {
        var bytes = await StallLimit.ReadAllAsync(new SlowStream(pieces: 6, TimeSpan.FromMilliseconds(60)), CancellationToken.None, TimeSpan.FromMilliseconds(250));
        Assert.Equal(6, bytes.Length);
    }

    private sealed class SlowStream(int pieces, TimeSpan delay) : MemoryStream
    {
        private int _left = pieces;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_left == 0) return 0;
            await Task.Delay(delay, cancellationToken);
            _left--;
            return 1;
        }
    }
}
