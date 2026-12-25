using System.Text.Json.Nodes;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Nothing the listener hasn't reached stands before the current song. The rules' cases are shared with the iPhone
/// (Tests/SonglessLogicTests/Fixtures/queue-order.json).</summary>
public class QueueOrderTests
{
    private static readonly JsonNode Shared = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "queue-order.json")))!;

    public static TheoryData<string> Cases(string rule) => [.. Shared[rule]!.AsArray().Select(c => (string)c!["name"]!)];

    private static JsonNode Case(string rule, string name) => Shared[rule]!.AsArray().Single(c => (string)c!["name"]! == name)!;

    private static List<string> Names(JsonNode? names) => [.. names!.AsArray().Select(n => n!.ToString())];

    /// <summary>[["a", "own"], …] as entries whose song has that id.</summary>
    private static List<QueueEntry> Entries(JsonNode? items) => [.. items!.AsArray().Select(item => (Id: (string)item![0]!, Kind: (string)item[1]!)).Select(item =>
        new QueueEntry(MakeTracks(1)[0] with { ProviderID = item.Id }, isAutoplay: item.Kind == "autoplay", isUserQueued: item.Kind == "queued") { IsDiscovery = item.Kind == "discovery" })];

    private static List<string> Names(IEnumerable<QueueEntry> entries) => [.. entries.Select(e => e.Track.ProviderID)];

    private static List<string> Names(IEnumerable<Guid> uids, List<QueueEntry> entries) => [.. uids.Select(uid => entries.Single(e => e.Uid == uid).Track.ProviderID).Order()];

    [Fact]
    public void AListStartsAtThePickedSong()
    {
        foreach (var item in Shared["starts"]!.AsArray())
        {
            List<QueueEntry> list = [.. Enumerable.Range(0, (int)item!["songs"]!).Select(i => new QueueEntry(MakeTracks(1)[0] with { ProviderID = $"{i}" }))];
            var (order, moved) = QueueOrder.Started(list, (int)item["at"]!);
            Assert.Equal(Names(item["order"]), Names(order));
            Assert.Equal(Names(item["moved"]), Names(moved, list));
        }
    }

    [Theory, MemberData(nameof(Cases), "jumps")]
    public void AJump(string name)
    {
        var item = Case("jumps", name);
        var queue = Entries(item["items"]);
        var stay = item["stay"] is { } names ? Names(names) : [];
        var sent = item["sent"] is { } others ? Names(others) : [];
        var (order, current, moved) = QueueOrder.Jumped(queue, (int)item["current"]! is >= 0 and var at ? at : null, (int)item["to"]!, e => stay.Contains(e.Track.ProviderID),
            queue.Where(e => sent.Contains(e.Track.ProviderID)).Select(e => e.Uid).ToHashSet());
        Assert.Equal(Names(item["order"]), Names(order));
        Assert.Equal((int)item["currentAfter"]!, current);
        Assert.Equal(Names(item["moved"]).Order(), Names(moved, queue));
    }

    [Theory]
    [MemberData(nameof(Cases), "pages")]
    public void ALaterPage(string name) => GoesIn(Case("pages", name), QueueOrder.PlaceOfPage);

    [Theory]
    [MemberData(nameof(Cases), "sent")]
    public void SongsAnotherDeviceSendsOn(string name) => GoesIn(Case("sent", name), QueueOrder.PlaceOfSent);

    private static void GoesIn(JsonNode item, Func<IReadOnlyList<QueueEntry>, IReadOnlySet<Guid>, int> place)
    {
        var waiting = Entries(item["upNext"]);
        // (A song that was moved and has played since isn't among them any more.)
        var moved = Names(item["moved"]).Select(id => waiting.Find(e => e.Track.ProviderID == id)?.Uid ?? Guid.NewGuid()).ToHashSet();
        var order = Names(waiting);
        order.InsertRange(place(waiting, moved), Names(item["page"]));
        Assert.Equal(Names(item["order"]), order);
    }

    [Theory, MemberData(nameof(Cases), "reached")]
    public void ASongIsReached(string name)
    {
        var item = Case("reached", name);
        List<string> queue = Names(item["queue"]), moved = Names(item["moved"]);
        var entries = queue.Union(moved).ToDictionary(id => id, id => new QueueEntry(MakeTracks(1)[0] with { ProviderID = id }));
        var skipped = item["skipped"] is { } names ? Names(names).ConvertAll(id => entries[id].Uid) : null;
        var left = QueueOrder.Reached(queue.ConvertAll(id => entries[id]), (int)item["current"]!, moved.Select(id => entries[id].Uid).ToHashSet(), skipped);
        Assert.Equal(Names(item["left"]).Order(), Names(left, [.. entries.Values]));
    }

    [Theory, MemberData(nameof(Cases), "unshuffles")]
    public void ShuffleGoesOff(string name)
    {
        var item = Case("unshuffles", name);
        var queue = Entries(item["items"]);
        var ranks = item["ranks"]!.AsObject().ToDictionary(r => queue.Single(e => e.Track.ProviderID == r.Key).Uid, r => (int)r.Value!);
        HashSet<Guid>? These(string key) => item[key] is { } names ? Names(names).Select(id => queue.Single(e => e.Track.ProviderID == id).Uid).ToHashSet() : null;
        var (order, current, moved) = QueueOrder.Unshuffled(queue, (int)item["current"]!, ranks, These("movedBefore"), These("sent"));
        Assert.Equal(Names(item["order"]), Names(order));
        Assert.Equal((int)item["currentAfter"]!, current);
        Assert.Equal(Names(item["moved"]).Order(), Names(moved, queue));
    }

    [Theory, MemberData(nameof(Cases), "restores")]
    public void ARemovalIsUndone(string name)
    {
        var item = Case("restores", name);
        List<QueueEntry> removed = Entries(item["removed"]), upNext = Entries(item["upNext"]);
        var all = removed.Concat(upNext).ToDictionary(e => e.Track.ProviderID);
        // (Songs that have played since, or are gone for good, have ids of their own.)
        foreach (var id in Names(item["before"]).Concat(Names(item["moved"])).Append((string)item["current"]!))
            all.TryAdd(id, new QueueEntry(MakeTracks(1)[0] with { ProviderID = id }));
        HashSet<Guid> These(JsonNode? names) => names is null ? [] : Names(names).Select(id => all[id].Uid).ToHashSet();
        var (order, moved) = QueueOrder.Restored(removed, upNext, Names(item["before"]).ConvertAll(id => all[id].Uid), all[(string)item["current"]!].Uid,
            These(item["moved"]), These(item["sent"]), These(item["movedThen"]));
        Assert.Equal(Names(item["order"]), Names(order));
        Assert.Equal(Names(item["movedAfter"]).Order(), Names(moved, [.. all.Values]));
    }

    [Fact]
    public void ASongAutoplayAddedSinceKeepsAutoplaysOthersBehindIt()
    {
        var queue = Entries(JsonNode.Parse("""[["a", "own"], ["s", "autoplay"], ["b", "own"], ["r", "autoplay"], ["t", "autoplay"]]"""));
        var ranks = new Dictionary<Guid, int> { [queue[0].Uid] = 0, [queue[2].Uid] = 1, [queue[3].Uid] = 2 };
        Assert.Equal(["a", "s", "b", "r", "t"], Names(QueueOrder.Unshuffled(queue, 1, ranks).Entries));
    }

    /// <summary>Also one of the songs put next that can't play stays.</summary>
    [Theory]
    [InlineData(3, "a x z y b c")]
    [InlineData(4, "a x b y z c")]
    public void ASongPutNextThatCantPlayStaysWhereItIs(int to, string expected)
    {
        var queue = Entries(JsonNode.Parse("""[["a", "own"], ["x", "queued"], ["y", "queued"], ["z", "queued"], ["b", "own"], ["c", "own"]]"""));
        var (order, current, moved) = QueueOrder.Jumped(queue, 0, to, stay: e => e.Track.ProviderID == "x");
        Assert.Equal((expected, 2), (string.Join(' ', Names(order)), current));
        Assert.Empty(moved);
    }

    // The player with it.

    private static readonly PlaybackContext Context = new(PlaybackContextKind.Playlist, "List", "list");

    private static PlayerController Player(bool autoplay = false)
    {
        var player = new PlayerController(new ManualScheduler()) { Autoplay = autoplay };
        player.Register(new FakeProvider());
        return player;
    }

    private static string Shown(PlayerController player) =>
        string.Join(' ', player.Queue.Select((e, i) => i == player.CurrentIndex ? $"[{e.Track.ProviderID}]" : e.Track.ProviderID));

    private static void Jump(PlayerController player, string song) => player.Jump(player.Queue.Single(e => e.Track.ProviderID == song).Uid);

    /// <summary>The listener's own words: a song far down comes first, then the rest of the playlist.</summary>
    [Fact]
    public void ASongFarDownIsTheFirstAndTheRestFollows() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(6), startAt: 3, shuffled: false, context: Context);
        Assert.Equal("[t3] t4 t5 t0 t1 t2", Shown(player));
        Assert.Empty(player.PreviousEntries);
        // Nothing before it: Previous starts it again.
        player.Previous();
        Assert.Equal("[t3] t4 t5 t0 t1 t2", Shown(player));
        Jump(player, "t0");
        Assert.Equal("t3 [t0] t1 t2 t4 t5", Shown(player));
        player.Next();
        player.Previous();
        player.Previous();
        Assert.Equal("[t3] t0 t1 t2 t4 t5", Shown(player));
        // Back is no jump: what was reached stays where it is.
        Jump(player, "t1");
        Assert.Equal("t3 [t1] t2 t4 t5 t0", Shown(player));
        Jump(player, "t3");
        Assert.Equal("[t3] t1 t2 t4 t5 t0", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>The place in the list isn't lost: Repeat All plays every song, in the list's circle.</summary>
    [Fact]
    public void RepeatAllGoesOnThroughTheFront() => OnMain(async () =>
    {
        var player = Player();
        player.RepeatMode = RepeatMode.All;
        player.Play(MakeTracks(4), startAt: 2, shuffled: false, context: Context);
        var heard = new List<string?>();
        for (var i = 0; i < 6; i++)
        {
            heard.Add(player.Current?.ProviderID);
            player.Next();
        }
        Assert.Equal(["t2", "t3", "t0", "t1", "t2", "t3"], heard);
        await player.SettleAsync();
    });

    [Fact]
    public void LaterPagesGoBeforeTheFrontOfTheList() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(4), startAt: 2, shuffled: false, context: Context);
        var list = player.Started;
        player.AddToQueue(MakeTracks(1, "mine"));
        Assert.True(player.Append(MakeTracks(1, "p"), list, Context));
        Assert.Equal("[t2] t3 p0 t0 t1 mine0", Shown(player));
        // What a jump skips waits behind all that followed.
        Jump(player, "p0");
        Assert.Equal("t2 [p0] t0 t1 mine0 t3", Shown(player));
        Assert.True(player.Append(MakeTracks(1, "q"), list, Context));
        Assert.Equal("t2 [p0] q0 t0 t1 mine0 t3", Shown(player));
        // One the listener put somewhere stands there because they want it so.
        player.MoveUpNext([1], 0);
        Assert.Equal("t2 [p0] t0 q0 t1 mine0 t3", Shown(player));
        Assert.True(player.Append(MakeTracks(1, "r"), list, Context));
        Assert.Equal("t2 [p0] t0 q0 r0 t1 mine0 t3", Shown(player));
        // Another list has nothing of it.
        player.Play(MakeTracks(3), shuffled: false, context: Context);
        Assert.True(player.Append(MakeTracks(1, "s"), player.Started, Context));
        Assert.Equal("[t0] t1 t2 s0", Shown(player));
        await player.SettleAsync();
    });

    [Fact]
    public void ShuffleInBetweenKeepsTheFrontBehindTheLaterPages() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(4), startAt: 2, shuffled: false, context: Context);
        var list = player.Started;
        player.Shuffle = true;
        Assert.True(player.Append(MakeTracks(2, "p"), list, Context));
        player.Shuffle = false;
        Assert.Equal("[t2] t3 p0 p1 t0 t1", Shown(player));
        Assert.True(player.Append(MakeTracks(1, "q"), list, Context));
        Assert.Equal("[t2] t3 p0 p1 q0 t0 t1", Shown(player));
        // Shuffled with the front picked: the page comes behind the front and what the jump skipped, all of it before the list's end.
        Jump(player, "t0");
        player.Shuffle = true;
        Assert.True(player.Append(MakeTracks(1, "r"), list, Context));
        player.Shuffle = false;
        Assert.Equal("t2 [t0] t1 t3 p0 p1 q0 r0", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>The front reached by itself: the list goes on in it, and a page follows behind it, shuffled in between or not.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APageAfterTheFrontWasReached(bool shuffledInBetween) => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(4), startAt: 2, shuffled: false, context: Context);
        player.Next();
        player.Next();
        Assert.Equal("t2 t3 [t0] t1", Shown(player));
        player.Shuffle = shuffledInBetween;
        Assert.True(player.Append(MakeTracks(2, "p"), player.Started, Context));
        player.Shuffle = false;
        Assert.Equal("t2 t3 [t0] t1 p0 p1", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>However the front is reached, nothing that comes later goes right behind the song that plays.</summary>
    [Theory]
    [InlineData("next")]
    [InlineData("end")]
    [InlineData("removed")]
    [InlineData("failed")]
    public void TheFrontGoesOnBeforeWhatComesLater(string way) => OnMain(async () =>
    {
        var provider = new FakeProvider();
        var player = new PlayerController(new ManualScheduler()) { Autoplay = false };
        player.Register(provider);
        var songs = MakeTracks(4);
        if (way == "failed") provider.Engine.FailingIds.Add(songs[3].Id);
        player.Play(songs, startAt: 3, shuffled: false, context: Context);
        await player.SettleAsync();
        if (way == "next") player.Next();
        else if (way == "end") provider.Engine.Finish();
        else if (way == "removed") player.Remove(player.Queue[0].Uid);
        await player.SettleAsync();
        Assert.Equal("t0", player.Current?.ProviderID);
        player.AddSent(MakeTracks(2, "y"));
        Assert.True(player.Append(MakeTracks(1, "p"), player.Started, Context));
        Assert.Equal(["t1", "t2", "y0", "y1", "p0"], Names(player.UpNext));
        await player.SettleAsync();
    });

    /// <summary>A song of the front that was removed before the front was reached comes back as one of the list going on.</summary>
    [Fact]
    public void ARemovedSongOfTheFrontComesBackIntoTheList() => OnMain(async () =>
    {
        var player = Player();
        var undo = new UndoStack();
        player.Play(MakeTracks(4), startAt: 3, shuffled: false, context: Context);
        player.RemoveUpNext([player.Queue[2].Uid], undo);
        player.Next();
        undo.Undo();
        Assert.Equal("t3 [t0] t1 t2", Shown(player));
        player.AddSent(MakeTracks(1, "y"));
        Assert.Equal("t3 [t0] t1 t2 y0", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>A song picked from the middle of the front doesn't mark the list's end: also back before it, nothing goes in
    /// between.</summary>
    [Fact]
    public void BackBeforeASongPickedFromTheFront() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(7), startAt: 5, shuffled: false, context: Context);
        Jump(player, "t2");
        player.Previous();
        player.AddSent(MakeTracks(1, "y"));
        Assert.True(player.Append(MakeTracks(1, "p"), player.Started, Context));
        Assert.Equal("[t5] t2 t3 t4 t6 y0 p0 t0 t1", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>Picked from the front, a song is followed by the rest of the front, whatever still loads.</summary>
    [Fact]
    public void ASongPickedFromTheFrontKeepsItsNextSong() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(7), startAt: 5, shuffled: false, context: Context);
        var list = player.Started;
        Jump(player, "t2");
        Assert.Equal("t5 [t2] t3 t4 t6 t0 t1", Shown(player));
        Assert.True(player.Append(MakeTracks(2, "p"), list, Context));
        Assert.Equal("t5 [t2] t3 t4 t6 p0 p1 t0 t1", Shown(player));
        // The very next song, picked: nothing is skipped, and it is none of the moved ones any more.
        Jump(player, "t3");
        Assert.True(player.Append(MakeTracks(1, "q"), list, Context));
        Assert.Equal("t5 t2 [t3] t4 t6 p0 p1 q0 t0 t1", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>A long list as another device gets it: the first songs, then the others with Add to Queue. A song picked in
    /// either part is followed by the rest of the list, not by what stood above it.</summary>
    [Theory]
    [InlineData(50)]
    [InlineData(99)]
    [InlineData(100)]
    [InlineData(130)]
    public void AListWhoseLaterSongsCameByAddToQueue(int picked) => OnMain(async () =>
    {
        var player = Player();
        var songs = MakeTracks(300);
        player.Load([.. songs.Take(100).Select(t => new QueueEntry(t))], 0, 0, shuffle: false, RepeatMode.Off, autoplay: true);
        player.AddToQueue([.. songs.Skip(100)]);
        Jump(player, $"t{picked}");
        Assert.Equal([0, .. Enumerable.Range(picked, 300 - picked), .. Enumerable.Range(1, picked - 1)], player.Queue.Select(e => int.Parse(e.Track.ProviderID[1..])));
        Assert.Equal(1, player.CurrentIndex);
        // Further down again, now among the added songs right behind it.
        Jump(player, "t200");
        Assert.Equal(Enumerable.Range(200, 100), player.Queue.Skip(player.CurrentIndex!.Value).Take(100).Select(e => int.Parse(e.Track.ProviderID[1..])));
        await player.SettleAsync();
    });

    private static int[] Numbers(PlayerController player) => [.. player.Queue.Select(e => int.Parse(e.Track.ProviderID[1..]))];

    private static IEnumerable<int> Songs(int from, int to) => Enumerable.Range(from, to - from + 1);

    /// <summary>A picked song is followed by the rest of the playlist, whether its later songs came as pages or from another
    /// device, and wherever those stand: right behind the current song they aren't what the listener put next.</summary>
    [Fact]
    public void SongsSentOnAreNoneThatTheListenerPutNext() => OnMain(async () =>
    {
        var songs = MakeTracks(300);
        foreach (var sent in new[] { false, true })
        {
            async Task<PlayerController> Started()
            {
                var player = Player();
                player.Play([.. songs.Take(100)], shuffled: false, context: Context);
                await player.SettleAsync();
                return player;
            }
            void Rest(PlayerController player)
            {
                if (sent) player.AddSent([.. songs.Skip(100)]);
                else Assert.True(player.Append([.. songs.Skip(100)], player.Started, Context));
            }
            // Into the later songs, then one from above.
            var player = await Started();
            Rest(player);
            Jump(player, "t150");
            var there = player.QueueForJump(player.Queue.Single(e => e.Track.ProviderID == "t10").Uid);
            Jump(player, "t10");
            Assert.Equal([0, 150, .. Songs(10, 149), .. Songs(151, 299), .. Songs(1, 9)], Numbers(player));
            Assert.Equal(there?.Queue.Select(e => e.Uid), player.Queue.Select(e => e.Uid));
            // The skipped later songs stand before the list's end, those from its front behind it: what still comes goes between.
            player.AddSent(MakeTracks(1, "y"));
            Assert.Equal([.. Songs(10, 149), .. Songs(151, 299), 0, .. Songs(1, 9)], Numbers(player).Skip(2));

            // The last of the list's own songs plays, or one of the later ones: theirs come right behind it.
            foreach (var last in new[] { 99, 110 })
            {
                player = await Started();
                Jump(player, "t60");
                Rest(player);
                while (player.Current?.ProviderID != $"t{last}") player.Next();
                Jump(player, "t10");
                Assert.Equal([0, .. Songs(60, last), .. Songs(10, 59), .. Songs(last + 1, 299), .. Songs(1, 9)], Numbers(player));
                await player.SettleAsync();
            }
        }
    });

    /// <summary>Shuffle mixes the songs another device sent on wherever they stand. Only what the listener put next stays.</summary>
    [Theory]
    [InlineData(10)]
    [InlineData(60)]
    public void ShuffleMixesWhatWasSentOn(int picked) => OnMain(async () =>
    {
        var player = Player();
        var songs = MakeTracks(300);
        player.Play([.. songs.Take(100)], shuffled: false, context: Context);
        Jump(player, $"t{picked}");
        player.AddSent([.. songs.Skip(100).Take(100)]);
        while (player.Current?.ProviderID != "t99") player.Next();
        player.PlayNext(MakeTracks(1, "x"));
        // One of them put next by hand counts as such.
        player.MoveUpNext([50], 1);
        player.Shuffle = true;
        Assert.Equal(["x0", "t149"], Names(player.UpNext.Take(2)));
        var mixed = Names(player.UpNext.Skip(2));
        var inOrder = Songs(100, 199).Where(i => i != 149).Concat(Songs(1, picked - 1)).Select(i => $"t{i}").ToList();
        Assert.Equal(inOrder.Order(), mixed.Order());
        Assert.NotEqual(inOrder.Take(99), mixed.Take(99));
        // A later page is mixed in among them, not behind them.
        Assert.True(player.Append([.. songs.Skip(200)], player.Started, Context));
        Assert.Equal(["x0", "t149"], Names(player.UpNext.Take(2)));
        Assert.Contains(player.UpNext.Take(100), e => songs.IndexOf(e.Track) >= 200);
        await player.SettleAsync();
    });

    /// <summary>Undo after a jump: the picked song keeps the rest of the list behind it, the song comes back to those it stood
    /// with, and a later page still goes behind the list's end.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(61)]
    [InlineData(70)]
    [InlineData(99)]
    public void UndoOfARemovalAfterAJump(int removed) => OnMain(async () =>
    {
        var player = Player();
        var undo = new UndoStack();
        var songs = MakeTracks(120);
        player.Play([.. songs.Take(100)], shuffled: false, context: Context);
        player.RemoveUpNext([player.Queue[removed].Uid], undo);
        Jump(player, "t60");
        undo.Undo();
        Assert.Equal([0, .. Songs(60, 99), .. Songs(1, 59)], Numbers(player));
        Assert.Equal(1, player.CurrentIndex);
        Assert.True(player.Append([.. songs.Skip(100)], player.Started, Context));
        Assert.Equal([0, .. Songs(60, 119), .. Songs(1, 59)], Numbers(player));
        await player.SettleAsync();
    });

    /// <summary>The song is picked while the list's later songs still come from the other device: they go before the skipped
    /// ones. What the listener adds on this device goes to the end as ever.</summary>
    [Fact]
    public void TheRestOfAListSentOnAfterAJumpFollowsThePickedSong() => OnMain(async () =>
    {
        var player = Player();
        var songs = MakeTracks(300);
        player.Load([.. songs.Take(100).Select(t => new QueueEntry(t))], 0, 0, shuffle: false, RepeatMode.Off, autoplay: true);
        Jump(player, "t60");
        player.AddSent([.. songs.Skip(100).Take(100)]);
        player.AddToQueue(MakeTracks(1, "x"));
        player.AddSent([.. songs.Skip(200)]);
        Assert.Equal([0, .. Enumerable.Range(60, 240), .. Enumerable.Range(1, 59)], player.Queue.SkipLast(1).Select(e => int.Parse(e.Track.ProviderID[1..])));
        Assert.Equal(("x0", 1), (player.Queue[^1].Track.ProviderID, player.CurrentIndex));
        // While shuffling the skipped ones stand anywhere: to the end.
        player.Shuffle = true;
        player.AddSent(MakeTracks(1, "y"));
        Assert.Equal("y0", player.Queue[^1].Track.ProviderID);
        // Nothing skipped: where Add to Queue puts them.
        player.Play(MakeTracks(2), shuffled: false, context: Context);
        player.AddToQueue(MakeTracks(1, "x"));
        player.AddSent(MakeTracks(1, "y"));
        Assert.Equal("[t0] t1 x0 y0", Shown(player));
        player.ClearQueue();
        player.AddSent(MakeTracks(2, "y"));
        Assert.Equal("[y0] y1", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>Shuffle in between puts the songs another device sent on back like the list's own, whichever song plays, and
    /// never all of them next, in shuffled order.</summary>
    [Theory]
    [InlineData(10)]
    [InlineData(80)]
    [InlineData(200)]
    public void ShuffleOffPutsWhatWasSentOnBackInOrder(int picked) => OnMain(async () =>
    {
        var songs = MakeTracks(300);
        PlayerController here = Player(), sent = Player();
        foreach (var player in new[] { here, sent })
        {
            player.Play([.. songs.Take(100)], startAt: 0, shuffled: false, context: Context);
            Jump(player, "t60");
        }
        Assert.True(here.Append([.. songs.Skip(100)], here.Started, Context));
        sent.AddSent([.. songs.Skip(100).Take(100)]);
        // Some of them come while it shuffles.
        sent.Shuffle = true;
        sent.AddSent([.. songs.Skip(200)]);
        here.Shuffle = true;
        foreach (var player in new[] { here, sent })
        {
            Jump(player, $"t{picked}");
            player.Shuffle = false;
        }
        int[] after = picked < 60 ? [.. Enumerable.Range(picked + 1, 59 - picked), .. Enumerable.Range(61, 239), .. Enumerable.Range(1, picked - 1)]
            : [.. Enumerable.Range(picked + 1, 299 - picked), .. Enumerable.Range(1, 59), .. Enumerable.Range(61, picked - 61)];
        Assert.Equal(["t0", "t60", $"t{picked}", .. after.Select(i => $"t{i}")], Names(sent.Queue));
        Assert.Equal(Names(here.Queue), Names(sent.Queue));
        Assert.Equal(2, sent.CurrentIndex);
        await here.SettleAsync();
        await sent.SettleAsync();
    });

    /// <summary>A song picked from the list's front: the same order whether the later songs, as pages or sent on, come before or
    /// after it is picked.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TheLaterSongsKeepTheirOrderWhenASongFromTheFrontIsPicked(bool sent, bool pickedFirst) => OnMain(async () =>
    {
        var songs = MakeTracks(300);
        PlayerController Started(int at)
        {
            var player = Player();
            player.Play([.. songs.Take(100)], startAt: at, shuffled: false, context: Context);
            return player;
        }
        void More(PlayerController player, int from)
        {
            Track[] page = [.. songs.Skip(from).Take(100)];
            if (sent) player.AddSent(page);
            else Assert.True(player.Append(page, player.Started, Context));
        }

        var player = Started(90);
        if (pickedFirst) Jump(player, "t20");
        More(player, 100);
        More(player, 200);
        if (!pickedFirst) Jump(player, "t20");
        Assert.Equal([90, .. Songs(20, 89), .. Songs(91, 299), .. Songs(0, 19)], Numbers(player));
        await player.SettleAsync();

        // The front came about by a jump.
        player = Started(0);
        More(player, 100);
        Jump(player, "t150");
        if (pickedFirst) Jump(player, "t20");
        More(player, 200);
        if (!pickedFirst) Jump(player, "t20");
        Assert.Equal([0, 150, .. Songs(20, 149), .. Songs(151, 299), .. Songs(1, 19)], Numbers(player));
        await player.SettleAsync();
    });

    /// <summary>Undo after a song from the front was picked: a later page goes behind the list's last song and before the front's
    /// first, also when one of those was the one removed.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(19)]
    [InlineData(21)]
    [InlineData(89)]
    [InlineData(91)]
    [InlineData(99)]
    public void UndoAfterASongFromTheFrontWasPicked(int removed) => OnMain(async () =>
    {
        var player = Player();
        var undo = new UndoStack();
        var songs = MakeTracks(120);
        player.Play([.. songs.Take(100)], startAt: 90, shuffled: false, context: Context);
        player.RemoveUpNext([player.Queue.Single(e => e.Track.ProviderID == $"t{removed}").Uid], undo);
        Jump(player, "t20");
        undo.Undo();
        Assert.True(player.Append([.. songs.Skip(100)], player.Started, Context));
        Assert.Equal([90, .. Songs(20, 89), .. Songs(91, 119), .. Songs(0, 19)], Numbers(player));
        await player.SettleAsync();
    });

    /// <summary>Later songs that come while shuffling shift the places of the others, a removed one's too: Undo, then shuffle
    /// off, and it stands where it did.</summary>
    [Theory]
    [InlineData(5, false)]
    [InlineData(5, true)]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(70, true)]
    [InlineData(99, false)]
    public void UndoWhileShufflingAfterLaterSongsCame(int removed, bool sent) => OnMain(async () =>
    {
        var player = Player();
        var undo = new UndoStack();
        var songs = MakeTracks(120);
        player.Play([.. songs.Take(100)], startAt: 60, shuffled: false, context: Context);
        player.Shuffle = true;
        player.RemoveUpNext([player.Queue.Single(e => e.Track.ProviderID == $"t{removed}").Uid], undo);
        if (sent) player.AddSent([.. songs.Skip(100).Take(10)]);
        else Assert.True(player.Append([.. songs.Skip(100).Take(10)], player.Started, Context));
        undo.Undo();
        Assert.Equal([.. Songs(60, 109), .. Songs(0, 59)], player.Snapshot().OriginalOrder!.Select(uid => int.Parse(player.Queue.Single(e => e.Uid == uid).Track.ProviderID[1..])));
        player.Shuffle = false;
        Assert.Equal([.. Songs(60, 109), .. Songs(0, 59)], Numbers(player));
        Assert.True(player.Append([.. songs.Skip(110)], player.Started, Context));
        Assert.Equal([.. Songs(60, 119), .. Songs(0, 59)], Numbers(player));
        await player.SettleAsync();
    });

    /// <summary>What is saved while shuffling names only songs of the queue, not a removed one.</summary>
    [Fact]
    public void TheSavedOrderHasNoRemovedSong() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(6), shuffled: false, context: Context);
        player.Shuffle = true;
        player.RemoveUpNext([player.Queue[3].Uid], new UndoStack());
        Assert.Equal(player.Queue.Select(e => e.Uid).Order(), player.Snapshot().OriginalOrder!.Order());
        await player.SettleAsync();
    });

    /// <summary>A song that waited behind the list's end and was removed still does after shuffle was on and off again.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(59)]
    [InlineData(70)]
    public void UndoAfterShuffleWasOnInBetween(int removed) => OnMain(async () =>
    {
        foreach (var later in new[] { false, true })
        {
            var player = Player();
            var undo = new UndoStack();
            var songs = MakeTracks(120);
            player.Play([.. songs.Take(100)], shuffled: false, context: Context);
            Jump(player, "t60");
            player.RemoveUpNext([player.Queue.Single(e => e.Track.ProviderID == $"t{removed}").Uid], undo);
            player.Shuffle = true;
            player.Shuffle = false;
            // (Songs that came since stand between the ones around it.)
            if (later) player.AddSent([.. songs.Skip(100).Take(10)]);
            undo.Undo();
            Assert.Equal([0, .. Songs(60, later ? 109 : 99), .. Songs(1, 59)], Numbers(player));
            Assert.True(player.Append([.. songs.Skip(later ? 110 : 100)], player.Started, Context));
            Assert.Equal([0, .. Songs(60, 119), .. Songs(1, 59)], Numbers(player));
            await player.SettleAsync();
        }
    });

    /// <summary>The same with Undo while it still shuffles.</summary>
    [Fact]
    public void UndoWhileShufflingOfASongRemovedBefore() => OnMain(async () =>
    {
        var player = Player();
        var undo = new UndoStack();
        player.Play(MakeTracks(4), shuffled: false, context: Context);
        Jump(player, "t2");
        player.RemoveUpNext([player.Queue.Single(e => e.Track.ProviderID == "t1").Uid], undo);
        player.Shuffle = true;
        undo.Undo();
        player.Shuffle = false;
        Assert.True(player.Append(MakeTracks(2, "p"), player.Started, Context));
        Assert.Equal("t0 [t2] t3 p0 p1 t1", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>One sent on that the listener puts next is theirs from then on; one removed and brought back is still one of
    /// the list's. The next list knows nothing of either.</summary>
    [Fact]
    public void ASentSongPutNextByHandStaysNext() => OnMain(async () =>
    {
        var player = Player();
        var undo = new UndoStack();
        player.Play(MakeTracks(3), startAt: 2, shuffled: false, context: Context);
        player.AddSent(MakeTracks(4, "y"));
        Assert.Equal("[t2] y0 y1 y2 y3 t0 t1", Shown(player));
        player.MoveUpNext([2], 0);
        player.RemoveUpNext([player.Queue[4].Uid], undo);
        undo.Undo();
        Assert.Equal("[t2] y2 y0 y1 y3 t0 t1", Shown(player));
        player.Shuffle = true;
        Jump(player, "t0");
        player.Shuffle = false;
        Assert.Equal("t2 [t0] y2 t1 y0 y1 y3", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>A song from the list's front picked while shuffling: in order again, the front's songs after it are the ones
    /// that follow, and a later page stands behind the list, before the rest of the front.</summary>
    [Fact]
    public void APageAfterShuffleWentOffInTheFront() => OnMain(async () =>
    {
        var player = Player();
        var songs = MakeTracks(120);
        player.Play([.. songs.Take(100)], startAt: 90, shuffled: false, context: Context);
        player.Shuffle = true;
        Jump(player, "t40");
        player.Shuffle = false;
        Assert.True(player.Append([.. songs.Skip(100)], player.Started, Context));
        Assert.Equal([90, 40, .. Enumerable.Range(41, 49), .. Enumerable.Range(91, 29), .. Enumerable.Range(0, 40)],
            player.Queue.Select(e => int.Parse(e.Track.ProviderID[1..])));
        Assert.Equal(1, player.CurrentIndex);
        // The front's first song: all of it follows, and the list ends behind it.
        player.Play([.. songs.Take(4)], startAt: 2, shuffled: false, context: Context);
        player.Shuffle = true;
        Jump(player, "t0");
        player.Shuffle = false;
        Assert.True(player.Append(MakeTracks(1, "p"), player.Started, Context));
        Assert.Equal("t2 [t0] t1 t3 p0", Shown(player));
        await player.SettleAsync();
    });

    /// <summary>One of Autoplay's songs dragged up doesn't pull a later page in front of the one before it.</summary>
    [Fact]
    public void ADraggedUpAutoplaySongLeavesThePagesInOrder() => OnMain(async () =>
    {
        var provider = new FakeProvider { RadioResult = MakeTracks(3, "r") };
        var player = new PlayerController(new ManualScheduler()) { Autoplay = true };
        player.Register(provider);
        player.Play(MakeTracks(2), startAt: 1, shuffled: false, context: Context);
        await player.SettleAsync();
        Assert.True(player.Append(MakeTracks(2, "p"), player.Started, Context));
        Assert.Equal("[t1] p0 p1 t0 r0 r1 r2", Shown(player));
        player.MoveUpNext([5], 0);
        Assert.True(player.Append(MakeTracks(1, "q"), player.Started, Context));
        Assert.Equal("[t1] r2 p0 p1 q0 t0 r0 r1", Shown(player));
        await player.SettleAsync();
    });

    [Fact]
    public void AnAlbumAddedByHandGoesOnAfterThePickedSong() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(3, "s"), shuffled: false, context: Context);
        var list = player.Started;
        player.AddToQueue(MakeTracks(5), new PlaybackContext(PlaybackContextKind.Album, "Album", "album"));
        Jump(player, "t2");
        Assert.Equal("s0 [t2] t3 t4 s1 s2 t0 t1", Shown(player));
        // The first list's later songs still go before those of it that wait.
        Assert.True(player.Append(MakeTracks(1, "p"), list, Context));
        Assert.Equal("s0 [t2] t3 t4 p0 s1 s2 t0 t1", Shown(player));
        // Put next instead, the album is what the listener wants before the list.
        player.Play(MakeTracks(3, "s"), shuffled: false, context: Context);
        player.PlayNext(MakeTracks(5));
        Jump(player, "t2");
        Assert.Equal("s0 [t2] t3 t4 t0 t1 s1 s2", Shown(player));
        await player.SettleAsync();
    });

    [Fact]
    public void AJumpLeavesASongThatCantPlayWhereItIs() => OnMain(async () =>
    {
        var provider = new FakeProvider();
        var player = new PlayerController(new ManualScheduler()) { Autoplay = false, Substitute = (_, _) => Task.FromResult<Track?>(null) };
        player.Register(provider);
        var songs = MakeTracks(5);
        provider.Engine.UnpreparableIds.Add(songs[1].Id);
        provider.Engine.FailingIds.Add(songs[1].Id);
        player.Play(songs, shuffled: false, context: Context);
        var cant = player.Queue[1].Uid;
        Assert.True(await WaitUntil(() => player.IsPassedOver(cant)));
        var there = player.QueueForJump(player.Queue[3].Uid);
        Assert.Equal(["t0", "t1", "t3", "t4", "t2"], there?.Queue.Select(e => e.Track.ProviderID));
        Assert.Equal(2, there?.Index);
        Jump(player, "t3");
        Assert.Equal("t0 t1 [t3] t4 t2", Shown(player));
        Assert.NotNull(player.WhyPassedOver(cant));
        Assert.True(player.Append(MakeTracks(1, "p"), player.Started, Context));
        Assert.Equal("t0 t1 [t3] t4 p0 t2", Shown(player));
        await player.SettleAsync();
    });

    [Fact]
    public void StartedShuffledTheFrontComesLastOnceShuffleIsOff() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(5), startAt: 2, shuffled: true, context: Context);
        var list = player.Started;
        player.Shuffle = false;
        Assert.Equal("[t2] t3 t4 t0 t1", Shown(player));
        Assert.True(player.Append(MakeTracks(1, "p"), list, Context));
        Assert.Equal("[t2] t3 t4 p0 t0 t1", Shown(player));
        await player.SettleAsync();
    });

    [Fact]
    public void AJumpWhileShufflingSkipsNothingForGood() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(8), startAt: 5, shuffled: true, context: Context);
        var before = player.UpNext.Select(e => e.Track.ProviderID).ToList();
        Jump(player, before[3]);
        Assert.Equal(["t5"], player.PreviousEntries.Select(e => e.Track.ProviderID));
        Assert.Equal([.. before.Skip(4), .. before.Take(3)], player.UpNext.Select(e => e.Track.ProviderID));
        await player.SettleAsync();
    });

    /// <summary>What plays on another device comes there in the order it would have here, and the queue here stays.</summary>
    [Fact]
    public void AJumpForAnotherDeviceIsInTheSameOrder() => OnMain(async () =>
    {
        var player = Player();
        player.Play(MakeTracks(6), startAt: 1, shuffled: false, context: Context);
        var there = player.QueueForJump(player.Queue[3].Uid);
        Assert.Equal("[t1] t2 t3 t4 t5 t0", Shown(player));
        Assert.Equal(["t1", "t4", "t5", "t0", "t2", "t3"], there?.Queue.Select(e => e.Track.ProviderID));
        Assert.Equal(1, there?.Index);
        Assert.Null(player.QueueForJump(Guid.NewGuid()));
        Jump(player, "t4");
        Assert.Equal(there?.Queue.Select(e => e.Uid), player.Queue.Select(e => e.Uid));
        await player.SettleAsync();
    });
}
