using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

public class LongSetTests
{
    private readonly ManualScheduler _scheduler = new();

    private (PlayerController, FakeProvider) Make()
    {
        var player = new PlayerController(_scheduler);
        var provider = new FakeProvider();
        player.Register(provider);
        player.Autoplay = false;
        return (player, provider);
    }

    [Fact]
    public void ALongSetLeftForAnotherSongStartsAtItsSpot() => OnMain(async () =>
    {
        var (player, provider) = Make();
        var set = MakeTracks(1, "set", duration: 3600)[0];
        var song = MakeTracks(1, "song")[0];
        player.Play([set, song]);
        await player.SettleAsync();
        provider.Engine.Tick(1500);
        player.Next();
        await player.SettleAsync();
        Assert.Equal(song.Id, player.Current?.Id);
        Assert.Equal(1500, player.LongSpots.Values.Single());
        player.Play(set);
        await player.SettleAsync();
        Assert.Equal(new FakeEngine.LoadCall(set.Id, 1500, true), provider.Engine.LastLoad);
        // Kept in the saved queue.
        Assert.Equal(1500, player.Snapshot().LongSpots!.Values.Single());
    });

    [Fact]
    public void PlayedToItsEndItStartsFromTheBeginning() => OnMain(async () =>
    {
        var (player, provider) = Make();
        var set = MakeTracks(1, "set", duration: 3600)[0];
        player.Play([set, .. MakeTracks(1, "song")]);
        await player.SettleAsync();
        provider.Engine.Tick(1500);
        player.Next();
        await player.SettleAsync();
        player.Play(set);
        await player.SettleAsync();
        provider.Engine.Tick(3590);
        provider.Engine.Finish();
        Assert.Empty(player.LongSpots);
        player.Play(set);
        await player.SettleAsync();
        Assert.Equal(0, provider.Engine.LastLoad!.StartAt);
    });

    [Fact]
    public void ShortSongsAndTheEdgesKeepNoSpot() => OnMain(async () =>
    {
        var (player, provider) = Make();
        var tracks = MakeTracks(3, duration: 600);
        var set = MakeTracks(1, "set", duration: 3600)[0];
        player.Play([tracks[0], set, tracks[1]]);
        await player.SettleAsync();
        provider.Engine.Tick(300);
        player.Next();
        await player.SettleAsync();
        // Under a minute in: nothing worth keeping.
        provider.Engine.Tick(30);
        player.Next();
        await player.SettleAsync();
        Assert.Empty(player.LongSpots);
    });

    [Fact]
    public void APlaceChosenForATransitionGoesBeforeTheSpot() => OnMain(async () =>
    {
        var (player, provider) = Make();
        var set = MakeTracks(1, "set", duration: 3600)[0];
        var song = MakeTracks(1, "song")[0];
        player.Play([set, song]);
        await player.SettleAsync();
        provider.Engine.Tick(1500);
        player.Play([song, set]);
        await player.SettleAsync();
        // Left in the middle: it isn't gone into.
        Assert.Null(provider.Engine.Prepared[^1]);
        // Unless there is a place for it, also when that is chosen while the song before plays.
        var chosen = true;
        player.EntersAtPlace = (a, b) => chosen && a.Id == song.Id && b.Id == set.Id;
        player.TransitionsChanged();
        Assert.Equal(set.Id, provider.Engine.Prepared[^1]);
        var asked = provider.Engine.Prepared.Count;
        player.TransitionsChanged();
        Assert.Equal(asked, provider.Engine.Prepared.Count);
        // The transition went into it: it plays on from there, not from the spot.
        provider.Engine.Duration = set.Duration;
        provider.Engine.HandOff(at: 1800);
        await player.SettleAsync();
        Assert.Equal(set.Id, provider.Engine.Adopted.Single());
        // It didn't come to it (the place taken back): the spot again.
        provider.Engine.Tick(1800);
        player.Play([song, set]);
        await player.SettleAsync();
        chosen = false;
        player.TransitionsChanged();
        Assert.Null(provider.Engine.Prepared[^1]);
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.Equal(new FakeEngine.LoadCall(set.Id, 1800, true), provider.Engine.LastLoad);
    });

    [Fact]
    public void ARestoredQueueKeepsItsSpots() => OnMain(async () =>
    {
        var (player, provider) = Make();
        var set = MakeTracks(1, "set", duration: 3600)[0];
        var song = MakeTracks(1, "song")[0];
        player.Play([set, song]);
        await player.SettleAsync();
        provider.Engine.Tick(2000);
        var saved = player.Snapshot();
        var (again, engine) = Make();
        again.Restore(saved);
        // The restored long set is where it was; leaving it for the next song keeps that spot.
        again.Next();
        await again.SettleAsync();
        Assert.Equal(2000, again.LongSpots.Values.Single());
        again.Play(set);
        await again.SettleAsync();
        Assert.Equal(2000, engine.Engine.LastLoad!.StartAt);
    });
}
