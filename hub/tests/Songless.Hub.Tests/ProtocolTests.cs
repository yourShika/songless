using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Songless.Hub.Client;
using Songless.Hub.Discovery;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Protocol.Dns;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

public class ProtocolTests
{
    public static TheoryData<string, object> Messages() => new()
    {
        { MessageTypes.Hello, new HelloData { Token = "slh1_abc", Protocol = 1, Device = new DeviceInfo { Name = "Riley's iPhone", Kind = DeviceKinds.IPhone, Model = "iPhone17,1", AppVersion = "1.4" } } },
        { MessageTypes.StatePublish, new StatePublishData { State = Samples.Playing() } },
        { MessageTypes.CommandSend, new CommandSendData { Target = "abc", CommandId = "x1", Command = new HubCommand { Kind = CommandKinds.Seek, PositionMs = 12_000 } } },
        { MessageTypes.CommandResult, new CommandResultData { CommandId = "c_1", Ok = false, Reason = CommandFailureReasons.ProviderUnavailable, Message = "Spotify isn't signed in" } },
        { MessageTypes.Transfer, new TransferData { From = "a", To = "b", PositionMs = 5, Play = false } },
        { MessageTypes.Welcome, new WelcomeData { Protocol = 1, DeviceId = "a", Hub = new HubInfo { Id = "h", Name = "Hub", Version = "0.1.0" }, ServerTime = 1, HeartbeatSeconds = 15, PresenceTimeoutSeconds = 45,
            Snapshot = new Snapshot { Devices = [new DeviceView { Id = "a", Name = "PC", Kind = DeviceKinds.Pc, Online = true }], States = [new DeviceStateEntry { DeviceId = "a", State = Samples.Playing() }], ActiveDeviceId = "a" } } },
        { MessageTypes.Command, new CommandData { CommandId = "c_1", From = "b", ExpiresAt = 9, Command = new HubCommand { Kind = CommandKinds.PlayTrack, Track = Samples.Track(), Queue = [Samples.Track()], Index = 0, PositionMs = 1000, PositionAt = 5, Play = true, TransferId = "t_1" } } },
        { MessageTypes.CommandSend, new CommandSendData { Target = "abc", Command = new HubCommand { Kind = CommandKinds.QueueNext, Tracks = [Samples.Track()] } } },
        { MessageTypes.CommandSend, new CommandSendData { Target = "abc", Command = new HubCommand { Kind = CommandKinds.Like, Track = Samples.Track(), Liked = false } } },
        { MessageTypes.CommandSend, new CommandSendData { Target = "abc", Command = new HubCommand { Kind = CommandKinds.SetRepeat, Repeat = "one" } } },
        { MessageTypes.Error, new ErrorData { Code = ErrorCodes.RateLimited, Message = "slow down", RetryAfterMs = 1500 } },
    };

    [Theory]
    [MemberData(nameof(Messages))]
    public void Every_message_round_trips(string type, object data)
    {
        var json = Envelope.Create(type, data, id: "r1").ToJson();
        var parsed = Envelope.Parse(json);
        Assert.Equal(type, parsed.Type);
        Assert.Equal("r1", parsed.Id);
        var back = parsed.Data!.Value.Deserialize(data.GetType(), HubProtocol.Json);
        Assert.Equal(JsonSerializer.Serialize(data, HubProtocol.Json), JsonSerializer.Serialize(back, HubProtocol.Json));
    }

    [Fact]
    public void Wire_shape_matches_the_spec()
    {
        var json = Envelope.Create(MessageTypes.StatePublish, new StatePublishData
        {
            State = new PlaybackState
            {
                Track = new Track
                {
                    Id = "4uLU6hMCjMI75M1A2tKUQC",
                    Provider = Providers.Spotify,
                    Title = "Get Lucky",
                    Artists = [new ArtistRef { Name = "Daft Punk" }],
                    DurationMs = 369_000,
                    Extra = new() { ["uri"] = "spotify:track:4uLU6hMCjMI75M1A2tKUQC" },
                },
                PositionMs = 133_000,
                IsPlaying = true,
                Volume = 0.5,
            },
        }, id: "7").ToJson();
        Assert.Equal(
            """{"type":"state.publish","id":"7","data":{"state":{"track":{"id":"4uLU6hMCjMI75M1A2tKUQC","provider":"spotify","title":"Get Lucky","artists":[{"name":"Daft Punk"}],"durationMs":369000,"extra":{"uri":"spotify:track:4uLU6hMCjMI75M1A2tKUQC"}},"positionMs":133000,"isPlaying":true,"volume":0.5}}}""",
            json);
    }

    [Fact]
    public void Unknown_fields_and_types_are_ignored_when_reading()
    {
        var envelope = Envelope.Parse("""{"type":"state.changed","future":1,"data":{"deviceId":"a","state":{"positionMs":3,"isPlaying":false,"newThing":{"x":1}}}}""");
        var data = envelope.Data<StateChangedData>();
        Assert.Equal("a", data.DeviceId);
        Assert.Equal(3, data.State!.PositionMs);
    }

    [Fact]
    public void Live_position_follows_the_anchor()
    {
        var state = new PlaybackState { Track = Samples.Track(duration: 10_000), PositionMs = 2_000, PositionAt = 1_000, IsPlaying = true };
        Assert.Equal(2_000, state.LivePositionMs(1_000));
        Assert.Equal(5_000, state.LivePositionMs(4_000));
        Assert.Equal(10_000, state.LivePositionMs(60_000)); // clamped to the duration
        Assert.Equal(2_000, state.LivePositionMs(500));     // never runs backwards
        Assert.Equal(2_000, (state with { IsPlaying = false }).LivePositionMs(9_000));
    }

    [Fact]
    public void Live_position_moves_at_the_songs_tempo()
    {
        var state = Envelope.Parse("""{"type":"state.changed","data":{"deviceId":"a","state":{"positionMs":2000,"positionAt":1000,"isPlaying":true,"rate":1.5}}}""")
            .Data<StateChangedData>().State!;
        Assert.Equal(5_000, state.LivePositionMs(3_000));
        Assert.Equal(2_000, (state with { IsPlaying = false }).LivePositionMs(3_000));
        Assert.Equal(4_000, (state with { Rate = null }).LivePositionMs(3_000));
        Assert.Equal(1.5, Validation.State(state, 3_000).Rate);
        Assert.Throws<HubRequestException>(() => Validation.State(state with { Rate = 0 }, 3_000));
        Assert.Throws<HubRequestException>(() => Validation.State(state with { Rate = double.NaN }, 3_000));
    }

    [Fact]
    public void Pairing_links_round_trip()
    {
        var link = new PairingUri(new Uri("https://192.168.1.5:7843"), "12345678", "TqPXI0V6+Umw+12BEk3eGBbYpbu0WNtEFSWYl1aBSqo=", "Hub & Co");
        var text = link.ToString();
        Assert.StartsWith("songless://pair?hub=https%3A%2F%2F192.168.1.5%3A7843&code=12345678&fp=", text);
        Assert.True(PairingUri.TryParse(text, out var parsed));
        Assert.Equal(link.HubUrl, parsed!.HubUrl);
        Assert.Equal("12345678", parsed.Code);
        Assert.Equal(link.Fingerprint, parsed.Fingerprint);
        Assert.Equal("Hub & Co", parsed.HubName);
        Assert.False(PairingUri.TryParse("https://example.com/pair?code=1", out _));
        Assert.True(PairingUri.TryParse("songless://pair?hub=http%3A%2F%2Fhub.local%3A7843&code=1234%205678", out var spaced));
        Assert.Equal("12345678", spaced!.Code);
        Assert.Equal("4EA3 D723 457A F949", Fingerprints.Short("TqPXI0V6+Umw+12BEk3eGBbYpbu0WNtEFSWYl1aBSqo="));
    }

    [Fact]
    public void The_pin_is_what_the_swift_recipe_computes_from_the_raw_p256_key()
    {
        using var harness = new EngineHarness();
        using var certificate = Songless.Hub.Hosting.TlsCertificates.LoadOrCreateSelfSigned(harness.Store, NullLogger.Instance);
        // PROTOCOL.md: SecKeyCopyExternalRepresentation gives 04||X||Y; prefix the fixed P-256 SPKI header, SHA-256, base64.
        var q = certificate.GetECDsaPublicKey()!.ExportParameters(false).Q;
        byte[] raw = [0x04, .. q.X!, .. q.Y!];
        byte[] spki = [.. Convert.FromHexString("3059301306072a8648ce3d020106082a8648ce3d030107034200"), .. raw];
        Assert.Equal(certificate.PublicKey.ExportSubjectPublicKeyInfo(), spki);
        Assert.Equal(Songless.Hub.Hosting.TlsCertificates.Pin(certificate), Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(spki)));
        // In UTC: both are local times, and a clock change between them would count as an hour.
        Assert.True(certificate.NotAfter.ToUniversalTime() - certificate.NotBefore.ToUniversalTime() <= TimeSpan.FromDays(826));
        Assert.True(certificate.HasPrivateKey);
    }

    [Fact]
    public void Dns_messages_round_trip()
    {
        var message = new DnsMessage { Id = 7, IsResponse = true, Authoritative = true };
        message.Questions.Add(new DnsQuestion(DnsSd.ServiceName, DnsType.Ptr, UnicastResponse: true));
        message.Answers.Add(new DnsRecord(DnsSd.ServiceName, DnsType.Ptr, 4500) { Target = "My Hub._songless._tcp.local" });
        message.Additionals.Add(new DnsRecord("My Hub._songless._tcp.local", DnsType.Srv, 120, CacheFlush: true) { Port = 7843, Host = "songless-12345678.local" });
        message.Additionals.Add(new DnsRecord("My Hub._songless._tcp.local", DnsType.Txt, 4500, CacheFlush: true) { Text = ["v=1", "tls=1"] });
        message.Additionals.Add(new DnsRecord("songless-12345678.local", DnsType.A, 120, CacheFlush: true) { Address = IPAddress.Parse("192.168.1.5") });

        var decoded = DnsMessage.Decode(message.Encode());
        Assert.Equal(7, decoded.Id);
        Assert.True(decoded.IsResponse);
        Assert.True(decoded.Questions[0].UnicastResponse);
        Assert.Equal("My Hub._songless._tcp.local", decoded.Answers[0].Target);
        Assert.Equal(7843, decoded.Additionals[0].Port);
        Assert.Equal("songless-12345678.local", decoded.Additionals[0].Host);
        Assert.True(decoded.Additionals[0].CacheFlush);
        Assert.Equal(["v=1", "tls=1"], decoded.Additionals[1].Text);
        Assert.Equal(IPAddress.Parse("192.168.1.5"), decoded.Additionals[2].Address);
    }

    [Fact]
    public void Dns_decoder_follows_compression_pointers()
    {
        // Answer: PTR _songless._tcp.local -> "x" + pointer to offset 12 (the question name).
        byte[] packet =
        [
            0, 0, 0x84, 0, 0, 1, 0, 1, 0, 0, 0, 0,
            9, (byte)'_', (byte)'s', (byte)'o', (byte)'n', (byte)'g', (byte)'l', (byte)'e', (byte)'s', (byte)'s',
            4, (byte)'_', (byte)'t', (byte)'c', (byte)'p', 5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0,
            0, 12, 0, 1,
            0xC0, 12, 0, 12, 0, 1, 0, 0, 0x11, 0x94, 0, 4, 1, (byte)'x', 0xC0, 12,
        ];
        var message = DnsMessage.Decode(packet);
        Assert.Equal(DnsSd.ServiceName, message.Questions[0].Name);
        Assert.Equal(DnsSd.ServiceName, message.Answers[0].Name);
        Assert.Equal("x." + DnsSd.ServiceName, message.Answers[0].Target);
        Assert.Throws<FormatException>(() => DnsMessage.Decode(packet.AsSpan(0, 20)));
    }

    [Fact]
    public void Responder_answers_service_queries_and_discovery_reads_them()
    {
        var responder = new MdnsResponder(new MdnsService("Living Room Hub", "songless-abcdef12", 7843, ["v=1", "id=abcdef12", "tls=1", "fp=PIN="]), NullLogger.Instance);
        var query = new DnsMessage { Id = 42 };
        query.Questions.Add(new DnsQuestion(DnsSd.ServiceName, DnsType.Ptr));
        var addresses = new[] { IPAddress.Parse("192.168.1.5") };

        var multicast = responder.BuildResponse(query, addresses, legacyUnicast: false)!;
        Assert.Equal(0, multicast.Id);
        Assert.Empty(multicast.Questions);
        Assert.Equal(DnsType.Ptr, multicast.Answers.Single().Type);
        Assert.Contains(multicast.Additionals, r => r.Type == DnsType.Srv && r.Port == 7843);
        Assert.Contains(multicast.Additionals, r => r.Type == DnsType.A && r.Address!.Equals(addresses[0]));

        var legacy = responder.BuildResponse(query, addresses, legacyUnicast: true)!;
        Assert.Equal(42, legacy.Id);
        Assert.Single(legacy.Questions);
        Assert.All(legacy.Answers.Concat(legacy.Additionals), r => Assert.True(r.Ttl <= 10 && !r.CacheFlush));

        var wire = DnsMessage.Decode(legacy.Encode());
        var hub = Assert.Single(HubDiscovery.Assemble(wire.Answers.Concat(wire.Additionals).ToList()));
        Assert.Equal("Living Room Hub", hub.InstanceName);
        Assert.Equal("abcdef12", hub.HubId);
        Assert.True(hub.Tls);
        Assert.Equal("PIN=", hub.Fingerprint);
        Assert.Equal(new Uri("https://192.168.1.5:7843"), hub.Url);

        var srvQuery = new DnsMessage();
        srvQuery.Questions.Add(new DnsQuestion(responder.InstanceFullName, DnsType.Srv));
        Assert.Equal(DnsType.Srv, responder.BuildResponse(srvQuery, addresses, false)!.Answers.Single().Type);
        var aQuery = new DnsMessage();
        aQuery.Questions.Add(new DnsQuestion(responder.HostFullName, DnsType.A));
        Assert.Equal(DnsType.A, responder.BuildResponse(aQuery, addresses, false)!.Answers.Single().Type);

        var other = new DnsMessage();
        other.Questions.Add(new DnsQuestion("_airplay._tcp.local", DnsType.Ptr));
        Assert.Null(responder.BuildResponse(other, addresses, false));
    }
}
