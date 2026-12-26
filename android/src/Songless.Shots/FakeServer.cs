using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Songless.Hub.Protocol;

/// <summary>A Songless Server on loopback for the checks: the account's door, pairing and the library over real sockets, nothing else. It
/// keeps one library in memory and what it was sent.</summary>
internal sealed class FakeServer : IDisposable
{
    public const string Name = "someone", Password = "made up for the checks";

    private readonly WebApplication _app;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, WebSocket> _sockets = new();
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly HashSet<string> _tokens = [];
    private long _revision;
    private int _signIns;

    public string HubId { get; }
    public Uri Url { get; }
    public List<LoginRequest> Logins { get; } = [];
    public List<DeviceInfo?> Hellos { get; } = [];
    public List<LibraryRecord> Records { get; } = [];
    /// <summary>It never says what is in the library.</summary>
    public volatile bool HoldsSync;
    /// <summary>How long a put takes, and whether the connection breaks instead.</summary>
    public TimeSpan PutTakes { get; set; }
    public volatile bool BreaksPuts;
    /// <summary>The library is full: it refuses every put that isn't removals alone.</summary>
    public volatile bool IsFull;
    /// <summary>The ids that came in puts it refused as full.</summary>
    public ConcurrentDictionary<string, bool> NoRoomFor { get; } = new();
    /// <summary>How long a refused sign-in takes.</summary>
    public TimeSpan RefusalTakes { get; set; }
    /// <summary>Like a connection from the internet.</summary>
    public bool IsOutside { get; init; }
    /// <summary>The next sign-in's answer; null: it checks the password.</summary>
    public (HttpStatusCode Status, ErrorData Error)? Refuses { get; set; }
    public bool IsConnected => !_sockets.IsEmpty;
    public int Puts, Syncs;

    public FakeServer(string id, bool tls = false)
    {
        HubId = id;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen =>
        {
            if (tls) listen.UseHttps(Certificate());
        }));
        _app = builder.Build();
        _app.UseWebSockets();
        _app.Run(AnswerAsync);
        Task.Run(() => _app.StartAsync()).GetAwaiter().GetResult();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Url = new Uri($"{(tls ? "https" : "http")}://127.0.0.1:{new Uri(address).Port}");
    }

    private static X509Certificate2 Certificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Songless Hub", key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    private HubInfo Info => new() { Id = HubId, Name = "Songless Server", Version = "test" };

    private async Task AnswerAsync(HttpContext context)
    {
        var path = context.Request.Path.Value;
        if (path == HubProtocol.WebSocketPath && context.WebSockets.IsWebSocketRequest) await TalkAsync(context);
        else if (path == HubProtocol.InfoPath) await Results.Json(new HubInfoResponse { Id = HubId, Name = Info.Name, Version = "test", Tls = Url.Scheme == "https", SignIn = true }, HubProtocol.Json).ExecuteAsync(context);
        else if (path == HubProtocol.PairPath)
        {
            // Any code is good here.
            var token = $"{HubProtocol.TokenPrefix}{HubId}-paired";
            lock (_gate) _tokens.Add(token);
            await Results.Json(new PairResponse { DeviceId = "me", Token = token, Hub = Info }, HubProtocol.Json).ExecuteAsync(context);
        }
        else if (path == HubProtocol.LoginPath && context.Request.Method == "POST")
        {
            var asked = (await JsonSerializer.DeserializeAsync<LoginRequest>(context.Request.Body, HubProtocol.Json))!;
            lock (_gate) Logins.Add(asked);
            var refused = Refuses ?? (asked.Name == Name && asked.Password == Password ? null : (HttpStatusCode.Unauthorized, new ErrorData { Code = ErrorCodes.InvalidCredentials }));
            if (refused is { } no)
            {
                await Task.Delay(RefusalTakes);
                await Results.Json(new HttpError { Error = no.Error }, HubProtocol.Json, statusCode: (int)no.Status).ExecuteAsync(context);
                return;
            }
            // One device is all this server knows, so it is always the same installation: the token before is void from here on, and its connection hears so before the answer is out.
            await RevokeAsync();
            string token;
            lock (_gate) _tokens.Add(token = $"{HubProtocol.TokenPrefix}{HubId}-{++_signIns}");
            await Task.Delay(300);
            await Results.Json(new LoginResponse { DeviceId = "me", Token = token, Hub = Info, Internet = IsOutside ? true : null, Access = IsOutside ? HubAccess.Library : null }, HubProtocol.Json).ExecuteAsync(context);
        }
        else context.Response.StatusCode = 404;
    }

    /// <summary>The server signs the device out.</summary>
    public async Task RevokeAsync()
    {
        lock (_gate) _tokens.Clear();
        foreach (var (id, socket) in _sockets)
        {
            _sockets.TryRemove(id, out _);
            await SendAsync(socket, Envelope.Create(MessageTypes.Revoked, new RevokedData { Reason = "removed" }));
            await CloseAsync(socket, CloseCodes.Revoked);
        }
    }

    private static async Task CloseAsync(WebSocket socket, int code)
    {
        try { await socket.CloseOutputAsync((WebSocketCloseStatus)code, null, CancellationToken.None); }
        catch (Exception e) when (e is WebSocketException or ObjectDisposedException) { }
    }

    private async Task SendAsync(WebSocket socket, Envelope message)
    {
        await _sending.WaitAsync();
        try { await socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJson()), WebSocketMessageType.Text, true, _stop.Token); }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        finally { _sending.Release(); }
    }

    private async Task TalkAsync(HttpContext context)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var id = context.Connection.Id;
        var buffer = new byte[HubProtocol.MaxMessageBytes];
        try
        {
            while (true)
            {
                var length = 0;
                ValueWebSocketReceiveResult part;
                do
                {
                    part = await socket.ReceiveAsync(buffer.AsMemory(length), _stop.Token);
                    length += part.Count;
                } while (!part.EndOfMessage);
                if (part.MessageType == WebSocketMessageType.Close) return;
                var message = Envelope.Parse(Encoding.UTF8.GetString(buffer, 0, length));
                switch (message.Type)
                {
                    case MessageTypes.Hello:
                        var hello = message.DataAs<HelloData>()!;
                        bool known;
                        lock (_gate)
                        {
                            Hellos.Add(hello.Device);
                            known = _tokens.Contains(hello.Token);
                        }
                        if (!known)
                        {
                            await CloseAsync(socket, CloseCodes.Unauthorized);
                            return;
                        }
                        _sockets[id] = socket;
                        await SendAsync(socket, Envelope.Create(MessageTypes.Welcome, Greeting(), re: message.Id));
                        break;
                    case MessageTypes.LibrarySync:
                        Interlocked.Increment(ref Syncs);
                        if (HoldsSync) break;
                        var since = message.DataAs<LibrarySyncData>()!.Since;
                        await SendAsync(socket, Envelope.Create(MessageTypes.Ok, Page(since), re: message.Id));
                        break;
                    case MessageTypes.LibraryPut:
                        Interlocked.Increment(ref Puts);
                        if (BreaksPuts)
                        {
                            context.Abort();
                            return;
                        }
                        if (PutTakes > TimeSpan.Zero) _ = TakeLaterAsync(socket, message, PutTakes);
                        else await TakeAsync(socket, message);
                        break;
                    case MessageTypes.DeviceRemove:
                        await SendAsync(socket, Envelope.Create(MessageTypes.Ok, re: message.Id));
                        await RevokeAsync();
                        break;
                    case MessageTypes.Ping:
                        await SendAsync(socket, Envelope.Create(MessageTypes.Ok, new PongData { ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, re: message.Id));
                        break;
                    default:
                        await SendAsync(socket, Envelope.Create(MessageTypes.Ok, re: message.Id));
                        break;
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
        {
        }
        finally
        {
            _sockets.TryRemove(id, out _);
        }
    }

    /// <summary>In pages, as the hub does: a device closes the connection over a message of more than 1 MiB.</summary>
    private LibrarySyncResult Page(long since)
    {
        lock (_gate)
        {
            // A record that is sent again goes to the end: they lie in the order of their revisions.
            var (records, characters, more) = (new List<LibraryRecord>(), 0, false);
            foreach (var record in Records.Where(r => r.Revision > since))
            {
                characters += record.Data is { } data ? data.GetRawText().Length : 0;
                if (more = records.Count > 0 && (records.Count >= 500 || characters > 200_000)) break;
                records.Add(record);
            }
            return new() { Records = records, Revision = more ? records[^1].Revision : Math.Max(since, _revision), More = more, Library = "library-" + HubId };
        }
    }

    private async Task TakeLaterAsync(WebSocket socket, Envelope message, TimeSpan after)
    {
        try { await Task.Delay(after, _stop.Token); }
        catch (OperationCanceledException) { return; }
        // Gone meanwhile, before it was all there.
        if (socket.State == WebSocketState.Open) await TakeAsync(socket, message);
    }

    private async Task TakeAsync(WebSocket socket, Envelope message)
    {
        var records = message.DataAs<LibraryPutData>()!.Records;
        if (IsFull && !records.All(r => r.Deleted))
        {
            foreach (var record in records) NoRoomFor[record.Id] = true;
            await SendAsync(socket, Envelope.Create(MessageTypes.Error, new ErrorData { Code = ErrorCodes.LibraryFull, Message = "the library is full" }, re: message.Id));
            return;
        }
        lock (_gate)
            foreach (var record in records)
            {
                Records.RemoveAll(r => r.Collection == record.Collection && r.Id == record.Id);
                Records.Add(record with { Revision = ++_revision });
            }
        await SendAsync(socket, Envelope.Create(MessageTypes.Ok, new LibraryPutResult { Revision = _revision, Applied = records.Count }, re: message.Id));
    }

    private WelcomeData Greeting() => new()
    {
        Protocol = HubProtocol.Version, DeviceId = "me", Hub = Info, ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), HeartbeatSeconds = 15, PresenceTimeoutSeconds = 45,
        Features = [HubFeatures.Library], Internet = IsOutside ? true : null, Access = IsOutside ? HubAccess.Library : null,
        Snapshot = new Snapshot { Devices = [new DeviceView { Id = "me", Name = "My Phone", Kind = DeviceKinds.Android, Online = true }] },
    };

    public void Dispose()
    {
        _stop.Cancel();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Task.Run(() => _app.StopAsync(limit.Token)).GetAwaiter().GetResult();
        Task.Run(() => _app.DisposeAsync().AsTask()).GetAwaiter().GetResult();
    }
}
