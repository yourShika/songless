using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;

namespace Songless.Hub.Tests.Support;

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
    public long NowMs => _now.ToUnixTimeMilliseconds();
}

/// <summary>Keeps what is logged.</summary>
internal sealed class ListLogger : ILogger, ILoggerFactory
{
    private readonly List<string> _lines = [];
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines) return [.. _lines];
        }
    }
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        lock (_lines) _lines.Add(formatter(state, exception) + exception);
    }
    public ILogger CreateLogger(string categoryName) => this;
    public void AddProvider(ILoggerProvider provider)
    {
    }
    public void Dispose()
    {
    }
}

/// <summary>Captures what the engine sends to one connection.</summary>
internal sealed class FakePeer : IHubPeer
{
    private readonly Channel<Envelope> _messages = Channel.CreateUnbounded<Envelope>();
    public List<Envelope> All { get; } = [];
    public int? CloseCode { get; private set; }
    public string? CloseReason { get; private set; }
    public bool Full { get; set; }

    public bool TrySend(string json)
    {
        if (Full || CloseCode is not null) return false;
        var envelope = Envelope.Parse(json);
        lock (All) All.Add(envelope);
        _messages.Writer.TryWrite(envelope);
        return true;
    }

    public void Close(int code, string reason)
    {
        CloseCode ??= code;
        CloseReason ??= reason;
    }

    public bool Aborted { get; private set; }
    public void Abort() => Aborted = true;

    /// <summary>The next message (skipping none). Fails after 5 s.</summary>
    public async Task<Envelope> NextAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
        return await _messages.Reader.ReadAsync(cts.Token);
    }

    /// <summary>The next message of <paramref name="type"/>, skipping others.</summary>
    public async Task<Envelope> NextAsync(string type, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            var message = await _messages.Reader.ReadAsync(cts.Token);
            if (message.Type == type) return message;
        }
    }

    /// <summary>Messages already received, without waiting.</summary>
    public List<Envelope> Drain()
    {
        var list = new List<Envelope>();
        while (_messages.Reader.TryRead(out var message)) list.Add(message);
        return list;
    }
}

internal sealed class FakeDevice(HubEngine engine, HubSession session, FakePeer peer, string id)
{
    public HubEngine Engine { get; } = engine;
    public HubSession Session { get; } = session;
    public FakePeer Peer { get; } = peer;
    public string Id { get; } = id;
    public WelcomeData? Welcome { get; set; }

    public void Send(string type, object? data = null, string? id = null) =>
        Engine.Handle(Session, (data is null ? Envelope.Create(type, id: id) : Envelope.Create(type, data, id: id)).ToJson());

    public void SendRaw(string json) => Engine.Handle(Session, json);

    public Task<Envelope> NextAsync(string type) => Peer.NextAsync(type);

    /// <summary>Waits for the reply to request <paramref name="id"/>.</summary>
    public async Task<Envelope> ReplyAsync(string id, TimeSpan? timeout = null) => (await RepliesAsync([id], timeout))[id];

    /// <summary>Waits for the replies to several requests, in whatever order they come.</summary>
    public async Task<Dictionary<string, Envelope>> RepliesAsync(string[] ids, TimeSpan? timeout = null)
    {
        var replies = new Dictionary<string, Envelope>();
        while (replies.Count < ids.Length)
        {
            var message = await Peer.NextAsync(timeout);
            if (message.Re is { } re && ids.Contains(re) && message.Type is MessageTypes.Ok or MessageTypes.Error) replies[re] = message;
        }
        return replies;
    }

    public void Disconnect() => Engine.Closed(Session);
}

/// <summary>An engine on a temporary data directory with a manual clock.</summary>
internal sealed class EngineHarness : IDisposable
{
    public string Directory { get; } = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));
    public ManualTime Time { get; } = new(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
    public HubOptions Options { get; }
    public HubStore Store { get; private set; }
    public HubEngine Engine { get; private set; }
    public List<PairingCodeData> CodesCreated { get; } = [];
    public ListLogger Log { get; } = new();

    public EngineHarness(Action<HubOptions>? configure = null)
    {
        Options = new HubOptions { DataDirectory = Directory, TimeProvider = Time, PairingCodeWhenEmpty = false, Mdns = false, PasswordIterations = 100 };
        configure?.Invoke(Options);
        Store = HubStore.Open(Directory, "Test Hub");
        Engine = NewEngine();
    }

    private HubEngine NewEngine()
    {
        var engine = new HubEngine(Store, Options, Log) { PublicUrl = new Uri("http://192.168.1.2:7843") };
        engine.PairingCodeCreated += (data, _) => { lock (CodesCreated) CodesCreated.Add(data); };
        return engine;
    }

    /// <summary>A new engine over the same data directory (a hub restart).</summary>
    public void Restart()
    {
        Engine.Shutdown();
        Store = HubStore.Open(Directory, null);
        Engine = NewEngine();
    }

    public (string Id, string Token) Pair(string name = "Phone", string kind = DeviceKinds.IPhone, string source = "10.0.0.1")
    {
        var code = Engine.CreatePairingCode("test").Code;
        var outcome = Engine.Pair(new PairRequest { Code = code, Device = new DeviceInfo { Name = name, Kind = kind, Model = "Model1", AppVersion = "1.0" } }, source);
        Assert.Equal(200, outcome.Status);
        return (outcome.Response!.DeviceId, outcome.Response.Token);
    }

    public FakeDevice Open(string source = "10.0.0.1", HubDoor door = HubDoor.Home)
    {
        var peer = new FakePeer();
        var session = Engine.Open(peer, source, door);
        return new FakeDevice(Engine, session, peer, "");
    }

    /// <summary>Pairs and connects a device; returns it after the welcome.</summary>
    public async Task<FakeDevice> ConnectAsync(string name = "Phone", string kind = DeviceKinds.IPhone, params string[] commands)
    {
        var (id, token) = Pair(name, kind);
        return await ConnectExistingAsync(id, token, commands);
    }

    public Task<FakeDevice> ConnectExistingAsync(string id, string token, params string[] commands) => ConnectExistingAsync(HubDoor.Home, id, token, commands);

    public async Task<FakeDevice> ConnectExistingAsync(HubDoor door, string id, string token, params string[] commands)
    {
        var peer = new FakePeer();
        var session = Engine.Open(peer, "10.0.0.9", door);
        var device = new FakeDevice(Engine, session, peer, id);
        device.Send(MessageTypes.Hello, new HelloData
        {
            Token = token,
            Protocol = HubProtocol.Version,
            Device = commands.Length == 0 ? null : new DeviceInfo { Commands = [.. commands] },
        }, "h");
        var welcome = await peer.NextAsync(MessageTypes.Welcome);
        device.Welcome = welcome.DataAs<WelcomeData>();
        Assert.Equal(id, device.Welcome!.DeviceId);
        return device;
    }

    public void Dispose()
    {
        Engine.Shutdown();
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

internal static class Samples
{
    public static Track Track(string id = "dQw4w9WgXcQ", long duration = 213_000) => new()
    {
        Id = id,
        Provider = Providers.YouTubeMusic,
        Title = "Never Gonna Give You Up",
        Artists = [new ArtistRef { Name = "Rick Astley", Id = "UCuAXFkgsw1L7xaCfnd5JJOw" }],
        Album = new AlbumRef { Title = "Whenever You Need Somebody" },
        ArtworkUrl = "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg",
        DurationMs = duration,
    };

    public static PlaybackState Playing(long position = 30_000, bool playing = true) => new()
    {
        Track = Track(),
        PositionMs = position,
        IsPlaying = playing,
        Volume = 0.5,
        Queue = new QueueSnapshot { Tracks = [Track("a"), Track(), Track("c")], Index = 1, Total = 3 },
    };

    public static T Data<T>(this Envelope envelope) where T : class =>
        envelope.DataAs<T>() ?? throw new InvalidOperationException($"{envelope.Type} has no {typeof(T).Name}: {JsonSerializer.Serialize(envelope)}");
}
