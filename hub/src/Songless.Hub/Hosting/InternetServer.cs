using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;

namespace Songless.Hub.Hosting;

/// <summary>
/// The way in from the internet, on a port of its own behind a proxy or tunnel that ends TLS: signing in and the WebSocket.
/// Everything else gets the same empty 404, and so does whoever comes without that proxy. It says neither what it is nor what
/// the hub is called, and it believes no header about who is asking: which door somebody came through is the port.
/// </summary>
internal sealed class InternetServer : IAsyncDisposable
{
    public const int MaxConnections = 256, MaxUpgraded = 128;
    private const string Source = "internet";

    private readonly WebApplication _app;
    private readonly HubEngine _engine;

    private InternetServer(WebApplication app, HubEngine engine) => (_app, _engine) = (app, engine);

    public int Port { get; private set; }

    public static async Task<InternetServer> StartAsync(HubEngine engine, HubOptions options, CancellationToken stop)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(InternetServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
            Args = [],
        });
        // The web server's own lines would let strangers fill the log.
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(4));
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = LoginEndpoint.MaxBody;
            kestrel.Limits.MaxConcurrentConnections = MaxConnections;
            kestrel.Limits.MaxConcurrentUpgradedConnections = MaxUpgraded;
            kestrel.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            kestrel.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
            static void Configure(ListenOptions listen) => listen.Protocols = HttpProtocols.Http1;
            switch ((options.InternetBindAddress ?? (options.InContainer ? "*" : "127.0.0.1")).Trim())
            {
                case "*" or "" or "0.0.0.0" or "::":
                    kestrel.ListenAnyIP(options.InternetPort, Configure);
                    break;
                case "localhost":
                    kestrel.ListenLocalhost(options.InternetPort, Configure);
                    break;
                case var address:
                    kestrel.Listen(IPAddress.Parse(address), options.InternetPort, Configure);
                    break;
            }
        });
        var app = builder.Build();
        var server = new InternetServer(app, engine);
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
        app.Run(server.HandleAsync);
        try
        {
            await app.StartAsync(stop).ConfigureAwait(false);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        server.Port = addresses.Select(a => new Uri(a.Replace("[::]", "localhost", StringComparison.Ordinal).Replace("*", "localhost", StringComparison.Ordinal)).Port)
            .FirstOrDefault(options.InternetPort);
        return server;
    }

    private Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        if (request.Headers["X-Forwarded-Proto"] is [{ } scheme] && scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            if (request.Path.Equals(HubProtocol.LoginPath, StringComparison.Ordinal))
            {
                if (HttpMethods.IsGet(request.Method)) return LoginEndpoint.AskedAsync(context);
                if (HttpMethods.IsPost(request.Method)) return LoginEndpoint.SignInAsync(context, _engine, HubDoor.Internet, Source);
            }
            else if (request.Path.Equals(HubProtocol.WebSocketPath, StringComparison.Ordinal) && context.WebSockets.IsWebSocketRequest) return ConnectAsync(context);
        }
        context.Response.StatusCode = 404;
        return Task.CompletedTask;
    }

    private async Task ConnectAsync(HttpContext context)
    {
        System.Net.WebSockets.WebSocket socket;
        try
        {
            socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            context.Response.StatusCode = 503; // all places taken (MaxUpgraded)
            return;
        }
        using (socket)
        {
            var peer = new WebSocketPeer(socket);
            var session = _engine.Open(peer, Source, HubDoor.Internet);
            await peer.RunAsync(_engine, session, context.RequestAborted).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _app.StopAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
