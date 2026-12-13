using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>The commands a device has to announce: shuffle, repeat, like and its queue.</summary>
public class AnnouncedCommandTests
{
    private static readonly string[] Everything = [.. CommandKinds.Announced];

    private static void Command(FakeDevice from, string target, HubCommand command, string id) =>
        from.Send(MessageTypes.CommandSend, new CommandSendData { Target = target, Command = command }, id);

    [Fact]
    public async Task A_device_announces_its_commands_while_it_is_connected()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        phone.Peer.Drain();
        var (id, token) = hub.Pair("PC", DeviceKinds.Pc);
        var pc = await hub.ConnectExistingAsync(id, token, CommandKinds.Like, CommandKinds.Like, "somethingNew");

        DeviceView? seen = null;
        while (seen is not { Online: true }) seen = (await phone.NextAsync(MessageTypes.DeviceUpdated)).Data<DeviceUpdatedData>().Device;
        Assert.Equal([CommandKinds.Like, "somethingNew"], seen.Commands);
        Assert.True(seen.Runs(CommandKinds.Like));
        Assert.True(seen.Runs(CommandKinds.Seek));
        Assert.False(seen.Runs(CommandKinds.QueueNext));

        // A newcomer reads them in the snapshot.
        var laptop = await hub.ConnectAsync("Laptop", DeviceKinds.Pc);
        Assert.Equal(seen.Commands, laptop.Welcome!.Snapshot.Devices.Single(d => d.Id == id).Commands);
        Assert.Null(laptop.Welcome.Snapshot.Devices.Single(d => d.Id == phone.Id).Commands);

        // They go with the connection: an older app on the same device has none.
        phone.Peer.Drain();
        pc.Disconnect();
        Assert.Null((await phone.NextAsync(MessageTypes.DeviceUpdated)).Data<DeviceUpdatedData>().Device.Commands);
        await hub.ConnectExistingAsync(id, token);
        Assert.Null((await phone.NextAsync(MessageTypes.DeviceUpdated)).Data<DeviceUpdatedData>().Device.Commands);
    }

    [Fact]
    public async Task A_device_that_does_not_announce_a_command_never_gets_it()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var old = await hub.ConnectAsync("Old PC", DeviceKinds.Pc);
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, CommandKinds.SetShuffle);
        old.Peer.Drain();

        Command(phone, old.Id, new HubCommand { Kind = CommandKinds.SetShuffle, Shuffle = true }, "a");
        var refused = (await phone.ReplyAsync("a")).Data<ErrorData>();
        Assert.Equal(ErrorCodes.CommandFailed, refused.Code);
        Assert.Equal(CommandFailureReasons.Unsupported, refused.Reason);
        Assert.DoesNotContain(old.Peer.Drain(), m => m.Type == MessageTypes.Command);

        Command(phone, pc.Id, new HubCommand { Kind = CommandKinds.SetShuffle, Shuffle = true, Volume = 1 }, "b");
        var command = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.True(command.Command.Shuffle);
        Assert.Null(command.Command.Volume); // only the kind's own fields go on
        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = command.CommandId, Ok = true });
        Assert.Equal(MessageTypes.Ok, (await phone.ReplyAsync("b")).Type);
    }

    [Fact]
    public async Task Each_command_carries_its_fields()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, Everything);
        HubCommand[] commands =
        [
            new() { Kind = CommandKinds.SetRepeat, Repeat = "all" },
            new() { Kind = CommandKinds.Like, Track = Samples.Track(), Liked = true },
            new() { Kind = CommandKinds.QueueNext, Tracks = [Samples.Track("a"), Samples.Track("b")] },
            new() { Kind = CommandKinds.QueueAdd, Tracks = [Samples.Track("a")] },
            new() { Kind = CommandKinds.PlayIndex, Index = 7, Track = Samples.Track("a") },
            new() { Kind = CommandKinds.QueueRemove, Index = 8, Track = Samples.Track("b") },
        ];
        for (var i = 0; i < commands.Length; i++)
        {
            Command(phone, pc.Id, commands[i], $"c{i}");
            var got = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>().Command;
            Assert.Equal(
                System.Text.Json.JsonSerializer.Serialize(commands[i], HubProtocol.Json),
                System.Text.Json.JsonSerializer.Serialize(got, HubProtocol.Json));
        }
    }

    [Theory]
    [InlineData("""{"kind":"setShuffle"}""")]
    [InlineData("""{"kind":"setRepeat","repeat":"sometimes"}""")]
    [InlineData("""{"kind":"like","liked":true}""")]
    [InlineData("""{"kind":"like","track":{"id":"a","provider":"spotify","title":"x"}}""")]
    [InlineData("""{"kind":"queueNext","tracks":[]}""")]
    [InlineData("""{"kind":"queueAdd"}""")]
    [InlineData("""{"kind":"playIndex","track":{"id":"a","provider":"spotify","title":"x"}}""")]
    [InlineData("""{"kind":"queueRemove","index":-1,"track":{"id":"a","provider":"spotify","title":"x"}}""")]
    public async Task Incomplete_commands_are_refused(string command)
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, Everything);
        phone.SendRaw($$$"""{"type":"command.send","id":"s","data":{"target":"{{{pc.Id}}}","command":{{{command}}}}}""");
        Assert.Equal(ErrorCodes.BadRequest, (await phone.ReplyAsync("s")).Data<ErrorData>().Code);
    }

    [Fact]
    public async Task The_state_carries_the_like_the_offer_and_the_queues_place()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, Everything);
        var state = Samples.Playing(playing: false);
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = state with { Liked = true, Offered = true, Queue = state.Queue! with { Start = 40, Total = 90 } } }, "s");
        var changed = (await phone.NextAsync(MessageTypes.StateChanged)).Data<StateChangedData>().State!;
        Assert.True(changed.Liked);
        Assert.True(changed.Offered);
        Assert.Equal(40, changed.Queue!.Start);

        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = state with { Queue = state.Queue! with { Start = -1 } } }, "bad");
        Assert.Equal(ErrorCodes.BadRequest, (await pc.ReplyAsync("bad")).Data<ErrorData>().Code);
    }

    // The same cases as SonglessHubKit's HubQueuePlacesTests.
    [Theory]
    [InlineData("a b c d", 2, "c", 2)]
    [InlineData("a b c d", 3, "c", 2)]       // the queue moved on
    [InlineData("a b c b d", 2, "b", 1)]     // twice as near on both sides: the first
    [InlineData("a b c d b", 3, "b", 4)]     // the nearest
    [InlineData("a b", 9, "a", 0)]
    [InlineData("a b", 1, "z", null)]
    [InlineData("", 0, "a", null)]
    public void An_entry_is_found_by_place_and_song(string queue, int index, string song, int? expected) =>
        Assert.Equal(expected, QueuePlaces.Find(queue.Split(' ', StringSplitOptions.RemoveEmptyEntries), index, song));

    // The same cases as SonglessHubKit's HubQueuePlacesTests.
    [Theory]
    [InlineData(0, false, "")]
    [InlineData(1, true, "0+1")]
    [InlineData(500, false, "0+500")]
    [InlineData(1200, false, "0+500 500+500 1000+200")]
    [InlineData(1200, true, "1000+200 500+500 0+500")]
    public void A_long_list_goes_in_pieces(int count, bool next, string expected) =>
        Assert.Equal(expected, string.Join(' ', QueuePlaces.Pieces(count, next).Select(p => $"{p.Start}+{p.Count}")));

    // The same steps as SonglessHubKit's HubQueuePlacesTests.
    [Fact]
    public void An_entry_is_removed_once()
    {
        var removals = new PendingRemovals();
        Assert.True(removals.Add("a#1", "a", ["b", "a", "c", "a"]));
        Assert.False(removals.Add("a#1", "a", ["b", "a", "c", "a"])); // tapped twice
        removals.Update(["b", "a", "c", "a"]); // something else changed there
        Assert.True(removals.Contains("a#1"));
        removals.Update(["a", "c", "a"]);
        Assert.True(removals.Contains("a#1"));
        removals.Update(["c", "a"]); // gone: what is first now is the other copy
        Assert.False(removals.Contains("a#1"));
        Assert.True(removals.Add("a#1", "a", ["c", "a"]));
        removals.Drop("a#1"); // it failed
        Assert.True(removals.Add("a#1", "a", ["c", "a"]));
        removals.Clear();
        Assert.False(removals.Contains("a#1"));
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(3, 1, 0, 3)]
    [InlineData(300, 0, 0, 101)]
    [InlineData(300, 150, 130, 121)]
    [InlineData(300, 299, 279, 21)]
    [InlineData(10, 40, 0, 10)]
    public void The_published_window(int count, int index, int start, int length) =>
        Assert.Equal((start, length), QueuePlaces.Window(count, index, before: 20, after: 100));
}
