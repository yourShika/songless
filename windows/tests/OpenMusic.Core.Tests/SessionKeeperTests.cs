using Songless.Devices;
using H = Songless.Hub.Protocol;

namespace OpenMusic.Core.Tests;

/// <summary>Two devices on a hub: what was heard last on one goes on on the other (hub/PROTOCOL.md 9a).</summary>
public sealed class SessionKeeperTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("songless-session").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class Device
    {
        public PlayerController Player { get; }
        public FakeProvider Provider { get; } = new();
        public SessionKeeper Keeper { get; }

        public Device(string folder, string name, Func<Track, bool>? plays = null)
        {
            Player = new PlayerController(new ManualScheduler()) { Autoplay = false };
            Player.Register(Provider);
            Keeper = new SessionKeeper(Player, Path.Combine(folder, name), t => $"{t.Provider.RawValue()}:{t.ProviderID}",
                h => new Track { ProviderID = h.Id, Provider = ProviderId.YouTubeMusic, Title = h.Title } is var t && plays?.Invoke(t) != false ? t : null);
        }

        private static H.Track ToHub(Track t) => new() { Id = t.ProviderID, Provider = t.Provider.RawValue(), Title = t.Title };

        /// <summary>What this device tells the hub.</summary>
        public Dictionary<string, H.PlaybackState> State(long now, int before = 20, int after = 250)
        {
            Keeper.Seen(now);
            var (start, count) = H.QueuePlaces.Window(Player.Queue.Count, Player.CurrentIndex ?? 0, before, after);
            return new()
            {
                ["other"] = new H.PlaybackState
                {
                    Track = Player.Current is { } current ? ToHub(current) : null,
                    PositionMs = (long)(Player.CurrentTime * 1000),
                    IsPlaying = Player.IsPlaying,
                    Repeat = Player.RepeatMode == RepeatMode.All ? "all" : "off",
                    PlayedAt = Keeper.PlayedAt,
                    Queue = new H.QueueSnapshot { Tracks = [.. Player.Queue.Skip(start).Take(count).Select(e => ToHub(e.Track) with { Origin = PlayerController.OriginOf(e) })], Index = (Player.CurrentIndex ?? 0) - start },
                },
            };
        }
    }

    /// <summary>The phone's music only rests for the transition editor: it stays, and what was heard elsewhere isn't counted as
    /// taken over.</summary>
    [Fact]
    public void Music_that_comes_back_after_the_editor_stays() => T.OnMain(async () =>
    {
        Device pc = new(_folder, "pc"), phone = new(_folder, "phone");
        phone.Player.Play(T.MakeTracks(3, "mine"));
        await phone.Player.SettleAsync();
        phone.Keeper.Seen(500);
        var rest = new MusicRest(phone.Player, () => { });
        rest.Begin();
        phone.Keeper.Seen(600);
        pc.Player.Play(T.MakeTracks(5, "a"), startAt: 2);
        await pc.Player.SettleAsync();
        pc.Keeper.Seen(1000);
        pc.Player.Pause();
        Assert.Null(phone.Keeper.Follow(pc.State(2000), 2100));
        Assert.Equal(("mine0", 600), (phone.Player.Current!.ProviderID, phone.Keeper.PlayedAt));
        rest.End();
        Assert.True(phone.Player.IsPlaying);
    });

    [Fact]
    public void A_playlist_that_repeats_stays_one_on_the_other_device() => T.OnMain(async () =>
    {
        Device pc = new(_folder, "pc"), phone = new(_folder, "phone");
        pc.Provider.RadioResult = T.MakeTracks(3, "radio");
        pc.Player.Autoplay = true;
        pc.Player.Play(T.MakeTracks(5, "a"), startAt: 4, context: new PlaybackContext(PlaybackContextKind.LikedSongs, "Liked Songs"));
        await pc.Player.SettleAsync();
        pc.Keeper.Seen(1000);
        pc.Player.Pause();
        Assert.Equal(8, pc.Player.Queue.Count);
        Assert.Equal("other", phone.Keeper.Follow(pc.State(2000), 2100));
        Assert.Equal((8, 4), (phone.Player.Queue.Count, phone.Player.CurrentIndex));
        phone.Player.RepeatMode = RepeatMode.All;
        Assert.Equal(T.MakeTracks(5, "a").Select(t => t.ProviderID), phone.Player.Queue.Select(e => e.Track.ProviderID));
    });

    [Fact]
    public void A_paused_song_goes_on_on_the_other_device() => T.OnMain(async () =>
    {
        Device pc = new(_folder, "pc"), phone = new(_folder, "phone");
        // The phone holds an older queue.
        phone.Player.Play(T.MakeTracks(3, "old"));
        await phone.Player.SettleAsync();
        phone.Keeper.Seen(500);
        phone.Player.Pause();
        phone.Keeper.Seen(600);

        pc.Player.Play(T.MakeTracks(5, "a"), startAt: 2);
        pc.Player.RepeatMode = RepeatMode.All;
        await pc.Player.SettleAsync();
        pc.Provider.Engine.Tick(42);
        // While it plays there, nothing moves.
        Assert.Null(phone.Keeper.Follow(pc.State(1000), 1000));
        pc.Player.Pause();
        var loads = phone.Provider.Engine.Loads.Count;
        Assert.Equal("other", phone.Keeper.Follow(pc.State(2000), 2100));
        Assert.Equal("a2", phone.Player.Current!.ProviderID);
        Assert.Equal((5, 2, 42.0, RepeatMode.All, false), (phone.Player.Queue.Count, phone.Player.CurrentIndex, phone.Player.CurrentTime, phone.Player.RepeatMode, phone.Player.IsPlaying));
        Assert.Equal(2000, phone.Keeper.PlayedAt);
        // Nothing is loaded for it, the queue from before is kept, and it doesn't come back as the phone's own.
        Assert.Equal(loads, phone.Provider.Engine.Loads.Count);
        Assert.Single(phone.Player.EarlierQueues);
        Assert.Null(phone.Keeper.Follow(pc.State(2200), 2200));
        Assert.Null(pc.Keeper.Follow(phone.State(2300), 2300));

        // Moved on over there while paused: the same queue stays, only the place changes.
        var entries = phone.Player.Queue.Select(e => e.Uid).ToList();
        pc.Player.Seek(60);
        Assert.Equal("other", phone.Keeper.Follow(pc.State(3000), 3000));
        Assert.Equal(60, phone.Player.CurrentTime);
        Assert.Equal(entries, phone.Player.Queue.Select(e => e.Uid));

        // Play goes on from there, and after a pause the PC has it.
        phone.Player.Resume();
        await phone.Player.SettleAsync();
        Assert.Equal(new FakeEngine.LoadCall("youtubeMusic:a2", 60, true), phone.Provider.Engine.LastLoad);
        phone.Provider.Engine.Tick(75);
        phone.State(4000);
        phone.Player.Pause();
        Assert.Equal("other", pc.Keeper.Follow(phone.State(5000), 5000));
        Assert.Equal((2, 75.0, false), (pc.Player.CurrentIndex, pc.Player.CurrentTime, pc.Player.IsPlaying));
        pc.Player.Resume();
        await pc.Player.SettleAsync();
        Assert.Equal(75, pc.Player.CurrentTime);
    });

    [Fact]
    public void What_the_listener_did_here_last_stays() => T.OnMain(async () =>
    {
        Device pc = new(_folder, "pc"), phone = new(_folder, "phone");
        pc.Player.Play(T.MakeTracks(3, "a"));
        await pc.Player.SettleAsync();
        pc.State(1000);
        pc.Player.Pause();
        var there = pc.State(1500);

        phone.Player.Play(T.MakeTracks(3, "b"));
        await phone.Player.SettleAsync();
        phone.Keeper.Seen(1200);
        Assert.Null(phone.Keeper.Follow(there, 1600));
        // Paused a moment ago, before anything was told: that is later.
        phone.Player.Pause();
        Assert.Null(phone.Keeper.Follow(there, 9000));
        Assert.Equal("b0", phone.Player.Current!.ProviderID);

        // The time outlives the app.
        var again = new Device(_folder, "phone");
        again.Player.Restore(phone.Player.Snapshot());
        Assert.Null(again.Keeper.Follow(there, 10_000));
        Assert.Equal(9000, again.Keeper.PlayedAt);
        // Never used: whatever there is.
        var fresh = new Device(_folder, "tv");
        Assert.Equal("other", fresh.Keeper.Follow(there, 10_000));
        Assert.Equal("a0", fresh.Player.Current!.ProviderID);
    });

    [Fact]
    public void A_private_session_neither_goes_nor_comes() => T.OnMain(async () =>
    {
        Device pc = new(_folder, "pc"), phone = new(_folder, "phone");
        pc.Player.IsPrivate = true;
        pc.Player.Play(T.MakeTracks(3, "a"));
        await pc.Player.SettleAsync();
        pc.Player.Pause();
        Assert.Null(phone.Keeper.Follow(pc.State(1000), 1000));
        phone.Player.Play(T.MakeTracks(3, "b"));
        await phone.Player.SettleAsync();
        phone.Player.Pause();
        Assert.Null(pc.Keeper.Follow(phone.State(2000), 2000));
    });

    [Fact]
    public void Songs_this_device_cannot_play_are_left_out() => T.OnMain(async () =>
    {
        Device pc = new(_folder, "pc"), phone = new(_folder, "phone", t => t.ProviderID != "a1");
        pc.Player.Play(T.MakeTracks(4, "a"), startAt: 2);
        await pc.Player.SettleAsync();
        pc.State(900);
        pc.Player.Pause();
        Assert.Equal("other", phone.Keeper.Follow(pc.State(1000), 1000));
        Assert.Equal(["a0", "a2", "a3"], phone.Player.Queue.Select(e => e.Track.ProviderID));
        Assert.Equal("a2", phone.Player.Current!.ProviderID);
        // The song itself can't play here: what is here stays.
        phone.Player.Jump(phone.Player.Queue[0].Uid);
        phone.Player.Pause();
        phone.Keeper.Seen(1100);
        pc.Player.Jump(pc.Player.Queue[1].Uid);
        pc.Player.Pause();
        Assert.Null(phone.Keeper.Follow(pc.State(2000), 2000));
        Assert.Equal("a0", phone.Player.Current!.ProviderID);
    });
}
