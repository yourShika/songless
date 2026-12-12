using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>State fan-out, the active device, command routing and transfer.</summary>
public class PlaybackTests
{
    [Fact]
    public async Task Published_state_fans_out_to_the_others_stamped_with_hub_time()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        var laptop = await hub.ConnectAsync("Laptop", DeviceKinds.Pc);
        phone.Peer.Drain();

        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() with { PositionAt = hub.Time.NowMs - 60_000 } }, "s");
        Assert.Equal(MessageTypes.Ok, (await phone.ReplyAsync("s")).Type);
        foreach (var other in new[] { pc, laptop })
        {
            var changed = (await other.NextAsync(MessageTypes.StateChanged)).Data<StateChangedData>();
            Assert.Equal(phone.Id, changed.DeviceId);
            Assert.Equal(hub.Time.NowMs - 10_000, changed.State!.PositionAt); // clamped to the last 10 s
            Assert.Equal(hub.Time.NowMs, changed.State.UpdatedAt);
            Assert.Equal(3, changed.State.Queue!.Tracks.Count);
            Assert.Equal(phone.Id, (await other.NextAsync(MessageTypes.ActiveChanged)).Data<ActiveChangedData>().DeviceId);
        }
        Assert.DoesNotContain(phone.Peer.Drain(), m => m.Type == MessageTypes.StateChanged); // not echoed

        // Pausing keeps the device active; another device starting to play takes over.
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(playing: false) });
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });
        Assert.Equal(pc.Id, hub.Engine.ActiveDeviceId);

        pc.Send(MessageTypes.StateClear, id: "c");
        await pc.ReplyAsync("c");
        Assert.Null(hub.Engine.ActiveDeviceId);
        Assert.Contains(laptop.Peer.Drain(), m => m.Type == MessageTypes.StateChanged && m.Data<StateChangedData>() is { State: null } d && d.DeviceId == pc.Id);
    }

    [Theory]
    [InlineData("""{"positionMs":-1,"isPlaying":true}""")]
    [InlineData("""{"positionMs":0,"isPlaying":true,"volume":1.5}""")]
    [InlineData("""{"positionMs":0,"isPlaying":true,"repeat":"sometimes"}""")]
    [InlineData("""{"positionMs":0,"isPlaying":true,"track":{"id":"","provider":"spotify","title":"x"}}""")]
    [InlineData("""{"positionMs":0,"isPlaying":true,"track":{"id":"a","provider":"spotify","title":"x","artworkUrl":"javascript:alert(1)"}}""")]
    [InlineData("""{"positionMs":0,"isPlaying":true,"queue":{"tracks":[],"index":3}}""")]
    public async Task Bad_states_are_refused(string state)
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        phone.SendRaw($$$"""{"type":"state.publish","id":"s","data":{"state":{{{state}}}}}""");
        var reply = await phone.ReplyAsync("s");
        Assert.Equal(ErrorCodes.BadRequest, reply.Data<ErrorData>().Code);
        Assert.Null(phone.Peer.CloseCode);
    }

    [Fact]
    public async Task Commands_are_routed_to_the_target_and_its_result_comes_back()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);

        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = pc.Id, Command = new HubCommand { Kind = CommandKinds.SetVolume, Volume = 0.3 } }, "c1");
        var command = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(phone.Id, command.From);
        Assert.Equal(CommandKinds.SetVolume, command.Command.Kind);
        Assert.Equal(0.3, command.Command.Volume);
        Assert.Equal(hub.Time.NowMs + 20_000, command.ExpiresAt);
        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = command.CommandId, Ok = true });
        var reply = await phone.ReplyAsync("c1");
        Assert.Equal(MessageTypes.Ok, reply.Type);
        Assert.Equal(command.CommandId, reply.Data<CommandAckData>().CommandId);

        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = pc.Id, Command = new HubCommand { Kind = CommandKinds.PlayTrack, Track = Samples.Track() } }, "c2");
        command = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = command.CommandId, Ok = false, Reason = CommandFailureReasons.ProviderUnavailable, Message = "Spotify isn't signed in on PC" });
        var failed = (await phone.ReplyAsync("c2")).Data<ErrorData>();
        Assert.Equal(ErrorCodes.CommandFailed, failed.Code);
        Assert.Equal(CommandFailureReasons.ProviderUnavailable, failed.Reason);
        Assert.Equal("Spotify isn't signed in on PC", failed.Message);
    }

    [Fact]
    public async Task Commands_to_missing_offline_or_self_targets_fail_fast()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var (laptopId, _) = hub.Pair("Laptop", DeviceKinds.Pc);
        var pause = new HubCommand { Kind = CommandKinds.Pause };

        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = laptopId, Command = pause }, "1");
        Assert.Equal(ErrorCodes.TargetOffline, (await phone.ReplyAsync("1")).Data<ErrorData>().Code);
        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = "missing", Command = pause }, "2");
        Assert.Equal(ErrorCodes.NotFound, (await phone.ReplyAsync("2")).Data<ErrorData>().Code);
        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = phone.Id, Command = pause }, "3");
        Assert.Equal(ErrorCodes.TargetIsSelf, (await phone.ReplyAsync("3")).Data<ErrorData>().Code);
        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = laptopId, Command = new HubCommand { Kind = "explode" } }, "4");
        Assert.Equal(ErrorCodes.BadRequest, (await phone.ReplyAsync("4")).Data<ErrorData>().Code);
        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = laptopId, Command = new HubCommand { Kind = CommandKinds.Seek } }, "5");
        Assert.Equal(ErrorCodes.BadRequest, (await phone.ReplyAsync("5")).Data<ErrorData>().Code);
    }

    [Fact]
    public async Task Unanswered_commands_time_out_and_commands_to_a_vanishing_target_fail()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = pc.Id, Command = new HubCommand { Kind = CommandKinds.Next } }, "t");
        await pc.NextAsync(MessageTypes.Command);
        hub.Time.Advance(TimeSpan.FromSeconds(21));
        phone.Send(MessageTypes.Ping);
        pc.Send(MessageTypes.Ping);
        hub.Engine.Sweep();
        Assert.Equal(ErrorCodes.Timeout, (await phone.ReplyAsync("t")).Data<ErrorData>().Code);

        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = pc.Id, Command = new HubCommand { Kind = CommandKinds.Next } }, "o");
        await pc.NextAsync(MessageTypes.Command);
        pc.Disconnect();
        Assert.Equal(ErrorCodes.TargetOffline, (await phone.ReplyAsync("o")).Data<ErrorData>().Code);
    }

    [Fact]
    public async Task A_retried_command_id_runs_once()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        var send = new CommandSendData { Target = pc.Id, CommandId = "tap-1", Command = new HubCommand { Kind = CommandKinds.Pause } };
        phone.Send(MessageTypes.CommandSend, send, "a");
        phone.Send(MessageTypes.CommandSend, send, "b");
        var command = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = command.CommandId, Ok = true });
        var replies = await phone.RepliesAsync(["a", "b"]); // replies may come in either order
        Assert.All(replies.Values, reply => Assert.Equal(MessageTypes.Ok, reply.Type));
        Assert.DoesNotContain(pc.Peer.Drain(), m => m.Type == MessageTypes.Command);
    }

    [Fact]
    public async Task Transfer_starts_the_target_at_the_live_position_then_pauses_the_source()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(position: 30_000) });
        hub.Time.Advance(TimeSpan.FromSeconds(5));

        // The PC pulls ("play here").
        pc.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "x");
        var start = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(CommandKinds.PlayTrack, start.Command.Kind);
        Assert.Equal("dQw4w9WgXcQ", start.Command.Track!.Id);
        Assert.Equal(35_000, start.Command.PositionMs);
        Assert.Equal(hub.Time.NowMs, start.Command.PositionAt);
        Assert.True(start.Command.Play);
        Assert.Equal(1, start.Command.Index);
        Assert.Equal(["a", "dQw4w9WgXcQ", "c"], start.Command.Queue!.Select(t => t.Id));
        Assert.NotNull(start.Command.TransferId);
        Assert.DoesNotContain(phone.Peer.Drain(), m => m.Type == MessageTypes.Command); // the source keeps playing until the target is up

        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = start.CommandId, Ok = true });
        var pause = (await phone.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(CommandKinds.Pause, pause.Command.Kind);
        Assert.Equal(start.Command.TransferId, pause.Command.TransferId);
        Assert.Equal(pc.Id, hub.Engine.ActiveDeviceId);
        phone.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = pause.CommandId, Ok = true });

        var result = (await pc.ReplyAsync("x")).Data<TransferResultData>();
        Assert.Equal(phone.Id, result.From);
        Assert.Equal(pc.Id, result.To);
        Assert.Equal(35_000, result.PositionMs);
        Assert.True(result.SourcePaused);
    }

    [Fact]
    public async Task A_transfer_tells_the_songs_tempo()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(position: 30_000) with { Rate = 2 } });
        hub.Time.Advance(TimeSpan.FromSeconds(5));

        pc.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "x");
        var start = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>().Command;
        Assert.Equal(40_000, start.PositionMs);
        // The song moves on at that tempo while the PC loads it.
        Assert.Equal(2, start.Rate);
        Assert.Equal(8_000, PlaybackState.Moved(4_000, start.Rate));
        Assert.Equal(4_000, PlaybackState.Moved(4_000, null));
        Assert.Equal(0, PlaybackState.Moved(-4_000, 2));
        Assert.Throws<HubRequestException>(() => Validation.Command(new HubCommand { Kind = CommandKinds.PlayTrack, Track = Samples.Track(), Rate = 9 }));
        Assert.Equal(0.5, Validation.Command(new HubCommand { Kind = CommandKinds.PlayTrack, Track = Samples.Track(), Rate = 0.5 }).Rate);
    }

    [Fact]
    public async Task A_failed_transfer_leaves_the_source_playing()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });

        phone.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "push");
        var start = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(phone.Id, start.From);
        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = start.CommandId, Ok = false, Reason = CommandFailureReasons.PlaybackFailed });
        var error = (await phone.ReplyAsync("push")).Data<ErrorData>();
        Assert.Equal(ErrorCodes.CommandFailed, error.Code);
        Assert.Equal(CommandFailureReasons.PlaybackFailed, error.Reason);
        Assert.DoesNotContain(phone.Peer.Drain(), m => m.Type == MessageTypes.Command);
        Assert.Equal(phone.Id, hub.Engine.ActiveDeviceId);
    }

    [Fact]
    public async Task Transfer_checks_its_devices()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        var (laptopId, _) = hub.Pair("Laptop", DeviceKinds.Pc);

        pc.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "1");
        Assert.Equal(ErrorCodes.NothingPlaying, (await pc.ReplyAsync("1")).Data<ErrorData>().Code);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });
        pc.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = laptopId }, "2");
        Assert.Equal(ErrorCodes.TargetOffline, (await pc.ReplyAsync("2")).Data<ErrorData>().Code);
        pc.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = phone.Id }, "3");
        Assert.Equal(ErrorCodes.TargetIsSelf, (await pc.ReplyAsync("3")).Data<ErrorData>().Code);
        pc.Send(MessageTypes.Transfer, new TransferData { From = "ghost", To = pc.Id }, "4");
        Assert.Equal(ErrorCodes.NotFound, (await pc.ReplyAsync("4")).Data<ErrorData>().Code);
    }

    [Fact]
    public async Task Transfer_from_an_offline_device_continues_where_it_stopped()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(position: 50_000) });
        hub.Time.Advance(TimeSpan.FromSeconds(3));
        phone.Disconnect(); // frozen at 53 s
        hub.Time.Advance(TimeSpan.FromMinutes(10));

        pc.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "x");
        var start = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(53_000, start.Command.PositionMs);
        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = start.CommandId, Ok = true });
        var result = (await pc.ReplyAsync("x")).Data<TransferResultData>();
        Assert.True(result.SourcePaused);
        Assert.Equal(pc.Id, hub.Engine.ActiveDeviceId);
    }

    [Fact]
    public async Task A_third_device_can_move_playback_between_two_others()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        var laptop = await hub.ConnectAsync("Laptop", DeviceKinds.Pc);
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });

        phone.Send(MessageTypes.Transfer, new TransferData { From = pc.Id, To = laptop.Id, PositionMs = 1_000, Play = false }, "x");
        var start = (await laptop.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(1_000, start.Command.PositionMs);
        Assert.False(start.Command.Play);
        laptop.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = start.CommandId, Ok = true });
        var pause = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(phone.Id, pause.From);
        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = pause.CommandId, Ok = false, Reason = CommandFailureReasons.Failed });
        var result = (await phone.ReplyAsync("x")).Data<TransferResultData>();
        Assert.False(result.SourcePaused);
    }
}
