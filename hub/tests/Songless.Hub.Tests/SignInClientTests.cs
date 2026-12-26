using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Songless.Hub.Client;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>Signing in with the client library, and what it does with the hub's internet address. The rules' cases are
/// shared with the iPhone app (server-sign-in.json).</summary>
public class SignInClientTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly JsonElement Fixture =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "server-sign-in.json"))).RootElement;
    private static readonly DeviceInfo Phone = new() { Name = "Phone", Kind = DeviceKinds.IPhone, InstallId = "0123456789abcdef0123456789abcdef" };

    private static string? Text(JsonElement at, string name) =>
        at.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;

    private static Uri? Url(JsonElement at, string name) => Text(at, name) is { } text ? new Uri(text) : null;

    private static void Same(string what, Uri? expected, Uri? actual) =>
        Assert.True(expected is null ? actual is null : actual is not null && HubCredentials.SameAddress(expected, actual), $"{what}: {actual?.ToString() ?? "none"} instead of {expected?.ToString() ?? "none"}");

    /// <summary>A port nothing listens on (yet).</summary>
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, what);
            await Task.Delay(10);
        }
    }

    // ---- the shared cases

    [Fact]
    public void What_was_typed_leads_to_these_addresses()
    {
        foreach (var at in Fixture.GetProperty("candidates").EnumerateArray())
        {
            var typed = Text(at, "typed")!;
            if (Text(at, "error") is { } code)
            {
                Assert.Equal(code, Assert.Throws<HubException>(() => HubSignIn.Candidates(typed)).Code);
                continue;
            }
            var urls = HubSignIn.Candidates(typed);
            var expected = at.GetProperty("urls").EnumerateArray().Select(u => new Uri(u.GetString()!)).ToList();
            Assert.Equal(expected.Count, urls.Count);
            for (var i = 0; i < urls.Count; i++) Same(typed, expected[i], urls[i]);
        }
    }

    [Fact]
    public void The_answer_becomes_credentials()
    {
        foreach (var at in Fixture.GetProperty("credentials").EnumerateArray())
        {
            var name = Text(at, "name")!;
            var place = at.GetProperty("place");
            var reply = at.GetProperty("reply").Deserialize<LoginResponse>(HubProtocol.Json)! with { DeviceId = "d", Token = "slh1_t", Hub = new HubInfo { Id = "hub-1", Name = "Hub" } };
            var credentials = HubSignIn.ToCredentials(new HubSignIn.Place(Url(place, "url")!, Text(place, "pin"), null), " Anna ", reply);
            Same(name, Url(at, "hub"), credentials.HubUrl);
            Same(name, Url(at, "away"), credentials.AwayUrl);
            Same(name, Url(at, "internet"), credentials.InternetUrl);
            Assert.Null(credentials.FoundUrl);
            Assert.Equal(Text(at, "fingerprint"), credentials.Fingerprint);
            Assert.Equal(("anna", "d", "slh1_t", "hub-1", "Hub"), (credentials.Account, credentials.DeviceId, credentials.Token, credentials.HubId, credentials.HubName));
        }
    }

    [Fact]
    public void A_welcome_changes_the_addresses()
    {
        foreach (var at in Fixture.GetProperty("welcome").EnumerateArray())
        {
            var name = Text(at, "name")!;
            JsonElement was = at.GetProperty("before"), then = at.GetProperty("after");
            var before = new HubCredentials
            {
                HubUrl = Url(was, "hub")!, FoundUrl = Url(was, "found"), AwayUrl = Url(was, "away"), InternetUrl = Url(was, "internet"), Fingerprint = Text(was, "fingerprint"),
                DeviceId = "d", Token = "slh1_t", HubId = "hub-1", Account = "anna",
            };
            var welcome = at.GetProperty("welcome").Deserialize<WelcomeData>(HubProtocol.Json)!;
            var after = before.With(welcome, Url(at, "from") ?? (welcome.Internet == true ? before.InternetUrl! : before.HubUrl));
            Same(name, Url(then, "hub"), after.HubUrl);
            Same(name, Url(then, "found"), after.FoundUrl);
            Same(name, Url(then, "away"), after.AwayUrl);
            Same(name, Url(then, "internet"), after.InternetUrl);
            Assert.Equal(Text(then, "fingerprint"), after.Fingerprint);
            Assert.Equal(("d", "slh1_t", "hub-1", "anna"), (after.DeviceId, after.Token, after.HubId, after.Account));
        }
    }

    [Fact]
    public void Another_hub_counts_as_foreign_only_at_the_internet_address()
    {
        foreach (var at in Fixture.GetProperty("foreign").EnumerateArray())
        {
            var credentials = new HubCredentials { HubUrl = new Uri("https://192.168.1.10:7843"), InternetUrl = new Uri("https://songless.example.org"), HubId = Text(at, "stored")! };
            var welcome = new WelcomeData { Hub = new HubInfo { Id = Text(at, "welcome")! } };
            Assert.Equal(at.GetProperty("foreign").GetBoolean(), credentials.IsForeign(welcome, Url(at, "address")!));
        }
    }

    [Fact]
    public void The_pin_is_for_every_address_but_the_internet_one()
    {
        var credentials = new HubCredentials
        {
            HubUrl = new Uri("https://192.168.1.10:7843"), AwayUrl = new Uri("https://100.101.102.103:7843"),
            InternetUrl = new Uri("https://songless.example.org"), Fingerprint = "PIN",
        };
        foreach (var at in Fixture.GetProperty("pins").EnumerateArray())
            Assert.Equal(Text(at, "pin"), credentials.PinFor(Url(at, "address")!));
    }

    [Fact]
    public void The_internet_address_is_never_the_own_network()
    {
        foreach (var at in Fixture.GetProperty("ownNetwork").EnumerateArray())
        {
            var address = Url(at, "address")!;
            var credentials = new HubCredentials { HubUrl = new Uri("https://192.168.1.10:7843"), InternetUrl = Url(at, "internet") };
            var internet = at.TryGetProperty("welcomeInternet", out var said) && said.GetBoolean();
            Assert.True(at.GetProperty("own").GetBoolean() == credentials.IsOwnNetwork(address, internet), at.ToString());
        }
    }

    // ---- what is kept, and what is shown

    [Fact]
    public void Addresses_are_tried_in_order_each_once()
    {
        var credentials = new HubCredentials
        {
            FoundUrl = new Uri("https://192.168.1.20:7843"), HubUrl = new Uri("https://hub.example.org/"),
            AwayUrl = new Uri("https://192.168.1.20:7843/"), InternetUrl = new Uri("https://HUB.example.org:443"),
        };
        Assert.Equal(["https://192.168.1.20:7843/", "https://hub.example.org/"], credentials.Addresses.Select(u => u.ToString()));
    }

    [Fact]
    public void Credentials_from_before_still_open_and_new_ones_come_back_whole()
    {
        // As the Windows and Android apps saved them until now.
        var old = JsonSerializer.Deserialize<HubCredentials>("""
            {"HubUrl":"https://192.168.1.10:7843","DeviceId":"d","Token":"slh1_t","Fingerprint":"PIN","HubId":"hub-1","HubName":"Hub","FoundUrl":null,"AwayUrl":"https://100.101.102.103:7843"}
            """)!;
        Assert.Equal((null, null, "PIN"), (old.Account, old.InternetUrl, old.PinFor(old.HubUrl)));
        var signedIn = old with { Account = "anna", InternetUrl = new Uri("https://songless.example.org") };
        var json = JsonSerializer.Serialize(signedIn);
        Assert.Equal(signedIn, JsonSerializer.Deserialize<HubCredentials>(json));
        Assert.DoesNotContain("Addresses", json);
    }

    [Fact]
    public void Older_messages_still_read_and_new_fields_stay_out_when_unused()
    {
        var welcome = JsonSerializer.Deserialize<WelcomeData>("""{"protocol":1,"deviceId":"a","hub":{"id":"h","name":"Hub","version":"0.1.0"},"serverTime":1,"snapshot":{"devices":[{"id":"a","name":"PC","kind":"pc","online":true}],"states":[]},"features":["library"]}""", HubProtocol.Json)!;
        Assert.Equal((null, null, null, null), (welcome.Internet, welcome.Access, welcome.Home, welcome.InternetUrl));
        Assert.Null(welcome.Snapshot.Devices[0].Syncing);
        Assert.Null(JsonSerializer.Deserialize<HubInfoResponse>("""{"id":"h","name":"Hub","version":"0.1.0","protocols":[1],"tls":true}""", HubProtocol.Json)!.SignIn);
        var json = JsonSerializer.Serialize(welcome, HubProtocol.Json);
        foreach (var field in new[] { "internet", "access", "home", "syncing", "installId" }) Assert.DoesNotContain($"\"{field}", json);
    }

    [Fact]
    public void Passwords_and_tokens_stay_out_of_texts()
    {
        const string Secret = "correct horse battery";
        Assert.DoesNotContain(Secret, new LoginRequest { Name = Secret, Password = Secret, Device = Phone }.ToString());
        Assert.DoesNotContain(Secret, new AccountRequest { Name = "anna", Password = Secret }.ToString());
        Assert.DoesNotContain(Secret, new LoginResponse { DeviceId = "d", Token = Secret }.ToString());
        Assert.DoesNotContain(Secret, new HubCredentials { Token = Secret }.ToString());
    }

    [Theory]
    [InlineData("0123456789abcdef", true)]
    [InlineData("5F0C-abcd-0123-XYZ", true)]
    [InlineData("0123456789abcde", false)]
    [InlineData("0123456789abcde_", false)]
    [InlineData("0123456789abcdé0", false)]
    [InlineData("", false)]
    public void Install_ids_are_checked_and_carried_on(string id, bool good)
    {
        Assert.Equal(good, Validation.IsInstallId(id));
        if (good) Assert.Equal(id, Validation.Device(Phone with { InstallId = id }).InstallId);
        else Assert.Equal(ErrorCodes.BadRequest, Assert.Throws<HubRequestException>(() => Validation.Device(Phone with { InstallId = id })).Code);
        Assert.False(Validation.IsInstallId(new string('a', 65)));
        Assert.Null(Validation.Device(Phone with { InstallId = null }).InstallId);
    }

    [Fact]
    public void A_new_install_id_is_one_the_hub_takes()
    {
        var id = HubSignIn.NewInstallId();
        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.True(Validation.IsInstallId(id));
        Assert.NotEqual(id, HubSignIn.NewInstallId());
    }

    // ---- finding the hub

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<HubException>(action)).Code;

    [Fact]
    public async Task A_hub_at_home_is_found_with_its_pin()
    {
        await using var hub = await new FakeHub().AtHome().StartAsync(FakeHub.NewCertificate());
        var place = await HubSignIn.FindAsync($"127.0.0.1:{hub.Port}");
        Assert.Equal((hub.Pin, "Songless Server"), (place.Pin, place.HubName));
        Same("place", hub.Url, place.Url);
    }

    [Fact]
    public async Task On_this_machine_plain_http_will_do()
    {
        await using var hub = await new FakeHub().AtHome().StartAsync();
        var place = await HubSignIn.FindAsync($"127.0.0.1:{hub.Port}");
        Assert.Null(place.Pin);
        Same("place", hub.Url, place.Url);
    }

    [Fact]
    public async Task The_internet_port_is_known_by_its_empty_answer()
    {
        await using var hub = await new FakeHub().OnTheInternet().StartAsync(FakeHub.NewCertificate());
        var place = await HubSignIn.FindAsync($"127.0.0.1:{hub.Port}", hub.Trusted, default);
        Assert.Equal((null, null), (place.Pin, place.HubName));
        Assert.Equal(["GET /v1/info", "GET /v1/login"], hub.Requests);
    }

    [Fact]
    public async Task Hubs_without_an_account_and_things_that_are_no_hub_say_so()
    {
        await using var hub = await new FakeHub().StartAsync();
        var typed = $"http://127.0.0.1:{hub.Port}";
        Assert.Equal(HubSignIn.Unreachable, await RefusedAsync(() => HubSignIn.FindAsync(typed)));
        hub.LoginAsked = HttpStatusCode.OK;
        Assert.Equal(HubSignIn.Unreachable, await RefusedAsync(() => HubSignIn.FindAsync(typed)));
        hub.Info = () => new HubInfoResponse();
        Assert.Equal(HubSignIn.Unreachable, await RefusedAsync(() => HubSignIn.FindAsync(typed)));
        hub.Info = () => new HubInfoResponse { Id = "hub-1" };
        Assert.Equal(HubSignIn.Unsupported, await RefusedAsync(() => HubSignIn.FindAsync(typed)));
        hub.Info = () => new HubInfoResponse { Id = "hub-1", SignIn = false };
        Assert.Equal(HubSignIn.NoAccount, await RefusedAsync(() => HubSignIn.FindAsync(typed)));
        Assert.Equal(HubSignIn.Unreachable, await RefusedAsync(() => HubSignIn.FindAsync($"127.0.0.1:{FreePort()}")));
        Assert.Equal(HubSignIn.BadAddress, await RefusedAsync(() => HubSignIn.FindAsync("")));
    }

    [Fact]
    public async Task A_stranger_with_its_own_certificate_is_no_place_for_a_password()
    {
        await using var hub = await new FakeHub().AtHome().StartAsync(FakeHub.NewCertificate());
        Assert.Equal(HubSignIn.UntrustedCertificate, await RefusedAsync(() => HubSignIn.FindAsync($"127.0.0.1:{hub.Port}", null, default, isLocal: _ => false)));
        Assert.Empty(hub.Requests);
    }

    [Fact]
    public async Task Stopping_the_search_is_no_failure()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HubSignIn.FindAsync($"127.0.0.1:{FreePort()}", stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HubSignIn.SignInAsync(new(new Uri($"http://127.0.0.1:{FreePort()}"), null, null), "anna", "x", Phone, stop.Token));
    }

    // ---- sending the password

    private static IResult Refuse(int status, string code, long? wait = null) =>
        Results.Json(new HttpError { Error = new ErrorData { Code = code, RetryAfterMs = wait } }, HubProtocol.Json, statusCode: status);

    [Fact]
    public async Task Signing_in_sends_the_device_and_keeps_what_the_hub_says()
    {
        await using var hub = await new FakeHub().AtHome().StartAsync(FakeHub.NewCertificate());
        hub.Login = _ => Results.Json(new LoginResponse
        {
            DeviceId = "d1", Token = "slh1_new", Hub = new HubInfo { Id = "hub-1", Name = "Songless Server" }, InternetUrl = "https://songless.example.org",
        }, HubProtocol.Json);
        var credentials = await HubSignIn.SignInAsync(new(hub.Url, hub.Pin, null), " Anna", "made-up password", Phone);
        Assert.Equal(("d1", "slh1_new", "anna", hub.Pin), (credentials.DeviceId, credentials.Token, credentials.Account, credentials.Fingerprint));
        Same("internet", new Uri("https://songless.example.org"), credentials.InternetUrl);
        var sent = JsonSerializer.Deserialize<LoginRequest>(Assert.Single(hub.Requests)["POST /v1/login ".Length..], HubProtocol.Json)!;
        Assert.Equal(("anna", "made-up password", Phone.InstallId, "Phone"), (sent.Name, sent.Password, sent.Device!.InstallId, sent.Device.Name));
    }

    [Fact]
    public async Task Refusals_come_with_their_code_and_the_wait()
    {
        await using var hub = await new FakeHub().StartAsync();
        Task<HubCredentials> SignIn() => HubSignIn.SignInAsync(new(hub.Url, null, null), "anna", "made-up password", Phone);
        hub.Login = _ => Refuse(403, ErrorCodes.InvalidCredentials);
        Assert.Equal(ErrorCodes.InvalidCredentials, await RefusedAsync(SignIn));
        hub.Login = _ => Refuse(409, ErrorCodes.TooManyDevices);
        Assert.Equal(ErrorCodes.TooManyDevices, await RefusedAsync(SignIn));
        hub.Login = _ => Refuse(429, ErrorCodes.RateLimited, 30_000);
        var limited = await Assert.ThrowsAsync<HubException>(SignIn);
        Assert.Equal((ErrorCodes.RateLimited, 30_000L), (limited.Code, limited.RetryAfterMs));
        hub.Login = context =>
        {
            context.Response.Headers.RetryAfter = "7";
            return Results.StatusCode(429);
        };
        limited = await Assert.ThrowsAsync<HubException>(SignIn);
        Assert.Equal((ErrorCodes.RateLimited, 7_000L), (limited.Code, limited.RetryAfterMs));
        hub.Login = _ => Results.StatusCode(502);
        Assert.Equal(HubSignIn.Unreachable, await RefusedAsync(SignIn));
        hub.Login = _ => Results.Text("<html>");
        Assert.Equal(HubSignIn.Unreachable, await RefusedAsync(SignIn));
    }

    [Fact]
    public async Task The_password_goes_nowhere_else()
    {
        using var certificate = FakeHub.NewCertificate();
        // With the same certificate, so only the redirect itself can stop it.
        await using var elsewhere = await new FakeHub().StartAsync(certificate);
        await using var hub = await new FakeHub().StartAsync(certificate);
        // Plain http to anything but this machine: not even a connection.
        Assert.Equal(ErrorCodes.InsecureAddress, await RefusedAsync(() => HubSignIn.SignInAsync(new(new Uri($"http://192.168.1.10:{hub.Port}"), null, null), "anna", "x", Phone)));
        // Another certificate than the one that was confirmed, and one nobody vouches for.
        Assert.Equal(HubSignIn.UntrustedCertificate, await RefusedAsync(() => HubSignIn.SignInAsync(new(hub.Url, Convert.ToBase64String(new byte[32]), null), "anna", "x", Phone)));
        Assert.Equal(HubSignIn.UntrustedCertificate, await RefusedAsync(() => HubSignIn.SignInAsync(new(hub.Url, null, null), "anna", "x", Phone)));
        Assert.Empty(hub.Requests);
        // A redirect isn't followed.
        hub.Login = _ => Results.Redirect(new Uri(elsewhere.Url, HubProtocol.LoginPath).ToString(), preserveMethod: true);
        Assert.Equal(HubSignIn.Unreachable, await RefusedAsync(() => HubSignIn.SignInAsync(new(hub.Url, hub.Pin, null), "anna", "x", Phone)));
        Assert.Single(hub.Requests);
        Assert.Empty(elsewhere.Requests);
    }

    // ---- the connection

    /// <summary>A client whose pauses would outlast the test: what it does in time, it does without one.</summary>
    private static HubClient Client(HubCredentials credentials, FakeHub internet, TimeSpan? lookAfter = null) => new(credentials, new HubClientOptions
    {
        MinReconnectDelay = TimeSpan.FromMinutes(5), MaxReconnectDelay = TimeSpan.FromMinutes(5),
        HomeLookAfter = lookAfter ?? TimeSpan.FromMinutes(5), HomeLookEvery = TimeSpan.FromMinutes(5),
        SystemCheck = internet.Trusted, Device = Phone,
    });

    private static HubCredentials SignedIn(FakeHub internet, int homePort, string? pin) => new()
    {
        HubUrl = new Uri($"https://127.0.0.1:{homePort}"), InternetUrl = internet.Url, Fingerprint = pin,
        DeviceId = "me", Token = "slh1_secret", HubId = "hub-1", Account = "anna",
    };

    private static bool Got(FakeHub hub, string type) => hub.Messages.Any(m => m.Type == type);

    /// <summary>What the hub repeats in every welcome.</summary>
    private static Func<WelcomeData, WelcomeData> Named(Func<FakeHub> hub) => welcome => welcome with { InternetUrl = hub().Url.ToString() };

    [Fact]
    public async Task Away_from_home_it_syncs_through_the_internet_and_goes_home_by_itself()
    {
        using var homeCertificate = FakeHub.NewCertificate();
        var homePort = FreePort();
        FakeHub? internet = null;
        internet = await new FakeHub().OnTheInternet(Named(() => internet!)).StartAsync(FakeHub.NewCertificate());
        await using var _ = internet;
        await using var client = Client(SignedIn(internet, homePort, HubPairing.Pin(homeCertificate)), internet, TimeSpan.FromMilliseconds(200));
        client.Start();
        await client.WaitUntilConnectedAsync().WaitAsync(Wait);
        Same("address", internet.Url, client.Address);
        Assert.True(client.IsLibraryOnly);
        Assert.False(client.IsOwnNetwork); // by its address it would be
        Assert.Equal(Phone.InstallId, internet.Messages.First().DataAs<HelloData>()!.Device!.InstallId);

        // Playback stays here, and nobody waits for an answer.
        await client.PublishStateAsync(Samples.Playing(position: 5_000)).WaitAsync(Wait);
        await client.PingAsync().WaitAsync(Wait);
        Assert.False(Got(internet, MessageTypes.StatePublish));

        // Nobody was home at the first look; the network changed, the app says so.
        await Task.Delay(300);
        await using var home = await new FakeHub().AtHome().StartAsync(homeCertificate, homePort);
        client.LookForHome();
        await UntilAsync(() => Got(home, MessageTypes.StatePublish), "the state never reached the hub at home");
        Same("address", home.Url, client.Address);
        Assert.False(client.IsLibraryOnly);
        Assert.True(client.IsOwnNetwork);
        // The look itself carries no token.
        Assert.Equal("GET /v1/info", home.Requests.First());
        Assert.True(home.Messages.First(m => m.Type == MessageTypes.StatePublish).DataAs<StatePublishData>()!.State.PositionMs >= 5_000);
    }

    [Fact]
    public async Task The_hub_at_home_was_only_gone_for_a_moment()
    {
        using var certificate = FakeHub.NewCertificate();
        FakeHub? internet = null;
        internet = await new FakeHub().OnTheInternet(Named(() => internet!)).StartAsync(FakeHub.NewCertificate());
        await using var _ = internet;
        var port = FreePort();
        await using var client = Client(SignedIn(internet, port, HubPairing.Pin(certificate)), internet, TimeSpan.FromMilliseconds(400));
        client.Start();
        await client.WaitUntilConnectedAsync().WaitAsync(Wait);
        await using var home = await new FakeHub().AtHome().StartAsync(certificate, port);
        // No event, no call: it looks by itself.
        await UntilAsync(() => Got(home, MessageTypes.Hello), "never came home");
        await client.WaitUntilConnectedAsync().WaitAsync(Wait);
        Same("address", home.Url, client.Address);
    }

    [Fact]
    public async Task The_way_over_the_tailnet_counts_too()
    {
        using var certificate = FakeHub.NewCertificate();
        var awayPort = FreePort();
        FakeHub? internet = null;
        internet = await new FakeHub().OnTheInternet(w => w with { InternetUrl = internet!.Url.ToString(), AwayUrls = [$"https://127.0.0.1:{awayPort}"] })
            .StartAsync(FakeHub.NewCertificate());
        await using var _ = internet;
        await using var client = Client(SignedIn(internet, FreePort(), HubPairing.Pin(certificate)), internet);
        client.Start();
        await client.WaitUntilConnectedAsync().WaitAsync(Wait);
        client.LookForHome(); // nobody there yet
        await Task.Delay(100);
        await using var away = await new FakeHub().AtHome().StartAsync(certificate, awayPort);
        client.LookForHome();
        await UntilAsync(() => Got(away, MessageTypes.Hello), "never connected over the away address");
    }

    [Fact]
    public async Task Home_that_answers_but_takes_no_connection_doesnt_send_it_back_and_forth()
    {
        using var certificate = FakeHub.NewCertificate();
        FakeHub? internet = null;
        internet = await new FakeHub().OnTheInternet(Named(() => internet!)).StartAsync(FakeHub.NewCertificate());
        await using var _ = internet;
        await using var home = await new FakeHub().AtHome().StartAsync(certificate);
        home.Welcome = null;
        await using var client = Client(SignedIn(internet, home.Port, HubPairing.Pin(certificate)), internet, TimeSpan.FromMilliseconds(50));
        client.Start();
        // Once at the start, once after the look, and then it stays.
        await UntilAsync(() => internet.Messages.Count(m => m.Type == MessageTypes.Hello) == 2, "never came back");
        await Task.Delay(600);
        Assert.Equal(2, internet.Messages.Count(m => m.Type == MessageTypes.Hello));
        Assert.Equal(1, home.Requests.Count(r => r == "GET /v1/info"));
        Assert.Equal(HubConnectionState.Connected, client.State);
    }

    [Fact]
    public async Task Another_hub_at_the_internet_address_gets_nothing_and_changes_nothing()
    {
        await using var stranger = await new FakeHub { HubId = "hub-2" }.OnTheInternet(w => w with
        {
            AwayUrls = ["https://203.0.113.9"], Home = new HomeAddress { Url = "https://203.0.113.9:7843", Fingerprint = "THEIRS" },
        }).StartAsync(FakeHub.NewCertificate());
        var credentials = SignedIn(stranger, FreePort(), "PIN");
        await using var client = Client(credentials, stranger);
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var heard = 0;
        client.Diagnostic += log.Enqueue;
        client.Welcomed += _ => heard++;
        client.AddressChanged += _ => heard++;
        client.Revoked += _ => heard++;
        await client.PublishStateAsync(Samples.Playing());
        client.Start();
        await UntilAsync(() => log.Any(l => l.Contains("another hub answers")), "it was taken for the own hub");
        await UntilAsync(() => client.State == HubConnectionState.Disconnected, "still connected");
        await Task.Delay(100);
        Assert.Equal(0, heard);
        Assert.Equal(MessageTypes.Hello, Assert.Single(stranger.Messages).Type);
        Assert.False(client.IsLibraryOnly);
    }

    [Fact]
    public async Task A_place_that_never_answers_holds_nobody_up()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start(); // takes the connection and says nothing
        FakeHub? internet = null;
        internet = await new FakeHub().OnTheInternet(Named(() => internet!)).StartAsync(FakeHub.NewCertificate());
        await using var _ = internet;
        await using var client = Client(SignedIn(internet, ((IPEndPoint)silent.LocalEndpoint).Port, "PIN"), internet);
        client.Start();
        // 3 s for the silent one, not 10.
        await client.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Same("address", internet.Url, client.Address);
    }

    [Fact]
    public async Task At_home_it_learns_the_internet_address_and_forgets_it_again()
    {
        await using var hub = await new FakeHub().AtHome().StartAsync();
        string? named = "https://songless.example.org";
        hub.Welcome = () => hub.Greeting() with { InternetUrl = named };
        var credentials = new HubCredentials { HubUrl = hub.Url, DeviceId = "me", Token = "slh1_secret", HubId = "hub-1" };
        for (var round = 0; round < 2; round++)
        {
            await using var client = Client(credentials, hub);
            client.AddressChanged += changed => credentials = changed;
            client.Start();
            await client.WaitUntilConnectedAsync().WaitAsync(Wait);
            await UntilAsync(() => credentials.InternetUrl?.ToString().TrimEnd('/') == named, "the address wasn't kept or forgotten");
            Assert.True(client.IsOwnNetwork);
            named = null;
        }
    }

    [Fact]
    public async Task Looking_for_home_does_no_harm_in_any_state()
    {
        await using var hub = await new FakeHub().AtHome().StartAsync();
        var client = Client(new HubCredentials { HubUrl = hub.Url, DeviceId = "me", Token = "slh1_secret", HubId = "hub-1" }, hub);
        client.LookForHome();
        client.Start();
        client.LookForHome();
        await client.WaitUntilConnectedAsync().WaitAsync(Wait);
        client.LookForHome();
        await Task.Delay(100);
        Assert.Equal(HubConnectionState.Connected, client.State);
        Assert.DoesNotContain("GET /v1/info", hub.Requests);
        await client.DisposeAsync();
        client.LookForHome();
        Assert.Equal(HubConnectionState.Stopped, client.State);
    }
}
