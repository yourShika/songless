using System.Text.Json.Nodes;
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
        var (order, current, moved) = QueueOrder.Jumped(queue, (int)item["current"]! is >= 0 and var at ? at : null, (int)item["to"]!);
        Assert.Equal(Names(item["order"]), Names(order));
        Assert.Equal((int)item["currentAfter"]!, current);
        Assert.Equal(Names(item["moved"]).Order(), Names(moved, queue));
    }

    [Theory, MemberData(nameof(Cases), "pages")]
    public void ALaterPage(string name)
    {
        var item = Case("pages", name);
        var waiting = Entries(item["upNext"]);
        // (A song that was moved and has played since isn't among them any more.)
        var moved = Names(item["moved"]).Select(id => waiting.Find(e => e.Track.ProviderID == id)?.Uid ?? Guid.NewGuid()).ToHashSet();
        var order = Names(waiting);
        order.InsertRange(QueueOrder.PlaceOfPage(waiting, moved), Names(item["page"]));
        Assert.Equal(Names(item["order"]), order);
    }

    [Theory, MemberData(nameof(Cases), "unshuffles")]
    public void ShuffleGoesOff(string name)
    {
        var item = Case("unshuffles", name);
        var queue = Entries(item["items"]);
        var ranks = item["ranks"]!.AsObject().ToDictionary(r => queue.Single(e => e.Track.ProviderID == r.Key).Uid, r => (int)r.Value!);
        var (order, current, moved) = QueueOrder.Unshuffled(queue, (int)item["current"]!, ranks);
        Assert.Equal(Names(item["order"]), Names(order));
        Assert.Equal((int)item["currentAfter"]!, current);
        Assert.Equal(Names(item["moved"]).Order(), Names(moved, queue));
    }

    [Fact]
    public void ASongAutoplayAddedSinceKeepsAutoplaysOthersBehindIt()
    {
        var queue = Entries(JsonNode.Parse("""[["a", "own"], ["s", "autoplay"], ["b", "own"], ["r", "autoplay"], ["t", "autoplay"]]"""));
        var ranks = new Dictionary<Guid, int> { [queue[0].Uid] = 0, [queue[2].Uid] = 1, [queue[3].Uid] = 2 };
        Assert.Equal(["a", "s", "b", "r", "t"], Names(QueueOrder.Unshuffled(queue, 1, ranks).Entries));
    }

    [Fact]
    public void ASongThatCantPlayStaysWhereItIs()
    {
        var queue = Entries(JsonNode.Parse("""[["a", "own"], ["b", "own"], ["x", "own"], ["c", "own"], ["d", "own"]]"""));
        var (order, current, moved) = QueueOrder.Jumped(queue, 0, 3, stay: e => e.Track.ProviderID == "x");
        Assert.Equal(["a", "x", "c", "d", "b"], Names(order));
        Assert.Equal(2, current);
        Assert.Equal(["b"], Names(moved, queue));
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
        // What a jump skips waits behind the end as well. (The page's songs come after the last one of the list.)
        Jump(player, "p0");
        Assert.Equal("t2 [p0] t0 t1 t3 mine0", Shown(player));
        Assert.True(player.Append(MakeTracks(1, "q"), list, Context));
        Assert.Equal("t2 [p0] q0 t0 t1 t3 mine0", Shown(player));
        // One the listener put somewhere stands there because they want it so.
        player.MoveUpNext([1], 0);
        Assert.Equal("t2 [p0] t0 q0 t1 t3 mine0", Shown(player));
        Assert.True(player.Append(MakeTracks(1, "r"), list, Context));
        Assert.Equal("t2 [p0] t0 q0 r0 t1 t3 mine0", Shown(player));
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
        // Shuffled with the front reached: the page still comes after the song that plays.
        Jump(player, "t0");
        player.Shuffle = true;
        Assert.True(player.Append(MakeTracks(1, "r"), list, Context));
        player.Shuffle = false;
        Assert.Equal("t2 [t0] r0 t1 t3 p0 p1 q0", Shown(player));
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
