using OpenMusic.Core.Threading;

namespace OpenMusic.Core.Tests;

// The same cases as Tests/OpenMusicCoreTests/EarlierQueueTests.swift.

public class EarlierQueueTests
{
    private static PlaybackContext Album(string id) => new(PlaybackContextKind.Album, $"Album {id}", id, ProviderId.YouTubeMusic);

    private static (PlayerController Player, FakeProvider Provider, ManualScheduler Clock) Make()
    {
        var clock = new ManualScheduler();
        var player = new PlayerController(clock) { Autoplay = false };
        var provider = new FakeProvider();
        player.Register(provider);
        return (player, provider, clock);
    }

    [Fact]
    public void AReplacedQueueComesBackWithItsPlaceAndPosition() => T.OnMain(async () =>
    {
        var (player, provider, _) = Make();
        EarlierQueue? told = null;
        player.OnQueueReplaced = q => told = q;
        player.Play(T.MakeTracks(5, "a"), startAt: 2, context: Album("a"));
        await player.SettleAsync();
        provider.Engine.Tick(42);
        player.AddToQueue(T.MakeTracks(1, "mine"));
        var before = player.Queue.Select(e => e.Uid).ToList();

        player.Play(T.MakeTracks(1, "b"));
        await player.SettleAsync();
        var kept = Assert.Single(player.EarlierQueues);
        Assert.Same(kept, told);
        Assert.Equal(1, kept.QueuedWaiting);
        Assert.Equal("Album a", kept.Source?.Title);
        Assert.Equal(42, kept.Position);

        Assert.True(player.RestoreEarlierQueue(kept.Id));
        await player.SettleAsync();
        Assert.Equal(before, player.Queue.Select(e => e.Uid));
        Assert.Equal(2, player.CurrentIndex);
        Assert.Equal(new FakeEngine.LoadCall("youtubeMusic:a2", 42, true), provider.Engine.LastLoad);
        // One song alone isn't kept, and the one put back is no earlier queue any more.
        Assert.Empty(player.EarlierQueues);
        Assert.False(player.RestoreEarlierQueue(kept.Id));
    });

    [Fact]
    public void ContinueListeningPutsAQueueBackFromTheSongsStart() => T.OnMain(async () =>
    {
        var (player, provider, _) = Make();
        Track Set(string id) => T.MakeTracks(1, id)[0] with { Duration = 3600 };
        player.Play([.. T.MakeTracks(2, "a"), Set("set")], startAt: 2, context: Album("a"));
        await player.SettleAsync();
        provider.Engine.Tick(1800);
        player.Play(T.MakeTracks(3, "b"));
        await player.SettleAsync();
        var kept = Assert.Single(player.EarlierQueues);
        Assert.Equal(1800, kept.Position);

        // The listener wants the song from its beginning, also a long set that remembered its place.
        Assert.True(player.RestoreEarlierQueue(kept.Id, fromStart: true));
        await player.SettleAsync();
        Assert.Equal(2, player.CurrentIndex);
        Assert.Equal(0, provider.Engine.LastLoad!.StartAt);
        Assert.DoesNotContain(player.LongSpots.Keys, k => k.EndsWith("set0", StringComparison.Ordinal));
    });

    [Fact]
    public void ALongMixAloneIsKeptInTheMiddle() => T.OnMain(async () =>
    {
        var (player, provider, _) = Make();
        var told = 0;
        player.OnQueueReplaced = _ => told++;
        Track Set(string id) => T.MakeTracks(1, id)[0] with { Duration = 3600 };
        player.Play(Set("set"));
        await player.SettleAsync();
        provider.Engine.Tick(1800);
        player.Play(T.MakeTracks(3, "a"));
        await player.SettleAsync();
        var kept = Assert.Single(player.EarlierQueues);
        Assert.Equal(1800, kept.Position);
        Assert.Equal(0, told);
        Assert.True(player.RestoreEarlierQueue(kept.Id));
        await player.SettleAsync();
        Assert.Equal(1800, provider.Engine.LastLoad!.StartAt);
        // Just begun, or over: nothing to come back to.
        provider.Engine.Tick(3590);
        player.Play(Set("other"));
        await player.SettleAsync();
        provider.Engine.Tick(20);
        player.Play(T.MakeTracks(2, "b"));
        Assert.DoesNotContain(player.EarlierQueues, q => q.Queue.Count == 1);
    });

    [Fact]
    public void PuttingOneBackKeepsTheQueueItReplacesWithoutANotice() => T.OnMain(async () =>
    {
        var (player, _, _) = Make();
        var told = 0;
        player.OnQueueReplaced = _ => told++;
        // Another list chosen on purpose: kept, but no notice.
        player.Play(T.MakeTracks(3, "a"));
        player.Play(T.MakeTracks(3, "b"), startAt: 1);
        await player.SettleAsync();
        Assert.Equal(0, told);
        player.RestoreEarlierQueue(player.EarlierQueues[0].Id);
        await player.SettleAsync();
        Assert.Equal("youtubeMusic:a0", player.Current?.Id);
        Assert.Equal("youtubeMusic:b1", Assert.Single(player.EarlierQueues).Current?.Track.Id);
        Assert.Equal(0, told);
        // The list was over: one song after it says nothing either.
        player.Jump(player.Queue[^1].Uid);
        player.Play(T.MakeTracks(1, "c"));
        Assert.Equal(0, told);
        // Songs of the listener's own still waited.
        player.Play(T.MakeTracks(3, "d"));
        player.PlayNext(T.MakeTracks(1, "mine"));
        player.Play(T.MakeTracks(3, "e"));
        Assert.Equal(1, told);
        await player.SettleAsync();
    });

    [Fact]
    public void ShuffleComesBackAndCanStillBeTurnedOff() => T.OnMain(async () =>
    {
        var (player, _, _) = Make();
        player.Play(T.MakeTracks(12, "a"), startAt: 0, shuffled: true);
        player.RepeatMode = RepeatMode.All;
        var shuffled = player.Queue.Select(e => e.Uid).ToList();
        player.Play(T.MakeTracks(2, "b"), shuffled: false);
        player.RepeatMode = RepeatMode.Off;
        player.RestoreEarlierQueue(player.EarlierQueues[0].Id);
        await player.SettleAsync();
        Assert.True(player.Shuffle);
        Assert.Equal(RepeatMode.Off, player.RepeatMode);
        Assert.Equal(shuffled, player.Queue.Select(e => e.Uid));
        player.Shuffle = false;
        Assert.Equal(Enumerable.Range(0, 12).Select(i => $"youtubeMusic:a{i}"), player.Queue.Select(e => e.Track.Id));
    });

    [Fact]
    public void TheSameListAgainIsNotKept() => T.OnMain(async () =>
    {
        var (player, _, _) = Make();
        var tracks = T.MakeTracks(5, "a");
        player.Play(tracks, context: Album("a"));
        player.Play(tracks, startAt: 3, context: Album("a"));
        // A long playlist starts again with its first page only.
        player.Play(tracks.Take(2).ToList(), context: Album("a"));
        Assert.Empty(player.EarlierQueues);
        // With songs of the listener's own in it, it is.
        player.AddToQueue(T.MakeTracks(1, "mine"));
        player.Play(tracks, context: Album("a"));
        Assert.Single(player.EarlierQueues);
        await player.SettleAsync();
    });

    [Fact]
    public void OnlyTheLastFiveAndNoListTwice() => T.OnMain(async () =>
    {
        var (player, _, _) = Make();
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f", "g" }) player.Play(T.MakeTracks(2, name));
        Assert.Equal(["f0", "e0", "d0", "c0", "b0"], player.EarlierQueues.Select(q => q.Current!.Track.ProviderID));
        // "e" starts again: it's the queue now, and "g" is the newest earlier one.
        player.Play(T.MakeTracks(2, "e"));
        Assert.Equal(["g0", "f0", "d0", "c0", "b0"], player.EarlierQueues.Select(q => q.Current!.Track.ProviderID));
        player.ForgetEarlierQueue(player.EarlierQueues[1].Id);
        Assert.Equal(4, player.EarlierQueues.Count);
        player.ClearEarlierQueues();
        Assert.Empty(player.EarlierQueues);
        await player.SettleAsync();
    });

    [Fact]
    public void APrivateSessionLeavesNoQueueBehind() => T.OnMain(async () =>
    {
        var (player, _, _) = Make();
        player.IsPrivate = true;
        player.Play(T.MakeTracks(3, "a"));
        player.Play(T.MakeTracks(3, "b"));
        Assert.Empty(player.EarlierQueues);
        await player.SettleAsync();
    });

    [Fact]
    public void APrivateQueueStaysPrivateAfterTheSession() => T.OnMain(async () =>
    {
        var (player, _, _) = Make();
        player.IsPrivate = true;
        player.Play(T.MakeTracks(3, "a"));
        player.IsPrivate = false;
        await player.SettleAsync();
        // Also after a relaunch.
        var saved = player.Snapshot();
        Assert.True(saved.IsPrivate);
        player.Play(T.MakeTracks(3, "b"));
        Assert.Empty(player.EarlierQueues);
        Assert.Null(player.Snapshot().IsPrivate);
        var (later, _, _) = Make();
        later.Restore(saved);
        later.Play(T.MakeTracks(3, "b"));
        Assert.Empty(later.EarlierQueues);

        // Songs added in a session make the queue a private one.
        player.IsPrivate = true;
        player.AddToQueue(T.MakeTracks(1, "secret"));
        player.IsPrivate = false;
        player.Play(T.MakeTracks(3, "c"));
        Assert.Empty(player.EarlierQueues);
        await player.SettleAsync();
        await later.SettleAsync();
    });

    [Fact]
    public void AQueueFromBeforeAPrivateSessionIsKept() => T.OnMain(async () =>
    {
        var (player, _, _) = Make();
        var told = 0;
        player.OnQueueReplaced = _ => told++;
        player.Play(T.MakeTracks(3, "a"));
        player.AddToQueue(T.MakeTracks(1, "mine"));
        player.IsPrivate = true;
        player.Play(T.MakeTracks(3, "b"));
        Assert.Equal("a0", Assert.Single(player.EarlierQueues).Current?.Track.ProviderID);
        Assert.Equal(1, told);
        await player.SettleAsync();
    });

    [Fact]
    public void AnEarlierQueuePutBackInAPrivateSessionStaysInTheList() => T.OnMain(async () =>
    {
        var (player, _, _) = Make();
        player.Play(T.MakeTracks(3, "a"), startAt: 1);
        player.Play(T.MakeTracks(3, "b"));
        player.IsPrivate = true;
        var kept = player.EarlierQueues[0];
        Assert.True(player.RestoreEarlierQueue(kept.Id));
        await player.SettleAsync();
        Assert.Equal("youtubeMusic:a1", player.Current?.Id);
        Assert.Equal(["b0", "a1"], player.EarlierQueues.Select(q => q.Current!.Track.ProviderID));
        player.Next();
        // The same album started anew in the session doesn't take it out either.
        player.Play(T.MakeTracks(3, "b"));
        player.Play(T.MakeTracks(3, "c"));
        player.IsPrivate = false;
        player.Play(T.MakeTracks(3, "d"));
        Assert.Equal(["b0", "a1"], player.EarlierQueues.Select(q => q.Current!.Track.ProviderID));
        Assert.Same(kept, player.EarlierQueues[1]);
        // Outside of one it leaves the list, as ever.
        Assert.True(player.RestoreEarlierQueue(kept.Id));
        Assert.DoesNotContain(kept, player.EarlierQueues);
        await player.SettleAsync();
    });

    [Fact]
    public void TheyAreStillThereAfterARelaunch() => T.OnMain(async () =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"earlier-{Guid.NewGuid():N}.json");
        try
        {
            var (player, _, _) = Make();
            var store = new EarlierQueueStore(path);
            player.OnEarlierQueuesChanged = store.Save;
            player.Play(T.MakeTracks(3, "a"), startAt: 1, context: Album("a"));
            player.Play(T.MakeTracks(3, "b"));
            player.Play(T.MakeTracks(3, "c"));
            store.Flush();
            await player.SettleAsync();

            var again = new EarlierQueueStore(path);
            var (later, _, _) = Make();
            later.SetEarlierQueues(again.Load());
            Assert.Null(again.Problem);
            Assert.Equal(["b0", "a1"], later.EarlierQueues.Select(q => q.Current!.Track.ProviderID));
            Assert.Equal(player.EarlierQueues[1].Queue, later.EarlierQueues[1].Queue);
            Assert.True(later.RestoreEarlierQueue(later.EarlierQueues[1].Id));
            await later.SettleAsync();
            Assert.Equal("youtubeMusic:a1", later.Current?.Id);

            // Cleared on purpose: not in the .bak either.
            player.ClearEarlierQueues();
            store.Flush();
            Assert.DoesNotContain("a1", File.ReadAllText(path + ".bak"));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    });
}
