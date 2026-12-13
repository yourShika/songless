using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenMusic.Core;

namespace OpenMusic.LocalApi;

/// <summary>What the server asks of the app. Called from worker threads.</summary>
public interface ILocalHost
{
    /// <summary>Runs a command (false: not possible right now, such as a like with nothing playing).</summary>
    Task<bool> RunAsync(LocalCommand command);
    /// <summary>The playing song's cover as a PNG, null when there is none.</summary>
    Task<byte[]?> CoverAsync();
    void Log(string line);
}

/// <summary>
/// The local interface: 127.0.0.1 only, so nothing outside this PC reaches it. A web page open in a browser on this PC
/// could try, so every request must name this address as its host (a page can point its own name here) and must not come
/// from another site, and everything but the empty overlay page needs a token.
/// </summary>
public sealed class LocalServer : IAsyncDisposable
{
    public const int DefaultPort = 7845;
    private const int MaxBody = 8 * 1024, MaxSockets = 16;
    private const string CommandPath = "/api/command/";
    /// <summary>Changes that come at once (a new song: title, cover, queue) go out together.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(40);

    private readonly WebApplication _app;
    private readonly ILocalHost _host;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Channel<bool>, bool> _listeners = new();
    private volatile LocalStatus _status;
    private volatile LocalTokens _tokens;
    private int _sockets;
    private HashSet<string> _hosts = [];
    private HashSet<string> _origins = [];

    private LocalServer(WebApplication app, ILocalHost host, LocalTokens tokens, LocalStatus status) =>
        (_app, _host, _tokens, _status) = (app, host, tokens, status);

    public int Port { get; private set; }

    /// <summary>Throws an <see cref="IOException"/> when the port is taken. Port 0 takes a free one (tests).</summary>
    public static async Task<LocalServer> StartAsync(ILocalHost host, LocalTokens tokens, LocalStatus status, int port = DefaultPort)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(LocalServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
            Args = [],
        });
        // Requests carry tokens in their addresses: the web server's own logs stay off.
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(1));
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = MaxBody;
            kestrel.Limits.MaxConcurrentConnections = 64;
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            kestrel.Listen(IPAddress.Loopback, port, listen => listen.Protocols = HttpProtocols.Http1);
        });
        var app = builder.Build();
        var server = new LocalServer(app, host, tokens, status);
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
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
        server.Port = addresses.Select(a => new Uri(a).Port).FirstOrDefault(port);
        server._origins = [$"http://127.0.0.1:{server.Port}", $"http://localhost:{server.Port}"];
        server._hosts = [$"127.0.0.1:{server.Port}", $"localhost:{server.Port}"];
        return server;
    }

    /// <summary>Something changed, or a few seconds of playing went by: everyone who listens hears of it.</summary>
    public void Publish(LocalStatus status)
    {
        _status = status;
        Notify();
    }

    /// <summary>New tokens count at once; whoever is connected with an old one is let go.</summary>
    public void Replace(LocalTokens tokens)
    {
        _tokens = tokens;
        Notify();
    }

    private void Notify()
    {
        foreach (var listener in _listeners.Keys) listener.Writer.TryWrite(true);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try { await _app.StopAsync().ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        await _app.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    // MARK: Requests

    private async Task HandleAsync(HttpContext context)
    {
        var (request, response) = (context.Request, context.Response);
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        if (!IsFromHere(request))
        {
            await FailAsync(response, 403, "only for programs on this PC").ConfigureAwait(false);
            return;
        }
        var path = request.Path.Value?.TrimEnd('/').ToLowerInvariant() ?? "";
        var read = HttpMethods.IsGet(request.Method);
        switch (path)
        {
            case "" when read:
                response.ContentType = "text/plain; charset=utf-8";
                await response.WriteAsync($"{ProductInfo.Name}: the local interface. Commands and examples: docs/local-api.md in the project.\n").ConfigureAwait(false);
                return;
            // The overlay page shows nothing by itself: what plays, it asks for with its token.
            case "/overlay" when read: await FileAsync(response, "overlay.html", "text/html; charset=utf-8").ConfigureAwait(false); return;
            case "/overlay.css" when read: await FileAsync(response, "overlay.css", "text/css; charset=utf-8").ConfigureAwait(false); return;
            case "/overlay.js" when read: await FileAsync(response, "overlay.js", "text/javascript; charset=utf-8").ConfigureAwait(false); return;
        }
        if (!path.StartsWith("/api/", StringComparison.Ordinal))
        {
            await FailAsync(response, 404, "no such page").ConfigureAwait(false);
            return;
        }
        var token = TokenOf(request);
        var access = _tokens.AccessOf(token);
        if (access == LocalAccess.None)
        {
            await FailAsync(response, 401, "a token is needed (Settings, Stream Deck & OBS)").ConfigureAwait(false);
            return;
        }
        switch (path)
        {
            case "/api/status":
                if (!read) break;
                response.StatusCode = 200;
                await response.WriteAsJsonAsync(_status.For(access, DateTimeOffset.UtcNow), LocalJson.Default.LocalStatus).ConfigureAwait(false);
                return;
            case "/api/cover":
                if (!read) break;
                await CoverAsync(response, access).ConfigureAwait(false);
                return;
            case "/api/ws":
                if (context.WebSockets.IsWebSocketRequest) await ListenAsync(context, token!, access).ConfigureAwait(false);
                else await FailAsync(response, 400, "open this one as a WebSocket").ConfigureAwait(false);
                return;
            case "/api/command":
            case var command when command.StartsWith(CommandPath, StringComparison.Ordinal):
                // GET too: a Stream Deck key can only open an address. The token and the checks above keep web pages out.
                if (!read && !HttpMethods.IsPost(request.Method)) break;
                await CommandAsync(request, response, path, access).ConfigureAwait(false);
                return;
            default:
                await FailAsync(response, 404, "no such page").ConfigureAwait(false);
                return;
        }
        await FailAsync(response, 405, "not with this method").ConfigureAwait(false);
    }

    /// <summary>The address asked for is this one (not a name some page points here), and no other site sent the request.</summary>
    private bool IsFromHere(HttpRequest request)
    {
        if (!_hosts.Contains(request.Host.Value?.ToLowerInvariant() ?? "")) return false;
        var origin = request.Headers.Origin;
        if (origin.Count > 1 || (origin.Count == 1 && !_origins.Contains(origin[0]?.ToLowerInvariant() ?? ""))) return false;
        var site = request.Headers["Sec-Fetch-Site"];
        return site.Count == 0 || (site.Count == 1 && site[0] is "same-origin" or "none");
    }

    /// <summary>"Authorization: Bearer …", or ?token= where a program can only open an address.</summary>
    private static string? TokenOf(HttpRequest request)
    {
        const string bearer = "Bearer ";
        var header = request.Headers.Authorization;
        if (header.Count == 1 && header[0] is { } value && value.StartsWith(bearer, StringComparison.OrdinalIgnoreCase)) return value[bearer.Length..].Trim();
        var token = request.Query["token"];
        return token.Count == 1 ? token[0] : null;
    }

    private async Task CommandAsync(HttpRequest request, HttpResponse response, string path, LocalAccess access)
    {
        if (access != LocalAccess.Control)
        {
            await FailAsync(response, 403, "this token may only look").ConfigureAwait(false);
            return;
        }
        var name = path.Length > CommandPath.Length ? path[CommandPath.Length..] : "";
        IReadOnlyDictionary<string, string> query;
        if (name.Length > 0)
        {
            query = request.Query.Where(p => p.Key != "token").ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);
        }
        else
        {
            // JSON only: a form on a web page can't send that without asking first.
            if (!request.HasJsonContentType() || await ReadAsync(request).ConfigureAwait(false) is not { } body || LocalCommand.FromJson(body) is not { } asked)
            {
                await FailAsync(response, 400, "ask for /api/command/next, or post {\"command\": \"next\"} as JSON").ConfigureAwait(false);
                return;
            }
            (name, query, _) = asked;
        }
        var (status, result) = await RunAsync(name, query).ConfigureAwait(false);
        response.StatusCode = status;
        await response.WriteAsJsonAsync(result, LocalJson.Default.LocalResult).ConfigureAwait(false);
    }

    private async Task<(int Status, LocalResult Result)> RunAsync(string name, IReadOnlyDictionary<string, string> query)
    {
        if (!LocalCommand.IsKnown(name)) return (404, new LocalResult(false, "unknown command"));
        if (LocalCommand.Parse(name, query) is not { } command) return (400, new LocalResult(false, "a parameter is missing or wrong"));
        try
        {
            return await _host.RunAsync(command).ConfigureAwait(false) ? (200, new LocalResult(true)) : (409, new LocalResult(false, "not possible right now"));
        }
        catch (Exception e)
        {
            _host.Log($"command {name.ToLowerInvariant()} failed: {e.GetType().Name}");
            return (500, new LocalResult(false, "it failed"));
        }
    }

    private static async Task<string?> ReadAsync(HttpRequest request)
    {
        try
        {
            using var reader = new StreamReader(request.Body, Encoding.UTF8);
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }
        catch (IOException) // too long, too
        {
            return null;
        }
    }

    private async Task CoverAsync(HttpResponse response, LocalAccess access)
    {
        var status = _status;
        var cover = status.Track is null || (status.Private && access != LocalAccess.Control) ? null : await _host.CoverAsync().ConfigureAwait(false);
        if (cover is null)
        {
            await FailAsync(response, 404, "no cover").ConfigureAwait(false);
            return;
        }
        response.ContentType = "image/png";
        response.ContentLength = cover.Length;
        await response.Body.WriteAsync(cover).ConfigureAwait(false);
    }

    private static async Task FileAsync(HttpResponse response, string name, string type)
    {
        var host = response.HttpContext.Request.Host.Value;
        response.ContentType = type;
        // Only its own script and style; the socket is named, as older browsers (OBS has one) don't count it as 'self'.
        response.Headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'self' ws://{host}; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        await using var file = typeof(LocalServer).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException(name);
        await file.CopyToAsync(response.Body).ConfigureAwait(false);
    }

    private static Task FailAsync(HttpResponse response, int status, string error)
    {
        response.StatusCode = status;
        return response.WriteAsJsonAsync(new LocalResult(false, error), LocalJson.Default.LocalResult);
    }

    // MARK: WebSocket

    /// <summary>Sends the status at once, then whenever it changes; takes commands from a token that may control.</summary>
    private async Task ListenAsync(HttpContext context, string token, LocalAccess access)
    {
        if (Interlocked.Increment(ref _sockets) > MaxSockets)
        {
            Interlocked.Decrement(ref _sockets);
            await FailAsync(context.Response, 503, "too many connections").ConfigureAwait(false);
            return;
        }
        var changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, context.RequestAborted);
        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
            using var listener = new Listener(this, socket, token, access, ended.Token);
            _listeners[changes] = true;
            var sending = listener.SendStatusAsync(changes.Reader);
            await listener.TakeCommandsAsync().ConfigureAwait(false);
            await ended.CancelAsync().ConfigureAwait(false);
            await sending.ConfigureAwait(false);
        }
        finally
        {
            _listeners.TryRemove(changes, out _);
            Interlocked.Decrement(ref _sockets);
        }
    }

    private sealed class Listener(LocalServer server, WebSocket socket, string token, LocalAccess access, CancellationToken ended) : IDisposable
    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        public async Task SendStatusAsync(ChannelReader<bool> changes)
        {
            try
            {
                while (true)
                {
                    while (changes.TryRead(out _)) { }
                    if (server._tokens.AccessOf(token) != access)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "new tokens", ended).ConfigureAwait(false);
                        return;
                    }
                    await SendAsync(JsonSerializer.SerializeToUtf8Bytes(server._status.For(access, DateTimeOffset.UtcNow), LocalJson.Default.LocalStatus)).ConfigureAwait(false);
                    await changes.WaitToReadAsync(ended).ConfigureAwait(false);
                    await Task.Delay(Settle, ended).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (IsOver(e)) { }
        }

        public async Task TakeCommandsAsync()
        {
            var buffer = new byte[MaxBody];
            var length = 0;
            try
            {
                while (true)
                {
                    var part = await socket.ReceiveAsync(buffer.AsMemory(length), ended).ConfigureAwait(false);
                    if (part.MessageType != WebSocketMessageType.Text) break;
                    length += part.Count;
                    if (!part.EndOfMessage)
                    {
                        if (length == buffer.Length) break; // no command is that long
                        continue;
                    }
                    var text = Encoding.UTF8.GetString(buffer, 0, length);
                    length = 0;
                    await SendAsync(JsonSerializer.SerializeToUtf8Bytes(await AnswerAsync(text).ConfigureAwait(false), LocalJson.Default.LocalResult)).ConfigureAwait(false);
                }
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ended).ConfigureAwait(false);
            }
            catch (Exception e) when (IsOver(e)) { }
        }

        private async Task<LocalResult> AnswerAsync(string text)
        {
            if (LocalCommand.FromJson(text) is not { } asked) return new LocalResult(false, "send {\"command\": \"next\"}");
            if (server._tokens.AccessOf(token) != LocalAccess.Control) return new LocalResult(false, "this token may only look", asked.Id);
            return (await server.RunAsync(asked.Name, asked.Query).ConfigureAwait(false)).Result with { Id = asked.Id };
        }

        /// <summary>One message at a time: the status and the answers come from two sides.</summary>
        private async Task SendAsync(byte[] message)
        {
            await _gate.WaitAsync(ended).ConfigureAwait(false);
            try { await socket.SendAsync(message, WebSocketMessageType.Text, true, ended).ConfigureAwait(false); }
            finally { _gate.Release(); }
        }

        private static bool IsOver(Exception e) => e is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException;

        public void Dispose() => _gate.Dispose();
    }
}
