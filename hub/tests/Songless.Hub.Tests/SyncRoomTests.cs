using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>The hub's part of playing in sync: who plays along, the cues, the moment.</summary>
public class SyncRoomTests
{
    private static List<Track> Queue(params string[] ids) => [.. ids.Select(id => Samples.Track(id, 200_000))];

    private static SyncStartData Start(bool playing = true, int delay = 0) => new() { Queue = Queue("a", "b", "c"), Index = 0, PositionMs = 5_000, IsPlaying = playing, DelayMs = delay };

    private static SyncState? Latest(FakeDevice device) => device.Peer.Drain().Where(m => m.Type == MessageTypes.SyncChanged).Select(m => m.Data<SyncChangedData>().Sync).LastOrDefault();

    private static void Ready(FakeDevice device, long rev, int delay = 0) =>
        device.Send(MessageTypes.SyncReport, new SyncReportData { Rev = rev, Status = SyncMemberStatus.Ready, DelayMs = delay });

    private static async Task<SyncState> Ask(FakeDevice device, string type, object data)
    {
        device.Send(type, data, "q");
        return (await device.ReplyAsync("q")).Data<SyncChangedData>().Sync!;
    }

    private static async Task<string?> Refusal(FakeDevice device, string type, object data)
    {
        device.Send(type, data, "q");
        return (await device.ReplyAsync("q")).DataAs<ErrorData>()?.Code;
    }

    [Fact]
    public async Task TheMomentComesOnceEverybodyIsReady()
    {
        using var h = new EngineHarness();
        var pc = await h.ConnectAsync("PC");
        var phone = await h.ConnectAsync("Phone");
        var other = await h.ConnectAsync("Other");
        Assert.Contains(HubFeatures.Sync, pc.Welcome!.Features);
        var begun = await Ask(pc, MessageTypes.SyncStart, Start());
        Assert.Equal(SyncPhases.Cueing, begun.Phase);
        Assert.Equal(pc.Id, begun.Lead);
        Assert.Null(begun.Queue);
        var joined = await Ask(phone, MessageTypes.SyncJoin, new SyncStartData { DelayMs = 200 });
        Assert.Equal(3, joined.Queue!.Count);
        // The others see who plays along, without the queue.
        var seen = Latest(other)!;
        Assert.Equal([pc.Id, phone.Id], seen.Members.Select(m => m.DeviceId));
        Assert.Null(seen.Queue);

        Ready(pc, joined.Rev);
        Assert.Equal(SyncPhases.Cueing, Latest(phone)!.Phase);
        h.Time.Advance(TimeSpan.FromSeconds(1));
        Ready(phone, joined.Rev, 200);
        var state = Latest(pc)!;
        Assert.Equal(SyncPhases.Playing, state.Phase);
        Assert.Equal(5_000, state.PositionMs);
        // The device with the late speaker has the time to start that much earlier.
        Assert.Equal(h.Time.NowMs + 600, state.At);
        Assert.Equal(state.At, Latest(phone)!.At);
        Assert.Equal(5_000 + 3_000, state.PositionAt(state.At!.Value + 3_000));
    }

    [Fact]
    public async Task ASlowDeviceIsWaitedForOnlyAWhileAndOneThatCannotNotAtAll()
    {
        using var h = new EngineHarness();
        var pc = await h.ConnectAsync("PC");
        var phone = await h.ConnectAsync("Phone");
        var tablet = await h.ConnectAsync("Tablet");
        var rev = (await Ask(pc, MessageTypes.SyncStart, Start())).Rev;
        await Ask(phone, MessageTypes.SyncJoin, new SyncStartData());
        await Ask(tablet, MessageTypes.SyncJoin, new SyncStartData());
        tablet.Send(MessageTypes.SyncReport, new SyncReportData { Rev = rev, Status = SyncMemberStatus.Cannot, Reason = SyncReasons.Service });
        Ready(pc, rev);
        h.Time.Advance(TimeSpan.FromSeconds(3));
        h.Engine.Sweep();
        Assert.Equal(SyncPhases.Cueing, Latest(pc)!.Phase);
        h.Time.Advance(TimeSpan.FromSeconds(4));
        h.Engine.Sweep();
        var state = Latest(pc)!;
        Assert.Equal(SyncPhases.Playing, state.Phase);
        Assert.Equal((SyncMemberStatus.Cannot, SyncReasons.Service), (state.Members[2].Status, state.Members[2].Reason));
        // The next song: it is asked again.
        pc.Send(MessageTypes.SyncSet, new SyncSetData { Index = 1 });
        Assert.All(Latest(pc)!.Members, m => Assert.Equal(SyncMemberStatus.Loading, m.Status));
    }

    [Fact]
    public async Task TheFirstDeviceAtTheEndTakesEverybodyOn()
    {
        using var h = new EngineHarness();
        var pc = await h.ConnectAsync("PC");
        var phone = await h.ConnectAsync("Phone");
        var rev = (await Ask(pc, MessageTypes.SyncStart, Start())).Rev;
        await Ask(phone, MessageTypes.SyncJoin, new SyncStartData());
        phone.Send(MessageTypes.SyncSet, new SyncSetData { BaseRev = rev, Index = 1, PositionMs = 0, IsPlaying = true });
        var next = Latest(pc)!;
        Assert.Equal((1, rev + 1, SyncPhases.Cueing), (next.Index, next.Rev, next.Phase));
        Assert.Equal(ErrorCodes.SyncStale, await Refusal(pc, MessageTypes.SyncSet, new SyncSetData { BaseRev = rev, Index = 1 }));
        // A pause counts whatever the rev; a report for the last song doesn't.
        Ready(pc, rev);
        pc.Send(MessageTypes.SyncSet, new SyncSetData { PositionMs = 100, IsPlaying = false });
        var paused = Latest(phone)!;
        Assert.Equal((SyncPhases.Paused, 100L, 1), (paused.Phase, paused.PositionMs, paused.Index));
        phone.Send(MessageTypes.SyncSet, new SyncSetData { IsPlaying = true });
        Assert.Equal((SyncPhases.Cueing, 100L), (Latest(pc)!.Phase, Latest(pc)?.PositionMs ?? 100L));
    }

    [Fact]
    public async Task ASongNobodyCanPlayIsSkipped()
    {
        using var h = new EngineHarness();
        var pc = await h.ConnectAsync("PC");
        var rev = (await Ask(pc, MessageTypes.SyncStart, Start())).Rev;
        pc.Send(MessageTypes.SyncReport, new SyncReportData { Rev = rev, Status = SyncMemberStatus.Cannot });
        Assert.Equal((1, SyncPhases.Cueing), (Latest(pc) is { } s ? (s.Index, s.Phase) : default));
        for (var i = 1; i < 3; i++) pc.Send(MessageTypes.SyncReport, new SyncReportData { Rev = rev + i, Status = SyncMemberStatus.Cannot });
        var state = Latest(pc)!;
        Assert.Equal((2, SyncPhases.Paused, SyncMemberStatus.Cannot), (state.Index, state.Phase, state.Members[0].Status));
    }

    [Fact]
    public async Task TheQueueAroundTheSongChangesWithoutACue()
    {
        using var h = new EngineHarness();
        var pc = await h.ConnectAsync("PC");
        var phone = await h.ConnectAsync("Phone");
        var begun = await Ask(pc, MessageTypes.SyncStart, Start());
        await Ask(phone, MessageTypes.SyncJoin, new SyncStartData());
        phone.Send(MessageTypes.SyncQueue, new SyncQueueData { BaseRev = begun.QueueRev, Queue = Queue("x", "a", "c"), Index = 1 });
        var state = Latest(pc)!;
        Assert.Equal((begun.Rev, 1), (state.Rev, state.Index));
        Assert.Equal(["x", "a", "c"], state.Queue!.Select(t => t.Id));
        // Who sent it isn't sent it back.
        Assert.Null(Latest(phone)!.Queue);
        Assert.Equal(ErrorCodes.SyncStale, await Refusal(pc, MessageTypes.SyncQueue, new SyncQueueData { BaseRev = begun.QueueRev, Queue = Queue("a"), Index = 0 }));
        Assert.Equal(ErrorCodes.SyncStale, await Refusal(pc, MessageTypes.SyncQueue, new SyncQueueData { BaseRev = state.QueueRev, Queue = Queue("b"), Index = 0 }));
        Assert.Equal(ErrorCodes.BadRequest, await Refusal(pc, MessageTypes.SyncSet, new SyncSetData { Index = 9 }));
        // The whole state again, with the queue.
        Assert.Equal(3, (await Ask(pc, MessageTypes.SyncJoin, new SyncStartData())).Queue!.Count);
    }

    [Fact]
    public async Task DevicesLeaveDropOffAndComeBack()
    {
        using var h = new EngineHarness();
        var pc = await h.ConnectAsync("PC");
        var (id, token) = h.Pair("Phone");
        var phone = await h.ConnectExistingAsync(id, token);
        await Ask(pc, MessageTypes.SyncStart, Start());
        Assert.Equal(ErrorCodes.SyncBusy, await Refusal(phone, MessageTypes.SyncStart, Start()));
        var rev = (await Ask(phone, MessageTypes.SyncJoin, new SyncStartData())).Rev;
        Ready(pc, rev);
        phone.Disconnect();
        // Nobody waits for a device that is gone.
        var state = Latest(pc)!;
        Assert.Equal((SyncPhases.Playing, SyncMemberStatus.Away), (state.Phase, state.Members[1].Status));
        phone = await h.ConnectExistingAsync(id, token);
        Assert.Equal(3, Latest(phone)!.Queue!.Count);
        Assert.Equal(SyncMemberStatus.Loading, Latest(pc)!.Members[1].Status);
        // The one who began goes: the other fills the queue up from now on.
        pc.Send(MessageTypes.SyncLeave);
        state = Latest(phone)!;
        Assert.Equal((id, 1), (state.Lead, state.Members.Count));
        Assert.Equal(ErrorCodes.NoSync, await Refusal(pc, MessageTypes.SyncSet, new SyncSetData { IsPlaying = false }));
        phone.Disconnect();
        h.Time.Advance(TimeSpan.FromMinutes(6));
        pc.Send(MessageTypes.Ping);
        h.Engine.Sweep();
        Assert.Equal(ErrorCodes.NoSync, await Refusal(pc, MessageTypes.SyncJoin, new SyncStartData()));
    }

    [Fact]
    public async Task TheLastOneOutEndsIt()
    {
        using var h = new EngineHarness();
        var pc = await h.ConnectAsync("PC");
        var other = await h.ConnectAsync("Other");
        await Ask(pc, MessageTypes.SyncStart, Start());
        other.Peer.Drain();
        pc.Send(MessageTypes.SyncLeave);
        var last = other.Peer.Drain().Last(m => m.Type == MessageTypes.SyncChanged);
        Assert.Null(last.Data<SyncChangedData>().Sync);
    }

    [Fact]
    public async Task ASongThatIsLongOverIsFollowedByTheNext()
    {
        using var h = new EngineHarness();
        var pc = await h.ConnectAsync("PC");
        var rev = (await Ask(pc, MessageTypes.SyncStart, Start())).Rev;
        Ready(pc, rev);
        for (var i = 0; i < 7; i++)
        {
            h.Time.Advance(TimeSpan.FromSeconds(30));
            pc.Send(MessageTypes.Ping);
            h.Engine.Sweep();
        }
        Assert.Equal((1, SyncPhases.Cueing), (Latest(pc) is { } s ? (s.Index, s.Phase) : default));
    }

    [Fact]
    public async Task OnlyDevicesThatCanAreAskedToPlayAlong()
    {
        using var h = new EngineHarness();
        var pc = await h.ConnectAsync("PC");
        var old = await h.ConnectAsync("Old");
        var phone = await h.ConnectAsync("Phone", DeviceKinds.IPhone, CommandKinds.SyncJoin);
        pc.Send(MessageTypes.CommandSend, new CommandSendData { Target = old.Id, Command = new HubCommand { Kind = CommandKinds.SyncJoin } }, "1");
        Assert.Equal(CommandFailureReasons.Unsupported, (await pc.ReplyAsync("1")).Data<ErrorData>().Reason);
        pc.Send(MessageTypes.CommandSend, new CommandSendData { Target = phone.Id, Command = new HubCommand { Kind = CommandKinds.SyncJoin } }, "2");
        Assert.Equal(CommandKinds.SyncJoin, (await phone.NextAsync(MessageTypes.Command)).Data<CommandData>().Command.Kind);
    }
}
