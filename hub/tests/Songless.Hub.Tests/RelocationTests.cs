using System.Net;
using Songless.Hub.Client;
using Songless.Hub.Protocol;

namespace Songless.Hub.Tests;

/// <summary>A hub whose address changed: the hub follows its network, and clients find it again by its id and pinned key.</summary>
public sealed class RelocationTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private HubOptions Options(HubTlsMode tls) => new()
    {
        DataDirectory = _directory,
        Port = 0,
        BindAddress = "127.0.0.1",
        Tls = tls,
        Mdns = false,
        PairingCodeWhenEmpty = false,
    };

    private static HubClientOptions Client(Func<HubCredentials, CancellationToken, Task<Uri?>> locate) => new()
    {
        Device = new DeviceInfo { Kind = DeviceKinds.Pc, AppVersion = "test" },
        MinReconnectDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectDelay = TimeSpan.FromMilliseconds(10),
        ConnectTimeout = TimeSpan.FromSeconds(4),
        Locate = locate,
    };

    /// <summary>A loopback address nothing listens on.</summary>
    private static Uri Gone(string scheme = "https") => new($"{scheme}://127.0.0.1:9");

    [Fact]
    public async Task The_client_finds_its_hub_at_another_address_and_keeps_both()
    {
        await using var hub = await SonglessHub.StartAsync(Options(HubTlsMode.SelfSigned));
        var paired = await HubPairing.PairAsync(hub.LocalUrl, hub.CreatePairingCode().Code, new DeviceInfo { Kind = DeviceKinds.Pc, Name = "PC" }, hub.Fingerprint);
        var asked = 0;
        var saved = new TaskCompletionSource<HubCredentials>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new HubClient(paired with { HubUrl = Gone() }, Client((credentials, _) =>
        {
            Assert.Equal(hub.Info.Id, credentials.HubId);
            asked++;
            return Task.FromResult<Uri?>(hub.LocalUrl);
        }));
        client.AddressChanged += credentials => saved.TrySetResult(credentials);
        client.Start();
        await client.WaitUntilConnectedAsync().WaitAsync(Wait);
        Assert.Equal(1, asked);
        Assert.Equal(hub.LocalUrl, client.Address);
        var kept = await saved.Task.WaitAsync(Wait);
        Assert.Equal(hub.LocalUrl, kept.FoundUrl);
        Assert.Equal(Gone(), kept.HubUrl); // what it was paired with stays
        await client.StopAsync();

        // The next start goes there first; nothing has to be looked for.
        await using var again = new HubClient(kept, Client((_, _) => throw new InvalidOperationException("not needed")));
        again.Start();
        await again.WaitUntilConnectedAsync().WaitAsync(Wait);
        await again.StopAsync();

        // Found at an address that no longer works, the one it was paired with does.
        await using var back = new HubClient(kept with { HubUrl = hub.LocalUrl, FoundUrl = Gone() }, Client((_, _) => Task.FromResult<Uri?>(null)));
        back.Start();
        await back.WaitUntilConnectedAsync().WaitAsync(Wait);
        Assert.Equal(hub.LocalUrl, back.Address);
    }

    [Fact]
    public async Task The_hub_names_its_Tailscale_address_and_the_client_keeps_it()
    {
        var options = Options(HubTlsMode.SelfSigned);
        options.Party = false;
        options.LocalAddresses = () => [IPAddress.Parse("192.168.1.20"), IPAddress.Parse("100.101.102.103")];
        await using var hub = await SonglessHub.StartAsync(options);
        var paired = await HubPairing.PairAsync(hub.LocalUrl, hub.CreatePairingCode().Code, new DeviceInfo { Kind = DeviceKinds.Pc, Name = "PC" }, hub.Fingerprint);
        var saved = new TaskCompletionSource<HubCredentials>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new HubClient(paired, Client((_, _) => Task.FromResult<Uri?>(null)));
        client.AddressChanged += credentials => saved.TrySetResult(credentials);
        client.Start();
        var kept = await saved.Task.WaitAsync(Wait);
        Assert.Equal(new Uri($"https://100.101.102.103:{hub.LocalUrl.Port}"), kept.AwayUrl);
        Assert.Equal(hub.LocalUrl, kept.HubUrl);
    }

    [Fact]
    public async Task Away_from_home_the_client_gets_through_at_the_away_address()
    {
        await using var hub = await SonglessHub.StartAsync(Options(HubTlsMode.SelfSigned));
        var paired = await HubPairing.PairAsync(hub.LocalUrl, hub.CreatePairingCode().Code, new DeviceInfo { Kind = DeviceKinds.Pc, Name = "PC" }, hub.Fingerprint);
        // Neither the address it was paired with nor the one found at home answers; the one for away does.
        var away = paired with { HubUrl = Gone(), FoundUrl = new Uri("https://127.0.0.1:10"), AwayUrl = hub.LocalUrl };
        await using var client = new HubClient(away, Client((_, _) => Task.FromResult<Uri?>(null)));
        client.Start();
        await client.WaitUntilConnectedAsync().WaitAsync(Wait);
        Assert.Equal(hub.LocalUrl, client.Address);
    }

    [Fact]
    public void Tailscale_addresses_become_the_hubs_away_urls()
    {
        IPAddress[] addresses = [IPAddress.Parse("192.168.1.20"), IPAddress.Parse("100.101.102.103"), IPAddress.Parse("fd7a:115c:a1e0::5"), IPAddress.Parse("10.0.0.2")];
        Assert.Equal([new Uri("https://100.101.102.103:7843"), new Uri("https://[fd7a:115c:a1e0::5]:7843")], SonglessHub.AwayUrls(tls: true, 7843, addresses));
        Assert.Empty(SonglessHub.AwayUrls(tls: false, 7843, [IPAddress.Parse("192.168.1.20")]));
    }

    [Fact]
    public async Task Without_a_pinned_key_nothing_is_looked_for()
    {
        var asked = 0;
        var attempts = 0;
        var credentials = new HubCredentials { HubUrl = Gone("http"), DeviceId = "d", Token = "t", HubId = "h" };
        await using var client = new HubClient(credentials, Client((_, _) =>
        {
            asked++;
            return Task.FromResult<Uri?>(null);
        }));
        var enough = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ConnectionStateChanged += state =>
        {
            if (state == HubConnectionState.Connecting && ++attempts == 5) enough.TrySetResult();
        };
        client.Start();
        await enough.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, asked);
        Assert.Null(await HubDiscovery.FindAsync(credentials, TimeSpan.FromMilliseconds(1)));
    }

    [Fact]
    public async Task Only_the_hub_with_the_same_id_and_key_counts()
    {
        DiscoveredHub Hub(string id, string address, bool tls = true) => new()
        {
            HubId = id, Host = "x.local", Port = 7843, Tls = tls, Addresses = address.Split(',').Select(IPAddress.Parse).ToList(),
        };
        var credentials = new HubCredentials { HubId = "h1", Fingerprint = "pin" };
        var asked = new List<string>();
        Task<HubInfoResponse> Info(Uri url, string? pin, CancellationToken cancellation)
        {
            asked.Add(url.Host);
            Assert.Equal("pin", pin);
            // Somebody else announces the id; their key isn't the pinned one.
            return url.Host is "192.0.2.66" ? throw new HttpRequestException("pin") : Task.FromResult(new HubInfoResponse { Id = "h1", Name = "Hub" });
        }
        var found = await HubDiscovery.VerifiedAsync(
            [Hub("h2", "192.0.2.7"), Hub("h1", "192.0.2.8", tls: false), Hub("h1", "192.0.2.66,192.0.2.9")], credentials, Info, default);
        Assert.Equal(new Uri("https://192.0.2.9:7843"), found);
        Assert.Equal(["192.0.2.66", "192.0.2.9"], asked);
        Assert.Null(await HubDiscovery.VerifiedAsync([Hub("h1", "192.0.2.9")], credentials with { Fingerprint = null }, Info, default));
    }

    [Fact]
    public async Task Pairing_links_follow_the_network()
    {
        IReadOnlyList<IPAddress> addresses = [IPAddress.Parse("192.0.2.5")];
        var options = Options(HubTlsMode.None);
        options.LocalAddresses = () => addresses;
        await using var hub = await SonglessHub.StartAsync(options);
        Assert.Equal("192.0.2.5", hub.PublicUrl!.Host);
        Uri? told = null;
        hub.PublicUrlChanged += url => told = url;

        await hub.NetworkChangedAsync([IPAddress.Parse("192.0.2.9")]);
        Assert.Equal("192.0.2.9", hub.PublicUrl!.Host);
        Assert.Equal(hub.PublicUrl, told);
        Assert.StartsWith("http://192.0.2.9:", hub.CreatePairingCode().HubUrl);

        // Offline for a moment: the last address stays.
        await hub.NetworkChangedAsync([]);
        Assert.Equal("192.0.2.9", hub.PublicUrl!.Host);
    }

    [Fact]
    public async Task A_configured_address_stays()
    {
        IReadOnlyList<IPAddress> addresses = [IPAddress.Parse("192.0.2.5")];
        var options = Options(HubTlsMode.None);
        options.LocalAddresses = () => addresses;
        options.PublicUrl = new Uri("https://hub.example.com");
        await using var hub = await SonglessHub.StartAsync(options);
        await hub.NetworkChangedAsync([IPAddress.Parse("192.0.2.9")]);
        Assert.Equal("hub.example.com", hub.PublicUrl!.Host);
    }
}
