using OpenMusic.App.Services;
using Songless.Hub.Client.Sync;
using Songless.Hub.Engine;
using static OpenMusic.Core.Tests.T;
using H = Songless.Hub.Protocol;

namespace OpenMusic.Core.Tests;

/// <summary>Playing in sync: the player with the hub's rules and a second device, in a time that only the test moves.</summary>
public class SyncPlayerTests
{
    /// <summary>An engine that starts when it is told to.</summary>
    private sealed class TimedEngine(ManualScheduler clock) : FakeEngine, ITimedPlaybackEngine, IPlaybackEngine
    {
        private DateTimeOffset? _since;
        private double _from;
        private ScheduledAction? _start;

        public bool InTime { get; set; }
        public List<double> Cues { get; } = [];
        public List<double> Nudges { get; } = [];
        public bool Lost { get; set; }

        public double? PreciseTime => _since is { } since ? _from + (clock.Now - since).TotalSeconds : null;

        public async Task<bool?> CueAsync(double seconds)
        {
            Cues.Add(seconds);
            Quiet();
            if (Lost) return Lost = false;
            await Task.Yield();
            CurrentTime = seconds;
            Emit(new PlaybackEvent.StateChanged(PlaybackState.Paused));
            return true;
        }

        public void PlayAt(double seconds, double inSeconds)
        {
            _start?.Cancel();
            _start = clock.Schedule(inSeconds, () =>
            {
                // From where it stands, as MediaPlayer does: it isn't moved by a start.
                if (_since is null) (_from, _since) = (CurrentTime, clock.Now);
                Emit(new PlaybackEvent.StateChanged(PlaybackState.Playing));
            });
        }

        public void Nudge(double seconds)
        {
            Nudges.Add(seconds);
            _from += seconds;
        }

        public void Drift(double seconds) => _from += seconds;

        private void Quiet()
        {
            _start?.Cancel();
            if (PreciseTime is { } now) CurrentTime = now;
            _since = null;
        }

        void IPlaybackEngine.Play()
        {
            (_from, _since) = (CurrentTime, clock.Now);
            Play();
        }

        void IPlaybackEngine.Pause()
        {
            Quiet();
            Pause();
        }

        void IPlaybackEngine.Stop()
        {
            Quiet();
            Stop();
        }

        Task IPlaybackEngine.LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct)
        {
            Quiet();
            return LoadAsync(track, startAt, autoplay, ct);
        }
    }

    private sealed class Device : ISyncLink
    {
        private readonly World _world;
        public string Id { get; }
        public TimedEngine Engine { get; }
        public FakeProvider Provider { get; }
        public FakeProvider Spotify { get; } = new(ProviderId.Spotify);
        public PlayerController Player { get; }
        public SyncPlayer Sync { get; }
        public bool Online { get; set; } = true;

        public Device(World world, string id)
        {
            (_world, Id) = (world, id);
            Engine = new TimedEngine(world.Clock);
            Provider = new FakeProvider(engine: Engine);
            Player = new PlayerController(world.Clock) { Autoplay = false };
            Player.Register(Provider);
            Player.Register(Spotify);
            var clock = new SyncClock();
            clock.Add(0, World.HubAhead, 0);
            Sync = new SyncPlayer(Player, id, this, clock, () => world.Ms, world.Clock, ToHub, FromHub);
            world.Devices.Add(this);
            world.Every(0.25, Sync.Follower.Tick);
        }

        public void Receive(H.SyncState? state) => _world.Clock.Schedule(0.01, () => Sync.Follower.Apply(state));

        public void Start()
        {
            var data = Sync.StartData(0)!;
            Sync.Begin(_world.Room.Start(Id, data), 0, data.Queue);
        }

        public void Join() => Sync.Begin(_world.Room.Join(Id, new H.SyncStartData()), 0);

        private void Send(Action<SyncRoom> order)
        {
            if (!Online)
            {
                _world.Clock.Schedule(0, Sync.Disconnected);
                return;
            }
            _world.Clock.Schedule(0.01, () =>
            {
                try
                {
                    order(_world.Room);
                }
                catch (HubRequestException e) when (e.Code == H.ErrorCodes.SyncStale)
                {
                    Sync.Follower.Refused(_world.Room.Join(Id, new H.SyncStartData()));
                }
            });
        }

        void ISyncLink.Set(H.SyncSetData data) => Send(r => r.Set(Id, data));
        void ISyncLink.SetQueue(H.SyncQueueData data) => Send(r => r.SetQueue(Id, data));
        void ISyncLink.Report(H.SyncReportData data) => Send(r => r.Report(Id, data));
        void ISyncLink.Leave() => Send(r => r.Leave(Id));
    }

    private sealed class World
    {
        public const double HubAhead = 5_000_000;
        public ManualScheduler Clock { get; } = new();
        public SyncRoom Room { get; }
        public List<Device> Devices { get; } = [];
        public double Ms => (Clock.Now - DateTimeOffset.FromUnixTimeSeconds(1_800_000_000)).TotalMilliseconds;

        public World() => Room = new SyncRoom(() => (long)(Ms + HubAhead), () => Devices.Where(d => d.Online).Select(d => d.Id), (id, state) => Devices.First(d => d.Id == id).Receive(state));

        public void Every(double seconds, Action action) => Clock.Schedule(seconds, () =>
        {
            action();
            Every(seconds, action);
        });

        public async Task Run(double seconds)
        {
            for (var t = 0.0; t < seconds; t += 0.02)
            {
                Clock.Advance(0.02);
                for (var i = 0; i < 4; i++) await Task.Yield();
            }
        }
    }

    private static int _lists;
    private static List<Track> Songs(int count) => MakeTracks(count, $"l{Interlocked.Increment(ref _lists)}-");

    private static H.Track ToHub(Track t) => new()
    {
        Id = t.ProviderID, Provider = t.Provider.RawValue(), Title = t.Title, Artists = [], DurationMs = (long?)(t.Duration * 1000),
        Extra = t.Extra.Count == 0 ? null : t.Extra.ToDictionary(),
    };

    private static Track? FromHub(H.Track t) => ProviderIdExtensions.Parse(t.Provider) is { } provider
        ? new Track { ProviderID = t.Id, Provider = provider, Title = t.Title, Artists = [], Duration = t.DurationMs / 1000.0, Extra = t.Extra ?? [] } : null;

    private static async Task<(World World, Device Pc, Device Other)> Together(int songs = 4, Action<Device>? prepare = null)
    {
        var world = new World();
        var pc = new Device(world, "pc");
        var other = new Device(world, "other");
        prepare?.Invoke(other);
        pc.Player.Play(Songs(songs));
        await world.Run(0.2);
        pc.Start();
        other.Join();
        await world.Run(2);
        return (world, pc, other);
    }

    private static void AssertTogether(Device a, Device b)
    {
        Assert.Equal(PlaybackState.Playing, a.Player.State);
        Assert.Equal(PlaybackState.Playing, b.Player.State);
        Assert.Equal(a.Player.Current!.Id, b.Player.Current!.Id);
        Assert.InRange(Math.Abs(a.Engine.PreciseTime!.Value - b.Engine.PreciseTime!.Value), 0, 0.005);
    }

    [Fact]
    public void BothPlayTheSameAtTheSameTime() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        AssertTogether(pc, other);
        Assert.Equal(pc.Player.Queue.Select(e => e.Track.Id), other.Player.Queue.Select(e => e.Track.Id));
        Assert.True(pc.Engine.InTime);
        // The song that was playing wasn't loaded again.
        Assert.Single(pc.Engine.Loads);
        Assert.False(other.Engine.LastLoad!.Autoplay);
        // At the end of the song everybody goes on.
        pc.Engine.Finish();
        other.Engine.Finish();
        Assert.True(pc.Player.IsPlaying);
        await world.Run(2);
        AssertTogether(pc, other);
        Assert.Equal(1, other.Player.CurrentIndex);
        Assert.Equal(2, other.Engine.Loads.Count);
    });

    [Fact]
    public void PauseSeekAndNextReachTheOther() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        other.Player.Pause();
        await world.Run(0.5);
        Assert.Equal((PlaybackState.Paused, PlaybackState.Paused), (pc.Player.State, other.Player.State));
        Assert.Null(pc.Engine.PreciseTime);
        pc.Player.Resume();
        await world.Run(1.5);
        AssertTogether(pc, other);
        pc.Player.Seek(60);
        // It shows as playing, and nothing is heard until both are there.
        Assert.True(pc.Player.IsPlaying);
        Assert.Null(pc.Engine.PreciseTime);
        await world.Run(1.5);
        AssertTogether(pc, other);
        Assert.InRange(other.Engine.PreciseTime!.Value, 60.5, 62);
        other.Player.Next();
        await world.Run(1.5);
        AssertTogether(pc, other);
        Assert.Equal(1, pc.Player.CurrentIndex);
        pc.Player.Previous();
        await world.Run(1.5);
        Assert.Equal(0, other.Player.CurrentIndex);
        // While paused a skip plays the next song, on both.
        pc.Player.Pause();
        await world.Run(0.5);
        pc.Player.Next();
        await world.Run(1.5);
        Assert.Equal((1, PlaybackState.Playing), (other.Player.CurrentIndex, other.Player.State));
        AssertTogether(pc, other);
    });

    /// <summary>The engine fades out before the group's seek and tells the old place meanwhile: the lyrics went there, back
    /// and there again.</summary>
    [Fact]
    public void ASeekInAGroupNeverTellsTheOldPlaceAgain() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        pc.Engine.Emit(new PlaybackEvent.Time(12, null));
        Assert.Equal(12, pc.Player.CurrentTime);
        pc.Player.Seek(60);
        pc.Engine.Emit(new PlaybackEvent.Time(12.3, null));
        Assert.Equal(60, pc.Player.CurrentTime);
        await world.Run(1.5);
        AssertTogether(pc, other);
        pc.Engine.Emit(new PlaybackEvent.Time(61, null));
        Assert.Equal(61, pc.Player.CurrentTime);
    });

    /// <summary>The song began at 0:00, and is wanted there again: nobody stays where it was, and nobody is silent.</summary>
    [Fact]
    public void TheSongFromItsStartAgain() => OnMain(async () =>
    {
        var (world, pc, other) = await Together(songs: 1);
        void FromTheStart()
        {
            AssertTogether(pc, other);
            Assert.InRange(pc.Engine.PreciseTime!.Value, 0.5, 2);
        }
        await world.Run(10);
        pc.Player.Seek(0);
        await world.Run(2);
        FromTheStart();
        await world.Run(10);
        other.Player.Previous();
        await world.Run(2);
        FromTheStart();
        foreach (var mode in new[] { RepeatMode.One, RepeatMode.All })
        {
            pc.Player.RepeatMode = mode;
            await world.Run(10);
            pc.Engine.Finish();
            other.Engine.Finish();
            await world.Run(2);
            FromTheStart();
        }
        // The queue's end, and Play.
        pc.Player.RepeatMode = RepeatMode.Off;
        await world.Run(10);
        pc.Engine.Finish();
        other.Engine.Finish();
        await world.Run(2);
        Assert.False(pc.Player.IsPlaying || other.Player.IsPlaying);
        other.Player.TogglePlayPause();
        await world.Run(2);
        FromTheStart();
    });

    [Fact]
    public void APrivateSessionOnOneDeviceHoldsOnAll() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        var counted = new List<string>();
        pc.Player.OnTrackPlayed = p => counted.Add(p.Track.Id);
        pc.Engine.PlayUntil(60);
        Assert.Single(counted);
        other.Sync.Follower.SetPrivate(true);
        await world.Run(0.5);
        Assert.True(pc.Player.IsPrivate);
        Assert.False(pc.Sync.Follower.IsPrivateHere);
        var kept = pc.Player.EarlierQueues.Count;
        // What the private one plays is kept nowhere, not even once the group is over.
        other.Player.Play(Songs(3));
        await world.Run(2);
        AssertTogether(pc, other);
        pc.Engine.PlayUntil(60);
        Assert.Single(counted);
        Assert.Single(pc.Player.RecentlyPlayed);
        Assert.True(pc.Player.Snapshot().IsPrivate);
        other.Sync.Follower.Leave();
        await world.Run(0.5);
        Assert.False(pc.Player.IsPrivate);
        var after = pc.Player.EarlierQueues.Count;
        pc.Player.Play(Songs(2));
        Assert.Equal(after, pc.Player.EarlierQueues.Count);
        Assert.InRange(after, kept, kept + 1); // the group's queue from before
    });

    [Fact]
    public void ADeviceThatIsOffHopsBack() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        other.Engine.Drift(-0.2);
        await world.Run(4);
        Assert.Single(other.Engine.Nudges);
        Assert.Empty(pc.Engine.Nudges);
        AssertTogether(pc, other);
        other.Engine.Drift(-3);
        await world.Run(5);
        Assert.Single(other.Engine.Nudges);
        AssertTogether(pc, other);
    });

    [Fact]
    public void TheQueueFollowsBothWays() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        var added = Songs(1);
        other.Player.PlayNext(added);
        await world.Run(1);
        Assert.Equal(added[0].ProviderID, pc.Player.UpNext[0].Track.ProviderID);
        pc.Player.Remove(pc.Player.UpNext[^1].Uid);
        pc.Player.RepeatMode = RepeatMode.All;
        await world.Run(1);
        Assert.Equal(pc.Player.Queue.Select(e => e.Track.Id), other.Player.Queue.Select(e => e.Track.Id));
        Assert.Equal(RepeatMode.All, other.Player.RepeatMode);
        // Nothing was interrupted.
        Assert.Single(pc.Engine.Loads);
        AssertTogether(pc, other);
        // Another list played on one of them is everybody's.
        var list = Songs(3);
        other.Player.Play(list, startAt: 2);
        await world.Run(2);
        AssertTogether(pc, other);
        Assert.Equal(0, pc.Player.CurrentIndex);
        Assert.Equal([list[2].Id, list[0].Id, list[1].Id], pc.Player.Queue.Select(e => e.Track.Id));
        // A song picked further down comes next there too, and the one skipped after it.
        other.Player.Jump(other.Player.Queue[2].Uid);
        await world.Run(2);
        AssertTogether(pc, other);
        Assert.Equal(1, pc.Player.CurrentIndex);
        Assert.Equal([list[2].Id, list[1].Id, list[0].Id], pc.Player.Queue.Select(e => e.Track.Id));
    });

    [Fact]
    public void ASongThatCannotPlayHereIsWaitedOut() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        var failures = new List<bool>();
        other.Player.OnLoadFailure = f => failures.Add(f.Skipped);
        other.Engine.FailingIds = [pc.Player.Queue[1].Track.Id];
        pc.Player.Next();
        await world.Run(2);
        Assert.Equal((PlaybackState.Playing, PlaybackState.Failed), (pc.Player.State, other.Player.State));
        Assert.Equal((1, 1), (pc.Player.CurrentIndex, other.Player.CurrentIndex));
        Assert.Equal([false], failures);
        Assert.Equal(H.SyncMemberStatus.Cannot, pc.Sync.Follower.Room!.Members[1].Status);
        pc.Player.Next();
        await world.Run(2);
        AssertTogether(pc, other);
    });

    [Fact]
    public void ASpotifySongPlaysFromItsStandIn() => OnMain(async () =>
    {
        Track Copy(Track track, double length) => track with
        {
            ProviderID = "copy", Provider = ProviderId.YouTubeMusic, Duration = length, Extra = new Dictionary<string, string> { ["substituteFor"] = track.Id },
        };
        var world = new World();
        var pc = new Device(world, "pc");
        var other = new Device(world, "other");
        var songs = Songs(1);
        var spotify = songs[0] with { ProviderID = "sp", Provider = ProviderId.Spotify };
        pc.Player.Substitute = (track, _) => Task.FromResult<Track?>(Copy(track, spotify.Duration!.Value + 1));
        pc.Player.Play([songs[0], spotify]);
        await world.Run(0.2);
        pc.Start();
        other.Join();
        await world.Run(2);
        pc.Player.Next();
        await world.Run(2);
        // Here it plays its copy; the other device has none, and Spotify's app can't be timed.
        Assert.Equal(PlaybackState.Playing, pc.Player.State);
        Assert.Equal("copy", pc.Player.Current!.ProviderID);
        Assert.Equal("sp", pc.Sync.Follower.Room!.Track!.Id);
        Assert.Equal((H.SyncMemberStatus.Cannot, H.SyncReasons.NotTimed), (pc.Sync.Follower.Room.Members[1].Status, pc.Sync.Follower.Room.Members[1].Reason));
        Assert.Empty(other.Spotify.Engine.Loads);
        // A copy of another length isn't the same recording.
        other.Player.Substitute = (track, _) => Task.FromResult<Track?>(Copy(track, spotify.Duration!.Value + 30));
        pc.Player.Seek(0);
        await world.Run(2);
        Assert.Equal(H.SyncReasons.OtherVersion, pc.Sync.Follower.Room.Members[1].Reason);
    });

    [Fact]
    public void LeavingAndLosingTheHub() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        other.Sync.Follower.Leave();
        Assert.Equal(PlaybackState.Paused, other.Player.State);
        Assert.False(other.Engine.InTime);
        await world.Run(0.5);
        Assert.Equal(PlaybackState.Playing, pc.Player.State);
        Assert.Single(pc.Sync.Follower.Room!.Members);
        // Its own again: it plays by itself.
        other.Player.Resume();
        Assert.Equal(PlaybackState.Playing, other.Player.State);
        Assert.True(pc.Sync.Follower.IsActive);
        // Without the hub the music plays on, and what is asked for happens here.
        pc.Online = false;
        await world.Run(3);
        Assert.Equal(PlaybackState.Playing, pc.Player.State);
        pc.Player.Next();
        await world.Run(0.5);
        Assert.False(pc.Player.IsInSync);
        Assert.Equal((1, PlaybackState.Playing), (pc.Player.CurrentIndex, pc.Player.State));
    });

    [Fact]
    public void PlayWithoutTheHubPlaysHere() => OnMain(async () =>
    {
        var (world, pc, _) = await Together();
        pc.Player.Pause();
        await world.Run(0.5);
        pc.Online = false;
        pc.Player.Resume();
        await world.Run(0.5);
        Assert.Equal((false, PlaybackState.Playing), (pc.Player.IsInSync, pc.Player.State));
    });

    [Fact]
    public void TheListenersOwnSettingsRestMeanwhile() => OnMain(async () =>
    {
        var (world, pc, other) = await Together(prepare: d => d.Player.Play(Songs(5)));
        pc.Player.SoftNext = true;
        pc.Player.SetTrim(pc.Player.Current!, new SongTrim(10, 20));
        Assert.True(pc.Player.CurrentTrim.IsEmpty);
        Assert.False(pc.Player.CanSetTempo);
        pc.Player.Seek(0);
        await world.Run(2);
        Assert.InRange(pc.Engine.PreciseTime!.Value, 0.5, 2);
        // The queue this device had before is kept.
        Assert.Equal(5, other.Player.EarlierQueues[0].Queue.Count);
        pc.Player.ClearQueue();
        Assert.False(pc.Player.IsInSync);
        await world.Run(1);
        Assert.Equal(PlaybackState.Playing, other.Player.State);
    });

    /// <summary>"Stop at the end of this song" on one device: the group stops there, also when another device was at the end
    /// first and went on to the next song.</summary>
    [Theory]
    [InlineData("together", 4)]
    [InlineData("the other first", 4)]
    [InlineData("the other far ahead", 4)]
    [InlineData("the other first", 1)]
    [InlineData("the other far ahead", 1)]
    public void TheSleepTimerStopsTheGroup(string who, int songs) => OnMain(async () =>
    {
        var (world, pc, other) = await Together(songs);
        if (songs == 1) pc.Player.RepeatMode = RepeatMode.One;
        pc.Player.Seek(pc.Player.Duration!.Value - 3);
        await world.Run(2);
        AssertTogether(pc, other);
        pc.Player.SetSleepTimerEndOfTrack();
        other.Engine.Finish();
        // Its "next, playing" is at the hub before this device's song is over, or has even come back from there.
        if (who == "the other first") await world.Run(0.012);
        if (who == "the other far ahead") await world.Run(0.3);
        else pc.Engine.Finish();
        await world.Run(3);
        Assert.Equal((PlaybackState.Paused, PlaybackState.Paused), (pc.Player.State, other.Player.State));
        var at = songs == 1 ? 0 : 1;
        Assert.Equal((at, at), (pc.Player.CurrentIndex, other.Player.CurrentIndex));
        Assert.Equal(H.SyncPhases.Paused, pc.Sync.Follower.Room!.Phase);
        Assert.Equal(SleepTimer.Off, pc.Player.SleepTimer);
        Assert.Null(pc.Engine.PreciseTime);
        // And goes on when somebody wants it to.
        other.Player.Resume();
        await world.Run(2);
        AssertTogether(pc, other);
        Assert.Equal(at, pc.Player.CurrentIndex);
    });

    /// <summary>A song skipped on another device isn't the end of this one: the timer waits for the next song's.</summary>
    [Fact]
    public void ASkipElsewhereLeavesTheSleepTimerOn() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        pc.Player.SetSleepTimerEndOfTrack();
        other.Player.Next();
        await world.Run(2);
        AssertTogether(pc, other);
        Assert.Equal(SleepTimer.EndOfTrack, pc.Player.SleepTimer);
    });

    /// <summary>Nor is one the group paused shortly before its end.</summary>
    [Fact]
    public void ASongPausedAtItsEndLeavesTheSleepTimerOn() => OnMain(async () =>
    {
        var (world, pc, other) = await Together();
        pc.Player.Seek(pc.Player.Duration!.Value - 3);
        await world.Run(2);
        pc.Player.SetSleepTimerEndOfTrack();
        other.Player.Pause();
        await world.Run(1);
        other.Player.Jump(other.Player.Queue[1].Uid);
        await world.Run(2);
        AssertTogether(pc, other);
        Assert.Equal((1, SleepTimer.EndOfTrack), (pc.Player.CurrentIndex, pc.Player.SleepTimer));
    });

    /// <summary>A start and end rest in sync, and aren't lost when one of them is set anyway.</summary>
    [Fact]
    public void AStartStaysWhenAnEndIsSetInSync() => OnMain(async () =>
    {
        var (world, pc, _) = await Together();
        var song = pc.Player.Current!;
        pc.Player.SetTrim(song, SongTrim.Of(12, 150));
        Assert.False(pc.Player.CanSetTrim);
        pc.Player.EndHere(100);
        Assert.Equal(SongTrim.Of(12, 100), pc.Player.TrimOf(song));
        pc.Player.StartHere(20);
        Assert.Equal(SongTrim.Of(20, 100), pc.Player.TrimOf(song));
        pc.Sync.Follower.Leave();
        await world.Run(0.5);
        Assert.True(pc.Player.CanSetTrim);
    });

    [Fact]
    public void OnlyOneDeviceAddsAutoplaysSongs() => OnMain(async () =>
    {
        var (world, pc, other) = await Together(songs: 1);
        foreach (var device in new[] { pc, other }) device.Provider.RadioResult = Songs(3);
        pc.Player.Autoplay = other.Player.Autoplay = true;
        await world.Run(2);
        Assert.Empty(other.Provider.RadioCalls);
        Assert.Equal((4, 4), (pc.Player.Queue.Count, other.Player.Queue.Count));
        // Once it leaves, the other one does.
        pc.Sync.Follower.Leave();
        await world.Run(0.5);
        Assert.True(other.Sync.Follower.IsLead);
    });

    private static readonly PlaybackContext List = new(PlaybackContextKind.Playlist, "Late Night", "PL1", ProviderId.YouTubeMusic);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARepeatedPlaylistStaysOneForEverybody(bool startedByOther) => OnMain(async () =>
    {
        // Who fills the queue up (the PC) doesn't know where the songs came from when the other device started them.
        var (world, pc, other) = await Together();
        var starter = startedByOther ? other : pc;
        var list = Songs(6);
        pc.Provider.RadioResult = Songs(3);
        pc.Player.Autoplay = true;
        starter.Player.PlayUpTo(list, 5, List);
        await world.Run(2);
        Assert.Equal((9, 9), (pc.Player.Queue.Count, other.Player.Queue.Count));
        starter.Player.RepeatMode = RepeatMode.All;
        await world.Run(2);
        foreach (var device in new[] { pc, other })
        {
            Assert.Equal(RepeatMode.All, device.Player.RepeatMode);
            Assert.Equal(list.Select(t => t.Id), device.Player.Queue.Select(e => e.Track.Id));
            Assert.Equal(5, device.Player.CurrentIndex);
        }
        AssertTogether(pc, other);
        other.Player.Next();
        await world.Run(2);
        AssertTogether(pc, other);
        Assert.Equal((0, 6), (pc.Player.CurrentIndex, pc.Player.Queue.Count));
        Assert.Single(pc.Provider.RadioCalls);
    });

    [Fact]
    public void ALongQueueGoesInPieces()
    {
        Assert.Equal((0, 120), SyncWindow.Of(120, 119));
        Assert.Equal((0, 300), SyncWindow.Of(1000, 99));
        Assert.Equal((50, 350), SyncWindow.Of(1000, 100));
        Assert.Equal((850, 1000), SyncWindow.Of(1000, 999));
        OnMain(async () =>
        {
            var world = new World();
            var pc = new Device(world, "pc");
            var other = new Device(world, "other");
            pc.Player.PlayUpTo(Songs(500), 120);
            await world.Run(0.2);
            pc.Start();
            other.Join();
            await world.Run(2);
            AssertTogether(pc, other);
            Assert.Equal((300, 70), (other.Player.Queue.Count, other.Player.CurrentIndex));
            other.Player.PlayNext(Songs(1));
            await world.Run(1);
            // Nothing of the long queue is lost.
            Assert.Equal((501, 120), (pc.Player.Queue.Count, pc.Player.CurrentIndex));
        });
    }
}
