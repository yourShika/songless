using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Songless.Hub.Engine;
using Songless.Hub.Hosting;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>The port for the proxy (PROTOCOL.md section 2), and signing in over HTTP, on real sockets on loopback.</summary>
public sealed class InternetServerTests : IDisposable
{
    private const string Password = "made-up-password-1";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly TempFolder _data = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly ListLogger _log = new();

    public void Dispose()
    {
        _http.Dispose();
        _data.Dispose();
    }

    private async Task<SonglessHub> StartAsync(Action<HubOptions>? configure = null, bool account = true)
    {
        var options = new HubOptions
        {
            DataDirectory = _data.Path, Port = 0, BindAddress = "127.0.0.1", Mdns = false, PairingCodeWhenEmpty = false, PasswordIterations = 100,
            InternetUrl = new Uri("https://songless.example.org"), InternetPort = 0,
        };
        configure?.Invoke(options);
        var hub = await SonglessHub.StartAsync(options, _log);
        if (account && hub.InternetPort is not null)
            Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(hub, HttpMethod.Post, HubProtocol.AdminAccountsPath, new AccountRequest { Name = "anna", Password = Password }, admin: true)).StatusCode);
        return hub;
    }

    private Task<HttpResponseMessage> SendAsync(SonglessHub hub, HttpMethod method, string path, object? body = null, bool admin = false)
    {
        var request = new HttpRequestMessage(method, new Uri(hub.LocalUrl, path));
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: HubProtocol.Json);
        if (admin) request.Headers.Authorization = new("Bearer", hub.AdminKey);
        return _http.SendAsync(request);
    }

    private Task<HttpResponseMessage> FromInternetAsync(SonglessHub hub, HttpMethod method, string path, HttpContent? body = null, string? proto = "https", params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(method, $"http://127.0.0.1:{hub.InternetPort}{path}") { Content = body };
        if (proto is not null) request.Headers.Add("X-Forwarded-Proto", proto);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return _http.SendAsync(request);
    }

    private static JsonContent Login(string password = Password) => JsonContent.Create(
        new LoginRequest { Name = "anna", Password = password, Device = new DeviceInfo { Name = "Phone", Kind = DeviceKinds.IPhone } }, options: HubProtocol.Json);

    private static async Task<ClientWebSocket> ConnectAsync(SonglessHub hub)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-Forwarded-Proto", "https");
        using var limit = new CancellationTokenSource(Wait);
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{hub.InternetPort}{HubProtocol.WebSocketPath}"), limit.Token);
        return socket;
    }

    private static Task SendAsync(ClientWebSocket socket, string text) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);
    private static string Hello(string token) => Envelope.Create(MessageTypes.Hello, new HelloData { Token = token, Protocol = 1 }, id: "h").ToJson();

    /// <summary>The next message, or null when the connection ends.</summary>
    private static async Task<Envelope?> NextAsync(ClientWebSocket socket)
    {
        var buffer = new byte[HubProtocol.MaxMessageBytes];
        using var limit = new CancellationTokenSource(Wait);
        var length = 0;
        ValueWebSocketReceiveResult part;
        do
        {
            part = await socket.ReceiveAsync(buffer.AsMemory(length), limit.Token);
            length += part.Count;
        } while (!part.EndOfMessage);
        return part.MessageType == WebSocketMessageType.Close ? null : Envelope.Parse(Encoding.UTF8.GetString(buffer, 0, length));
    }

    private async Task AssertNothingAsync(HttpResponseMessage response, string what)
    {
        Assert.True(HttpStatusCode.NotFound == response.StatusCode, $"{what}: {(int)response.StatusCode}");
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.False(response.Headers.Contains("Server"), what);
        // Nothing beyond what every answer has.
        Assert.All(response.Headers, h => Assert.Equal("Date", h.Key));
    }

    // ---- what is there

    [Fact]
    public async Task There_is_signing_in_and_nothing_else()
    {
        await using var hub = await StartAsync();
        var asked = await FromInternetAsync(hub, HttpMethod.Get, HubProtocol.LoginPath);
        Assert.Equal(HttpStatusCode.NoContent, asked.StatusCode);
        Assert.True(asked.Headers.CacheControl!.NoStore);

        string[] paths =
        [
            "/", "/healthz", "/index.html", HubProtocol.InfoPath, HubProtocol.PairPath, HubProtocol.WebSocketPath, HubProtocol.LoginPath + "/", "/V1/LOGIN", "/v1/login/x",
            HubProtocol.AdminPairingCodePath, HubProtocol.AdminDevicesPath, HubProtocol.AdminAccountsPath, HubProtocol.AdminBackupPath, HubProtocol.AdminStatusPath,
        ];
        foreach (var path in paths)
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete, HttpMethod.Options })
                await AssertNothingAsync(await FromInternetAsync(hub, method, path, null, "https", ("Authorization", "Bearer " + hub.AdminKey), ("X-Forwarded-For", "127.0.0.1")), $"{method} {path}");
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete, HttpMethod.Options, HttpMethod.Head, HttpMethod.Patch })
            await AssertNothingAsync(await FromInternetAsync(hub, method, HubProtocol.LoginPath), $"{method} login");
        foreach (var proto in new[] { null, "http", "", "http,https" })
        {
            await AssertNothingAsync(await FromInternetAsync(hub, HttpMethod.Get, HubProtocol.LoginPath, null, proto), $"proto {proto}");
            await AssertNothingAsync(await FromInternetAsync(hub, HttpMethod.Post, HubProtocol.LoginPath, Login(), proto), $"POST proto {proto}");
        }
        using var plain = new ClientWebSocket();
        await Assert.ThrowsAsync<WebSocketException>(() => plain.ConnectAsync(new Uri($"ws://127.0.0.1:{hub.InternetPort}{HubProtocol.WebSocketPath}"), CancellationToken.None));
        Assert.Empty(hub.Devices);
    }

    [Fact]
    public async Task Signing_in_from_outside_gives_a_connection_that_syncs()
    {
        await using var hub = await StartAsync(o =>
        {
            o.Tls = HubTlsMode.SelfSigned;
            o.PublicUrl = new Uri("https://192.168.1.10:7843");
        }, account: false);
        // The admin endpoints of a hub with its own certificate: through the engine's owner here.
        using var pinned = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true });
        pinned.DefaultRequestHeaders.Authorization = new("Bearer", hub.AdminKey);
        (await pinned.PostAsJsonAsync(new Uri(hub.LocalUrl, HubProtocol.AdminAccountsPath), new AccountRequest { Name = "anna", Password = Password }, HubProtocol.Json)).EnsureSuccessStatusCode();

        var response = await FromInternetAsync(hub, HttpMethod.Post, HubProtocol.LoginPath, Login());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var answer = (await response.Content.ReadFromJsonAsync<LoginResponse>(HubProtocol.Json))!;
        Assert.Equal((true, HubAccess.Library, "https://songless.example.org"), (answer.Internet, answer.Access, answer.InternetUrl));
        Assert.Equal(new HomeAddress { Url = "https://192.168.1.10:7843", Fingerprint = hub.Fingerprint }, answer.Home);
        using var socket = await ConnectAsync(hub);
        await SendAsync(socket, Hello(answer.Token));
        var welcome = (await NextAsync(socket))!.Data<WelcomeData>();
        Assert.Equal((HubAccess.Library, answer.Home), (welcome.Access, welcome.Home));

        // The home port says who it is and that one can sign in; its number is the one in runtime.json.
        var info = (await pinned.GetFromJsonAsync<HubInfoResponse>(new Uri(hub.LocalUrl, HubProtocol.InfoPath), HubProtocol.Json))!;
        Assert.True(info.SignIn);
        Assert.Equal((hub.Port, true, Environment.ProcessId, hub.InternetPort), SonglessHub.ReadRuntimeInfo(_data.Path) is { } r ? (r.Port, r.Tls, r.Pid, r.InternetPort) : default);
        Assert.NotEqual(hub.Port, hub.InternetPort);
    }

    [Fact]
    public async Task Refusals_have_their_status_and_the_wait_on_both_ports()
    {
        await using var hub = await StartAsync();
        foreach (var outside in new[] { false, true })
        {
            Task<HttpResponseMessage> Post(HttpContent body) => outside ? FromInternetAsync(hub, HttpMethod.Post, HubProtocol.LoginPath, body)
                : _http.PostAsync(new Uri(hub.LocalUrl, HubProtocol.LoginPath), body);
            async Task<ErrorData> Error(HttpResponseMessage response, HttpStatusCode status)
            {
                Assert.Equal(status, response.StatusCode);
                Assert.True(response.Headers.CacheControl!.NoStore);
                return (await response.Content.ReadFromJsonAsync<HttpError>(HubProtocol.Json))!.Error;
            }
            Assert.Equal(ErrorCodes.BadRequest, (await Error(await Post(new StringContent("{")), HttpStatusCode.BadRequest)).Code);
            Assert.Equal(ErrorCodes.BadRequest, (await Error(await Post(new StringContent("null")), HttpStatusCode.BadRequest)).Code);
            Assert.Equal(ErrorCodes.BadRequest, (await Error(await Post(new StringContent("{}")), HttpStatusCode.BadRequest)).Code);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Post(new StringContent(new string(' ', LoginEndpoint.MaxBody + 1)))).StatusCode);
            for (var i = 0; i < 5; i++) Assert.Equal(ErrorCodes.InvalidCredentials, (await Error(await Post(Login("wrong-password-1")), HttpStatusCode.Forbidden)).Code);
            var limited = await Post(Login());
            var error = await Error(limited, HttpStatusCode.TooManyRequests);
            Assert.Equal(ErrorCodes.RateLimited, error.Code);
            Assert.InRange(error.RetryAfterMs!.Value, 20_000, 30_000);
            Assert.InRange(limited.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 20, 30);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(hub, HttpMethod.Get, HubProtocol.LoginPath)).StatusCode);
    }

    /// <summary>The hub at home takes the address of who asks from a proxy it trusts, which loopback is.</summary>
    [Fact]
    public async Task At_home_a_password_needs_https_unless_it_stays_on_this_machine()
    {
        await using var hub = await StartAsync();
        async Task<HttpStatusCode> Post(string? from, string? proto)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, new Uri(hub.LocalUrl, HubProtocol.LoginPath)) { Content = Login() };
            if (from is not null) request.Headers.Add("X-Forwarded-For", from);
            if (proto is not null) request.Headers.Add("X-Forwarded-Proto", proto);
            var response = await _http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.Forbidden) Assert.Equal(ErrorCodes.InsecureAddress, (await response.Content.ReadFromJsonAsync<HttpError>(HubProtocol.Json))!.Error.Code);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await Post(null, null));
        Assert.Equal(HttpStatusCode.Forbidden, await Post("192.168.1.20", null));
        Assert.Equal(HttpStatusCode.OK, await Post("192.168.1.20", "https"));
    }

    // ---- connections

    [Fact]
    public async Task A_long_first_message_ends_the_connection_and_a_long_later_one_doesnt()
    {
        await using var hub = await StartAsync();
        using (var stranger = await ConnectAsync(hub))
        {
            await SendAsync(stranger, new string('x', WebSocketPeer.MaxHelloBytes + 1));
            Assert.Null(await NextAsync(stranger));
            Assert.Equal(WebSocketCloseStatus.MessageTooBig, stranger.CloseStatus);
        }
        var answer = (await (await FromInternetAsync(hub, HttpMethod.Post, HubProtocol.LoginPath, Login())).Content.ReadFromJsonAsync<LoginResponse>(HubProtocol.Json))!;
        using var phone = await ConnectAsync(hub);
        await SendAsync(phone, Hello(answer.Token));
        await NextAsync(phone);
        var data = System.Text.Json.JsonSerializer.SerializeToElement(new string[] { new('x', 100_000) });
        await SendAsync(phone, Envelope.Create(MessageTypes.LibraryPut, new LibraryPutData { Records = [new LibraryRecord { Collection = "c", Id = "a", UpdatedAt = 5, Data = data }] }, id: "p").ToJson());
        Assert.Equal(1, (await NextAsync(phone))!.Data<LibraryPutResult>().Applied);
    }

    /// <summary>One device, also one with a lost phone's token, doesn't fill the hub's memory.</summary>
    [Fact]
    public async Task Whoever_asks_and_doesnt_read_is_dropped()
    {
        await using var hub = await StartAsync();
        var token = (await (await FromInternetAsync(hub, HttpMethod.Post, HubProtocol.LoginPath, Login())).Content.ReadFromJsonAsync<PairResponse>(HubProtocol.Json))!.Token;
        async Task<ClientWebSocket> SyncAsync(int asks)
        {
            var socket = await ConnectAsync(hub);
            await SendAsync(socket, Hello(token));
            Assert.Equal(MessageTypes.Welcome, (await NextAsync(socket))!.Type);
            try
            {
                for (var i = 0; i < asks; i++) await SendAsync(socket, Envelope.Create(MessageTypes.LibrarySync, new LibrarySyncData(), id: "s" + i).ToJson());
            }
            catch (WebSocketException)
            {
                // Dropped while it still asked.
            }
            return socket;
        }
        async Task<int> ReadToTheEndAsync(ClientWebSocket socket)
        {
            var read = 0;
            try
            {
                while (await NextAsync(socket) is not null) read++;
            }
            catch (WebSocketException)
            {
                return read;
            }
            throw new InvalidOperationException($"it was all sent and closed, after {read} messages");
        }
        using (var first = await SyncAsync(0))
        {
            var data = JsonSerializer.SerializeToElement(new { text = new string('x', 240_000) });
            await SendAsync(first, Envelope.Create(MessageTypes.LibraryPut, new LibraryPutData
            {
                Records = [.. Enumerable.Range(1, 3).Select(i => new LibraryRecord { Collection = "test", Id = "r" + i, UpdatedAt = i, Data = data })],
            }, id: "p").ToJson());
            Assert.Equal(MessageTypes.Ok, (await NextAsync(first))!.Type);
        }
        using (var asking = await SyncAsync(100))
        {
            for (var i = 0; i < 100 && !_log.Lines.Any(l => l.StartsWith("Send queue", StringComparison.Ordinal)); i++) await Task.Delay(100);
            Assert.Contains(_log.Lines, l => l.StartsWith("Send queue", StringComparison.Ordinal));
            Assert.InRange(await ReadToTheEndAsync(asking), 0, 40);
        }
        // Nor one connection after the other, each with a little less.
        using (var before = await SyncAsync(8))
        using (var now = await SyncAsync(1))
        {
            Assert.Equal(MessageTypes.Ok, (await NextAsync(now))!.Type);
            await ReadToTheEndAsync(before);
        }
        // One that reads gets as much as it likes.
        using var reading = await SyncAsync(0);
        for (var i = 0; i < 40; i++)
        {
            await SendAsync(reading, Envelope.Create(MessageTypes.LibrarySync, new LibrarySyncData(), id: "s").ToJson());
            Assert.Equal(3, (await NextAsync(reading))!.Data<LibrarySyncResult>().Records.Count);
        }
    }

    [Fact]
    public async Task Without_a_hello_it_ends_soon()
    {
        await using var hub = await StartAsync(o => o.InternetHelloTimeout = TimeSpan.FromSeconds(1));
        Assert.Equal(TimeSpan.FromSeconds(5), new HubOptions().InternetHelloTimeout);
        using var silent = await ConnectAsync(hub);
        while (await NextAsync(silent) is not null)
        {
        }
        Assert.Equal(CloseCodes.HelloTimeout, (int)silent.CloseStatus!);
    }

    /// <summary>With a close that waits for its answer they'd keep every place for seconds.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Many_that_hold_on_dont_keep_the_owner_out(bool withWrongToken)
    {
        await using var hub = await StartAsync(o => o.InternetHelloTimeout = TimeSpan.FromMinutes(1));
        var answer = (await (await FromInternetAsync(hub, HttpMethod.Post, HubProtocol.LoginPath, Login())).Content.ReadFromJsonAsync<LoginResponse>(HubProtocol.Json))!;
        var strangers = new List<ClientWebSocket>();
        try
        {
            for (var i = 0; i < 200; i++)
            {
                var stranger = await ConnectAsync(hub);
                strangers.Add(stranger);
                if (withWrongToken) await SendAsync(stranger, Hello("slh1_wrong")); // and never reads the close
            }
            using var phone = await ConnectAsync(hub);
            await SendAsync(phone, Hello(answer.Token));
            Assert.Equal(MessageTypes.Welcome, (await NextAsync(phone))!.Type);
            await SendAsync(phone, Envelope.Create(MessageTypes.Ping, id: "p").ToJson());
            Assert.Equal(MessageTypes.Ok, (await NextAsync(phone))!.Type);
        }
        finally
        {
            foreach (var stranger in strangers) stranger.Dispose();
        }
    }

    // ---- starting

    [Fact]
    public async Task Without_an_address_there_is_no_port()
    {
        await using var hub = await StartAsync(o => o.InternetUrl = null);
        Assert.Null(hub.InternetPort);
        Assert.Null(SonglessHub.ReadRuntimeInfo(_data.Path)!.InternetPort);
        Assert.False((await _http.GetFromJsonAsync<HubInfoResponse>(new Uri(hub.LocalUrl, HubProtocol.InfoPath), HubProtocol.Json))!.SignIn);
        Assert.DoesNotContain(_log.Lines, l => l.Contains("no account", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_address_without_an_account_is_said()
    {
        await using var hub = await StartAsync(account: false);
        Assert.Contains(_log.Lines, l => l.Contains("no account", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Forbidden, (await FromInternetAsync(hub, HttpMethod.Post, HubProtocol.LoginPath, Login())).StatusCode);
    }

    [Theory]
    [InlineData("http://songless.example.org")]
    [InlineData("https://songless.example.org/hub")]
    [InlineData("https://songless.example.org/?a=b")]
    [InlineData("https://anna@songless.example.org")]
    public async Task Only_a_plain_https_address_will_do(string url) =>
        await Assert.ThrowsAsync<ArgumentException>(() => StartAsync(o => o.InternetUrl = new Uri(url)));

    /// <summary>A start that failed leaves the folder free, and the first hub keeps it for itself.</summary>
    [Fact]
    public async Task A_folder_has_one_hub()
    {
        await using (var hub = await StartAsync())
        {
            var refused = await Assert.ThrowsAsync<HubFolderInUseException>(() => StartAsync(account: false));
            Assert.Contains("another hub uses this folder", refused.Message);
            using var other = new TempFolder();
            await Assert.ThrowsAnyAsync<IOException>(() => StartAsync(o => (o.DataDirectory, o.InternetPort) = (other.Path, hub.InternetPort!.Value), account: false));
            await Assert.ThrowsAnyAsync<IOException>(() => StartAsync(o => (o.DataDirectory, o.Port) = (other.Path, hub.Port), account: false));
            await using var next = await StartAsync(o => o.DataDirectory = other.Path);
        }
        await using var again = await StartAsync(account: false);
        Assert.False(File.Exists(_data["library.json.tmp"]));
    }

    // ---- the owner's side

    [Fact]
    public async Task The_admin_endpoints_do_what_the_commands_need()
    {
        await using var hub = await StartAsync();
        const string anna = HubProtocol.AdminAccountsPath + "/anna";
        async Task<HttpStatusCode> Do(HttpMethod method, string path, object? body = null) => (await SendAsync(hub, method, path, body, admin: true)).StatusCode;

        Assert.Equal(HttpStatusCode.Conflict, await Do(HttpMethod.Post, HubProtocol.AdminAccountsPath, new AccountRequest { Name = "bert", Password = Password }));
        Assert.Equal(HttpStatusCode.BadRequest, await Do(HttpMethod.Put, anna + "/password", new AccountRequest { Password = "short" }));
        Assert.Equal(HttpStatusCode.NoContent, await Do(HttpMethod.Put, anna + "/password", new AccountRequest { Password = "another-password" }));
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.PostAsync(new Uri(hub.LocalUrl, HubProtocol.LoginPath), Login())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsync(new Uri(hub.LocalUrl, HubProtocol.LoginPath), Login("another-password"))).StatusCode);
        var status = (await (await SendAsync(hub, HttpMethod.Get, HubProtocol.AdminStatusPath, admin: true)).Content.ReadFromJsonAsync<AdminStatus>(HubProtocol.Json))!;
        Assert.Equal(("anna", 1, 0, "Phone"), (status.Account, status.RefusedHome, status.RefusedInternet, status.LastSignInDevice));
        Assert.Equal(HttpStatusCode.NoContent, await Do(HttpMethod.Post, anna + "/unlock"));
        Assert.Equal(HttpStatusCode.NoContent, await Do(HttpMethod.Post, anna + "/logout"));
        Assert.Empty(hub.Devices);
        Assert.Equal(HttpStatusCode.BadRequest, await Do(HttpMethod.Post, HubProtocol.AdminBackupPath)); // no folder for them
        Assert.Equal(HttpStatusCode.NotFound, await Do(HttpMethod.Delete, HubProtocol.AdminAccountsPath + "/bert"));
        Assert.Equal(HttpStatusCode.NoContent, await Do(HttpMethod.Delete, anna));
        Assert.Equal("[]", await (await SendAsync(hub, HttpMethod.Get, HubProtocol.AdminAccountsPath, admin: true)).Content.ReadAsStringAsync());

        foreach (var (method, path) in new[]
                 {
                     (HttpMethod.Get, HubProtocol.AdminAccountsPath), (HttpMethod.Post, HubProtocol.AdminAccountsPath), (HttpMethod.Put, anna + "/password"), (HttpMethod.Post, anna + "/logout"),
                     (HttpMethod.Post, anna + "/unlock"), (HttpMethod.Delete, anna), (HttpMethod.Post, HubProtocol.AdminBackupPath), (HttpMethod.Get, HubProtocol.AdminStatusPath),
                 })
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(hub, method, path)).StatusCode);
    }
}
