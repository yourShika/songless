using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>A song another device sent is answered only once it plays here (audit 2026-12-20, BUG-14 / HUB-1).</summary>
public class HandoffStartTests
{
    private static (PlayerController Player, FakeProvider Provider, Func<bool> Failed) Make()
    {
        var player = new PlayerController(new ManualScheduler());
        var provider = new FakeProvider();
        player.Register(provider);
        var failed = false;
        player.OnLoadFailure = _ => failed = true;
        return (player, provider, () => failed);
    }

    private static List<QueueEntry> Entries(int count) => MakeTracks(count).ConvertAll(t => new QueueEntry(t));

    [Fact]
    public void ItAnswersOncePlayingAndCatchesUpToWhereTheSongIsNow() => OnMain(async () =>
    {
        var (player, provider, failed) = Make();
        provider.Engine.HoldLoads = true;
        var entries = Entries(3);
        player.Load(entries, 1, 20, shuffle: false, RepeatMode.Off, autoplay: true);
        var wait = HandoffStart.WaitAsync(player, entries[1].Uid, play: true, catchUp: true, () => 26, failed);
        await Task.Delay(300);
        Assert.False(wait.IsCompleted);
        provider.Engine.Release(0);
        Assert.Equal(HandoffStart.Outcome.Playing, await wait);
        Assert.Equal([26.0], provider.Engine.Seeks);
    });

    [Fact]
    public void ASongPickedThereStartsWhereItStarts() => OnMain(async () =>
    {
        var (player, provider, failed) = Make();
        var entries = Entries(2);
        player.Load(entries, 0, 0, shuffle: false, RepeatMode.Off, autoplay: true);
        Assert.Equal(HandoffStart.Outcome.Playing, await HandoffStart.WaitAsync(player, entries[0].Uid, play: true, catchUp: false, () => 5, failed));
        Assert.Empty(provider.Engine.Seeks);
    });

    [Fact]
    public void ASongSentPausedIsReadyWhenCued() => OnMain(async () =>
    {
        var (player, _, failed) = Make();
        var entries = Entries(2);
        player.Load(entries, 0, 12, shuffle: false, RepeatMode.Off, autoplay: false);
        Assert.Equal(HandoffStart.Outcome.Cued, await HandoffStart.WaitAsync(player, entries[0].Uid, play: false, catchUp: true, () => 12, failed));
    });

    [Fact]
    public void ASongThatCannotPlayIsTold() => OnMain(async () =>
    {
        var (player, provider, failed) = Make();
        var entries = Entries(3);
        provider.Engine.FailingIds = [entries[1].Track.Id];
        player.Load(entries, 1, 0, shuffle: false, RepeatMode.Off, autoplay: true);
        var outcome = await HandoffStart.WaitAsync(player, entries[1].Uid, play: true, catchUp: true, () => 0, failed);
        // The player either stops on it or goes on to the next one: neither is the song the other device sent.
        Assert.Contains(outcome, new[] { HandoffStart.Outcome.Failed, HandoffStart.Outcome.MovedOn });
        Assert.True(failed());

        var (alone, aloneProvider, aloneFailed) = Make();
        var one = Entries(1);
        aloneProvider.Engine.FailingIds = [one[0].Track.Id];
        alone.Load(one, 0, 0, shuffle: false, RepeatMode.Off, autoplay: true);
        Assert.Equal(HandoffStart.Outcome.Failed, await HandoffStart.WaitAsync(alone, one[0].Uid, play: true, catchUp: true, () => 0, aloneFailed));
    });

    [Fact]
    public void AnotherSongPickedHereMeanwhileIsNotTheOneSent() => OnMain(async () =>
    {
        var (player, provider, failed) = Make();
        provider.Engine.HoldLoads = true;
        var entries = Entries(3);
        player.Load(entries, 0, 0, shuffle: false, RepeatMode.Off, autoplay: true);
        var wait = HandoffStart.WaitAsync(player, entries[0].Uid, play: true, catchUp: true, () => 40, failed);
        provider.Engine.HoldLoads = false;
        player.Play(MakeTracks(1, "mine"));
        Assert.Equal(HandoffStart.Outcome.OtherPicked, await wait);
        // And it isn't moved to the sent song's place.
        Assert.Empty(provider.Engine.Seeks);
    });

    [Fact]
    public void WhatStillLoadsWhenTheTimeIsUpIsSaid() => OnMain(async () =>
    {
        var (player, provider, failed) = Make();
        provider.Engine.HoldLoads = true;
        var entries = Entries(1);
        player.Load(entries, 0, 0, shuffle: false, RepeatMode.Off, autoplay: true);
        Assert.Equal(HandoffStart.Outcome.StillLoading,
            await HandoffStart.WaitAsync(player, entries[0].Uid, play: true, catchUp: true, () => 0, failed, TimeSpan.FromMilliseconds(400)));
        Assert.True(HandoffStart.Limit < TimeSpan.FromSeconds(20)); // the hub's time for an answer
    });

    [Fact]
    public void WithoutInternetItSaysSo() => OnMain(async () =>
    {
        var (player, provider, failed) = Make();
        player.IsOnline = () => false;
        var entries = Entries(1);
        provider.Engine.FailWith = ProviderException.Network("No such host is known.");
        provider.Engine.FailingIds = [entries[0].Track.Id];
        player.Load(entries, 0, 0, shuffle: false, RepeatMode.Off, autoplay: true);
        Assert.Equal(HandoffStart.Outcome.NoConnection,
            await HandoffStart.WaitAsync(player, entries[0].Uid, play: true, catchUp: true, () => 0, failed, TimeSpan.FromMilliseconds(600)));
    });
}
