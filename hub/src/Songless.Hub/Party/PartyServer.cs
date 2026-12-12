using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Songless.Hub.Party;

/// <summary>
/// The page of a party and what it asks for, on a port of its own: it has nothing to do with the hub's, and nothing of the
/// hub or the library can be reached through it. Only for private networks: other connections are dropped before anything is
/// read, and a request has to name a private address as its host (so no web page elsewhere can point its name here). All
/// but the empty page needs the party's key, which a guest has from the QR code, in a header: no cookies, so no other
/// page can act for a guest. It runs only while the party does.
/// </summary>
internal sealed class PartyServer : IAsyncDisposable
{
    public const int DefaultPort = 7847;
    /// <summary>Other programs (or a second hub on this machine) may have the port: the next ones are tried.</summary>
    private const int PortsTried = 5;
    private const int MaxBody = 4 * 1024;
    /// <summary>The page asks again at least this often; what changes is told at once.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(25);

    private readonly WebApplication _app;
    private readonly PartyRoom _room;
    private readonly PartySearch _search;
    private readonly ILogger _log;

    private PartyServer(WebApplication app, PartyRoom room, PartySearch search, ILogger log) => (_app, _room, _search, _log) = (app, room, search, log);

    public int Port { get; private set; }

    /// <param name="port">0 takes a free one (tests).</param>
    /// <param name="loopback">Only this machine (tests, demo runs).</param>
    public static async Task<PartyServer> StartAsync(PartyRoom room, PartySearch search, int port, bool loopback, ILogger log)
    {
        for (var tried = 0; ; tried++)
        {
            try
            {
                return await TryStartAsync(room, search, port == 0 ? 0 : port + tried, loopback, log).ConfigureAwait(false);
            }
            catch (IOException e) when (port != 0 && tried + 1 < PortsTried)
            {
                log.LogInformation("Port {Port} is taken ({Error}), trying the next one for the party", port + tried, e.GetType().Name);
            }
        }
    }

    private static async Task<PartyServer> TryStartAsync(PartyRoom room, PartySearch search, int port, bool loopback, ILogger log)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(PartyServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
            Args = [],
        });
        // What guests search for and their addresses are nobody's business: the web server's own logs stay off.
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(1));
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = MaxBody;
            kestrel.Limits.MaxConcurrentConnections = 4 * PartyRoom.MaxGuests;
            kestrel.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            kestrel.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(60);
            void Configure(ListenOptions listen)
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.Use(next => connection =>
                {
                    if (PrivateNetwork.Contains((connection.RemoteEndPoint as IPEndPoint)?.Address) && PrivateNetwork.Contains((connection.LocalEndPoint as IPEndPoint)?.Address))
                        return next(connection);
                    connection.Abort();
                    return Task.CompletedTask;
                });
            }
            if (loopback) kestrel.Listen(IPAddress.Loopback, port, Configure);
            else kestrel.ListenAnyIP(port, Configure);
        });
        var app = builder.Build();
        var server = new PartyServer(app, room, search, log);
        app.Run(server.HandleAsync);
        try
        {
            await app.StartAsync().ConfigureAwait(false);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        server.Port = addresses.Select(a => new Uri(a.Replace("[::]", "localhost", StringComparison.Ordinal).Replace("*", "localhost", StringComparison.Ordinal)).Port).FirstOrDefault(port);
        return server;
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

    // MARK: Requests

    private async Task HandleAsync(HttpContext context)
    {
        var (request, response) = (context.Request, context.Response);
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.XFrameOptions = "DENY";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
        response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        // Only its own script and style; pictures are the covers of the songs, from the music service.
        response.Headers.ContentSecurityPolicy =
            "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' https:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        var source = context.Connection.RemoteIpAddress is { } address ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString() : "";
        try
        {
            if (!IsForHere(request))
            {
                await RefuseAsync(response, 403, PartyRefusals.Bad).ConfigureAwait(false);
                return;
            }
            if (!_room.Allows(source)) throw new PartyRefusedException(PartyRefusals.Slow);
            await AnswerAsync(context, source).ConfigureAwait(false);
        }
        catch (PartyRefusedException e)
        {
            if (!response.HasStarted) await RefuseAsync(response, StatusOf(e.Code), e.Code).ConfigureAwait(false);
        }
        catch (Exception e) when (e is JsonException or Microsoft.AspNetCore.Http.BadHttpRequestException)
        {
            if (!response.HasStarted) await RefuseAsync(response, 400, PartyRefusals.Bad).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The guest closed the page.
        }
        catch (Exception e)
        {
            _log.LogError(e, "A request of a party guest failed");
            if (!response.HasStarted) await RefuseAsync(response, 500, PartyRefusals.Bad).ConfigureAwait(false);
        }
    }

    private async Task AnswerAsync(HttpContext context, string source)
    {
        var (request, response) = (context.Request, context.Response);
        var path = request.Path.Value ?? "";
        if (HttpMethods.IsGet(request.Method))
        {
            // The page is the same for everyone and says nothing about the party: the rest it asks for with its key.
            switch (path)
            {
                case "/": await FileAsync(response, "party.html", "text/html; charset=utf-8").ConfigureAwait(false); return;
                case "/party.css": await FileAsync(response, "party.css", "text/css; charset=utf-8").ConfigureAwait(false); return;
                case "/party.js": await FileAsync(response, "party.js", "text/javascript; charset=utf-8").ConfigureAwait(false); return;
                case "/icon.svg": await FileAsync(response, "party.svg", "image/svg+xml").ConfigureAwait(false); return;
            }
        }
        if (!path.StartsWith("/api/", StringComparison.Ordinal))
        {
            await RefuseAsync(response, 404, PartyRefusals.Bad).ConfigureAwait(false);
            return;
        }
        _room.CheckKey(Header(request, "X-Party"), source);
        var guest = Header(request, "X-Guest");
        switch (path)
        {
            case "/api/state" when HttpMethods.IsGet(request.Method):
                long.TryParse(request.Query["v"].ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seen);
                var view = await _room.ViewAsync(guest, seen, LongestWait, context.RequestAborted).ConfigureAwait(false);
                await JsonAsync(response, 200, view, PartyJson.Default.PartyView).ConfigureAwait(false);
                return;
            case "/api/join" when HttpMethods.IsPost(request.Method):
                var join = await BodyAsync(request, PartyJson.Default.PartyJoinRequest).ConfigureAwait(false);
                var (_, key, name) = _room.Join(join.Name, source);
                await JsonAsync(response, 200, new PartyJoined { Key = key, Name = name }, PartyJson.Default.PartyJoined).ConfigureAwait(false);
                return;
            case "/api/search" when HttpMethods.IsPost(request.Method):
                var search = await BodyAsync(request, PartyJson.Default.PartySearchRequest).ConfigureAwait(false);
                if (PartySearch.Clean(search.Query) is not { } query) throw new PartyRefusedException(PartyRefusals.Bad);
                _room.CountSearch(guest);
                var found = await _search.FindAsync(query).ConfigureAwait(false);
                await JsonAsync(response, 200, new PartyFound { Songs = _room.Offer(guest, found) }, PartyJson.Default.PartyFound).ConfigureAwait(false);
                return;
            case "/api/wish" when HttpMethods.IsPost(request.Method):
                var wish = await BodyAsync(request, PartyJson.Default.PartyWishRequest).ConfigureAwait(false);
                await JsonAsync(response, 200, new PartyWished { Status = _room.MakeWish(guest, wish.Ref) }, PartyJson.Default.PartyWished).ConfigureAwait(false);
                return;
            case "/api/vote" when HttpMethods.IsPost(request.Method):
                var vote = await BodyAsync(request, PartyJson.Default.PartyVoteRequest).ConfigureAwait(false);
                _room.Vote(guest, vote.Wish, vote.On);
                response.StatusCode = 204;
                return;
            case "/api/withdraw" when HttpMethods.IsPost(request.Method):
                var back = await BodyAsync(request, PartyJson.Default.PartyVoteRequest).ConfigureAwait(false);
                _room.Withdraw(guest, back.Wish);
                response.StatusCode = 204;
                return;
            default:
                await RefuseAsync(response, 404, PartyRefusals.Bad).ConfigureAwait(false);
                return;
        }
    }

    /// <summary>The host it names is a private address with this port, and no other site sent it.</summary>
    private bool IsForHere(HttpRequest request)
    {
        var host = request.Host.Value;
        if (!PrivateNetwork.IsHost(host, Port)) return false;
        var origin = request.Headers.Origin;
        if (origin.Count > 1 || (origin.Count == 1 && origin[0] != "http://" + host)) return false;
        var site = request.Headers["Sec-Fetch-Site"];
        // "none" and "cross-site": the page itself, opened from the camera or a message.
        return site.Count == 0 || (site.Count == 1 && (site[0] is "same-origin" or "none" || request.Path == "/"));
    }

    private static string? Header(HttpRequest request, string name)
    {
        var header = request.Headers[name];
        return header.Count == 1 ? header[0] : null;
    }

    /// <summary>JSON only: a form on another page can't send that without asking first (and isn't answered then).</summary>
    private static async Task<T> BodyAsync<T>(HttpRequest request, JsonTypeInfo<T> type) where T : class
    {
        if (!request.HasJsonContentType()) throw new PartyRefusedException(PartyRefusals.Bad);
        return await JsonSerializer.DeserializeAsync(request.Body, type, request.HttpContext.RequestAborted).ConfigureAwait(false) ?? throw new PartyRefusedException(PartyRefusals.Bad);
    }

    private static int StatusOf(string refusal) => refusal switch
    {
        PartyRefusals.Ended => 410,
        PartyRefusals.Link or PartyRefusals.Join => 401,
        PartyRefusals.Blocked => 403,
        PartyRefusals.Slow => 429,
        PartyRefusals.Search => 502,
        PartyRefusals.Bad or PartyRefusals.Name => 400,
        _ => 409,
    };

    private static Task RefuseAsync(HttpResponse response, int status, string code) =>
        JsonAsync(response, status, new PartyRefused { Error = code }, PartyJson.Default.PartyRefused);

    private static Task JsonAsync<T>(HttpResponse response, int status, T body, JsonTypeInfo<T> type)
    {
        response.StatusCode = status;
        return response.WriteAsJsonAsync(body, type);
    }

    private static async Task FileAsync(HttpResponse response, string name, string type)
    {
        response.ContentType = type;
        await using var file = typeof(PartyServer).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException(name);
        response.ContentLength = file.Length;
        await file.CopyToAsync(response.Body).ConfigureAwait(false);
    }
}
