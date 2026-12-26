#if DEBUG
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using Songless.Hub;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// Debug self-test commands for a Songless Server (needs <c>--hub</c>): an account on loopback in front of a real hub in this
/// process, which can be reached "from outside", refuse, break off and sign out. <c>server start [tls]</c>, <c>server address</c>
/// (types its address), <c>server home|away|devices-away</c>, <c>server login &lt;error&gt;|ok</c>, <c>server put ok|drop|full|hang</c>,
/// <c>server slow &lt;ms&gt;</c>, <c>server pair</c>, <c>server phone</c>, <c>server revoke</c>, <c>server drop</c>, <c>server off|on</c>,
/// <c>server play &lt;n&gt;</c>, <c>server enter [held]</c> (the key, where the focus is), <c>server state</c>.
/// </summary>
internal static class SelfTestServer
{
    private const string Account = "anna", Password = "correct horse battery";
    private static SonglessHub? _hub;
    private static WebApplication? _web;
    private static string _address = "";
    private static string _login = "ok", _put = "ok";
    private static bool _outside, _phoneAway, _off;
    private static int _slow, _puts, _logins;
    private static HubClient? _phone;
    private static readonly List<WebSocket> _open = [];

    public static async Task<bool> RunAsync(string command, string arg, Func<string, Microsoft.UI.Xaml.FrameworkElement> find)
    {
        if (command != "server") return false;
        var (what, rest) = arg.Split(' ', 2) is { Length: 2 } two ? (two[0], two[1]) : (arg, "");
        var services = App.Services;
        switch (what)
        {
            case "start": await Task.Run(() => StartAsync(rest == "tls")); break;
            case "address": ((TextBox)find("ServerAddress")).Text = _address; break;
            case "home": (_outside, _phoneAway) = (false, false); break;
            case "devices-away": (_outside, _phoneAway) = (false, true); break;
            case "away": _outside = true; break;
            case "login": _login = rest; break;
            case "put": _put = rest; break;
            case "slow": _slow = int.Parse(rest, System.Globalization.CultureInfo.InvariantCulture); break;
            case "off": _off = true; DropAll(); break;
            case "on": _off = false; break;
            case "drop": DropAll(); break;
            case "revoke":
                WebSocket[] sockets;
                lock (_open) sockets = [.. _open];
                foreach (var socket in sockets) await socket.CloseOutputAsync((WebSocketCloseStatus)H.CloseCodes.Revoked, "removed", CancellationToken.None);
                break;
            case "pair":
            {
                // Paired with it by a code, as with any hub.
                var paired = await HubPairing.PairAsync(_hub!.LocalUrl, _hub.CreatePairingCode().Code, HubService.ThisDevice(services.Settings));
                services.Hub.TestConnect(paired with { HubUrl = new Uri(_address) });
                break;
            }
            case "phone": await Task.Run(PhoneAsync); break;
            case "play":
                // Counts as heard: that goes to the server.
                services.PlayLog.Record(new PlayedTrack(services.Mock!.Catalog.AllTracks.DistinctBy(t => t.Id).ElementAt(int.Parse(rest, System.Globalization.CultureInfo.InvariantCulture)), DateTimeOffset.UtcNow));
                break;
            case "enter":
            {
                var key = (nint)(0x001C0001 | (rest == "held" ? 0x40000000 : 0));
                PostMessage(GetFocus(), 0x100, 13, key);
                PostMessage(GetFocus(), 0x101, 13, unchecked((nint)0xC01C0001));
                break;
            }
            case "state":
            {
                var focused = ShellPage.Current is { } page ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(page.XamlRoot) as Microsoft.UI.Xaml.DependencyObject : null;
                var hub = services.Hub;
                var notice = ShellPage.Current is { } shell ? shell.TestNotice : "";
                Log.Info($"selftest: server {rest}: signed in {hub.IsSignedIn} ({hub.Account}), paired {hub.IsPaired}, {hub.State}, \"{hub.ServerStatus.Text}\", syncing only {hub.IsLibraryOnly}, manages {hub.CanManageDevices}, "
                    + $"synced {hub.LastSynced?.ToUnixTimeMilliseconds()}, runs the hub {hub.Host is not null}/{services.Settings.Values.HubHost}, logins {_logins}, puts {_puts}, on the server {(_hub is null ? 0 : _hub.Devices.Count)} device(s), notice \"{notice}\", "
                    + $"unsent plays {services.PlayLog.Unsynced.Count}, focus {(focused is null ? "" : Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(focused))}/{focused?.GetType().Name}");
                break;
            }
            default: return false;
        }
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetFocus();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    private static async Task StartAsync(bool tls)
    {
        _hub = await SonglessHub.StartAsync(new HubOptions
        {
            DataDirectory = Path.Combine(AppServices.DataDirectory, "selftest-server"),
            Port = 0,
            Tls = HubTlsMode.None,
            Name = "Songless Server",
            BindAddress = "127.0.0.1",
            Mdns = false,
            PairingCodeWhenEmpty = false,
        });
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        X509Certificate2? certificate = null;
        if (tls)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var made = new CertificateRequest("CN=Songless Server", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        }
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen =>
        {
            if (certificate is not null) listen.UseHttps(certificate);
        }));
        _web = builder.Build();
        _web.UseWebSockets();
        _web.Run(AnswerAsync);
        await _web.StartAsync();
        _address = _web.Urls.First();
        Log.Info($"selftest: a server at {_address}");
    }

    private static async Task AnswerAsync(HttpContext context)
    {
        if (_off)
        {
            context.Response.StatusCode = 503;
            return;
        }
        switch (context.Request.Path.Value)
        {
            case H.HubProtocol.InfoPath:
                await context.Response.WriteAsJsonAsync(new H.HubInfoResponse
                {
                    Id = _hub!.Info.Id, Name = _hub.Info.Name, Version = _hub.Info.Version,
                    SignIn = _login switch { "noAccount" => false, "old" => null, _ => true },
                }, H.HubProtocol.Json);
                break;
            case H.HubProtocol.LoginPath when context.Request.Method == "POST":
                await LoginAsync(context);
                break;
            case H.HubProtocol.WebSocketPath when context.WebSockets.IsWebSocketRequest:
                using (var socket = await context.WebSockets.AcceptWebSocketAsync()) await PassAsync(socket);
                break;
            default:
                context.Response.StatusCode = 404;
                break;
        }
    }

    private static async Task LoginAsync(HttpContext context)
    {
        Interlocked.Increment(ref _logins);
        await Task.Delay(_slow);
        var asked = await context.Request.ReadFromJsonAsync<H.LoginRequest>(H.HubProtocol.Json);
        var code = _login is not "ok" ? _login : asked is { Name: Account, Password: Password } ? null : H.ErrorCodes.InvalidCredentials;
        if (code is not null)
        {
            context.Response.StatusCode = code == H.ErrorCodes.RateLimited ? 429 : code == H.ErrorCodes.TooManyDevices ? 409 : 403;
            await context.Response.WriteAsJsonAsync(new H.HttpError { Error = new() { Code = code, Message = "no", RetryAfterMs = code == H.ErrorCodes.RateLimited ? 300_000 : null } }, H.HubProtocol.Json);
            return;
        }
        var device = await HubPairing.PairAsync(_hub!.LocalUrl, _hub.CreatePairingCode().Code, asked!.Device!);
        Log.Info($"selftest: the server got the installation {asked.Device!.InstallId is { Length: 32 }}");
        await context.Response.WriteAsJsonAsync(new H.LoginResponse
        {
            DeviceId = device.DeviceId, Token = device.Token, Hub = _hub.Info, InternetUrl = "https://songless.example.org",
        }, H.HubProtocol.Json);
    }

    private static void DropAll()
    {
        lock (_open)
            foreach (var socket in _open) socket.Abort();
    }

    /// <summary>One connection, passed on to the hub; its welcome says what the server would.</summary>
    private static async Task PassAsync(WebSocket near)
    {
        lock (_open) _open.Add(near);
        using var far = new ClientWebSocket();
        try
        {
            await far.ConnectAsync(new UriBuilder(_hub!.LocalUrl) { Scheme = "ws", Path = H.HubProtocol.WebSocketPath }.Uri, CancellationToken.None);
            Task[] ways = [CopyAsync(near, far, FromDevice), CopyAsync(far, near, message => Task.FromResult<string?>(FromHub(message)))];
            // The other way ends with an error once this one is over.
            foreach (var way in ways) _ = way.ContinueWith(t => t.Exception, TaskScheduler.Default);
            await Task.WhenAny(ways);
        }
        catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException)
        {
        }
        finally
        {
            lock (_open) _open.Remove(near);
            near.Abort();
            far.Abort();
        }

        // Null: answered here, or broken off.
        async Task<string?> FromDevice(string message)
        {
            var envelope = H.Envelope.Parse(message);
            if (envelope.Type != H.MessageTypes.LibraryPut) return message;
            if (_put == "drop")
            {
                near.Abort();
                return null;
            }
            if (_put == "hang") return null;
            if (_put == "full")
            {
                var full = H.Envelope.Create(H.MessageTypes.Error, new H.ErrorData { Code = H.ErrorCodes.LibraryFull, Message = "the library is full" }, re: envelope.Id).ToJson();
                await near.SendAsync(System.Text.Encoding.UTF8.GetBytes(full), WebSocketMessageType.Text, true, CancellationToken.None);
                return null;
            }
            Interlocked.Increment(ref _puts);
            return message;
        }
    }

    private static string FromHub(string message)
    {
        var envelope = H.Envelope.Parse(message);
        if (envelope.Type != H.MessageTypes.Welcome || envelope.DataAs<H.WelcomeData>() is not { } welcome) return message;
        welcome = welcome with { InternetUrl = "https://songless.example.org" };
        if (_outside)
            welcome = welcome with
            {
                Internet = true, Access = H.HubAccess.Library, Features = [H.HubFeatures.Library],
                Snapshot = welcome.Snapshot with { Devices = [.. welcome.Snapshot.Devices.Select(d => d with { Online = false })], States = [], ActiveDeviceId = null },
            };
        else if (_phoneAway)
            welcome = welcome with { Snapshot = welcome.Snapshot with { Devices = [.. welcome.Snapshot.Devices.Select(d => d.Kind == H.DeviceKinds.IPhone ? d with { Online = false, Syncing = true } : d)] } };
        return (H.Envelope.Create(H.MessageTypes.Welcome, welcome, envelope.Id, envelope.Re)).ToJson();
    }

    private static async Task CopyAsync(WebSocket from, WebSocket to, Func<string, Task<string?>> change)
    {
        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var message = new MemoryStream();
            ValueWebSocketReceiveResult part;
            do
            {
                part = await from.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    if (from.CloseStatus is { } status) await to.CloseOutputAsync(status, from.CloseStatusDescription, CancellationToken.None);
                    return;
                }
                message.Write(buffer, 0, part.Count);
            }
            while (!part.EndOfMessage);
            if (await change(System.Text.Encoding.UTF8.GetString(message.ToArray())) is { } text)
                await to.SendAsync(System.Text.Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);
        }
    }

    /// <summary>A made-up iPhone on the server.</summary>
    private static async Task PhoneAsync()
    {
        var device = new H.DeviceInfo { Name = "iPhone", Kind = H.DeviceKinds.IPhone, Model = "iPhone17,1", AppVersion = "0" };
        var credentials = await HubPairing.PairAsync(_hub!.LocalUrl, _hub.CreatePairingCode().Code, device);
        _phone = new HubClient(credentials, new HubClientOptions { Device = device });
        _phone.Start();
        await _phone.WaitUntilConnectedAsync();
    }
}
#endif
