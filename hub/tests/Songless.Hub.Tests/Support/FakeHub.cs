using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Songless.Hub.Client;
using Songless.Hub.Hosting;
using Songless.Hub.Protocol;

namespace Songless.Hub.Tests.Support;

/// <summary>Answers on loopback what a test tells it to, over real sockets: a hub at home, one behind an internet address, or
/// something that isn't one. Keeps everything it was sent.</summary>
internal sealed class FakeHub : IAsyncDisposable
{
    private WebApplication _app = null!;
    private readonly CancellationTokenSource _stop = new();

    public string HubId { get; set; } = "hub-1";
    /// <summary>Null: /v1/info isn't there, as on the internet port.</summary>
    public Func<HubInfoResponse?> Info { get; set; } = () => null;
    /// <summary>What GET /v1/login says; null: it isn't there.</summary>
    public HttpStatusCode? LoginAsked { get; set; }
    public Func<HttpContext, IResult>? Login { get; set; }
    /// <summary>Null: no WebSocket here.</summary>
    public Func<WelcomeData>? Welcome { get; set; }

    /// <summary>"GET /v1/info", with the body behind it when there is one.</summary>
    public ConcurrentQueue<string> Requests { get; } = new();
    /// <summary>What came over WebSockets, hello included.</summary>
    public ConcurrentQueue<Envelope> Messages { get; } = new();

    public int Port { get; private set; }
    public string? Pin { get; private set; }
    public Uri Url => new($"{(Pin is null ? "http" : "https")}://127.0.0.1:{Port}");

    public WelcomeData Greeting(bool internet = false) => new()
    {
        Protocol = HubProtocol.Version, DeviceId = "me", Hub = new HubInfo { Id = HubId, Name = "Songless Server", Version = "test" },
        ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), HeartbeatSeconds = 15, PresenceTimeoutSeconds = 45,
        Features = [HubFeatures.Library],
        Internet = internet ? true : null, Access = internet ? HubAccess.Library : null,
    };

    /// <summary>A hub at home that says hello to everyone.</summary>
    public FakeHub AtHome()
    {
        Info = () => new HubInfoResponse { Id = HubId, Name = "Songless Server", Version = "test", Tls = true, SignIn = true };
        Welcome = () => Greeting();
        return this;
    }

    public FakeHub OnTheInternet(Func<WelcomeData, WelcomeData>? more = null)
    {
        LoginAsked = HttpStatusCode.NoContent;
        Welcome = () => more is null ? Greeting(internet: true) : more(Greeting(internet: true));
        return this;
    }

    public static X509Certificate2 NewCertificate()
    {
        using var harness = new EngineHarness();
        return TlsCertificates.LoadOrCreateSelfSigned(harness.Store, NullLogger.Instance);
    }

    /// <summary>Stands in for the system's check, which trusts no certificate a test can make.</summary>
    public RemoteCertificateValidationCallback Trusted => (_, certificate, _, _) => certificate is not null && HubPairing.Pin(certificate) == Pin;

    public async Task<FakeHub> StartAsync(X509Certificate2? certificate = null, int port = 0)
    {
        Pin = certificate is null ? null : HubPairing.Pin(certificate);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, port, listen =>
        {
            if (certificate is not null) listen.UseHttps(certificate);
        }));
        _app = builder.Build();
        _app.UseWebSockets();
        _app.Run(AnswerAsync);
        await _app.StartAsync();
        Port = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        return this;
    }

    private async Task AnswerAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body);
        var body = context.WebSockets.IsWebSocketRequest ? "" : await reader.ReadToEndAsync();
        Requests.Enqueue($"{context.Request.Method} {context.Request.Path} {body}".TrimEnd());
        var answer = (context.Request.Method, context.Request.Path.Value) switch
        {
            ("GET", HubProtocol.InfoPath) when Info() is { } info => Results.Json(info, HubProtocol.Json),
            ("GET", HubProtocol.LoginPath) when LoginAsked is { } status => Results.StatusCode((int)status),
            ("POST", HubProtocol.LoginPath) when Login is { } login => login(context),
            _ => null,
        };
        if (answer is not null) await answer.ExecuteAsync(context);
        else if (context.Request.Path == HubProtocol.WebSocketPath && context.WebSockets.IsWebSocketRequest && Welcome is { } welcome) await TalkAsync(context, welcome);
        else context.Response.StatusCode = 404;
    }

    private async Task TalkAsync(HttpContext context, Func<WelcomeData> welcome)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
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
                Messages.Enqueue(message);
                var reply = message.Type switch
                {
                    MessageTypes.Hello => Envelope.Create(MessageTypes.Welcome, welcome(), re: message.Id),
                    MessageTypes.Ping => Envelope.Create(MessageTypes.Ok, new PongData { ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, re: message.Id),
                    _ => Envelope.Create(MessageTypes.Ok, re: message.Id),
                };
                await socket.SendAsync(Encoding.UTF8.GetBytes(reply.ToJson()), WebSocketMessageType.Text, true, _stop.Token);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
