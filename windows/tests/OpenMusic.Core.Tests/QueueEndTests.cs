using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>The end of the queue: Autoplay turned off, the last song removed, a skip right at the end, and a long set
/// coming next (audit 2026-12-20, BUG-20 and BUG-31). Swift has the same tests in PlayerControllerTests.</summary>
public class QueueEndTests
{
    private static (PlayerController Player, FakeProvider Provider) Make(bool autoplay = false)
    {
        var player = new PlayerController(new ManualScheduler());
        var provider = new FakeProvider();
        player.Register(provider);
        player.Autoplay = autoplay;
        return (player, provider);
    }

    [Fact]
    public void AutoplayOffWhileItsRadioLoadsBringsNothing() => OnMain(async () =>
    {
        var (p, f) = Make(autoplay: true);
        f.HoldRadio = true;
        f.RadioResult = MakeTracks(5, "r");
        p.Play(MakeTracks(1));
        await WaitUntil(() => f.RadioCalls.Count == 1);
        p.Autoplay = false;
        f.ReleaseRadio();
        await p.SettleAsync();
        Assert.Single(p.Queue);
        f.Engine.Finish();
        await p.SettleAsync();
        Assert.Equal(PlaybackState.Ended, p.State);
    });

    [Fact]
    public void AutoplayOffStopsAfterTheListenersSongs() => OnMain(async () =>
    {
        var (p, f) = Make(autoplay: true);
        f.RadioResult = MakeTracks(5, "r");
        p.Play(MakeTracks(2));
        await p.SettleAsync();
        f.Engine.Finish();
        await p.SettleAsync();
        await WaitUntil(() => p.Queue.Count == 7);
        p.Autoplay = false;
        Assert.Equal(["t0", "t1"], p.Queue.Select(e => e.Track.ProviderID));
        Assert.Equal("t1", p.Current!.ProviderID);
        f.Engine.Finish();
        await p.SettleAsync();
        Assert.Equal(PlaybackState.Ended, p.State);
    });

    [Fact]
    public void AnAutoplaySongTheListenerMovedStays() => OnMain(async () =>
    {
        var (p, f) = Make(autoplay: true);
        f.RadioResult = MakeTracks(5, "r");
        p.Play(MakeTracks(1));
        await WaitUntil(() => p.Queue.Count == 6);
        // r3 to the front of Up Next.
        p.Move([4], 1);
        p.Autoplay = false;
        Assert.Equal(["t0", "r3"], p.Queue.Select(e => e.Track.ProviderID));
        f.Engine.Finish();
        await p.SettleAsync();
        Assert.Equal("r3", p.Current!.ProviderID);
    });

    [Fact]
    public void AutoplayOffWhileTheEndWaitsForItEnds() => OnMain(async () =>
    {
        var (p, f) = Make(autoplay: true);
        f.HoldRadio = true;
        f.RadioResult = MakeTracks(5, "r");
        p.Play(MakeTracks(1));
        // Not settled: that would wait for the held radio.
        await WaitUntil(() => f.RadioCalls.Count == 1 && p.State == PlaybackState.Playing);
        f.Engine.Finish();
        await Task.Delay(20);
        Assert.NotEqual(PlaybackState.Ended, p.State);
        p.Autoplay = false;
        Assert.Equal(PlaybackState.Ended, p.State);
        f.ReleaseRadio();
        await p.SettleAsync();
        Assert.Single(p.Queue);
        Assert.Equal(PlaybackState.Ended, p.State);
    });

    [Fact]
    public void RemovingTheLastPlayingSongShowsTheLengthOfTheOneShown() => OnMain(async () =>
    {
        var (p, _) = Make();
        var t = MakeTracks(2);
        t[0] = t[0] with { Duration = 100 };
        t[1] = t[1] with { Duration = 300 };
        p.PlayUpTo(t, 1);
        await p.SettleAsync();
        p.Remove(p.Queue[1].Uid);
        await p.SettleAsync();
        Assert.Equal("t0", p.Current!.ProviderID);
        Assert.Equal(100, p.Duration);
    });

    [Fact]
    public void SkippingAtTheVeryEndSkipsOnlyOne() => OnMain(async () =>
    {
        var (p, f) = Make();
        p.Play(MakeTracks(4));
        await p.SettleAsync();
        p.Next();
        // The old song ends before the new one is loaded.
        f.Engine.Finish();
        await p.SettleAsync();
        Assert.Equal("t1", p.Current!.ProviderID);
    });

    [Fact]
    public void AHandOverStillMovesOn() => OnMain(async () =>
    {
        var (p, f) = Make();
        p.Play(MakeTracks(3));
        await p.SettleAsync();
        f.Engine.HandOff();
        await p.SettleAsync();
        Assert.Equal("t1", p.Current!.ProviderID);
    });

    [Fact]
    public void ALongSetLeftInTheMiddleIsNotPreparedAndLoadsOnceAtItsSpot() => OnMain(async () =>
    {
        var (p, f) = Make();
        var set = MakeTracks(1, "set", duration: 3600)[0];
        var song = MakeTracks(1, "song")[0];
        p.Play([set, song]);
        await p.SettleAsync();
        f.Engine.Tick(1500);
        p.Next();
        await p.SettleAsync();
        p.Play([song, set]);
        await p.SettleAsync();
        Assert.Equal((true, (string?)null), f.Engine.LastPrepared);
        var loads = f.Engine.Loads.Count;
        f.Engine.Finish();
        await p.SettleAsync();
        Assert.Equal(set.Id, p.Current?.Id);
        var load = Assert.Single(f.Engine.Loads.Skip(loads));
        Assert.Equal((set.Id, 1500.0), (load.TrackId, load.StartAt));
    });

    [Fact]
    public void ALongSetWithoutASpotIsStillPrepared() => OnMain(async () =>
    {
        var (p, f) = Make();
        var set = MakeTracks(1, "set", duration: 3600)[0];
        var song = MakeTracks(1, "song")[0];
        p.Play([song, set]);
        await p.SettleAsync();
        Assert.Equal((true, (string?)set.Id), f.Engine.LastPrepared);
    });
}
