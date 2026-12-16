using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Songless.Hub.Discovery;
using Songless.Hub.Engine;
using Songless.Hub.Hosting;
using Songless.Hub.Party;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;

namespace Songless.Hub;

/// <summary>
/// A running hub: the Kestrel server (HTTP pairing + WebSocket), the engine, the sweep timer and the mDNS responder.
/// Start one with <see cref="StartAsync"/> from any .NET 10 process (the console server, the Windows app, tests).
/// </summary>
public sealed class SonglessHub : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly HubEngine _engine;
    private readonly HubStore _store;
    private readonly ILogger _log;
    private readonly CancellationTokenSource _stop = new();
    private MdnsResponder? _mdns;
    private Task? _sweep;
    private Task? _network;
    private readonly SemaphoreSlim _networkChanged = new(0, 1);
    /// <summary>The URL for these addresses; null when it is configured or the hub is bound to loopback.</summary>
    private Func<Uri?>? _findPublicUrl;
    private Func<IReadOnlyList<Uri>>? _findAwayUrls;
    private IReadOnlyList<IPAddress> _addresses = [];
    private int _stopped;

    private SonglessHub(WebApplication app, HubEngine engine, HubStore store, ILogger log, bool tls)
    {
        _app = app;
        _engine = engine;
        _store = store;
        _log = log;
        UsesTls = tls;
    }

    /// <summary>The hub's id, name and version.</summary>
    public HubInfo Info => _engine.Info;

    /// <summary>The port the hub listens on (useful with <see cref="HubOptions.Port"/> 0).</summary>
    public int Port { get; private set; }

    public bool UsesTls { get; }

    /// <summary>A URL that reaches the hub from this machine (loopback).</summary>
    public Uri LocalUrl => new($"{(UsesTls ? "https" : "http")}://127.0.0.1:{Port}");

    /// <summary>The URL put into pairing links (configured, or the first LAN address, which follows the network). Null
    /// when bound to loopback only.</summary>
    public Uri? PublicUrl => _engine.PublicUrl;

    /// <summary>Base64 SHA-256 of the certificate's public key when the hub terminates TLS itself.</summary>
    public string? Fingerprint => _engine.Fingerprint;

    /// <summary>The key the local admin endpoints take. The CLI derives it from hub.secret.</summary>
    public string AdminKey => _store.AdminKey;

    public string DataDirectory => _store.Directory;

    public IReadOnlyList<DeviceView> Devices => _engine.Devices;

    public string? ActiveDeviceId => _engine.ActiveDeviceId;

    /// <summary>Raised whenever a pairing code is made (by a device, the CLI, this app or because none is paired).</summary>
    public event Action<PairingCodeData>? PairingCodeCreated;

    /// <summary>Raised when the machine's network changed and <see cref="PublicUrl"/> with it (on a thread-pool thread).</summary>
    public event Action<Uri?>? PublicUrlChanged;

    /// <summary>Makes a one-time pairing code (8 digits, 5 minutes) to show on this machine.</summary>
    public PairingCodeData CreatePairingCode(string createdBy = "this machine") => _engine.CreatePairingCode(createdBy);

    /// <summary>Removes a device and revokes its token. False when there is no such device.</summary>
    public bool RemoveDevice(string deviceId) => _engine.RemoveDevice(deviceId, "removed on the hub");

    public static async Task<SonglessHub> StartAsync(HubOptions options, ILoggerFactory? loggerFactory = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        loggerFactory ??= NullLoggerFactory.Instance;
        var log = loggerFactory.CreateLogger("Songless.Hub");
        var store = HubStore.Open(options.DataDirectory, options.Name);

        X509Certificate2? certificate = options.Tls switch
        {
            HubTlsMode.SelfSigned => TlsCertificates.LoadOrCreateSelfSigned(store, log),
            HubTlsMode.Certificate => TlsCertificates.Load(
                options.CertificatePath ?? throw new ArgumentException("Tls = Certificate needs CertificatePath"), options.CertificatePassword),
            _ => null,
        };

        var engine = new HubEngine(store, options, loggerFactory.CreateLogger("Songless.Hub.Engine"))
        {
            Fingerprint = certificate is null ? null : TlsCertificates.Pin(certificate),
        };

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(SonglessHub).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
            Args = [],
        });
        builder.Logging.ClearProviders();
        builder.Services.Replace(ServiceDescriptor.Singleton(loggerFactory));
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 64 * 1024;
            kestrel.Limits.MaxConcurrentConnections = 512;
            Action<Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions> configure = listen =>
            {
                if (certificate is not null) listen.UseHttps(certificate);
            };
            switch (options.BindAddress.Trim())
            {
                case "*" or "" or "0.0.0.0" or "::":
                    kestrel.ListenAnyIP(options.Port, configure);
                    break;
                case "localhost":
                    kestrel.ListenLocalhost(options.Port, configure);
                    break;
                default:
                    kestrel.Listen(IPAddress.Parse(options.BindAddress.Trim()), options.Port, configure);
                    break;
            }
        });

        var app = builder.Build();
        var hub = new SonglessHub(app, engine, store, log, certificate is not null);
        engine.PairingCodeCreated += hub.OnPairingCode;

        var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
        foreach (var proxy in options.TrustedProxies) forwarded.KnownProxies.Add(proxy);
        app.UseForwardedHeaders(forwarded);
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
        hub.MapEndpoints(app);

        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        hub.Port = addresses.Select(a => new Uri(a.Replace("*", "localhost", StringComparison.Ordinal).Replace("[::]", "localhost", StringComparison.Ordinal)).Port).FirstOrDefault(options.Port);

        var loopbackOnly = options.LocalAddresses is null && (options.BindAddress.Trim() is "localhost" ||
                           (IPAddress.TryParse(options.BindAddress.Trim(), out var bound) && IPAddress.IsLoopback(bound)));
        var localAddresses = options.LocalAddresses ?? TlsCertificates.LocalAddresses;
        hub._addresses = localAddresses();
        if (options.PublicUrl is null && !loopbackOnly) hub._findPublicUrl = () => DefaultPublicUrl(certificate is not null, hub.Port, hub._addresses);
        engine.PublicUrl = options.PublicUrl ?? hub._findPublicUrl?.Invoke();
        hub._findAwayUrls = () => options.AwayUrl is { } away ? [away] : AwayUrls(certificate is not null, hub.Port, hub._addresses);
        engine.AwayUrls = hub._findAwayUrls();

        if (options.Party && !loopbackOnly)
            engine.Party = new PartyRelay(options, () => hub._addresses, () => engine.PublicUrl, engine.SendTo, loggerFactory.CreateLogger("Songless.Hub.Party"));

        hub.WriteRuntimeFile();
        if (options.Mdns && !loopbackOnly)
        {
            var txt = new List<string> { $"v={HubProtocol.Version}", $"id={store.Data.HubId}", $"tls={(certificate is null ? 0 : 1)}", $"path={HubProtocol.WebSocketPath}" };
            if (engine.Fingerprint is not null) txt.Add($"fp={engine.Fingerprint}");
            var mdns = new MdnsResponder(new MdnsService(store.Data.Name, TlsCertificates.MdnsHostLabel(store.Data.HubId), hub.Port, txt),
                loggerFactory.CreateLogger("Songless.Hub.Mdns"));
            mdns.Start();
            hub._mdns = mdns;
        }
        if (!loopbackOnly) hub._network = hub.NetworkLoopAsync(localAddresses);

        log.LogInformation("Songless Hub {Version} \"{Name}\" ({HubId}) listening on {Addresses}{Tls}", HubEngine.Version, store.Data.Name,
            store.Data.HubId, string.Join(", ", addresses), certificate is null ? "" : $", TLS pin {engine.Fingerprint}");
        if (engine.PublicUrl is not null) log.LogInformation("Devices reach this hub at {Url}", engine.PublicUrl.ToString().TrimEnd('/'));
        if (engine.AwayUrls.Count > 0) log.LogInformation("Away from home at {Urls}", string.Join(", ", engine.AwayUrls.Select(u => u.ToString().TrimEnd('/'))));
        hub._sweep = hub.SweepLoopAsync(options.SweepInterval);
        engine.Sweep(); // makes the first pairing code right away when nothing is paired
        return hub;
    }

    /// <summary>How long the network has to be quiet after a change (an adapter coming up reports several), and how often
    /// the addresses are compared in case the system said nothing.</summary>
    private static readonly TimeSpan NetworkSettles = TimeSpan.FromSeconds(2), NetworkCheck = TimeSpan.FromMinutes(1);

    /// <summary>Follows the machine's addresses: devices find the hub again by its id over mDNS, and new pairing links
    /// name an address that works.</summary>
    private async Task NetworkLoopAsync(Func<IReadOnlyList<IPAddress>> localAddresses)
    {
        NetworkAddressChangedEventHandler changed = (_, _) => SignalNetworkChange();
        NetworkChange.NetworkAddressChanged += changed;
        try
        {
            while (true)
            {
                var told = await _networkChanged.WaitAsync(NetworkCheck, _stop.Token).ConfigureAwait(false);
                if (told)
                {
                    while (await _networkChanged.WaitAsync(NetworkSettles, _stop.Token).ConfigureAwait(false))
                    {
                    }
                }
                try
                {
                    var now = localAddresses();
                    if (told || !now.SequenceEqual(_addresses)) await NetworkChangedAsync(now).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log.LogWarning("Couldn't follow the network change: {Message}", e.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            NetworkChange.NetworkAddressChanged -= changed;
        }
    }

    private void SignalNetworkChange()
    {
        try
        {
            _networkChanged.Release();
        }
        catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException)
        {
            // Already on its way, or the hub has stopped.
        }
    }

    internal async Task NetworkChangedAsync(IReadOnlyList<IPAddress> addresses)
    {
        _addresses = addresses;
        // Offline for now: links keep the last address.
        if (_findPublicUrl?.Invoke() is { } url && url != _engine.PublicUrl)
        {
            _engine.PublicUrl = url;
            _log.LogInformation("The network changed. Devices reach this hub at {Url} now", url.ToString().TrimEnd('/'));
            PublicUrlChanged?.Invoke(url);
        }
        if (_findAwayUrls?.Invoke() is { } away && !away.SequenceEqual(_engine.AwayUrls))
        {
            _engine.AwayUrls = away;
            _log.LogInformation("Away from home at {Urls} now", away.Count == 0 ? "nowhere" : string.Join(", ", away.Select(u => u.ToString().TrimEnd('/'))));
        }
        if (_mdns is not null) await _mdns.NetworkChangedAsync(_stop.Token).ConfigureAwait(false);
    }

    /// <summary>The machine's addresses in a Tailscale network, as URLs of this hub.</summary>
    internal static IReadOnlyList<Uri> AwayUrls(bool tls, int port, IReadOnlyList<IPAddress> addresses) =>
        [.. addresses.Where(Tailnet.Contains).Select(a => new Uri($"{(tls ? "https" : "http")}://{(a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{a}]" : a.ToString())}:{port}"))];

    private static Uri? DefaultPublicUrl(bool tls, int port, IReadOnlyList<IPAddress> addresses)
    {
        var address = addresses.FirstOrDefault();
        return address is null ? null : new Uri($"{(tls ? "https" : "http")}://{address}:{port}");
    }

    private void OnPairingCode(PairingCodeData data, string createdBy)
    {
        var minutes = Math.Max(1, (int)Math.Round((data.ExpiresAt - _engine.Now) / 60000.0));
        _log.LogInformation("Pairing code {Code} (one use, valid {Minutes} min; asked for by {By})", PairingCodes.Format(data.Code), minutes, createdBy);
        if (data.Fingerprint is not null) _log.LogInformation("  Certificate fingerprint {Short} (full pin {Pin})", Fingerprints.Short(data.Fingerprint), data.Fingerprint);
        if (data.Uri is not null) _log.LogInformation("  Pairing link {Uri}", data.Uri);
        PairingCodeCreated?.Invoke(data);
    }

    private async Task SweepLoopAsync(TimeSpan interval)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                try
                {
                    _engine.Sweep();
                }
                catch (Exception e)
                {
                    _log.LogError(e, "Sweep failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void WriteRuntimeFile()
    {
        var runtime = new RuntimeInfo(Port, UsesTls, Environment.ProcessId);
        try
        {
            HubStore.WritePrivateFile(Path.Combine(_store.Directory, HubStore.RuntimeFile), JsonSerializer.Serialize(runtime, StoreJsonContext.Default.RuntimeInfo));
        }
        catch (IOException e)
        {
            _log.LogWarning("Couldn't write {File}: {Message}", HubStore.RuntimeFile, e.Message);
        }
    }

    /// <summary>Written to runtime.json so the CLI (<c>pair</c>, <c>devices</c>) finds the running hub.</summary>
    public sealed record RuntimeInfo(int Port, bool Tls, int Pid);

    /// <summary>The runtime.json of a hub running on this data directory, or null.</summary>
    public static RuntimeInfo? ReadRuntimeInfo(string dataDirectory)
    {
        var path = Path.Combine(Path.GetFullPath(dataDirectory), HubStore.RuntimeFile);
        return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), StoreJsonContext.Default.RuntimeInfo) : null;
    }

    // -----------------------------------------------------------------------------------------------------------
    // HTTP

    private void MapEndpoints(WebApplication app)
    {
        app.MapGet("/", () => Results.Text($"Songless Hub {HubEngine.Version}. Protocol: https://github.com/yourShika/songless/blob/main/hub/PROTOCOL.md\n"));
        app.MapGet("/healthz", () => Results.Text("ok\n"));
        app.MapGet(HubProtocol.InfoPath, () => Json(200, new HubInfoResponse
        {
            Id = Info.Id,
            Name = Info.Name,
            Version = Info.Version,
            Tls = UsesTls,
            Fingerprint = Fingerprint,
        }));
        app.MapPost(HubProtocol.PairPath, (Delegate)((HttpContext context) => PairAsync(context)));
        app.Map(HubProtocol.WebSocketPath, WebSocketAsync);

        app.MapPost(HubProtocol.AdminPairingCodePath, (HttpContext context) =>
            !IsAdmin(context) ? AdminRefused() : Json(200, _engine.CreatePairingCode("the command line")));
        app.MapGet(HubProtocol.AdminDevicesPath, (HttpContext context) =>
            !IsAdmin(context) ? AdminRefused() : Json(200, _engine.Devices));
        app.MapDelete(HubProtocol.AdminDevicesPath + "/{id}", (HttpContext context, string id) =>
            !IsAdmin(context) ? AdminRefused()
            : _engine.RemoveDevice(id, "removed on the hub") ? Results.NoContent()
            : Json(404, new HttpError { Error = new ErrorData { Code = ErrorCodes.NotFound, Message = "no such device" } }));
    }

    private async Task<IResult> PairAsync(HttpContext context)
    {
        PairRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<PairRequest>(context.Request.Body, HubProtocol.Json, context.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return Json(400, new HttpError { Error = new ErrorData { Code = ErrorCodes.BadRequest, Message = "the body isn't valid JSON" } });
        }
        var outcome = _engine.Pair(request, Source(context));
        if (outcome.Response is not null) return Json(200, outcome.Response);
        if (outcome.Error?.RetryAfterMs is { } retry)
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retry / 1000.0)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Json(outcome.Status, new HttpError { Error = outcome.Error! });
    }

    private async Task WebSocketAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = 426;
            context.Response.Headers.Upgrade = "websocket";
            await context.Response.WriteAsync("WebSocket required\n").ConfigureAwait(false);
            return;
        }
        using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var peer = new WebSocketPeer(socket);
        var session = _engine.Open(peer, Source(context));
        await peer.RunAsync(_engine, session, context.RequestAborted).ConfigureAwait(false);
    }

    private static string Source(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    /// <summary>Admin endpoints need a loopback caller (after trusted proxy headers) and the admin key.</summary>
    private bool IsAdmin(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote)) return false;
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        var given = Encoding.UTF8.GetBytes(header["Bearer ".Length..].Trim());
        return CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(_store.AdminKey));
    }

    private static IResult AdminRefused() =>
        Json(403, new HttpError { Error = new ErrorData { Code = ErrorCodes.Unauthorized, Message = "admin endpoints take the local admin key from loopback only" } });

    private static IResult Json<T>(int status, T body) => Results.Json(body, HubProtocol.Json, statusCode: status);

    // -----------------------------------------------------------------------------------------------------------

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        if (_engine.Party is { } party) await party.DisposeAsync().ConfigureAwait(false);
        _engine.Shutdown();
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_sweep is not null) await _sweep.ConfigureAwait(false);
        if (_network is not null) await _network.ConfigureAwait(false);
        if (_mdns is not null) await _mdns.DisposeAsync().ConfigureAwait(false);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            try
            {
                await _app.StopAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        try
        {
            File.Delete(Path.Combine(_store.Directory, HubStore.RuntimeFile));
        }
        catch (IOException)
        {
        }
        _log.LogInformation("Songless Hub stopped");
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
        _networkChanged.Dispose();
    }
}
