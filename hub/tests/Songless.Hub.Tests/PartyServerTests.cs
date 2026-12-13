using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Songless.Hub.Party;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>The party's page over real HTTP (this machine only), and a party on the hub for a phone.</summary>
public sealed class PartyServerTests
{
    private static Task<PartyHost> StartAsync() =>
        PartyHost.StartAsync(new PartyOptions(), (_, _) => Task.FromResult<IReadOnlyList<Track>>([Samples.Track("a"), Samples.Track("b")]),
            new PartyHostOptions { Port = 0, Loopback = true });

    private sealed class GuestPage(PartyState party) : IDisposable
    {
        private readonly Uri _url = new(party.Url);
        public HttpClient Http { get; } = new(new SocketsHttpHandler { UseCookies = false });
        public string Key { get; set; } = new Uri(party.Url).Fragment[1..];
        public string? Guest { get; set; }

        public HttpRequestMessage Request(HttpMethod method, string path, object? body = null)
        {
            var request = new HttpRequestMessage(method, new Uri(_url, path));
            if (Key.Length > 0) request.Headers.Add("X-Party", Key);
            if (Guest is not null) request.Headers.Add("X-Guest", Guest);
            if (body is not null) request.Content = JsonContent.Create(body);
            return request;
        }

        public async Task<(int Status, JsonElement Body)> SendAsync(HttpRequestMessage request)
        {
            using var response = await Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
        }

        public Task<(int Status, JsonElement Body)> PostAsync(string path, object body) => SendAsync(Request(HttpMethod.Post, path, body));
        public Task<(int Status, JsonElement Body)> GetAsync(string path) => SendAsync(Request(HttpMethod.Get, path));

        public async Task JoinAsync(string name)
        {
            var (status, body) = await PostAsync("/api/join", new { name });
            Assert.Equal(200, status);
            Guest = body.GetProperty("key").GetString();
        }

        public void Dispose() => Http.Dispose();
    }

    private static (int, string?) Refused((int Status, JsonElement Body) answer) => (answer.Status, answer.Body.GetProperty("error").GetString());

    [Fact]
    public async Task AGuestJoinsSearchesWishesAndVotes()
    {
        await using var party = await StartAsync();
        using var anna = new GuestPage(party.State);
        using var ben = new GuestPage(party.State);
        await anna.JoinAsync("Anna");
        await ben.JoinAsync("Ben");
        var (status, found) = await anna.PostAsync("/api/search", new { query = "rick" });
        Assert.Equal(200, status);
        var songs = found.GetProperty("songs");
        Assert.Equal(2, songs.GetArrayLength());
        var (wished, answer) = await anna.PostAsync("/api/wish", new { @ref = songs[0].GetProperty("ref").GetString() });
        Assert.Equal((200, "queued"), (wished, answer.GetProperty("status").GetString()));
        party.SetNow(new PartyNow { IsPlaying = true, Queue = [new PartyQueueEntry { Track = Samples.Track("a"), WishId = "w1" }] });
        Assert.Equal(204, (await ben.PostAsync("/api/vote", new { wish = "w1", on = true })).Status);
        var (_, state) = await ben.GetAsync("/api/state?v=0");
        var entry = state.GetProperty("queue")[0];
        Assert.Equal(("Anna", 2, true), (entry.GetProperty("by").GetString(), entry.GetProperty("votes").GetInt32(), entry.GetProperty("voted").GetBoolean()));
        Assert.Equal(2, party.State.Wishes[0].Votes);
        Assert.Equal(204, (await anna.PostAsync("/api/withdraw", new { wish = "w1" })).Status);
        Assert.Equal(PartyWishStatus.Withdrawn, party.State.Wishes[0].Status);
    }

    /// <summary>In Polish the guest is written to as in the apps: Twój, Ci.</summary>
    [Fact]
    public async Task ThePolishPageWritesToTheGuestWithACapital()
    {
        await using var party = await StartAsync();
        using var guest = new GuestPage(party.State);
        using var response = await guest.Http.SendAsync(guest.Request(HttpMethod.Get, "/party.js"));
        var script = await response.Content.ReadAsStringAsync();
        Assert.Contains("Twoje", script);
        Assert.DoesNotMatch(@"\b(twój|twoj\w*|twoi\w*|twoim|ci|cię|tobie|ciebie)\b", script);
    }

    [Fact]
    public async Task ThePageIsEmptyAndLocked()
    {
        await using var party = await StartAsync();
        using var guest = new GuestPage(party.State) { Key = "" };
        var key = new Uri(party.State.Url).Fragment[1..];
        foreach (var path in new[] { "/", "/party.js", "/party.css", "/icon.svg" })
        {
            using var response = await guest.Http.SendAsync(guest.Request(HttpMethod.Get, path));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains("Set-Cookie"));
            Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
            var policy = string.Join(';', response.Headers.GetValues("Content-Security-Policy"));
            Assert.Contains("default-src 'none'", policy);
            Assert.DoesNotContain("unsafe", policy);
            Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            // The key is in no page.
            Assert.DoesNotContain(key, await response.Content.ReadAsStringAsync());
        }
        // Without the key, or as nobody, nothing is told.
        Assert.Equal((401, "link"), Refused(await guest.GetAsync("/api/state?v=0")));
        Assert.Equal((401, "link"), Refused(await guest.PostAsync("/api/join", new { name = "Eve" })));
        Assert.Equal((401, "link"), Refused(await guest.GetAsync("/api/state?v=0&key=" + key)));
        guest.Key = key;
        Assert.Equal((401, "join"), Refused(await guest.GetAsync("/api/state?v=0")));
        Assert.Equal((401, "join"), Refused(await guest.PostAsync("/api/search", new { query = "abc" })));
        // Nothing else is here, and nothing of the hub.
        foreach (var path in new[] { "/api/else", "/v1/info", "/v1/ws", "/overlay", "/../hub.json", "/party.html" })
            Assert.Equal(404, (await guest.GetAsync(path)).Status);
        Assert.Empty(party.State.Guests);
    }

    [Fact]
    public async Task OtherSitesAndNamesAreRefused()
    {
        await using var party = await StartAsync();
        using var guest = new GuestPage(party.State);
        await guest.JoinAsync("Anna");
        // A name pointed at this machine (DNS rebinding).
        var named = guest.Request(HttpMethod.Get, "/api/state?v=0");
        named.Headers.Host = $"party.example:{party.Port}";
        Assert.Equal(403, (await guest.SendAsync(named)).Status);
        // A page elsewhere.
        var elsewhere = guest.Request(HttpMethod.Post, "/api/join", new { name = "Eve" });
        elsewhere.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(403, (await guest.SendAsync(elsewhere)).Status);
        var across = guest.Request(HttpMethod.Get, "/api/state?v=0");
        across.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(403, (await guest.SendAsync(across)).Status);
        // Its own page is fine, and a link to the page from a message.
        var own = guest.Request(HttpMethod.Get, "/api/state?v=0");
        own.Headers.Add("Origin", $"http://127.0.0.1:{party.Port}");
        own.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(200, (await guest.SendAsync(own)).Status);
        var opened = guest.Request(HttpMethod.Get, "/");
        opened.Headers.Add("Sec-Fetch-Site", "cross-site");
        using (var page = await guest.Http.SendAsync(opened)) Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        // A form can't send JSON.
        var form = guest.Request(HttpMethod.Post, "/api/wish");
        form.Content = new StringContent("{\"ref\":\"x\"}", Encoding.UTF8, "text/plain");
        Assert.Equal(400, (await guest.SendAsync(form)).Status);
    }

    [Fact]
    public async Task TooLongOrBrokenRequestsAreRefused()
    {
        await using var party = await StartAsync();
        using var guest = new GuestPage(party.State);
        await guest.JoinAsync("Anna");
        Assert.Equal(400, (await guest.PostAsync("/api/search", new { query = new string('x', 5000) })).Status);
        Assert.Equal(400, (await guest.PostAsync("/api/search", new { query = "a" })).Status);
        var broken = guest.Request(HttpMethod.Post, "/api/search");
        broken.Content = new StringContent("{", Encoding.UTF8, "application/json");
        Assert.Equal(400, (await guest.SendAsync(broken)).Status);
        Assert.Equal((409, "gone"), Refused(await guest.PostAsync("/api/wish", new { @ref = "<script>" })));
    }

    [Fact]
    public async Task EndingThePartyTellsEveryOpenPageAndClosesThePort()
    {
        var party = await StartAsync();
        using var guest = new GuestPage(party.State);
        await guest.JoinAsync("Anna");
        var (_, state) = await guest.GetAsync("/api/state?v=0");
        var waiting = guest.GetAsync($"/api/state?v={state.GetProperty("v").GetInt64()}");
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);
        party.End();
        Assert.Equal((410, "ended"), Refused(await waiting.WaitAsync(TimeSpan.FromSeconds(5))));
        Assert.Equal((410, "ended"), Refused(await guest.PostAsync("/api/search", new { query = "abc" })));
        var port = party.Port;
        await party.DisposeAsync();
        using var socket = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => socket.ConnectAsync(IPAddress.Loopback, port));
    }

    [Fact]
    public async Task ATakenPortIsPassedOver()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var taken = ((IPEndPoint)other.LocalEndpoint).Port;
        await using var party = await PartyHost.StartAsync(new PartyOptions(), (_, _) => Task.FromResult<IReadOnlyList<Track>>([]), new PartyHostOptions { Port = taken, Loopback = true });
        Assert.InRange(party.Port, taken + 1, taken + 4);
    }

    [Fact]
    public async Task WithoutAPrivateNetworkThereIsNoParty()
    {
        var options = new PartyHostOptions { Port = 0, LocalAddresses = () => [IPAddress.Parse("100.64.1.2"), IPAddress.Parse("203.0.113.5")] };
        Assert.False(PartyHost.IsPossible(options));
        await Assert.ThrowsAsync<NoPrivateNetworkException>(() => PartyHost.StartAsync(new PartyOptions(), (_, _) => Task.FromResult<IReadOnlyList<Track>>([]), options));
    }

    // MARK: On the hub, for a phone

    private static (EngineHarness Hub, PartyRelay Relay) WithParty()
    {
        var hub = new EngineHarness(o =>
        {
            o.PartyPort = 0;
            o.PartyOnLoopback = true;
        });
        var relay = new PartyRelay(hub.Options, () => [], () => null, hub.Engine.SendTo, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        hub.Engine.Party = relay;
        return (hub, relay);
    }

    [Fact]
    public async Task APhoneHasAPartyOnTheHub()
    {
        var (hub, relay) = WithParty();
        using var _ = hub;
        await using var __ = relay;
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        Assert.Contains(HubFeatures.Party, phone.Welcome!.Features);
        phone.Send(MessageTypes.PartyOpen, new PartyOpenData { Options = new PartyOptions { Approve = true } }, "1");
        var party = (await phone.ReplyAsync("1")).Data<PartyChangedData>().Party;
        pc.Send(MessageTypes.PartyOpen, new PartyOpenData(), "2");
        Assert.Equal(ErrorCodes.PartyBusy, (await pc.ReplyAsync("2")).Data<ErrorData>().Code);
        pc.Send(MessageTypes.PartyAct, new PartyActData { Action = PartyActions.Accept, Id = "w1" }, "3");
        Assert.Equal(ErrorCodes.NoParty, (await pc.ReplyAsync("3")).Data<ErrorData>().Code);

        using var anna = new GuestPage(party);
        await anna.JoinAsync("Anna");
        Assert.Equal("Anna", Assert.Single((await phone.NextAsync(MessageTypes.PartyChanged)).Data<PartyChangedData>().Party.Guests).Name);
        // The phone does the searching.
        var searching = anna.PostAsync("/api/search", new { query = "rick astley" });
        var search = (await phone.NextAsync(MessageTypes.PartySearch)).Data<PartySearchData>();
        Assert.Equal("rick astley", search.Query);
        phone.Send(MessageTypes.PartyResult, new PartyResultData { SearchId = search.SearchId, Tracks = [Samples.Track("a")] });
        var (status, found) = await searching;
        Assert.Equal(200, status);
        await anna.PostAsync("/api/wish", new { @ref = found.GetProperty("songs")[0].GetProperty("ref").GetString() });
        var wish = Assert.Single((await phone.NextAsync(MessageTypes.PartyChanged)).Data<PartyChangedData>().Party.Wishes);
        Assert.Equal((PartyWishStatus.Waiting, "a"), (wish.Status, wish.Track.Id));
        phone.Send(MessageTypes.PartyAct, new PartyActData { Action = PartyActions.Accept, Id = wish.Id }, "4");
        Assert.Equal(MessageTypes.Ok, (await phone.ReplyAsync("4")).Type);
        phone.Send(MessageTypes.PartyUpdate, new PartyUpdateData { Now = new PartyNow { Current = new PartyQueueEntry { Track = wish.Track, WishId = wish.Id }, IsPlaying = true } }, "5");
        await phone.ReplyAsync("5");
        Assert.Equal("Anna", (await anna.GetAsync("/api/state?v=0")).Body.GetProperty("now").GetProperty("by").GetString());

        phone.Send(MessageTypes.PartyClose, id: "6");
        Assert.Equal(PartyEndReasons.Host, (await phone.NextAsync(MessageTypes.PartyEnded)).Data<PartyEndedData>().Reason);
        Assert.Equal((410, "ended"), Refused(await anna.GetAsync("/api/state?v=0")));
        Assert.DoesNotContain(pc.Peer.All, m => m.Type.StartsWith("party.", StringComparison.Ordinal));
        // The next one opens at once.
        pc.Send(MessageTypes.PartyOpen, new PartyOpenData(), "7");
        Assert.NotEqual(party.Url, (await pc.ReplyAsync("7")).Data<PartyChangedData>().Party.Url);
    }

    [Fact]
    public async Task ThePartyWaitsForASleepingPhone()
    {
        var (hub, relay) = WithParty();
        using var _ = hub;
        await using var __ = relay;
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(id, token);
        phone.Send(MessageTypes.PartyOpen, new PartyOpenData(), "1");
        var party = (await phone.ReplyAsync("1")).Data<PartyChangedData>().Party;
        using var anna = new GuestPage(party);
        await anna.JoinAsync("Anna");
        phone.Disconnect();
        // Nobody can search for her, but she stays.
        Assert.Equal((502, "search"), Refused(await anna.PostAsync("/api/search", new { query = "abc" })));
        hub.Time.Advance(TimeSpan.FromMinutes(10));
        hub.Engine.Sweep();
        phone = await hub.ConnectExistingAsync(id, token);
        Assert.Equal(party.Url, (await phone.NextAsync(MessageTypes.PartyChanged)).Data<PartyChangedData>().Party.Url);
        phone.Disconnect();
        hub.Time.Advance(PartyRelay.WaitsForHost);
        hub.Engine.Sweep();
        for (var i = 0; i < 50 && (await anna.GetAsync("/api/state?v=0")).Status != 410; i++) await Task.Delay(50);
        Assert.Equal((410, "ended"), Refused(await anna.GetAsync("/api/state?v=0")));
    }

    /// <summary>Its page is still starting when the phone drops off: nobody there to search, and not for hours.</summary>
    [Fact]
    public async Task APhoneThatDropsOffWhileItsPartyOpensCountsAsAway()
    {
        var (hub, relay) = WithParty();
        using var _ = hub;
        await using var __ = relay;
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(id, token);
        var (pcId, pcToken) = hub.Pair("PC");
        var pc = await hub.ConnectExistingAsync(pcId, pcToken);
        phone.Send(MessageTypes.PartyOpen, new PartyOpenData(), "1");
        phone.Disconnect();
        pc.Send(MessageTypes.PartyOpen, new PartyOpenData(), "2");
        Assert.Equal(ErrorCodes.PartyBusy, (await pc.ReplyAsync("2")).Data<ErrorData>().Code);
        hub.Time.Advance(PartyRelay.WaitsForHost);
        hub.Engine.Sweep();
        pc = await hub.ConnectExistingAsync(pcId, pcToken);
        var code = ErrorCodes.PartyBusy;
        for (var i = 0; i < 50 && code == ErrorCodes.PartyBusy; i++)
        {
            await Task.Delay(50);
            pc.Send(MessageTypes.PartyOpen, new PartyOpenData(), "again" + i);
            var answer = await pc.ReplyAsync("again" + i);
            code = answer.Type == MessageTypes.Ok ? null : answer.Data<ErrorData>().Code;
        }
        Assert.Null(code);
    }

    [Theory]
    [InlineData(null, "https://192.168.1.10:7843", "7847")]
    [InlineData("1", "https://hub.example.org", "hub.example.org")]
    [InlineData("1", "https://203.0.113.5:7843", "203.0.113.5")]
    [InlineData("1", "https://192.168.1.10:7843", null)]
    [InlineData("true", null, null)]
    public void InAContainerOnlyWhenGuestsCanReachIt(string? setting, string? url, string? says)
    {
        var why = PartyContainer.WhyNot(setting, url is null ? null : new Uri(url));
        if (says is null) Assert.Null(why);
        else Assert.Contains(says, why);
    }

    [Fact]
    public async Task InAContainerTheCodeNamesTheMachine()
    {
        using var hub = new EngineHarness(o =>
        {
            o.PartyPort = 0;
            o.InContainer = true;
        });
        await using var named = new PartyRelay(hub.Options, () => [IPAddress.Parse("172.18.0.2")], () => new Uri("https://192.168.1.10:7843"), hub.Engine.SendTo,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        Assert.Equal(["192.168.1.10"], named.Addresses.Select(a => a.ToString()));
        hub.Options.InContainer = false;
        Assert.Equal(["192.168.1.10", "172.18.0.2"], named.Addresses.Select(a => a.ToString()));
    }

    [Fact]
    public async Task AHubWithoutPartiesSaysNothingOfThem()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        Assert.DoesNotContain(HubFeatures.Party, phone.Welcome!.Features);
        phone.Send(MessageTypes.PartyOpen, new PartyOpenData(), "1");
        Assert.Equal(ErrorCodes.UnknownType, (await phone.ReplyAsync("1")).Data<ErrorData>().Code);
    }
}
