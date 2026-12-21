using System.Text.Json;
using Songless.Hub.Client;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>Moving playback so that one device plays, not two or none (audit 2026-12-20: BUG-14, BUG-30, FRAGE-05), songs
/// over the limits (HUB-9) and damaged files (HUB-10).</summary>
public class HandoverTests
{
    // ---- The source pauses only once the target plays, and also when it loads its next song (HUB-2)

    [Fact]
    public async Task A_source_that_loads_its_next_song_is_paused_too()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        // Between two songs a phone says it doesn't play while it loads the next one, which it then plays by itself.
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(playing: false) });

        pc.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "x");
        var start = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.DoesNotContain(phone.Peer.Drain(), m => m.Type == MessageTypes.Command);
        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = start.CommandId, Ok = true });
        var pause = (await phone.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(CommandKinds.Pause, pause.Command.Kind);
        Assert.Equal(start.Command.TransferId, pause.Command.TransferId);
        // Even if it says no: it wasn't playing as far as anyone knew.
        phone.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = pause.CommandId, Ok = false, Reason = CommandFailureReasons.Failed });
        Assert.True((await pc.ReplyAsync("x")).Data<TransferResultData>().SourcePaused);
    }

    // ---- A target that drops off in the middle (HUB-8)

    [Fact]
    public async Task A_target_that_drops_off_and_comes_back_playing_pauses_the_source()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var (pcId, pcToken) = hub.Pair("PC", DeviceKinds.Pc);
        var pc = await hub.ConnectExistingAsync(pcId, pcToken);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });

        phone.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "x");
        var start = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        // The PC starts and loses its connection before it answers: the source plays on, as for any failure.
        pc.Disconnect();
        Assert.Equal(ErrorCodes.TargetOffline, (await phone.ReplyAsync("x")).Data<ErrorData>().Code);
        Assert.DoesNotContain(phone.Peer.Drain(), m => m.Type == MessageTypes.Command);

        // Back, and it says it plays that song: now the phone pauses.
        hub.Time.Advance(TimeSpan.FromSeconds(10));
        pc = await hub.ConnectExistingAsync(pcId, pcToken);
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(position: 40_000) });
        var pause = (await phone.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(CommandKinds.Pause, pause.Command.Kind);
        Assert.Equal(start.Command.TransferId, pause.Command.TransferId);
        Assert.Equal(pc.Id, pause.From);
        Assert.Equal(pc.Id, hub.Engine.ActiveDeviceId);
        phone.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = pause.CommandId, Ok = true });

        // Only once: the next state of the PC doesn't pause the phone again.
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(position: 41_000) });
        Assert.DoesNotContain(phone.Peer.Drain(), m => m.Type == MessageTypes.Command);
    }

    [Theory]
    [InlineData("another song")]
    [InlineData("too late")]
    [InlineData("paused")]
    public async Task A_target_that_comes_back_with_something_else_leaves_the_source_playing(string how)
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var (pcId, pcToken) = hub.Pair("PC", DeviceKinds.Pc);
        var pc = await hub.ConnectExistingAsync(pcId, pcToken);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });
        phone.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "x");
        await pc.NextAsync(MessageTypes.Command);
        pc.Disconnect();
        await phone.ReplyAsync("x");

        hub.Time.Advance(TimeSpan.FromSeconds(how == "too late" ? 61 : 5));
        pc = await hub.ConnectExistingAsync(pcId, pcToken);
        var state = how switch
        {
            "another song" => Samples.Playing() with { Track = Samples.Track("other") },
            "paused" => Samples.Playing(playing: false),
            _ => Samples.Playing(),
        };
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = state }, "s");
        await pc.ReplyAsync("s");
        Assert.DoesNotContain(phone.Peer.Drain(), m => m.Type == MessageTypes.Command);
    }

    [Fact]
    public async Task A_slow_target_that_plays_when_its_time_is_up_still_takes_over()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });
        phone.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "x");
        await pc.NextAsync(MessageTypes.Command);
        // It plays, but its answer doesn't come in time.
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing(position: 31_000) });
        hub.Time.Advance(TimeSpan.FromSeconds(21));
        phone.Send(MessageTypes.Ping);
        pc.Send(MessageTypes.Ping);
        hub.Engine.Sweep();
        var pause = (await phone.NextAsync(MessageTypes.Command)).Data<CommandData>();
        Assert.Equal(CommandKinds.Pause, pause.Command.Kind);
        phone.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = pause.CommandId, Ok = true });
        var result = await phone.ReplyAsync("x");
        Assert.Equal(MessageTypes.Ok, result.Type);
        Assert.True(result.Data<TransferResultData>().SourcePaused);
        Assert.Equal(pc.Id, hub.Engine.ActiveDeviceId);
    }

    [Fact]
    public async Task A_target_that_says_it_cannot_play_leaves_nothing_open()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });
        phone.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "x");
        var start = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>();
        pc.Send(MessageTypes.CommandResult, new CommandResultData { CommandId = start.CommandId, Ok = false, Reason = CommandFailureReasons.PlaybackFailed });
        Assert.Equal(CommandFailureReasons.PlaybackFailed, (await phone.ReplyAsync("x")).Data<ErrorData>().Reason);
        // Later the listener plays the same song on the PC by hand: that's no transfer, the phone isn't touched.
        pc.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() }, "s");
        await pc.ReplyAsync("s");
        Assert.DoesNotContain(phone.Peer.Drain(), m => m.Type == MessageTypes.Command);
    }

    // ---- Repeat and shuffle go along (FRAGE-05, HUB-12)

    [Fact]
    public async Task Repeat_and_shuffle_go_along_with_a_transfer()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() with { Shuffle = true, Repeat = "all" } });
        pc.Send(MessageTypes.Transfer, new TransferData { From = phone.Id, To = pc.Id }, "x");
        var start = (await pc.NextAsync(MessageTypes.Command)).Data<CommandData>().Command;
        Assert.True(start.Shuffle);
        Assert.Equal("all", start.Repeat);
        // The order stays as it played there: the target mixes nothing again.
        Assert.Equal(["a", "dQw4w9WgXcQ", "c"], start.Queue!.Select(t => t.Id));

        // An app from before tells neither: the target keeps its own.
        using var older = new EngineHarness();
        var phone2 = await older.ConnectAsync("Phone");
        var pc2 = await older.ConnectAsync("PC", DeviceKinds.Pc);
        phone2.Send(MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() });
        pc2.Send(MessageTypes.Transfer, new TransferData { From = phone2.Id, To = pc2.Id }, "x");
        var plain = (await pc2.NextAsync(MessageTypes.Command)).Data<CommandData>().Command;
        Assert.Null(plain.Shuffle);
        Assert.Null(plain.Repeat);

        // A playTrack a device sends itself may carry them too; a wrong repeat is refused.
        Assert.Equal("one", Validation.Command(new HubCommand { Kind = CommandKinds.PlayTrack, Track = Samples.Track(), Repeat = "one", Shuffle = false }).Repeat);
        Assert.Throws<HubRequestException>(() => Validation.Command(new HubCommand { Kind = CommandKinds.PlayTrack, Track = Samples.Track(), Repeat = "twice" }));
    }

    // ---- Songs over the limits are cut, not refused (HUB-9)

    [Fact]
    public async Task A_song_over_the_limits_is_cut_and_the_device_stays_visible()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        var many = Samples.Track("many") with
        {
            Title = new string('x', 501),
            Artists = [.. Enumerable.Range(0, 21).Select(i => new ArtistRef { Name = "A" + i })],
            ArtworkUrl = "https://example.org/" + new string('p', 2049),
            Extra = Enumerable.Range(0, 17).ToDictionary(i => $"k{i:00}", _ => "v"),
        };
        phone.Send(MessageTypes.StatePublish, new StatePublishData
        {
            State = new PlaybackState { Track = Samples.Track(), IsPlaying = true, Queue = new QueueSnapshot { Tracks = [Samples.Track(), many], Index = 0, Total = 2 } },
        }, "p");
        Assert.Equal(MessageTypes.Ok, (await phone.ReplyAsync("p")).Type);
        var seen = (await pc.NextAsync(MessageTypes.StateChanged)).Data<StateChangedData>().State!.Queue!.Tracks[1];
        Assert.Equal(20, seen.Artists.Count);
        Assert.Equal(500, seen.Title.Length);
        Assert.Null(seen.ArtworkUrl);
        Assert.Equal(16, seen.Extra!.Count);
        Assert.DoesNotContain("k16", seen.Extra.Keys);
        // An id can't be cut: it would name another song.
        phone.Send(MessageTypes.StatePublish, new StatePublishData { State = new PlaybackState { Track = Samples.Track(new string('i', 257)), IsPlaying = true } }, "q");
        Assert.Equal(ErrorCodes.BadRequest, (await phone.ReplyAsync("q")).Data<ErrorData>().Code);
    }

    private sealed record LimitCase(string Name, Track Track, Track Fitted);
    private sealed record LimitCases(List<LimitCase> Cases);

    [Fact]
    public void The_shared_cases_of_the_track_limits()
    {
        var cases = JsonSerializer.Deserialize<LimitCases>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "hub-track-limits.json")), Web)!;
        Assert.True(cases.Cases.Count >= 10);
        foreach (var c in cases.Cases)
        {
            Assert.True(Canonical(c.Fitted) == Canonical(TrackLimits.Fit(c.Track)), c.Name);
            // What the hub checks then passes, but for an id that's too long (refused: it can't be cut).
            if (c.Fitted.Id.Length <= TrackLimits.MaxIdLength) Validation.Track(c.Fitted);
            else Assert.Throws<HubRequestException>(() => Validation.Track(c.Fitted));
        }
        static string Canonical(Track track) => JsonSerializer.Serialize(track with
        {
            Extra = track.Extra?.OrderBy(e => e.Key, StringComparer.Ordinal).ToDictionary(e => e.Key, e => e.Value),
        }, Web);
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    // ---- Damaged files (HUB-10)

    [Fact]
    public async Task A_damaged_library_is_set_aside_and_the_hub_starts()
    {
        string directory, oldLibrary;
        using (var hub = new EngineHarness())
        {
            directory = hub.Directory;
            var phone = await hub.ConnectAsync("Phone");
            phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [new LibraryRecord { Collection = "mix", Id = "a", UpdatedAt = 1000, Data = JsonDocument.Parse("""{"title":"Road"}""").RootElement.Clone() }] }, "p");
            await phone.ReplyAsync("p");
            phone.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = 0 }, "s");
            oldLibrary = (await phone.ReplyAsync("s")).Data<LibrarySyncResult>().Library!;
            hub.Restart(); // saved
            var path = Path.Combine(directory, LibraryStore.FileName);
            var text = File.ReadAllText(path);
            File.WriteAllText(path, text[..(text.Length / 2)]);

            hub.Restart();
            var aside = Directory.GetFiles(directory, "library.broken-*.json");
            Assert.Single(aside);
            Assert.Equal(text[..(text.Length / 2)], File.ReadAllText(aside[0]));
            var again = await hub.ConnectAsync("Tablet");
            again.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = 1 }, "s");
            var page = (await again.ReplyAsync("s")).Data<LibrarySyncResult>();
            // A new, empty library: the devices see its new id and send what they have once more.
            Assert.Empty(page.Records);
            Assert.NotEqual(oldLibrary, page.Library);
            Assert.Equal(2, hub.Engine.Devices.Count);
        }
        Assert.False(Directory.Exists(directory));
    }

    [Theory]
    [InlineData(HubStore.StateFile)]
    [InlineData(HubStore.SecretFile)]
    public void A_damaged_hub_file_stops_the_start_with_a_message_and_stays(string file)
    {
        var directory = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));
        try
        {
            HubStore.Open(directory, "Test Hub");
            var path = Path.Combine(directory, file);
            var text = File.ReadAllText(path);
            var broken = file == HubStore.StateFile ? text[..(text.Length / 2)] : "not base64 at all!";
            File.WriteAllText(path, broken);
            var error = Assert.Throws<HubDataException>(() => HubStore.Open(directory, null));
            Assert.Equal(path, error.FilePath);
            Assert.Contains(file, error.Message);
            Assert.Contains("pairs again", error.Message);
            // Left as it was, for whoever repairs it.
            Assert.Equal(broken, File.ReadAllText(path));
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }

    // ---- A state given while the hub was away goes out when it's back (HUB-7)

    [Fact]
    public async Task The_state_given_while_away_is_what_the_hub_learns_after_a_reconnect()
    {
        var dir = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));
        HubOptions Options(int port = 0) => new() { DataDirectory = dir, Port = port, BindAddress = "127.0.0.1", Tls = HubTlsMode.None, Mdns = false, PairingCodeWhenEmpty = false };
        var hub = await SonglessHub.StartAsync(Options());
        var port = hub.Port;
        async Task<HubClient> PairAsync(string name, string kind)
        {
            var credentials = await HubPairing.PairAsync(hub.LocalUrl, hub.CreatePairingCode().Code, new DeviceInfo { Name = name, Kind = kind }, null);
            var client = new HubClient(credentials, new HubClientOptions
            {
                Device = new DeviceInfo { Kind = kind },
                MinReconnectDelay = TimeSpan.FromMilliseconds(100),
                MaxReconnectDelay = TimeSpan.FromMilliseconds(300),
                CommandHandler = (c, _) => Task.FromResult(new CommandResultData { CommandId = c.CommandId, Ok = true }),
            });
            client.Start();
            await client.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(10));
            return client;
        }
        var phone = await PairAsync("Phone", DeviceKinds.IPhone);
        var pc = await PairAsync("PC", DeviceKinds.Pc);
        try
        {
            await pc.PublishStateAsync(Samples.Playing() with { Track = Samples.Track("pcsong") });
            await hub.DisposeAsync();
            for (var i = 0; i < 300 && (pc.State == HubConnectionState.Connected || phone.State == HubConnectionState.Connected); i++) await Task.Delay(20);
            // Meanwhile the PC was paused and the phone plays: both tell their client, which sends it once it's back.
            await pc.PublishStateAsync(Samples.Playing(playing: false) with { Track = Samples.Track("pcsong") });
            await phone.PublishStateAsync(Samples.Playing());
            await using var again = await SonglessHub.StartAsync(Options(port));
            await pc.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await phone.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(10));
            for (var i = 0; i < 100 && again.ActiveDeviceId != phone.DeviceId; i++) await Task.Delay(20);
            await Task.Delay(300);
            Assert.Equal(phone.DeviceId, again.ActiveDeviceId);
        }
        finally
        {
            await phone.DisposeAsync();
            await pc.DisposeAsync();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
