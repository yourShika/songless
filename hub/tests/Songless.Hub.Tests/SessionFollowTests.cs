using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>What was heard last goes on where the listener is (PROTOCOL.md 9a). SonglessHubKit's HubSessionFollowTests
/// checks the same cases.</summary>
public class SessionFollowTests
{
    private static PlaybackState State(long? playedAt, bool playing = false, bool empty = false) => new()
    {
        Track = empty ? null : new Track { Id = "t", Provider = "youtubeMusic", Title = "T" },
        IsPlaying = playing,
        PlayedAt = playedAt,
    };

    private static Dictionary<string, PlaybackState> Others(params (string Id, PlaybackState State)[] states) => states.ToDictionary(s => s.Id, s => s.State);

    [Fact]
    public void The_device_used_last_is_gone_on_with()
    {
        Assert.Equal("pc", SessionFollow.Source(null, 100, Others(("pc", State(300)), ("tv", State(200)))));
        Assert.Equal("pc", SessionFollow.Source(null, null, Others(("pc", State(300)))));
        // Used here later, or at the same time.
        Assert.Null(SessionFollow.Source(null, 400, Others(("pc", State(300)))));
        Assert.Null(SessionFollow.Source(null, 300, Others(("pc", State(300)))));
        // One plays, has nothing, or doesn't say when.
        Assert.Null(SessionFollow.Source(null, 100, Others(("pc", State(300)), ("tv", State(200, playing: true)))));
        Assert.Null(SessionFollow.Source(State(100, playing: true), 100, Others(("pc", State(300)))));
        Assert.Null(SessionFollow.Source(null, 100, Others(("pc", State(300, empty: true)), ("tv", State(null)))));
        // The same one everywhere.
        Assert.Equal("a", SessionFollow.Source(null, 100, Others(("b", State(300)), ("a", State(300)))));
    }

    [Fact]
    public void A_paused_device_is_held_for_a_while()
    {
        Assert.True(SessionFollow.Holds(State(0, playing: true), 0, 10_000_000));
        Assert.True(SessionFollow.Holds(State(1000), 0, 1000 + SessionFollow.HoldsMs - 1));
        Assert.False(SessionFollow.Holds(State(1000), 0, 1000 + SessionFollow.HoldsMs));
        Assert.True(SessionFollow.Holds(State(1000), 5000, 1000 + SessionFollow.HoldsMs));
    }

    [Fact]
    public void A_window_is_found_in_the_queue()
    {
        Assert.Equal(2, SessionFollow.Place(["a", "b", "c", "d"], ["b", "c"], 1));
        Assert.Equal(3, SessionFollow.Place(["a", "b", "a", "c"], ["a", "c"], 1));
        Assert.Null(SessionFollow.Place(["a", "b", "c"], ["b", "d"], 0));
        Assert.Null(SessionFollow.Place(["a"], ["a", "b"], 0));
        Assert.Null(SessionFollow.Place(["a"], ["a"], 1));
        Assert.Null(SessionFollow.Place(["a"], [], 0));
    }

    [Fact]
    public void Only_what_the_listener_does_counts_as_use()
    {
        var clock = new SessionClock(50);
        // Put back at launch.
        Assert.False(clock.Seen("a", "q", 10_000, false, 1000));
        Assert.Equal(50, clock.PlayedAt);
        Assert.False(clock.Seen("a", "q", 10_900, false, 1100));
        // Moved on, another queue, another song.
        Assert.True(clock.Seen("a", "q", 20_000, false, 1200));
        Assert.True(clock.Seen("a", "r", 20_000, false, 1300));
        Assert.True(clock.Seen("b", "r", 0, false, 1400));
        Assert.Equal(1400, clock.PlayedAt);
        // Playing always counts, and so does the pause after it.
        Assert.True(clock.Seen("b", "r", 0, true, 1500));
        Assert.True(clock.Seen("b", "r", 0, true, 1600));
        Assert.True(clock.Seen("b", "r", 0, false, 1700));
        Assert.False(clock.Seen("b", "r", 0, false, 1800));
        Assert.Equal(1700, clock.PlayedAt);
        // Taken over: as old as it was there.
        clock.Took("c", "s", 5000, 900);
        Assert.False(clock.Seen("c", "s", 5000, false, 1900));
        Assert.Equal(900, clock.PlayedAt);
        // Emptied by the listener; nothing there to begin with doesn't count.
        Assert.True(clock.Cleared(2000));
        Assert.False(clock.Cleared(2100));
        Assert.Equal(2000, clock.PlayedAt);
        Assert.False(new SessionClock().Cleared(10));
    }

    [Fact]
    public async Task The_hub_passes_on_when_a_device_was_used()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        async Task<long?> Told(PlaybackState state)
        {
            phone.Send(MessageTypes.StatePublish, new StatePublishData { State = state });
            return (await pc.NextAsync(MessageTypes.StateChanged)).Data<StateChangedData>().State!.PlayedAt;
        }

        var now = hub.Time.NowMs;
        Assert.Equal(now - 5000, await Told(Samples.Playing(playing: false) with { PlayedAt = now - 5000 }));
        Assert.Equal(now, await Told(Samples.Playing(playing: false) with { PlayedAt = now + 60_000 }));
        Assert.Null(await Told(Samples.Playing(playing: false)));
        Assert.Equal(now, await Told(Samples.Playing() with { PlayedAt = 1 }));
        Assert.Null(await Told(Samples.Playing()));
    }
}
