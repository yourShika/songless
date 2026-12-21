using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>Authentication, presence and the device registry.</summary>
public class SessionTests
{
    [Fact]
    public async Task Messages_before_hello_are_refused()
    {
        using var hub = new EngineHarness();
        var client = hub.Open();
        client.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() }, "1");
        var error = await client.Peer.NextAsync(MessageTypes.Error);
        Assert.Equal(ErrorCodes.NotAuthenticated, error.Data<ErrorData>().Code);
        Assert.Equal(CloseCodes.ProtocolError, client.Peer.CloseCode);
    }

    [Fact]
    public async Task An_unknown_token_is_refused_and_closed_for_good()
    {
        using var hub = new EngineHarness();
        hub.Pair();
        var client = hub.Open();
        client.Send(MessageTypes.Hello, new HelloData { Token = HubProtocol.TokenPrefix + "not-a-real-token", Protocol = 1 }, "h");
        var error = await client.Peer.NextAsync(MessageTypes.Error);
        Assert.Equal("h", error.Re);
        Assert.Equal(ErrorCodes.Unauthorized, error.Data<ErrorData>().Code);
        Assert.Equal(CloseCodes.Unauthorized, client.Peer.CloseCode);
        Assert.True(CloseCodes.IsTerminal(CloseCodes.Unauthorized));
    }

    [Fact]
    public async Task A_different_protocol_version_is_refused()
    {
        using var hub = new EngineHarness();
        var (_, token) = hub.Pair();
        var client = hub.Open();
        client.Send(MessageTypes.Hello, new HelloData { Token = token, Protocol = 2 });
        Assert.Equal(ErrorCodes.UnsupportedProtocol, (await client.Peer.NextAsync(MessageTypes.Error)).Data<ErrorData>().Code);
        Assert.Equal(CloseCodes.UnsupportedProtocol, client.Peer.CloseCode);
    }

    [Fact]
    public void Garbage_closes_the_connection()
    {
        using var hub = new EngineHarness();
        var client = hub.Open();
        client.SendRaw("{not json");
        Assert.Equal(CloseCodes.ProtocolError, client.Peer.CloseCode);
    }

    [Fact]
    public void A_connection_without_hello_times_out()
    {
        using var hub = new EngineHarness();
        var client = hub.Open();
        hub.Time.Advance(TimeSpan.FromSeconds(9));
        hub.Engine.Sweep();
        Assert.Null(client.Peer.CloseCode);
        hub.Time.Advance(TimeSpan.FromSeconds(2));
        hub.Engine.Sweep();
        Assert.Equal(CloseCodes.HelloTimeout, client.Peer.CloseCode);
    }

    [Fact]
    public async Task A_removed_device_is_revoked_and_its_token_stops_working()
    {
        using var hub = new EngineHarness();
        var (phoneId, phoneToken) = hub.Pair("Phone");
        var phone = await hub.ConnectExistingAsync(phoneId, phoneToken);
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });

        pc.Send(MessageTypes.DeviceRemove, new DeviceRemoveData { DeviceId = phoneId }, "rm");
        Assert.Equal(MessageTypes.Ok, (await pc.ReplyAsync("rm")).Type);
        var revoked = await phone.NextAsync(MessageTypes.Revoked);
        Assert.Contains("PC", revoked.Data<RevokedData>().Reason);
        Assert.Equal(CloseCodes.Revoked, phone.Peer.CloseCode);
        Assert.Equal(phoneId, (await pc.NextAsync(MessageTypes.DeviceRemoved)).Data<DeviceRemovedData>().DeviceId);
        Assert.DoesNotContain(hub.Engine.Devices, d => d.Id == phoneId);
        Assert.Null(hub.Engine.ActiveDeviceId);

        var again = hub.Open();
        again.Send(MessageTypes.Hello, new HelloData { Token = phoneToken, Protocol = 1 });
        Assert.Equal(ErrorCodes.Unauthorized, (await again.Peer.NextAsync(MessageTypes.Error)).Data<ErrorData>().Code);
        Assert.Equal(CloseCodes.Unauthorized, again.Peer.CloseCode);
    }

    [Fact]
    public async Task A_device_can_remove_itself()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        phone.Send(MessageTypes.DeviceRemove, new DeviceRemoveData { DeviceId = phone.Id }, "rm");
        Assert.Equal(MessageTypes.Ok, (await phone.ReplyAsync("rm")).Type);
        await phone.NextAsync(MessageTypes.Revoked);
        Assert.Equal(CloseCodes.Revoked, phone.Peer.CloseCode);
        Assert.Empty(hub.Engine.Devices);
    }

    [Fact]
    public async Task A_new_connection_of_the_same_device_replaces_the_old_one()
    {
        using var hub = new EngineHarness();
        var (id, token) = hub.Pair();
        var first = await hub.ConnectExistingAsync(id, token);
        var second = await hub.ConnectExistingAsync(id, token);
        Assert.Equal(CloseCodes.Replaced, first.Peer.CloseCode);
        first.Disconnect(); // the old socket closing must not take the device offline
        Assert.True(hub.Engine.Devices.Single().Online);
        Assert.Null(second.Peer.CloseCode);
    }

    [Fact]
    public async Task Commands_to_a_replaced_connection_fail_at_once()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var (id, token) = hub.Pair("PC");
        var pc = await hub.ConnectExistingAsync(id, token);
        phone.Send(MessageTypes.CommandSend, new CommandSendData { Target = pc.Id, Command = new HubCommand { Kind = CommandKinds.Next } }, "n");
        await pc.NextAsync(MessageTypes.Command);
        await hub.ConnectExistingAsync(id, token); // Wi-Fi to mobile data: the old connection never answers
        Assert.Equal(ErrorCodes.TargetOffline, (await phone.ReplyAsync("n")).Data<ErrorData>().Code);
    }

    [Fact]
    public async Task Presence_times_out_and_freezes_playback_where_it_was_last_heard()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(position: 10_000) });
        await pc.NextAsync(MessageTypes.StateChanged);
        Assert.Equal(phone.Id, hub.Engine.ActiveDeviceId);

        hub.Time.Advance(TimeSpan.FromSeconds(30));
        pc.Send(MessageTypes.Ping); // the PC stays alive
        hub.Engine.Sweep();
        Assert.Null(phone.Peer.CloseCode);

        hub.Time.Advance(TimeSpan.FromSeconds(16)); // phone silent for 46 s
        hub.Engine.Sweep();
        Assert.Equal(CloseCodes.PresenceTimeout, phone.Peer.CloseCode);
        Assert.Null(pc.Peer.CloseCode);

        var frozen = (await pc.NextAsync(MessageTypes.StateChanged)).Data<StateChangedData>().State!;
        Assert.False(frozen.IsPlaying);
        Assert.Equal(10_000, frozen.PositionMs); // last heard right after the publish
        var offline = (await pc.NextAsync(MessageTypes.DeviceUpdated)).Data<DeviceUpdatedData>().Device;
        Assert.Equal(phone.Id, offline.Id);
        Assert.False(offline.Online);
        Assert.Null((await pc.NextAsync(MessageTypes.ActiveChanged)).Data<ActiveChangedData>().DeviceId);
    }

    /// <summary>A device that says it loads a song to play: the others hear it, and one that goes away meanwhile doesn't load
    /// any more (it would show as playing elsewhere for as long as a load may take).</summary>
    [Fact]
    public async Task A_load_is_passed_on_and_ends_when_the_device_goes_away()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(position: 0, playing: false) with { Loading = true } });
        var loading = (await pc.NextAsync(MessageTypes.StateChanged)).Data<StateChangedData>().State!;
        Assert.True(loading.Loading);
        Assert.False(loading.IsPlaying);

        phone.Disconnect();
        var frozen = (await pc.NextAsync(MessageTypes.StateChanged)).Data<StateChangedData>().State!;
        Assert.False(frozen.Loading);
        Assert.False(frozen.IsPlaying);
    }

    [Fact]
    public async Task Disconnecting_tells_the_others()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Disconnect();
        var update = (await pc.NextAsync(MessageTypes.DeviceUpdated)).Data<DeviceUpdatedData>().Device;
        Assert.False(update.Online);
        Assert.Equal(hub.Time.NowMs, update.LastSeenAt);
    }

    [Fact]
    public async Task The_welcome_carries_the_whole_picture()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });
        hub.Pair("Laptop", DeviceKinds.Pc); // paired, never connected

        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        var snapshot = pc.Welcome!.Snapshot;
        Assert.Equal(["Phone", "Laptop", "PC"], snapshot.Devices.Select(d => d.Name));
        Assert.Equal([true, false, true], snapshot.Devices.Select(d => d.Online));
        Assert.Equal(phone.Id, snapshot.ActiveDeviceId);
        var state = Assert.Single(snapshot.States);
        Assert.Equal(phone.Id, state.DeviceId);
        Assert.Equal("Never Gonna Give You Up", state.State!.Track!.Title);
        Assert.Equal(hub.Time.NowMs, pc.Welcome.ServerTime);
        Assert.Equal(15, pc.Welcome.HeartbeatSeconds);
        Assert.Equal(45, pc.Welcome.PresenceTimeoutSeconds);
        Assert.Equal("Test Hub", pc.Welcome.Hub.Name);
    }

    [Fact]
    public async Task Renames_reach_everyone()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.DeviceRename, new DeviceRenameData { DeviceId = pc.Id, Name = "  Office PC " }, "r");
        Assert.Equal(MessageTypes.Ok, (await phone.ReplyAsync("r")).Type);
        Assert.Equal("Office PC", (await pc.NextAsync(MessageTypes.DeviceUpdated)).Data<DeviceUpdatedData>().Device.Name);

        phone.Send(MessageTypes.DeviceRename, new DeviceRenameData { DeviceId = pc.Id, Name = new string('x', 65) }, "r2");
        Assert.Equal(ErrorCodes.BadRequest, (await phone.ReplyAsync("r2")).Data<ErrorData>().Code);
        phone.Send(MessageTypes.DeviceRename, new DeviceRenameData { DeviceId = "nope", Name = "x" }, "r3");
        Assert.Equal(ErrorCodes.NotFound, (await phone.ReplyAsync("r3")).Data<ErrorData>().Code);
    }

    [Fact]
    public async Task Unknown_types_get_an_error_but_keep_the_connection()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        phone.SendRaw("""{"type":"playlist.sync","id":"u","data":{}}""");
        Assert.Equal(ErrorCodes.UnknownType, (await phone.ReplyAsync("u")).Data<ErrorData>().Code);
        Assert.Null(phone.Peer.CloseCode);
        phone.Send(MessageTypes.Ping, id: "p");
        Assert.Equal(hub.Time.NowMs, (await phone.ReplyAsync("p")).Data<PongData>().ServerTime);
    }

    [Fact]
    public async Task Flooding_closes_the_connection()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        for (var i = 0; i < 250 && phone.Peer.CloseCode is null; i++) phone.Send(MessageTypes.Ping);
        Assert.Equal(CloseCodes.RateLimited, phone.Peer.CloseCode);
    }
}
