using System.Text.Json;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>A cover that doesn't come. The Swift twin is Tests/SonglessLogicTests/ArtworkPlanTests.swift; both read
/// Fixtures/artwork-plan.json.</summary>
public class ArtworkPlanTests
{
    private static IEnumerable<JsonElement> Section(string name) => JsonDocument.Parse(T.Fixture("swift/artwork-plan")).RootElement.GetProperty(name).EnumerateArray();
    private static List<string> Texts(JsonElement of, string name) => [.. of.GetProperty(name).EnumerateArray().Select(e => e.GetString()!)];
    private static ArtworkFailure Failure(string name) => Enum.Parse<ArtworkFailure>(name, ignoreCase: true);

    [Fact]
    public void TheOtherSizesOfACover()
    {
        foreach (var test in Section("sizes"))
        {
            var given = test.TryGetProperty("given", out var list)
                ? list.EnumerateArray().Select(i => new ArtworkImage(new Uri(i.GetProperty("url").GetString()!), i.TryGetProperty("width", out var w) ? w.GetInt32() : null)).ToList() : null;
            var order = ArtworkSizes.Order(new Uri(test.GetProperty("asked").GetString()!), given);
            Assert.True(order.Select(u => u.OriginalString).SequenceEqual(Texts(test, "order")), $"{test.GetProperty("name")}: {string.Join(" ", order)}");
        }
    }

    [Fact]
    public void WhatAStatusMeans()
    {
        foreach (var test in Section("statuses"))
            Assert.Equal(Failure(test.GetProperty("failure").GetString()!), ArtworkPlan.FailureOf(test.GetProperty("status").GetInt32()));
    }

    [Fact]
    public void WhatIsAskedNext()
    {
        foreach (var test in Section("runs"))
        {
            var names = Texts(test, "addresses").ToDictionary(n => new Uri("https://img.example/" + n));
            var plan = new ArtworkPlan(names.Keys);
            string Now() => plan.Next is { } next ? $"{names[next]} {plan.Wait}" : "over";
            var asks = new List<string> { Now() };
            foreach (var answer in Texts(test, "answers"))
            {
                if (answer == "again") plan.StartOver();
                else plan.Failed(Failure(answer));
                asks.Add(Now());
            }
            Assert.True(asks.SequenceEqual(Texts(test, "asks")), $"{test.GetProperty("name")}: {string.Join(", ", asks)}");
        }
    }
}

public class ArtworkFilesTests
{
    private static readonly Uri Sd = new("https://i.ytimg.com/vi/abcdefghijk/sddefault.jpg"), Hq = new("https://i.ytimg.com/vi/abcdefghijk/hqdefault.jpg");
    private static readonly Uri Lone = new("https://img.example/lone.jpg");

    /// <summary>A server that says what it's told, and a clock that stands still until it's moved.</summary>
    private sealed class World
    {
        private readonly List<(TimeSpan At, TaskCompletionSource Done)> _waits = [];
        private TimeSpan _now;
        public List<Uri> Asked { get; } = [];
        public List<string> Log { get; } = [];
        public List<Uri> Came { get; } = [];
        public Func<Uri, ArtworkAnswer> Answer { get; set; } = _ => Down;
        /// <summary>While set, answers wait for it.</summary>
        public TaskCompletionSource? Hold { get; set; }
        public ArtworkFiles Files { get; }

        public static readonly ArtworkAnswer Down = new(null, ArtworkFailure.Passing, "ConnectionError");
        public static readonly ArtworkAnswer Fine = new([1, 2, 3]);

        public World()
        {
            Files = new(async url =>
            {
                Asked.Add(url);
                if (Hold is { } hold) await hold.Task;
                return Answer(url);
            }, Log.Add, wait =>
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waits.Add((_now + wait, done));
                return done.Task;
            }, () => _now);
            Files.Arrived += (url, _) => Came.Add(url);
        }

        public async Task Pass(double seconds)
        {
            await Settle();
            var end = _now + TimeSpan.FromSeconds(seconds);
            while (_waits.Where(w => w.At <= end).OrderBy(w => w.At).FirstOrDefault() is { Done: { } done } due)
            {
                _waits.Remove(due);
                _now = due.At;
                done.SetResult();
                await Settle();
            }
            _now = end;
        }

        /// <summary>Everything that can go on has.</summary>
        public static async Task Settle()
        {
            for (var i = 0; i < 200; i++) await Task.Yield();
        }
    }

    [Fact]
    public void AMissingSizeIsReplacedAtOnceAndNeverAskedForAgain() => T.OnMain(async () =>
    {
        var world = new World { Answer = u => u == Sd ? ArtworkAnswer.Status(404) : World.Fine };
        Assert.NotNull(await world.Files.GetAsync(Sd));
        Assert.Equal([Sd, Hq], world.Asked);
        Assert.NotNull(await world.Files.GetAsync(Sd));
        Assert.Equal([Sd, Hq, Hq], world.Asked);
        Assert.Equal(["cover: missing at i.ytimg.com (404)"], world.Log);
        Assert.Empty(world.Came); // who asked has it
    });

    [Fact]
    public void TwoSizesOfACoverAskOnceForWhatBothTurnTo() => T.OnMain(async () =>
    {
        var world = new World { Answer = _ => ArtworkAnswer.Status(404) };
        await Task.WhenAll(world.Files.GetAsync(Sd), world.Files.GetAsync(Hq));
        Assert.Equal(3, world.Asked.Count);
        Assert.Equal(3, world.Asked.Distinct().Count());
        world.Files.NetworkIsBack();
        await world.Pass(100);
        Assert.Null(await world.Files.GetAsync(Sd));
        Assert.Equal(3, world.Asked.Count); // none of them exists
    });

    [Fact]
    public void ADroppedRequestIsRepeatedOnceForAllItsViews() => T.OnMain(async () =>
    {
        var world = new World();
        var views = await Task.WhenAll(world.Files.GetAsync(Lone), world.Files.GetAsync(Lone), world.Files.GetAsync(Lone));
        Assert.All(views, Assert.Null);
        Assert.Single(world.Asked);
        Assert.Null(await world.Files.GetAsync(Lone)); // one more view while it waits: no request of its own
        Assert.Single(world.Asked);
        world.Answer = _ => World.Fine;
        await world.Pass(0.9);
        Assert.Empty(world.Came);
        await world.Pass(0.2);
        Assert.Equal([Lone], world.Came);
        Assert.Equal(2, world.Asked.Count);
        await world.Pass(100);
        Assert.Equal(2, world.Asked.Count);
        Assert.Single(world.Log);
    });

    [Fact]
    public void ItEndsAndBeginsAnewWithAViewLaterOrTheNetwork() => T.OnMain(async () =>
    {
        var world = new World();
        await world.Files.GetAsync(Lone);
        await world.Pass(1000);
        Assert.Equal(5, world.Asked.Count); // the first and four more, however long it takes
        Assert.Null(await world.Files.GetAsync(Lone));
        await world.Pass(0);
        Assert.Equal(6, world.Asked.Count); // long ago by now: a new view asks anew
        await world.Pass(45);
        var asked = world.Asked.Count;
        Assert.Null(await world.Files.GetAsync(Lone)); // just given up
        Assert.Equal(asked, world.Asked.Count);
        world.Answer = _ => World.Fine;
        world.Files.NetworkIsBack();
        await World.Settle();
        Assert.Equal([Lone], world.Came);
    });

    [Fact]
    public void TheNetworkEndsAWaitAndWhatWaitedDoesNotAskTwice() => T.OnMain(async () =>
    {
        var world = new World();
        await world.Files.GetAsync(Lone);
        await world.Pass(5); // asked at 0, 1 and 4; the next at 14
        Assert.Equal(3, world.Asked.Count);
        world.Files.NetworkIsBack();
        await World.Settle();
        Assert.Equal(4, world.Asked.Count);
        world.Answer = _ => World.Fine;
        await world.Pass(1);
        Assert.Equal([Lone], world.Came);
        await world.Pass(100);
        Assert.Equal(5, world.Asked.Count);
    });

    [Fact]
    public void TheNetworkComesBackDuringARequest() => T.OnMain(async () =>
    {
        var world = new World { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var first = world.Files.GetAsync(Lone);
        world.Files.NetworkIsBack();
        world.Hold.SetResult();
        Assert.Null(await first);
        await World.Settle();
        Assert.Equal(2, world.Asked.Count); // without the wait
    });

    /// <summary>As the apps do it: a view waits only from its answer on, so nobody seems to want its cover during the request.</summary>
    [Fact]
    public void TheNetworkComesBackDuringAViewsFirstRequest() => T.OnMain(async () =>
    {
        foreach (var comesAtOnce in new[] { true, false })
        {
            var waits = false;
            var world = new World { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            world.Files.Wanted = _ => waits;
            var answers = new Queue<ArtworkAnswer>(comesAtOnce ? [World.Down] : [World.Down, World.Down]);
            world.Answer = _ => answers.TryDequeue(out var bad) ? bad : World.Fine;
            var view = View();
            await World.Settle();
            world.Files.NetworkIsBack();
            world.Hold.SetResult();
            world.Hold = null;
            await World.Settle();
            Assert.Equal(comesAtOnce, await view);
            Assert.Equal(2, world.Asked.Count); // without the wait
            await world.Pass(2);
            Assert.Equal(comesAtOnce ? [] : [Lone], world.Came);

            async Task<bool> View() => !(waits = await world.Files.GetAsync(Lone) is null);
        }
    });

    [Fact]
    public void TheNetworkComesBackJustBeforeAViewSaysThatItWaits() => T.OnMain(async () =>
    {
        var waits = false;
        var world = new World();
        world.Files.Wanted = _ => waits;
        Assert.Null(await world.Files.GetAsync(Lone));
        world.Files.NetworkIsBack();
        waits = true;
        world.Answer = _ => World.Fine;
        await world.Pass(2);
        Assert.Equal([Lone], world.Came);
        Assert.Equal(2, world.Asked.Count);
    });

    [Fact]
    public void TheNetworkComesBackDuringATryThatANewViewJoined() => T.OnMain(async () =>
    {
        var waits = true;
        var world = new World();
        world.Files.Wanted = _ => waits;
        await world.Files.GetAsync(Lone);
        world.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await world.Pass(1);
        waits = false; // the first one is gone
        var joined = world.Files.GetAsync(Lone);
        world.Files.NetworkIsBack();
        world.Hold.SetResult();
        world.Hold = null;
        await World.Settle();
        Assert.Null(await joined);
        Assert.Equal(3, world.Asked.Count); // once more at once, before it was answered
        waits = true;
        world.Answer = _ => World.Fine;
        await world.Pass(2);
        Assert.Equal([Lone], world.Came);
    });

    [Fact]
    public void WhatNobodyLooksAtIsNotRepeated() => T.OnMain(async () =>
    {
        var wanted = true;
        var world = new World();
        world.Files.Wanted = _ => wanted;
        await world.Files.GetAsync(Lone);
        wanted = false;
        await world.Pass(100);
        world.Files.NetworkIsBack();
        await World.Settle();
        Assert.Single(world.Asked);
        wanted = true;
        world.Answer = _ => World.Fine;
        Assert.NotNull(await world.Files.GetAsync(Lone)); // scrolled back to: asked at once
    });

    [Fact]
    public void AListIsRepeatedAFewAtATime() => T.OnMain(async () =>
    {
        var world = new World();
        var list = Enumerable.Range(0, 40).Select(i => new Uri($"https://img.example/{i}.jpg")).ToList();
        foreach (var url in list) _ = world.Files.GetAsync(url);
        await World.Settle();
        Assert.Equal(40, world.Asked.Count);
        world.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Answer = _ => World.Fine;
        await world.Pass(1);
        Assert.Equal(40 + ArtworkFiles.AtOnce, world.Asked.Count);
        world.Hold.SetResult();
        world.Hold = null;
        await World.Settle();
        await World.Settle();
        Assert.Equal(80, world.Asked.Count);
        Assert.Equal(list.Count, world.Came.Distinct().Count());
    });

    [Fact]
    public void AnErrorInTheRequestIsAFailureLikeAnyOther() => T.OnMain(async () =>
    {
        var world = new World { Answer = _ => throw new InvalidOperationException("https://img.example/secret") };
        Assert.Null(await world.Files.GetAsync(Lone));
        Assert.Equal(["cover: passing at img.example (InvalidOperationException)"], world.Log);
    });
}
