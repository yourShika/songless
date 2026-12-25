using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Playing a service's playlist while its later pages still load, and loading all of it.</summary>
public class PlaylistPlaybackTests
{
    /// <summary>Pages "p1", "p2"… of <paramref name="size"/> songs; a page waits for its gate when it has one.</summary>
    private sealed class Pages(int pages, int size)
    {
        public List<string> Asked { get; } = [];
        public Dictionary<string, TaskCompletionSource> Gates { get; } = [];
        public Dictionary<string, int> Failures { get; } = [];

        public List<Track> Songs(int page) => MakeTracks(size, $"s{page}-");

        public PlaylistPager Pager() => new(Songs(0), pages > 1 ? "p1" : null, knownTotal: pages * size);

        public async Task<Page<Track>> Fetch(string token, CancellationToken ct)
        {
            Asked.Add(token);
            if (Gates.TryGetValue(token, out var gate)) await gate.Task;
            if (Failures.GetValueOrDefault(token) > 0)
            {
                Failures[token]--;
                throw new HttpRequestException("offline");
            }
            var page = int.Parse(token[1..]);
            return new Page<Track>(Songs(page)) { Continuation = page + 1 < pages ? $"p{page + 1}" : null };
        }
    }

    private static PlayerController Player()
    {
        var player = new PlayerController(new ManualScheduler()) { Autoplay = false };
        player.Register(new FakeProvider());
        return player;
    }

    private static readonly PlaybackContext Context = new(PlaybackContextKind.Playlist, "List", "list");

    [Fact]
    public void PlayStartsAtOnceAndAddsTheLaterPages() => OnMain(async () =>
    {
        var player = Player();
        var pages = new Pages(3, 4);
        pages.Gates["p1"] = new TaskCompletionSource();
        var pager = pages.Pager();
        var playing = PlaylistPlayback.PlayAsync(player, pager, pages.Fetch, Context, shuffled: false);
        Assert.Equal("s0-0", player.Current?.ProviderID);
        Assert.Equal(4, player.Queue.Count);
        pages.Gates["p1"].SetResult();
        Assert.Equal(PlaylistPlayback.Result.Whole, (await playing).Result);
        Assert.Equal(pager.Tracks.Select(t => t.Id), player.Queue.Select(e => e.Track.Id));
        Assert.Equal(12, player.Queue.Count);
        // As if they had been there from the start: the playlist's own songs, not ones queued by hand.
        Assert.All(player.Queue, e => Assert.True(!e.IsUserQueued && !e.IsAutoplay && e.Context == Context));
        await player.SettleAsync();
    });

    [Fact]
    public void LaterPagesFollowTheStartToAnotherDevice() => OnMain(async () =>
    {
        var player = Player();
        var (first, more) = (new List<string>(), new List<string>());
        player.StartsElsewhere = (songs, _, _) =>
        {
            first = [.. songs.Select(e => e.Track.ProviderID)];
            return true;
        };
        player.MoreElsewhere = songs => more.AddRange(songs.Select(t => t.ProviderID));
        var pages = new Pages(3, 2) { Failures = { ["p2"] = 1 } };
        var pager = pages.Pager();
        var partial = await PlaylistPlayback.PlayAsync(player, pager, pages.Fetch, Context, shuffled: false);
        Assert.Equal(["s0-0", "s0-1"], first);
        Assert.Equal(["s1-0", "s1-1"], more);
        Assert.Equal(PlaylistPlayback.Result.Partial, partial.Result);
        // Try Again sends only what is missing.
        Assert.Equal(PlaylistPlayback.Result.Whole, (await PlaylistPlayback.ContinueAsync(player, pager, pages.Fetch, Context, partial)).Result);
        Assert.Equal(["s1-0", "s1-1", "s2-0", "s2-1"], more);
        Assert.Empty(player.Queue);

        // Started further down: the front waits for the last page, as songs only go to the end there.
        more.Clear();
        pages = new Pages(3, 3) { Gates = { ["p1"] = new TaskCompletionSource() } };
        var further = PlaylistPlayback.PlayAsync(player, pages.Pager(), pages.Fetch, Context, startAt: 1, shuffled: false);
        Assert.Equal(["s0-1", "s0-2"], first);
        Assert.Empty(more);
        pages.Gates["p1"].SetResult();
        Assert.Equal(PlaylistPlayback.Result.Whole, (await further).Result);
        Assert.Equal(["s1-0", "s1-1", "s1-2", "s2-0", "s2-1", "s2-2", "s0-0"], more);
        // A page that doesn't come doesn't keep it back, and Try Again doesn't send it twice.
        more.Clear();
        pages = new Pages(2, 2) { Failures = { ["p1"] = 1 } };
        pager = pages.Pager();
        partial = await PlaylistPlayback.PlayAsync(player, pager, pages.Fetch, Context, startAt: 1, shuffled: false);
        Assert.Equal(["s0-0"], more);
        await PlaylistPlayback.ContinueAsync(player, pager, pages.Fetch, Context, partial);
        Assert.Equal(["s0-0", "s1-0", "s1-1"], more);
        // All of it known: it goes in one piece.
        more.Clear();
        await PlaylistPlayback.PlayAsync(player, new Pages(1, 3).Pager(), pages.Fetch, Context, startAt: 1, shuffled: false);
        Assert.Equal(["s0-1", "s0-2", "s0-0"], first);
        Assert.Empty(more);

        // A song of the history picked meanwhile plays in front of the rest.
        more.Clear();
        pages = new Pages(3, 2) { Gates = { ["p1"] = new TaskCompletionSource() } };
        var kept = PlaylistPlayback.PlayAsync(player, pages.Pager(), pages.Fetch, Context, shuffled: false);
        player.BeginStart();
        pages.Gates["p1"].SetResult();
        Assert.Equal(PlaylistPlayback.Result.Whole, (await kept).Result);
        Assert.Equal(4, more.Count);

        // Another list that device took, and something played here: no more of it.
        foreach (var other in new Action[] { player.ListTakenElsewhere, () => player.PlayHere(MakeTracks(1, "here")) })
        {
            more.Clear();
            pages = new Pages(3, 2) { Gates = { ["p1"] = new TaskCompletionSource() } };
            var stopped = PlaylistPlayback.PlayAsync(player, pages.Pager(), pages.Fetch, Context, shuffled: false);
            other();
            pages.Gates["p1"].SetResult();
            Assert.Equal(PlaylistPlayback.Result.Replaced, (await stopped).Result);
            Assert.Empty(more);
        }
        await player.SettleAsync();

        // Something else picked meanwhile: no more of it.
        more.Clear();
        pages = new Pages(3, 2) { Gates = { ["p1"] = new TaskCompletionSource() } };
        var replaced = PlaylistPlayback.PlayAsync(player, pages.Pager(), pages.Fetch, Context, shuffled: false);
        player.Play(MakeTracks(1, "other"));
        pages.Gates["p1"].SetResult();
        Assert.Equal(PlaylistPlayback.Result.Replaced, (await replaced).Result);
        Assert.Empty(more);
    });

    [Fact]
    public void LaterPagesGoAfterSongsQueuedByHand() => OnMain(async () =>
    {
        var player = Player();
        var pages = new Pages(2, 2);
        pages.Gates["p1"] = new TaskCompletionSource();
        var playing = PlaylistPlayback.PlayAsync(player, pages.Pager(), pages.Fetch, Context, startAt: 1, shuffled: false);
        player.PlayNext(MakeTracks(1, "mine"));
        pages.Gates["p1"].SetResult();
        await playing;
        // (And before the front of the list, which follows after its end.)
        Assert.Equal(["s0-1", "mine0", "s1-0", "s1-1", "s0-0"], player.Queue.Select(e => e.Track.ProviderID));
        Assert.Equal("s0-1", player.Current?.ProviderID);
        await player.SettleAsync();
    });

    [Fact]
    public void SomethingElsePlayedStopsTheLoading() => OnMain(async () =>
    {
        var player = Player();
        var pages = new Pages(5, 2);
        pages.Gates["p1"] = new TaskCompletionSource();
        var playing = PlaylistPlayback.PlayAsync(player, pages.Pager(), pages.Fetch, Context, shuffled: false);
        player.Play(MakeTracks(2, "other"));
        pages.Gates["p1"].SetResult();
        Assert.Equal(PlaylistPlayback.Result.Replaced, (await playing).Result);
        Assert.Equal(["other0", "other1"], player.Queue.Select(e => e.Track.ProviderID));
        Assert.Equal(["p1"], pages.Asked);
        await player.SettleAsync();
    });

    [Fact]
    public void ClearUpNextStopsTheLoading() => OnMain(async () =>
    {
        var player = Player();
        var pages = new Pages(3, 2);
        pages.Gates["p1"] = new TaskCompletionSource();
        var playing = PlaylistPlayback.PlayAsync(player, pages.Pager(), pages.Fetch, Context, shuffled: false);
        player.ClearUpNext();
        pages.Gates["p1"].SetResult();
        Assert.Equal(PlaylistPlayback.Result.Replaced, (await playing).Result);
        Assert.Single(player.Queue);
        await player.SettleAsync();
    });

    [Fact]
    public void ShuffleLoadsEveryPageFirst() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(1, "before"));
        var pages = new Pages(4, 25);
        pages.Gates["p3"] = new TaskCompletionSource();
        var playing = PlaylistPlayback.PlayAsync(player, pages.Pager(), pages.Fetch, Context, shuffled: true);
        Assert.Equal("before0", player.Current?.ProviderID); // plays on until all of it is there
        pages.Gates["p3"].SetResult();
        Assert.Equal(PlaylistPlayback.Result.Whole, (await playing).Result);
        Assert.Equal(100, player.Queue.Count);
        Assert.True(player.Shuffle);
        // Songs of every page among the first half: not the first page in front.
        Assert.Equal(4, player.Queue.Take(50).Select(e => e.Track.ProviderID.Split('-')[0]).Distinct().Count());
        await player.SettleAsync();
    });

    [Fact]
    public void ASongPickedWithShuffleOnStartsAtOnceAndTheRestIsMixedIn() => OnMain(async () =>
    {
        var player = Player();
        player.Shuffle = true;
        var pages = new Pages(4, 25);
        pages.Gates["p1"] = new TaskCompletionSource();
        var pager = pages.Pager();
        var playing = PlaylistPlayback.PlayAsync(player, pager, pages.Fetch, Context, startAt: 7);
        Assert.Equal("s0-7", player.Current?.ProviderID);
        pages.Gates["p1"].SetResult();
        await playing;
        Assert.Equal(100, player.Queue.Count);
        Assert.Contains(player.Queue.Take(30), e => !e.Track.ProviderID.StartsWith("s0-", StringComparison.Ordinal));
        // Shuffle off puts every song back in the playlist's order and goes on after the playing one, its front at the end.
        player.Shuffle = false;
        Assert.Empty(player.PreviousEntries);
        Assert.Equal(pager.Tracks.Skip(7).Concat(pager.Tracks.Take(7)).Select(t => t.Id), player.Queue.Select(e => e.Track.Id));
        await player.SettleAsync();
    });

    /// <summary>A list sorted by a column: its later pages belong in between, so they're loaded before it plays.</summary>
    [Fact]
    public void ASortedListIsLoadedWholeBeforeItPlays() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(1, "before"));
        var pages = new Pages(3, 2);
        pages.Gates["p2"] = new TaskCompletionSource();
        var pager = pages.Pager();
        (IReadOnlyList<Track>, int?) Sorted() => (pager.Tracks.OrderByDescending(t => t.ProviderID, StringComparer.Ordinal).ToList(), 1);
        var playing = PlaylistPlayback.PlayAsync(player, pager, pages.Fetch, Context, shuffled: false, sorted: Sorted);
        Assert.Equal("before0", player.Current?.ProviderID);
        pages.Gates["p2"].SetResult();
        Assert.Equal(PlaylistPlayback.Result.Whole, (await playing).Result);
        Assert.Equal(["s2-0", "s1-1", "s1-0", "s0-1", "s0-0", "s2-1"], player.Queue.Select(e => e.Track.ProviderID));
        Assert.Equal("s2-0", player.Current?.ProviderID);
        await player.SettleAsync();
    });

    [Fact]
    public void ASortedListThatFailsHalfwayPlaysWhatIsThereAndSaysSo() => OnMain(async () =>
    {
        var player = Player();
        var pages = new Pages(3, 2);
        pages.Failures["p1"] = 1;
        var pager = pages.Pager();
        var partial = await PlaylistPlayback.PlayAsync(player, pager, pages.Fetch, Context, shuffled: false, sorted: () => (pager.Tracks.Reverse().ToList(), null));
        Assert.Equal(PlaylistPlayback.Result.Partial, partial.Result);
        Assert.Equal(["s0-1", "s0-0"], player.Queue.Select(e => e.Track.ProviderID));
        Assert.Equal(PlaylistPlayback.Result.Whole, (await PlaylistPlayback.ContinueAsync(player, pager, pages.Fetch, Context, partial)).Result);
        Assert.Equal(6, player.Queue.Count);
        await player.SettleAsync();
    });

    [Fact]
    public void OfTwoListsStillLoadingTheLastOnePlays() => OnMain(async () =>
    {
        var player = Player();
        var pages = new Pages(2, 3);
        pages.Gates["p1"] = new TaskCompletionSource();
        var pager = pages.Pager();
        var first = PlaylistPlayback.PlayAsync(player, pager, pages.Fetch, Context, shuffled: false, sorted: () => (pager.Tracks, 0));
        var second = PlaylistPlayback.PlayAsync(player, pager, pages.Fetch, Context, shuffled: false, sorted: () => (pager.Tracks, 4));
        pages.Gates["p1"].SetResult();
        Assert.Equal(PlaylistPlayback.Result.Replaced, (await first).Result);
        Assert.Equal(PlaylistPlayback.Result.Whole, (await second).Result);
        Assert.Equal("s1-1", player.Current?.ProviderID);
        Assert.Equal(["p1"], pages.Asked);
        await player.SettleAsync();
    });

    [Fact]
    public void AFailedPageIsPartialAndTheRestFollowsWhenAskedAgain() => OnMain(async () =>
    {
        var player = Player();
        var pages = new Pages(3, 2);
        pages.Failures["p1"] = 1;
        var pager = pages.Pager();
        var partial = await PlaylistPlayback.PlayAsync(player, pager, pages.Fetch, Context, shuffled: false);
        Assert.Equal(PlaylistPlayback.Result.Partial, partial.Result);
        Assert.Equal(2, player.Queue.Count);
        Assert.True(pager.IsPartial);
        player.Next();
        var second = player.Current?.Id;
        Assert.Equal(PlaylistPlayback.Result.Whole, (await PlaylistPlayback.ContinueAsync(player, pager, pages.Fetch, Context, partial)).Result);
        // The rest joins; what plays plays on.
        Assert.Equal(second, player.Current?.Id);
        Assert.Equal(pager.Tracks.Select(x => x.Id), player.Queue.Select(e => e.Track.Id));
        Assert.Equal(6, player.Queue.Count);
        // Asked again later, with another queue playing: that one stays as it is.
        player.Play(pages.Songs(2).Take(1).ToList(), shuffled: false);
        Assert.Equal(PlaylistPlayback.Result.Replaced, (await PlaylistPlayback.ContinueAsync(player, pager, pages.Fetch, Context, partial)).Result);
        Assert.Single(player.Queue);
        await player.SettleAsync();
    });

    [Fact]
    public void AListWithNothingPlayableAddsNothingToWhatPlays() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(2, "other"));
        var dead = MakeTracks(3, "dead").Select(t => t with { IsPlayable = false }).ToList();
        var pager = new PlaylistPager(dead, "p1", 6);
        Task<Page<Track>> Fetch(string token, CancellationToken ct) => Task.FromResult(new Page<Track>(MakeTracks(3, "dead2").Select(t => t with { IsPlayable = false }).ToList()));
        await PlaylistPlayback.PlayAsync(player, pager, Fetch, Context, shuffled: false);
        Assert.Equal(["other0", "other1"], player.Queue.Select(e => e.Track.ProviderID));
        await player.SettleAsync();
    });

    [Fact]
    public void ThePageAndThePlayerShareOneRequest() => OnMain(async () =>
    {
        var pages = new Pages(3, 2);
        pages.Gates["p1"] = new TaskCompletionSource();
        var pager = pages.Pager();
        var scrolled = pager.LoadNextAsync(pages.Fetch);
        var rest = pager.LoadRestAsync(pages.Fetch);
        pages.Gates["p1"].SetResult();
        Assert.Equal(2, await scrolled);
        Assert.True(await rest);
        Assert.Equal(["p1", "p2"], pages.Asked);
        Assert.Equal(6, pager.Tracks.Count);
    });

    /// <summary>The other way round: the playlist's page opens while the player loads the rest.</summary>
    [Fact]
    public void ThePageJoinsThePlayersRequest() => OnMain(async () =>
    {
        var pages = new Pages(3, 2);
        pages.Gates["p1"] = new TaskCompletionSource();
        var pager = pages.Pager();
        var rest = pager.LoadRestAsync(pages.Fetch);
        var opened = pager.LoadNextSharedAsync(pages.Fetch, eager: true);
        pages.Gates["p1"].SetResult();
        Assert.Equal(2, await opened);
        Assert.True(await rest);
        Assert.Equal(["p1", "p2"], pages.Asked);
        Assert.Equal(6, pager.Tracks.Count);
    });

    [Fact]
    public void LoadingTheRestSaysWhenSongsAreMissing() => OnMain(async () =>
    {
        var pages = new Pages(4, 2);
        pages.Failures["p2"] = 1;
        var pager = pages.Pager();
        Assert.False(await pager.LoadRestAsync(pages.Fetch));
        Assert.Equal((4, 8), (pager.Tracks.Count, pager.EntryTotal));
        pager.ClearError();
        Assert.True(await pager.LoadRestAsync(pages.Fetch)); // carries on where it stopped
        Assert.Equal(8, pager.Tracks.Count);
        Assert.False(await pages.Pager().LoadRestAsync(pages.Fetch, maxPages: 1));
        // The service counts songs it doesn't list: that's all there is.
        Assert.True(await new PlaylistPager(MakeTracks(3), null, knownTotal: 5).LoadRestAsync(pages.Fetch));
    });
}

[Collection("YouTubeBotCheck")]
public class DownloadRetryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "songless-dlq-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    [Fact]
    public void ANetworkFailureIsTriedThreeTimesInAll()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var queue = new DownloadQueue(() => now);
        queue.Enqueue(MakeTracks(2));
        var first = queue.TakeNext()!;
        Assert.Equal(DownloadQueue.Outcome.Retrying, queue.Fail(first.Id, "no route", network: true));
        Assert.Equal(first.Id, queue.Waiting[0].Id); // first in line again
        Assert.Null(queue.TakeNext()); // everything waits a moment
        now += TimeSpan.FromSeconds(6);
        Assert.Equal(first.Id, queue.TakeNext()!.Id);
        Assert.Equal(DownloadQueue.Outcome.Retrying, queue.Fail(first.Id, "no route", network: true));
        now += TimeSpan.FromSeconds(31);
        Assert.Equal(first.Id, queue.TakeNext()!.Id);
        Assert.Equal(DownloadQueue.Outcome.Failed, queue.Fail(first.Id, "no route", network: true));
        Assert.Equal("no route", queue.Failed[first.Id]);
        Assert.Single(queue.Waiting);
    }

    [Fact]
    public void BackOnlineEverySongHasAllItsTriesAgain()
    {
        var queue = new DownloadQueue(() => DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        queue.Enqueue(MakeTracks(1));
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(DownloadQueue.Outcome.Retrying, queue.Fail(queue.TakeNext()!.Id, "gone", network: true));
            queue.NetworkIsBack();
        }
        Assert.Empty(queue.Failed);
    }

    [Fact]
    public void OnlyTheConnectionCountsAsNetwork()
    {
        Assert.True(DownloadQueue.IsNetworkFailure(new HttpRequestException("no host")));
        Assert.True(DownloadQueue.IsNetworkFailure(ProviderException.Network("x")));
        Assert.True(DownloadQueue.IsNetworkFailure(new HttpRequestException("busy", null, System.Net.HttpStatusCode.BadGateway)));
        Assert.True(DownloadQueue.IsNetworkFailure(new IOException("cut", new System.Net.Sockets.SocketException(10054))));
        Assert.True(DownloadQueue.IsNetworkFailure(new TaskCanceledException("timeout")));
        Assert.False(DownloadQueue.IsNetworkFailure(new HttpRequestException("gone", null, System.Net.HttpStatusCode.Forbidden)));
        Assert.False(DownloadQueue.IsNetworkFailure(ProviderException.Unplayable("removed")));
        Assert.False(DownloadQueue.IsNetworkFailure(new IOException("There is not enough space on the disk.")));
        Assert.False(DownloadQueue.IsNetworkFailure(new UnauthorizedAccessException()));
    }

    [Fact]
    public void TheWaitingSongsSurviveARestart()
    {
        var file = new DownloadQueueFile(_folder);
        Assert.Empty(file.Load().Songs);
        file.Save(MakeTracks(3));
        Assert.Equal(["t0", "t1", "t2"], new DownloadQueueFile(_folder).Load().Songs.Select(t => t.ProviderID));
        Assert.Null(new DownloadQueueFile(_folder).Load().PausedUntil);
        file.Save([]);
        file.Save([]);
        Assert.Empty(new DownloadQueueFile(_folder).Load().Songs);
        Assert.Empty(Directory.GetFiles(_folder));
        // Damaged: no songs, no exception, and the file is kept aside.
        File.WriteAllText(Path.Combine(_folder, DownloadQueueFile.FileName), "[{]");
        Assert.Empty(new DownloadQueueFile(_folder).Load().Songs);
        Assert.Single(Directory.GetFiles(_folder), f => f.Contains(".broken-"));
    }

    /// <summary>YouTube asked for a bot check, the app was closed and opened again: downloads still wait the pause out.</summary>
    [Fact]
    public void TheBotCheckPauseSurvivesARestart()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var queue = new DownloadQueue(() => now);
        queue.Enqueue(MakeTracks(2));
        Assert.Equal(DownloadQueue.Outcome.Paused, queue.Fail(queue.TakeNext()!.Id, "Sign in to confirm you’re not a bot"));
        new DownloadQueueFile(_folder).Save([.. queue.Waiting.Select(j => j.Track)], queue.PausedUntil);

        now += TimeSpan.FromMinutes(10);
        var saved = new DownloadQueueFile(_folder).Load();
        Assert.Equal(now + TimeSpan.FromMinutes(50), saved.PausedUntil);
        var next = new DownloadQueue(() => now);
        next.Enqueue(saved.Songs);
        next.PauseUntil(saved.PausedUntil!.Value);
        Assert.Null(next.TakeNext());
        now += TimeSpan.FromMinutes(51);
        Assert.NotNull(next.TakeNext());

        // Long over, or a clock that was wrong: no pause, never more than a full one.
        next.PauseUntil(now - TimeSpan.FromMinutes(1));
        Assert.Null(next.PausedUntil);
        next.PauseUntil(now + TimeSpan.FromDays(3));
        Assert.Equal(now + DownloadQueue.BotPause, next.PausedUntil);
    }

    [Fact]
    public void OfflineASongFailsForWantOfAConnectionUnlessYouTubeRefusedIt()
    {
        Assert.True(DownloadQueue.MayBeOffline(ProviderException.Unplayable("VISIONOS: LOGIN_REQUIRED; ANDROID_VR: The request timed out.")));
        Assert.True(DownloadQueue.MayBeOffline(new IOException("cut")));
        Assert.False(DownloadQueue.MayBeOffline(ProviderException.Unplayable("VISIONOS: This video is not available")));
        Assert.False(DownloadQueue.MayBeOffline(ProviderException.Unplayable("VISIONOS: Sign in to confirm your age")));
        Assert.False(DownloadQueue.MayBeOffline(new IOException("full", unchecked((int)0x80070070))));
        Assert.False(DownloadQueue.MayBeOffline(new UnauthorizedAccessException()));
    }
}
