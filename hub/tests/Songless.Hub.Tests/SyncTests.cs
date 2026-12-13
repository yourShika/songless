using System.Text.Json.Nodes;
using Songless.Hub.Client.Sync;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>Devices that play in sync, with clocks, delays and losses of their own.</summary>
public class SyncTests
{
    private static List<Track> Songs(int count) => [.. Enumerable.Range(0, count).Select(i => Samples.Track("s" + i, 60_000))];

    /// <summary>The most the devices are apart while the group plays, looked at 20 times a second.</summary>
    private static double Worst(SyncWorld world, double ms)
    {
        var worst = 0.0;
        for (var t = 0.0; t < ms; t += 50)
        {
            world.Run(50);
            worst = Math.Max(worst, world.Spread());
        }
        return worst;
    }

    private static (SyncWorld World, SyncDevice Pc, SyncDevice Phone) Two(double startsLate = 0)
    {
        var world = new SyncWorld();
        var pc = new SyncDevice(world, "pc") { Drift = 80e-6, StartsLate = startsLate };
        var phone = new SyncDevice(world, "phone") { Drift = -120e-6, Latency = 25, Jitter = 20, LoadsIn = 1_500 };
        world.Run(2_000);
        pc.Start(Songs(4));
        world.Run(200);
        phone.Join();
        return (world, pc, phone);
    }

    [Fact]
    public void TheSharedCases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "sync.json");
        var cases = JsonNode.Parse(File.ReadAllText(path))!;
        foreach (var c in cases["clock"]!.AsArray())
        {
            var clock = new SyncClock();
            foreach (var p in c!["pings"]!.AsArray()) clock.Add((double)p![0]!, (double)p[1]!, (double)p[2]!);
            Assert.Equal((double)c["offset"]!, clock.OffsetMs, 3);
        }
        foreach (var c in cases["correct"]!.AsArray())
        {
            var limits = new SyncLimits((double?)c!["tolerance"] ?? 40, (double?)c["jumpAbove"] ?? 800, (bool?)c["bends"] ?? true);
            var answer = SyncCorrector.Decide((double)c["drift"]!, (double?)c["rate"] ?? 1, limits);
            Assert.Equal((string)c["does"]!, char.ToLowerInvariant(answer.Kind.ToString()[0]) + answer.Kind.ToString()[1..]);
            if (c["to"] is { } to) Assert.Equal((double)to, answer.Rate, 6);
        }
    }

    [Fact]
    public void TwoDevicesPlayTogetherThroughTheirQueue()
    {
        var (world, pc, phone) = Two();
        world.Run(8_000);
        Assert.Equal(("s0", "s0"), (pc.Song, phone.Song));
        Assert.True(phone.Heard > 2_000);
        Assert.InRange(Worst(world, 40_000), 0, 45);
        // Over the ends of the songs: the first one at the end takes the other along, and each is loaded once.
        world.Run(25_000);
        Assert.Equal(("s1", "s1"), (pc.Song, phone.Song));
        Assert.InRange(Worst(world, 30_000), 0, 45);
        Assert.DoesNotContain("load s1", pc.Log);
        // The queue's end: both stop, back at its start.
        world.Run(220_000);
        Assert.Null(pc.Heard);
        Assert.Null(phone.Heard);
        Assert.Equal((0, SyncPhases.Paused), (pc.Follower.Room!.Index, pc.Follower.Room.Phase));
        Assert.True(phone.Follower.IsActive);
    }

    [Fact]
    public void ALateStartIsCaughtUpGently()
    {
        var (world, pc, _) = Two(startsLate: 150);
        world.Run(6_000);
        Assert.InRange(world.Spread(), 30, 170);
        world.Run(18_000);
        Assert.InRange(Worst(world, 10_000), 0, 45);
        Assert.Contains(pc.Log, l => l.StartsWith("bend", StringComparison.Ordinal));
        Assert.DoesNotContain("load s0", pc.Log);
    }

    [Fact]
    public void APlayerThatCannotBendHops()
    {
        var world = new SyncWorld();
        var pc = new SyncDevice(world, "pc", new SyncLimits(Bends: false)) { StartsLate = 120 };
        var phone = new SyncDevice(world, "phone");
        world.Run(1_000);
        pc.Start(Songs(2));
        phone.Join();
        world.Run(8_000);
        Assert.InRange(Worst(world, 10_000), 0, 45);
        Assert.Equal(1, pc.Log.Count(l => l.StartsWith("nudge", StringComparison.Ordinal)));
        Assert.DoesNotContain(pc.Log, l => l.StartsWith("bend", StringComparison.Ordinal));
    }

    [Fact]
    public void TheDelayOfASpeakerIsMadeUpFor()
    {
        var world = new SyncWorld();
        var pc = new SyncDevice(world, "pc");
        var phone = new SyncDevice(world, "phone") { Speaker = 250 };
        world.Run(1_000);
        pc.Start(Songs(2));
        phone.Join(delay: 250);
        world.Run(6_000);
        Assert.True(phone.Heard > 1_000);
        Assert.InRange(Worst(world, 10_000), 0, 45);
        // Set by ear while it plays.
        phone.Follower.SetDelay(150);
        world.Run(12_000);
        Assert.InRange(world.Spread(), 60, 145);
    }

    [Fact]
    public void PausePlaySeekAndNextFromAnyDevice()
    {
        var (world, pc, phone) = Two();
        world.Run(10_000);
        phone.Pause();
        world.Run(500);
        Assert.Null(pc.Heard);
        Assert.Equal(SyncPhases.Paused, pc.Follower.Room!.Phase);
        world.Run(60_000);
        pc.Follower.LocalResumed();
        world.Run(1_500);
        var at = pc.Heard!.Value;
        Assert.InRange(at, 8_000, 13_000);
        Assert.InRange(Worst(world, 5_000), 0, 45);
        pc.Seek(40_000);
        world.Run(3_000);
        Assert.InRange(phone.Heard!.Value, 41_000, 43_000);
        phone.Pick(3);
        world.Run(5_000);
        Assert.Equal(("s3", "s3"), (pc.Song, phone.Song));
        Assert.InRange(Worst(world, 5_000), 0, 45);
        // Both pick at the same time: they end up with the same one.
        pc.Pick(1);
        phone.Pick(2);
        world.Run(8_000);
        Assert.Equal(pc.Song, phone.Song);
        Assert.InRange(Worst(world, 5_000), 0, 45);
    }

    /// <summary>A song that began at its start is asked for at its start again: the others have to go back there too.</summary>
    [Fact]
    public void BackToTheStartFromAnyDevice()
    {
        var (world, pc, phone) = Two();
        world.Run(20_000);
        foreach (var device in new[] { pc, phone })
        {
            device.Seek(0);
            Assert.InRange(Worst(world, 2_500), 0, 45);
            Assert.InRange(pc.Heard!.Value, 500, 2_500);
            Assert.InRange(phone.Heard!.Value, 500, 2_500);
            Assert.InRange(Worst(world, 15_000), 0, 45);
        }
        // The same place twice in a row.
        pc.Seek(30_000);
        world.Run(5_000);
        phone.Seek(30_000);
        Assert.InRange(Worst(world, 2_500), 0, 45);
        Assert.InRange(pc.Heard!.Value, 30_500, 32_500);
    }

    [Theory]
    [InlineData("one")]
    [InlineData("all")]
    [InlineData("off")]
    public void AQueueOfOneSongAgain(string repeat)
    {
        var world = new SyncWorld();
        var pc = new SyncDevice(world, "pc");
        var phone = new SyncDevice(world, "phone") { Latency = 25, Jitter = 20 };
        world.Run(1_000);
        pc.Start(Songs(1));
        phone.Join();
        world.Run(5_000);
        pc.Repeat = repeat;
        pc.Follower.LocalQueue(pc.Queue, 0, repeat);
        world.Run(60_000);
        if (repeat == "off")
        {
            Assert.Null(pc.Heard);
            Assert.Null(phone.Heard);
            Assert.Equal(SyncPhases.Paused, phone.Follower.Room!.Phase);
            phone.Follower.LocalResumed();
            world.Run(6_000);
        }
        Assert.InRange(pc.Heard!.Value, 2_000, 8_000);
        Assert.InRange(phone.Heard!.Value, 2_000, 8_000);
        Assert.InRange(Worst(world, 10_000), 0, 45);
        Assert.Equal(["load s0"], phone.Log.Where(l => l.StartsWith("load", StringComparison.Ordinal)));
    }

    /// <summary>The router starts anew, or the hub's: all devices are gone for the hub, and play on.</summary>
    [Fact]
    public void WhenEverybodyLosesTheHubTheMusicGoesOn()
    {
        var (world, pc, phone) = Two();
        world.Run(10_000);
        pc.DropOff();
        phone.DropOff();
        Assert.InRange(Worst(world, 30_000), 0, 45);
        var before = pc.Heard!.Value;
        pc.ComeBack();
        world.Run(2_000);
        phone.ComeBack();
        Assert.InRange(Worst(world, 5_000), 0, 45);
        Assert.Equal((SyncPhases.Playing, SyncMemberStatus.Ready, SyncMemberStatus.Ready),
            (pc.Follower.Room!.Phase, pc.Follower.Room.Members[0].Status, pc.Follower.Room.Members[1].Status));
        Assert.InRange(pc.Heard!.Value - before, 6_900, 7_100);
        Assert.Empty(pc.Log);
        // While a song is being made ready: it is waited for anew, not taken for one that can't play.
        pc.Pick(1);
        world.Run(60);
        pc.DropOff();
        phone.DropOff();
        world.Run(60_000);
        pc.ComeBack();
        phone.ComeBack();
        world.Run(8_000);
        Assert.Equal(("s1", "s1"), (pc.Song, phone.Song));
        Assert.InRange(Worst(world, 5_000), 0, 45);
        // Over the end of the song: it goes on with the next one.
        pc.DropOff();
        phone.DropOff();
        world.Run(60_000);
        pc.ComeBack();
        phone.ComeBack();
        world.Run(8_000);
        Assert.Equal(("s2", "s2"), (pc.Song, phone.Song));
        Assert.NotNull(pc.Heard);
        Assert.InRange(Worst(world, 5_000), 0, 45);
        // For good: the group is over after a while.
        pc.DropOff();
        phone.DropOff();
        world.Run(6 * 60_000);
        Assert.False(world.Room.IsOpen);
    }

    [Fact]
    public void APrivateSessionOfOneHoldsForAll()
    {
        var (world, pc, phone) = Two();
        world.Run(5_000);
        Assert.False(pc.Follower.IsPrivate);
        phone.Follower.SetPrivate(true);
        Assert.True(phone.Follower.IsPrivate);
        world.Run(500);
        Assert.True(pc.Follower.IsPrivate);
        Assert.False(pc.Follower.IsPrivateHere);
        phone.Follower.SetPrivate(false);
        world.Run(500);
        Assert.False(pc.Follower.IsPrivate);
        phone.Follower.SetPrivate(true);
        world.Run(500);
        phone.Follower.Leave();
        world.Run(500);
        Assert.False(pc.Follower.IsPrivate);
        Assert.False(phone.Follower.IsPrivate);
        Assert.InRange(pc.Heard!.Value, 4_000, 8_000);
    }

    [Fact]
    public void ADeviceThatCannotPlayASongWaitsForTheNext()
    {
        var (world, pc, phone) = Two();
        phone.CannotPlay.Add("s1");
        world.Run(10_000);
        pc.Pick(1);
        world.Run(6_000);
        Assert.NotNull(pc.Heard);
        Assert.Null(phone.Heard);
        Assert.Equal(SyncMemberStatus.Cannot, pc.Follower.Room!.Members.Single(m => m.DeviceId == "phone").Status);
        pc.Pick(2);
        world.Run(6_000);
        Assert.NotNull(phone.Heard);
        Assert.InRange(Worst(world, 5_000), 0, 45);
    }

    [Fact]
    public void LateComersComeInWhereTheOthersAre()
    {
        var world = new SyncWorld();
        var pc = new SyncDevice(world, "pc");
        world.Run(1_000);
        pc.Start(Songs(2));
        world.Run(20_000);
        var before = pc.Heard!.Value;
        // Slow to load and slow to cue: it aims further ahead until it fits.
        var phone = new SyncDevice(world, "phone") { LoadsIn = 4_000 };
        world.Run(1_000);
        phone.Join();
        world.Run(15_000);
        Assert.InRange(Worst(world, 5_000), 0, 45);
        // The one who played never stopped for it.
        Assert.InRange(pc.Heard!.Value - before, 20_900, 21_100);
    }

    [Fact]
    public void ADroppedConnectionAndAStalledSongAreOvercome()
    {
        var (world, pc, phone) = Two();
        world.Run(10_000);
        phone.DropOff();
        // It knows the timeline and plays on.
        Assert.InRange(Worst(world, 8_000), 0, 45);
        pc.Pick(2);
        world.Run(4_000);
        Assert.Equal("s0", phone.Song);
        phone.ComeBack();
        world.Run(8_000);
        Assert.Equal("s2", phone.Song);
        Assert.InRange(Worst(world, 5_000), 0, 45);
        // Interrupted there only: the others don't notice, and it comes back in.
        phone.Interrupted();
        world.Run(3_000);
        Assert.NotNull(pc.Heard);
        phone.Follower.LocalResumed();
        world.Run(4_000);
        Assert.InRange(Worst(world, 3_000), 0, 45);
    }

    [Fact]
    public void TheHubsClockMayBeSetAnew()
    {
        var (world, _, _) = Two();
        world.Run(10_000);
        // Set between two songs' moments the timeline moves with it: the devices find back together.
        world.StepHubClock(2_000);
        world.Run(25_000);
        Assert.InRange(Worst(world, 5_000), 0, 45);
    }

    [Fact]
    public void LeavingPausesOnlyTheOneWhoLeaves()
    {
        var (world, pc, phone) = Two();
        world.Run(10_000);
        pc.Follower.Leave();
        world.Run(1_000);
        Assert.True(pc.LeftPaused);
        Assert.Null(pc.Heard);
        Assert.NotNull(phone.Heard);
        Assert.True(phone.Follower.IsLead);
        // The last one plays on alone.
        phone.Follower.Leave();
        world.Run(1_000);
        Assert.False(phone.LeftPaused);
        Assert.NotNull(phone.Heard);
        Assert.False(world.Room.IsOpen);
    }

    /// <summary>Three devices, and somebody does something every few seconds. Left alone for a while, they play the same
    /// song at the same place again, whatever happened.</summary>
    [Fact]
    public void WhateverHappensTheyFindBackTogether()
    {
        for (var seed = 1; seed <= 60; seed++)
        {
            var world = new SyncWorld(seed);
            var devices = new[]
            {
                new SyncDevice(world, "pc") { Drift = 100e-6, StartsLate = 70 },
                new SyncDevice(world, "phone") { Drift = -100e-6, Latency = 60, Jitter = 40, LoadsIn = 2_500 },
                new SyncDevice(world, "tablet") { Latency = 3, LoadsIn = 5_000, StartsLate = 20 },
            };
            world.Run(1_500);
            devices[0].Start(Songs(12));
            world.Run(300);
            devices[1].Join();
            devices[2].Join();
            for (var i = 0; i < 25; i++)
            {
                world.Run(world.Random.Next(50, 9_000));
                var device = devices[world.Random.Next(3)];
                switch (world.Random.Next(8))
                {
                    case 0: device.Pause(); break;
                    case 1: device.Follower.LocalResumed(); break;
                    case 2: device.Seek(world.Random.Next(3) == 0 ? 0 : world.Random.Next(0, 55_000)); break;
                    case 3: device.Pick(world.Random.Next(device.Queue.Count)); break;
                    case 4 when device.Online: device.DropOff(); break;
                    case 4 or 5: if (!device.Online) device.ComeBack(); break;
                    case 6: device.Interrupted(); break;
                    case 7: device.Follower.LocalQueue([.. device.Queue, Samples.Track("more" + i, 60_000)], device.Index, "off"); break;
                }
            }
            foreach (var device in devices.Where(d => !d.Online)) device.ComeBack();
            world.Run(5_000);
            devices[0].Pick(0);
            world.Run(25_000);
            Assert.All(devices, d => Assert.True(d.Heard > 10_000, $"seed {seed}: {d.Id} is silent at {d.Song}"));
            Assert.True(devices.All(d => d.Song == devices[0].Song && d.Queue.Count == devices[0].Queue.Count), $"seed {seed}");
            var worst = Worst(world, 5_000);
            Assert.True(worst < 60, $"seed {seed}: {worst} ms apart");
        }
    }

    [Fact]
    public void TheQueueStaysTheSame()
    {
        var (world, pc, phone) = Two();
        world.Run(10_000);
        List<Track> more = [.. pc.Queue, Samples.Track("new", 60_000)];
        phone.Follower.LocalQueue(more, 0, "off");
        world.Run(1_000);
        Assert.Equal("new", pc.Queue[^1].Id);
        Assert.InRange(world.Spread(), 0, 45);
        // Two at once: the hub's first one holds for both.
        pc.Follower.LocalQueue([.. pc.Queue, Samples.Track("pc")], 0, "off");
        phone.Follower.LocalQueue([.. pc.Queue, Samples.Track("phone")], 0, "off");
        world.Run(2_000);
        Assert.Equal(pc.Queue.Select(t => t.Id), phone.Queue.Select(t => t.Id));
        Assert.Equal(6, pc.Queue.Count);
    }

    /// <summary>Takes down what it is asked for.</summary>
    private sealed class Asked : ISyncPlayer, ISyncLink
    {
        public List<string> Log { get; } = [];
        public double? PositionMs => null;
        public void Load(IReadOnlyList<Track> queue, int index, double positionMs, bool plays, string repeat) => Log.Add("load");
        public void SetQueue(IReadOnlyList<Track> queue, int index, string repeat) { }
        public void Cue(double positionMs, bool plays) => Log.Add(plays ? "cue" : "cue paused");
        public void StartAt(double positionMs, double inMs) => Log.Add(FormattableString.Invariant($"start {positionMs}"));
        public void Bend(double rate) { }
        public void Nudge(double ms) { }
        public void Left(bool pause) { }
        public void Set(SyncSetData data) { }
        public void SetQueue(SyncQueueData data) { }
        public void Report(SyncReportData data) { }
        public void Leave() { }
    }

    /// <summary>Paused here just before the agreed moment, and the hub didn't take it: the song isn't in place any more.</summary>
    [Fact]
    public void ARefusedPauseDoesNotStartTheSongAtNoPlace()
    {
        var asked = new Asked();
        var follower = new SyncFollower("pc", asked, asked, new SyncClock(), () => 0, new SyncLimits());
        var room = new SyncState
        {
            Id = "g", Seq = 1, Rev = 1, Phase = SyncPhases.Cueing, QueueRev = 1, Queue = Songs(1), Lead = "pc", Members = [new SyncMember { DeviceId = "pc" }],
        };
        follower.Begin(room, 0);
        follower.Loaded();
        follower.LocalPaused();
        follower.Refused(room with { Seq = 2, Phase = SyncPhases.Playing, At = 400 });
        Assert.Equal(["load", "cue"], asked.Log);
        follower.Loaded();
        Assert.Equal("start 300", asked.Log[^1]);
    }

    /// <summary>The group pauses right where this device is cued to play: its player no longer waits for the others.</summary>
    [Fact]
    public void APauseWhereItIsCuedIsCuedAgain()
    {
        var asked = new Asked();
        var follower = new SyncFollower("pc", asked, asked, new SyncClock(), () => 0, new SyncLimits());
        var room = new SyncState
        {
            Id = "g", Seq = 1, Rev = 1, Phase = SyncPhases.Cueing, QueueRev = 1, Queue = Songs(1), Lead = "pc", Members = [new SyncMember { DeviceId = "pc" }],
        };
        follower.Begin(room, 0);
        follower.Loaded();
        follower.Apply(room with { Seq = 2, Rev = 2, Phase = SyncPhases.Paused });
        Assert.Equal(["load", "cue paused"], asked.Log);
        follower.Loaded();
        // It stands there, paused: the same place again needs nothing.
        follower.Apply(room with { Seq = 3, Rev = 3, Phase = SyncPhases.Paused });
        Assert.Equal(["load", "cue paused"], asked.Log);
    }
}
