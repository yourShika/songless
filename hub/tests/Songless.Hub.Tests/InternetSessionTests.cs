using System.Reflection;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>What a connection through the internet port may do (PROTOCOL.md sections 5 and 7).</summary>
public class InternetSessionTests
{
    private static readonly Uri Internet = new("https://songless.example.org");

    private static EngineHarness Hub(bool control = false) => new(o => (o.InternetUrl, o.InternetControl) = (Internet, control));

    private static LibraryRecord Record(string id, long updatedAt, bool deleted = false, string collection = "folder") => new()
    {
        Collection = collection, Id = id, UpdatedAt = updatedAt, Deleted = deleted, Data = deleted ? null : System.Text.Json.JsonDocument.Parse("""{"name":"x"}""").RootElement.Clone(),
    };

    /// <summary>What a device sends, each with something in it that would do.</summary>
    private static readonly string[] SentByDevices =
    [
        MessageTypes.Ping, MessageTypes.StatePublish, MessageTypes.StateClear, MessageTypes.CommandSend, MessageTypes.CommandResult, MessageTypes.Transfer,
        MessageTypes.DeviceRename, MessageTypes.DeviceRemove, MessageTypes.PairingCreate, MessageTypes.LibrarySync, MessageTypes.LibraryPut,
        MessageTypes.PartyOpen, MessageTypes.PartyUpdate, MessageTypes.PartyAct, MessageTypes.PartyResult, MessageTypes.PartyClose,
        MessageTypes.SyncStart, MessageTypes.SyncJoin, MessageTypes.SyncLeave, MessageTypes.SyncSet, MessageTypes.SyncQueue, MessageTypes.SyncReport,
        MessageTypes.SongAsk, MessageTypes.SongPart,
    ];

    private static readonly string[] SentByTheHub =
    [
        MessageTypes.Welcome, MessageTypes.Ok, MessageTypes.Error, MessageTypes.DeviceUpdated, MessageTypes.DeviceRemoved, MessageTypes.StateChanged,
        MessageTypes.ActiveChanged, MessageTypes.Command, MessageTypes.Revoked, MessageTypes.LibraryChanged, MessageTypes.LibraryComing, MessageTypes.PartyChanged,
        MessageTypes.PartySearch, MessageTypes.PartyEnded, MessageTypes.SyncChanged, MessageTypes.SongAsked,
    ];

    /// <summary>A new message has to be put into one of the lists, and so be decided for the internet.</summary>
    [Fact]
    public void Every_message_is_decided()
    {
        var all = typeof(MessageTypes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!).Order();
        Assert.Equal(all, SentByDevices.Concat(SentByTheHub).Append(MessageTypes.Hello).Order());
    }

    private static object? Data(string type, string other) => type switch
    {
        MessageTypes.StatePublish => new StatePublishData { State = Samples.Playing() },
        MessageTypes.CommandSend => new CommandSendData { Target = other, Command = new HubCommand { Kind = CommandKinds.Pause } },
        MessageTypes.Transfer => new TransferData { From = other, To = other },
        MessageTypes.DeviceRename => new DeviceRenameData { DeviceId = other, Name = "Mine now" },
        MessageTypes.DeviceRemove => new DeviceRemoveData { DeviceId = other },
        MessageTypes.LibraryPut => new LibraryPutData { Records = [Record("a", 5)] },
        MessageTypes.SongAsk => new SongAskData { Target = other, Song = "s", Formats = ["mp3"] },
        _ => null,
    };

    [Fact]
    public async Task Syncing_only_everything_else_is_refused()
    {
        using var hub = Hub();
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, SongFiles.Gives);
        var (id, token) = hub.Pair();
        string[] allowed = [MessageTypes.Ping, MessageTypes.LibrarySync, MessageTypes.LibraryPut, MessageTypes.StatePublish, MessageTypes.StateClear];
        foreach (var type in SentByDevices.Append("something.new").Append(MessageTypes.Hello))
        {
            var phone = await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
            pc.Peer.Drain();
            phone.Send(type, Data(type, pc.Id), "r");
            var reply = await phone.ReplyAsync("r");
            if (allowed.Contains(type)) Assert.Equal(MessageTypes.Ok, reply.Type);
            else Assert.Equal(ErrorCodes.LibraryOnly, reply.Data<ErrorData>().Code);
            Assert.Null(phone.Peer.CloseCode);
            Assert.DoesNotContain(pc.Peer.Drain(), m => m.Type is not MessageTypes.LibraryChanged);
        }
        Assert.Equal(2, hub.Engine.Devices.Count);
        Assert.Null(hub.Engine.ActiveDeviceId);
    }

    /// <summary>Whatever is missing in a message, it is answered: a closed connection with an error of the hub's own would write
    /// a page into the log each time.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_message_with_something_missing_is_answered(bool fromOutside, bool control)
    {
        using var hub = Hub(control);
        var (id, token) = hub.Pair();
        string[] datas = ["", ",\"data\":null", ",\"data\":{}", ",\"data\":[]", ",\"data\":\"x\"", ",\"data\":{\"records\":null}", ",\"data\":{\"records\":[null]}",
            ",\"data\":{\"records\":[{}]}", ",\"data\":{\"command\":{},\"target\":\"x\",\"state\":{},\"tracks\":[null]}"];
        foreach (var type in SentByDevices)
            foreach (var data in datas)
            {
                var phone = await hub.ConnectExistingAsync(fromOutside ? HubDoor.Internet : HubDoor.Home, id, token);
                hub.Engine.Handle(phone.Session, $$"""{"type":"{{type}}","id":"r"{{data}}}""");
                Assert.True(phone.Peer.CloseCode is null, $"{type} {data} closed it with {phone.Peer.CloseCode}");
                if (type == MessageTypes.SongPart) continue; // a part nobody waits for gets no answer
                Assert.Contains((await phone.ReplyAsync("r")).Type, new[] { MessageTypes.Ok, MessageTypes.Error });
            }
        Assert.DoesNotContain(hub.Log.Lines, l => l.StartsWith("Handling a message", StringComparison.Ordinal));
    }

    [Fact]
    public async Task It_may_rename_and_remove_itself()
    {
        using var hub = Hub();
        var pc = await hub.ConnectAsync("PC");
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
        phone.Send(MessageTypes.DeviceRename, new DeviceRenameData { DeviceId = id, Name = "Kitchen" }, "r");
        Assert.Equal(MessageTypes.Ok, (await phone.ReplyAsync("r")).Type);
        Assert.Equal("Kitchen", hub.Engine.Devices.Single(d => d.Id == id).Name);
        phone.Send(MessageTypes.DeviceRemove, new DeviceRemoveData { DeviceId = id }, "x");
        Assert.Equal(MessageTypes.Ok, (await phone.ReplyAsync("x")).Type);
        Assert.Equal(CloseCodes.Revoked, phone.Peer.CloseCode);
        Assert.Equal(id, (await pc.NextAsync(MessageTypes.DeviceRemoved)).Data<DeviceRemovedData>().DeviceId);
    }

    [Fact]
    public async Task Its_welcome_says_what_it_is_and_nothing_of_the_others()
    {
        using var hub = Hub();
        hub.Engine.AwayUrls = [new Uri("https://100.101.102.103:7843")];
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, "commandOfThePc");
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() }, "s");
        await pc.ReplyAsync("s");
        var (id, token) = hub.Pair();
        var welcome = (await hub.ConnectExistingAsync(HubDoor.Internet, id, token)).Welcome!;
        Assert.True(welcome.Internet);
        Assert.Equal(HubAccess.Library, welcome.Access);
        Assert.Equal([HubFeatures.Library, HubFeatures.Pages], welcome.Features!);
        Assert.Equal("https://songless.example.org", welcome.InternetUrl);
        Assert.Equal(["https://100.101.102.103:7843"], welcome.AwayUrls!);
        Assert.Null(welcome.Home); // this hub has no certificate of its own
        Assert.Equal(2, welcome.Snapshot.Devices.Count);
        Assert.All(welcome.Snapshot.Devices, d => Assert.True(d is { Online: false, Commands: null }));
        Assert.Empty(welcome.Snapshot.States);
        Assert.Null(welcome.Snapshot.ActiveDeviceId);

        // At home the same device hears the addresses too, or it would forget them.
        welcome = (await hub.ConnectExistingAsync(id, token)).Welcome!;
        Assert.True(welcome is { Internet: null, Access: null, Home: null, InternetUrl: "https://songless.example.org", AwayUrls.Count: 1 });
        Assert.Equal(pc.Id, welcome.Snapshot.ActiveDeviceId);
    }

    [Theory]
    [InlineData("https://192.168.1.10:7843", "pin", true, true, true)]
    [InlineData("https://192.168.1.10:7843", null, true, true, false)]
    [InlineData("http://192.168.1.10:7843", "pin", true, true, false)]
    [InlineData("https://192.168.1.10:7843", "pin", false, true, false)] // the container's own address
    [InlineData("https://192.168.1.10:7843", "pin", false, false, true)]
    public async Task The_address_at_home_is_told_only_with_its_pin(string url, string? pin, bool configured, bool container, bool told)
    {
        using var hub = new EngineHarness(o =>
        {
            o.InternetUrl = Internet;
            o.InContainer = container;
            if (configured) o.PublicUrl = new Uri(url);
        });
        hub.Engine.PublicUrl = new Uri(url);
        hub.Engine.Fingerprint = pin;
        var (id, token) = hub.Pair();
        var home = (await hub.ConnectExistingAsync(HubDoor.Internet, id, token)).Welcome!.Home;
        Assert.Equal(told ? new HomeAddress { Url = url, Fingerprint = pin } : null, home);
        Assert.Null((await hub.ConnectExistingAsync(id, token)).Welcome!.Home);
    }

    [Fact]
    public async Task Changes_go_both_ways_and_nothing_else_reaches_it()
    {
        using var hub = Hub();
        var pc = await hub.ConnectAsync("PC");
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
        var (tabletId, tabletToken) = hub.Pair("Tablet");
        var tablet = await hub.ConnectExistingAsync(HubDoor.Internet, tabletId, tabletToken);
        foreach (var device in new[] { pc, phone, tablet }) device.Peer.Drain();

        phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Record("a", hub.Time.NowMs)] }, "p");
        await phone.ReplyAsync("p");
        Assert.Equal("a", (await pc.NextAsync(MessageTypes.LibraryChanged)).Data<LibraryChangedData>().Records[0].Id);
        Assert.Equal("a", (await tablet.NextAsync(MessageTypes.LibraryChanged)).Data<LibraryChangedData>().Records[0].Id);
        pc.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Record("b", hub.Time.NowMs)] });
        Assert.Equal("b", (await phone.NextAsync(MessageTypes.LibraryChanged)).Data<LibraryChangedData>().Records[0].Id);

        phone.Peer.Drain();
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });
        pc.Send(MessageTypes.DeviceRename, new DeviceRenameData { DeviceId = pc.Id, Name = "Desk" });
        await hub.ConnectAsync("Another");
        pc.Send(MessageTypes.StateClear);
        pc.Disconnect();
        Assert.Empty(phone.Peer.Drain());
    }

    [Fact]
    public async Task Nobody_can_play_on_it_and_others_see_that_it_syncs()
    {
        using var hub = Hub();
        var pc = await hub.ConnectAsync("PC");
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
        DeviceView view;
        do view = (await pc.NextAsync(MessageTypes.DeviceUpdated)).Data<DeviceUpdatedData>().Device; while (view.Syncing != true);
        Assert.Equal((id, false), (view.Id, view.Online));
        pc.Send(MessageTypes.CommandSend, new CommandSendData { Target = id, Command = new HubCommand { Kind = CommandKinds.Play } }, "c");
        Assert.Equal(ErrorCodes.TargetOffline, (await pc.ReplyAsync("c")).Data<ErrorData>().Code);

        hub.Time.Advance(TimeSpan.FromSeconds(5));
        phone.Disconnect();
        view = (await pc.NextAsync(MessageTypes.DeviceUpdated)).Data<DeviceUpdatedData>().Device;
        Assert.Equal((null, hub.Time.NowMs), (view.Syncing, view.LastSeenAt));
    }

    [Fact]
    public async Task Leaving_home_while_playing_pauses_and_answers_who_waits()
    {
        using var hub = Hub();
        var pc = await hub.ConnectAsync("PC");
        var (id, token) = hub.Pair();
        var atHome = await hub.ConnectExistingAsync(id, token);
        atHome.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() }, "s");
        await atHome.ReplyAsync("s");
        pc.Send(MessageTypes.CommandSend, new CommandSendData { Target = id, Command = new HubCommand { Kind = CommandKinds.Next } }, "c");
        await atHome.NextAsync(MessageTypes.Command);

        await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
        Assert.Equal(CloseCodes.Replaced, atHome.Peer.CloseCode);
        Assert.Equal(ErrorCodes.TargetOffline, (await pc.ReplyAsync("c", TimeSpan.FromSeconds(2))).Data<ErrorData>().Code);
        Assert.Null(hub.Engine.ActiveDeviceId);
        var other = await hub.ConnectAsync("Another");
        Assert.False(other.Welcome!.Snapshot.States.Single(s => s.DeviceId == id).State!.IsPlaying);
        Assert.True(other.Welcome.Snapshot.Devices.Single(d => d.Id == id) is { Online: false, Syncing: true });

        // The old connection ending afterwards changes nothing.
        atHome.Disconnect();
        Assert.True(hub.Engine.Devices.Single(d => d.Id == id).Syncing);

        var back = await hub.ConnectExistingAsync(id, token);
        Assert.Contains(HubFeatures.Sync, back.Welcome!.Features!);
        Assert.True(hub.Engine.Devices.Single(d => d.Id == id) is { Online: true, Syncing: null });
        pc.Send(MessageTypes.CommandSend, new CommandSendData { Target = id, Command = new HubCommand { Kind = CommandKinds.Next } }, "d");
        back.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = (await back.NextAsync(MessageTypes.Command)).Data<CommandData>().CommandId, Ok = true });
        Assert.Equal(MessageTypes.Ok, (await pc.ReplyAsync("d")).Type);
    }

    [Fact]
    public async Task Removing_it_tells_it_and_silence_ends_it()
    {
        using var hub = Hub();
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
        hub.Engine.RemoveDevice(id, "removed on the hub");
        await phone.NextAsync(MessageTypes.Revoked);
        Assert.Equal(CloseCodes.Revoked, phone.Peer.CloseCode);

        (id, token) = hub.Pair();
        phone = await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
        hub.Time.Advance(TimeSpan.FromSeconds(46));
        hub.Engine.Sweep();
        Assert.Equal(CloseCodes.PresenceTimeout, phone.Peer.CloseCode);
        Assert.Null(hub.Engine.Devices[0].Syncing);
    }

    // ---- with control allowed

    [Fact]
    public async Task With_control_what_belongs_to_the_home_stays_there()
    {
        using var hub = Hub(control: true);
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, SongFiles.Gives);
        var (id, token) = hub.Pair();
        string[] atHome =
        [
            MessageTypes.DeviceRename, MessageTypes.DeviceRemove, MessageTypes.PairingCreate, MessageTypes.PartyOpen, MessageTypes.PartyUpdate,
            MessageTypes.PartyAct, MessageTypes.PartyResult, MessageTypes.PartyClose, MessageTypes.SongAsk, MessageTypes.SongPart,
        ];
        foreach (var type in SentByDevices)
        {
            var phone = await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
            Assert.True(phone.Welcome is { Internet: true, Access: null });
            Assert.Equal([HubFeatures.Library, HubFeatures.Pages, HubFeatures.Sync], phone.Welcome!.Features!);
            pc.Peer.Drain();
            phone.Send(type, Data(type, pc.Id), "r");
            if (type == MessageTypes.CommandSend)
                pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>().CommandId, Ok = true });
            var reply = await phone.ReplyAsync("r");
            var code = reply.Type == MessageTypes.Error ? reply.Data<ErrorData>().Code : null;
            if (atHome.Contains(type)) Assert.Equal(ErrorCodes.HomeOnly, code);
            else Assert.False(code is ErrorCodes.HomeOnly or ErrorCodes.LibraryOnly, type);
        }
        Assert.Equal("PC", hub.Engine.Devices.Single(d => d.Id == pc.Id).Name);
        Assert.Empty(hub.CodesCreated.Skip(2));
    }

    [Fact]
    public async Task With_control_it_is_a_device_like_the_others_but_gives_no_songs()
    {
        using var hub = Hub(control: true);
        var pc = await hub.ConnectAsync("PC");
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(HubDoor.Internet, id, token, SongFiles.Gives, SongPack.Gives, "setSpeed");
        Assert.Equal(["setSpeed"], hub.Engine.Devices.Single(d => d.Id == id).Commands!);
        Assert.True(hub.Engine.Devices.Single(d => d.Id == id) is { Online: true, Syncing: null });
        pc.Send(MessageTypes.SongAsk, new SongAskData { Target = id, Song = "s", Formats = ["mp3"] }, "a");
        Assert.Equal(ErrorCodes.TargetOffline, (await pc.ReplyAsync("a")).Data<ErrorData>().Code);
        pc.Send(MessageTypes.CommandSend, new CommandSendData { Target = id, Command = new HubCommand { Kind = CommandKinds.Pause } }, "c");
        phone.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = (await phone.NextAsync(MessageTypes.Command)).Data<CommandData>().CommandId, Ok = true });
        Assert.Equal(MessageTypes.Ok, (await pc.ReplyAsync("c")).Type);
        phone.Send(MessageTypes.DeviceRename, new DeviceRenameData { DeviceId = id, Name = "Kitchen" }, "r");
        Assert.Equal(MessageTypes.Ok, (await phone.ReplyAsync("r")).Type);
    }

    // ---- connections without a hello

    [Fact]
    public async Task The_oldest_silent_connection_makes_room_and_the_owner_gets_in()
    {
        using var hub = Hub();
        var (id, token) = hub.Pair();
        var home = hub.Open();
        var silent = new List<FakeDevice>();
        for (var i = 0; i < HubEngine.MaxWaitingFromInternet; i++)
        {
            hub.Time.Advance(TimeSpan.FromMilliseconds(10));
            silent.Add(hub.Open("internet", HubDoor.Internet));
        }
        Assert.DoesNotContain(silent, s => s.Peer.Aborted);
        await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
        Assert.True(silent[0].Peer.Aborted);
        Assert.Single(silent, s => s.Peer.Aborted);
        // One that is closing already goes before an older one that isn't.
        silent[5].Send(MessageTypes.Hello, new HelloData { Token = "slh1_wrong", Protocol = 1 });
        hub.Open("internet", HubDoor.Internet);
        Assert.False(silent[5].Peer.Aborted); // room was left by the owner
        hub.Open("internet", HubDoor.Internet);
        Assert.True(silent[5].Peer.Aborted);
        Assert.False(silent[1].Peer.Aborted);
        Assert.False(home.Peer.Aborted);

        hub.Time.Advance(TimeSpan.FromSeconds(6));
        hub.Engine.Sweep();
        Assert.Equal(CloseCodes.HelloTimeout, silent[1].Peer.CloseCode);
        Assert.Null(home.Peer.CloseCode);
    }
}
