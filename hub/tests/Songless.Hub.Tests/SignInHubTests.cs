using System.Text.Json;
using Songless.Hub.Accounts;
using Songless.Hub.Client;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>The client library and the commands against a real hub, at home with its own certificate and from the internet through
/// a proxy that ends TLS. Everything on loopback.</summary>
public sealed class SignInHubTests : IAsyncLifetime, IDisposable
{
    private const string Password = "made-up-password-1";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private static readonly DeviceInfo Phone = new() { Name = "Phone", Kind = DeviceKinds.IPhone, InstallId = "0123456789abcdef0123456789abcdef" };
    private readonly TempFolder _folder = new();
    private readonly TlsProxy _proxy = new();
    private SonglessHub _hub = null!;

    public async Task InitializeAsync()
    {
        await StartAsync();
        Assert.Equal(0, (await CommandAsync(Password, "user", "add", " Anna ")).Exit);
    }

    public async Task DisposeAsync()
    {
        await _hub.DisposeAsync();
        await _proxy.DisposeAsync();
    }

    public void Dispose() => _folder.Dispose();

    private async Task StartAsync(Action<HubOptions>? configure = null, int port = 0)
    {
        var options = new HubOptions
        {
            DataDirectory = _folder["data"], Port = port, BindAddress = "127.0.0.1", Tls = HubTlsMode.SelfSigned, Mdns = false, PairingCodeWhenEmpty = false,
            PasswordIterations = 100, InternetUrl = _proxy.Url, InternetPort = 0, BackupDirectory = _folder["backups"],
        };
        configure?.Invoke(options);
        _hub = await SonglessHub.StartAsync(options);
        _proxy.Target = () => _hub.InternetPort ?? 0;
    }

    private Task<(int Exit, string Output)> CommandAsync(string? input, params string[] arguments) => HubProcess.RunAsync(input, [.. arguments, "--data", _folder["data"]]);

    private HubClient Connect(HubCredentials credentials)
    {
        var client = new HubClient(credentials, new HubClientOptions
        {
            Device = Phone, SystemCheck = _proxy.Trusted, MinReconnectDelay = TimeSpan.FromMilliseconds(100), MaxReconnectDelay = TimeSpan.FromMilliseconds(500),
            NearConnectTimeout = TimeSpan.FromSeconds(3), HomeLookAfter = TimeSpan.FromMinutes(5),
        });
        client.Start();
        return client;
    }

    private async Task<HubCredentials> SignInOutsideAsync() =>
        await HubSignIn.SignInAsync(await HubSignIn.FindAsync(_proxy.Url.ToString(), _proxy.Trusted, default), "anna", Password, Phone, _proxy.Trusted, default);

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var i = 0; i < 1000 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition(), what);
    }

    private static LibraryRecord Record(string id, string data = """{"name":"x"}""") =>
        new() { Collection = "folder", Id = id, UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Data = JsonDocument.Parse(data).RootElement.Clone() };

    [Fact]
    public async Task From_finding_the_hub_to_syncing_at_home_and_outside()
    {
        var place = await HubSignIn.FindAsync($"127.0.0.1:{_hub.Port}");
        Assert.Equal((_hub.Fingerprint, _hub.Info.Name), (place.Pin, place.HubName));
        Assert.Equal(ErrorCodes.InvalidCredentials, (await Assert.ThrowsAsync<HubException>(() => HubSignIn.SignInAsync(place, "anna", "wrong", Phone))).Code);
        var credentials = await HubSignIn.SignInAsync(place, "Anna", Password, Phone);
        Assert.True(HubCredentials.SameAddress(_proxy.Url, credentials.InternetUrl!));
        await using (var home = Connect(credentials))
        {
            await home.WaitUntilConnectedAsync().WaitAsync(Wait);
            Assert.False(home.IsLibraryOnly);
            await home.LibraryPutAsync([Record("a")]);

            // Away: another port at home, so nobody answers there.
            var outside = await HubSignIn.FindAsync(_proxy.Url.ToString(), _proxy.Trusted, default);
            Assert.Equal((null, null), (outside.Pin, outside.HubName));
            var again = await HubSignIn.SignInAsync(outside, "anna", Password, Phone, _proxy.Trusted, default);
            Assert.Equal(credentials.DeviceId, again.DeviceId); // the same installation
            Assert.Null(home.StopCode);
            await using var away = Connect(again);
            await away.WaitUntilConnectedAsync().WaitAsync(Wait);
            Assert.True(away.IsLibraryOnly);
            Assert.Equal("a", Assert.Single((await away.LibrarySyncAsync(0)).Records).Id);
            await UntilAsync(() => home.StopCode is not null, "the old connection never heard that it was replaced");
            Assert.Equal(CloseCodes.Replaced, home.StopCode);
            await away.LibraryPutAsync([Record("b")]);
        }
        Assert.Single(_hub.Devices);
    }

    /// <summary>An app from before accounts was given the internet address by hand: it takes it for the hub's own.</summary>
    [Fact]
    public async Task An_older_app_with_the_internet_address_alone_syncs()
    {
        var signedIn = await SignInOutsideAsync();
        var old = signedIn with { HubUrl = _proxy.Url, InternetUrl = null, Fingerprint = null, Account = null };
        await using var client = Connect(old);
        await client.WaitUntilConnectedAsync().WaitAsync(Wait);
        await client.PublishStateAsync(Samples.Playing()).WaitAsync(Wait);
        await client.LibraryPutAsync([Record("a")]);
        Assert.Single((await client.LibrarySyncAsync(0)).Records);
    }

    [Fact]
    public async Task Removed_or_restored_it_has_to_sign_in_again()
    {
        var credentials = await SignInOutsideAsync();
        var revoked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var client = Connect(credentials))
        {
            client.Revoked += reason => revoked.TrySetResult(reason);
            await client.WaitUntilConnectedAsync().WaitAsync(Wait);
            await client.LibraryPutAsync([Record("a")]);
            Assert.Contains("syncing", (await CommandAsync(null, "devices")).Output);
            var backup = await CommandAsync(null, "backup");
            Assert.Equal(0, backup.Exit);
            Assert.Equal(0, (await CommandAsync(null, "remove", credentials.DeviceId)).Exit);
            await revoked.Task.WaitAsync(Wait);
            Assert.Equal(CloseCodes.Revoked, client.StopCode);
        }
        var file = Assert.Single(Directory.EnumerateFiles(_folder["backups"]));
        var running = await CommandAsync(null, "restore", file);
        Assert.Equal(1, running.Exit);
        Assert.Contains("another hub uses this folder", running.Output);
        await _hub.DisposeAsync();
        var restored = await CommandAsync(null, "restore", file, "--all");
        Assert.True(restored.Exit == 0, restored.Output);
        await StartAsync();

        await using (var client = Connect(credentials))
        {
            await UntilAsync(() => client.StopCode is not null, "the old token still works");
            Assert.Equal(CloseCodes.Unauthorized, client.StopCode);
        }
        await using var again = Connect(await SignInOutsideAsync());
        await again.WaitUntilConnectedAsync().WaitAsync(Wait);
        Assert.Equal("a", Assert.Single((await again.LibrarySyncAsync(0)).Records).Id);
    }

    [Fact]
    public async Task The_commands_do_what_they_say()
    {
        Assert.Contains("already", (await CommandAsync(Password, "user", "add", "bert")).Output);
        Assert.Equal((1, true), await CommandAsync("short", "user", "passwd", "anna") is var refused ? (refused.Exit, refused.Output.Contains("12-128", StringComparison.Ordinal)) : default);
        var generated = await CommandAsync(null, "user", "passwd", "anna", "--generate");
        Assert.Equal(0, generated.Exit);
        var password = generated.Output.Split('\n').Single(l => l.StartsWith("Password: ", StringComparison.Ordinal))["Password: ".Length..].Trim();
        Assert.Null(PasswordHash.Problem("anna", password));
        Assert.Contains("logout-all", generated.Output);
        var place = await HubSignIn.FindAsync($"127.0.0.1:{_hub.Port}");
        await HubSignIn.SignInAsync(place, "anna", password, Phone);
        Assert.Contains("anna  since", (await CommandAsync(null, "user", "list")).Output);
        Assert.Contains("1 device(s)", (await CommandAsync(null, "user", "list")).Output);
        Assert.Equal((0, "ok"), await CommandAsync(null, "health") is var health ? (health.Exit, health.Output.Trim()) : default);
        Assert.Equal(0, (await CommandAsync(null, "user", "unlock", "anna")).Exit);
        Assert.Equal(0, (await CommandAsync(null, "backup")).Exit);

        for (var i = 0; i < 2; i++) await Assert.ThrowsAsync<HubException>(() => HubSignIn.SignInAsync(place, "anna", "wrong", Phone));
        var info = (await CommandAsync(null, "info")).Output;
        foreach (var said in new[] { "Account:  anna", $"Internet: {_proxy.Url.ToString().TrimEnd('/')}", "Backup:   20", "MiB of 64", ", Phone (since the start)", "Refused:  2 at home, 0 from the internet, last 20" })
            Assert.Contains(said, info);

        Assert.Equal(0, (await CommandAsync(null, "user", "logout-all", "anna")).Exit);
        Assert.Empty(_hub.Devices);
        Assert.Equal(0, (await CommandAsync(null, "user", "remove", "anna")).Exit);
        Assert.Contains("No account yet", (await CommandAsync(null, "user", "list")).Output);
        Assert.Equal(1, (await CommandAsync(null, "user", "remove", "anna")).Exit);
        foreach (var wrong in new string[][] { ["user"], ["user", "add"], ["user", "list", "anna"], ["user", "forget", "anna"], ["user", "list", "--generate"], ["restore"], ["run", "--internet-url", "http://songless.example.org"], ["run", "--backup-keep", "0"] })
            Assert.Equal(2, (await CommandAsync(null, wrong)).Exit);

        await _hub.StopAsync();
        Assert.Equal(1, (await CommandAsync(null, "health")).Exit);
        Assert.Equal(0, (await CommandAsync(null, "info")).Exit);
    }

    /// <summary>What a hub and an app from before wrote.</summary>
    [Fact]
    public async Task Data_from_before_accounts_still_opens()
    {
        await _hub.DisposeAsync();
        var path = Path.Combine(_folder["data"], "hub.json");
        File.WriteAllText(path, """
            {
              "version": 1,
              "hubId": "0123456789abcdef0123456789abcdef",
              "name": "Old Hub",
              "devices": [
                { "id": "d1", "name": "PC", "kind": "pc", "tokenHash": "00", "pairedAt": 5, "lastSeenAt": 6 }
              ]
            }
            """);
        await StartAsync();
        Assert.Equal(("Old Hub", "PC"), (_hub.Info.Name, Assert.Single(_hub.Devices).Name));
        Assert.Equal(HubSignIn.NoAccount, (await Assert.ThrowsAsync<HubException>(() => HubSignIn.FindAsync($"127.0.0.1:{_hub.Port}"))).Code);
        Assert.Equal(0, (await CommandAsync(Password, "user", "add", "anna")).Exit);
        await HubSignIn.SignInAsync(await HubSignIn.FindAsync($"127.0.0.1:{_hub.Port}"), "anna", Password, Phone);
        Assert.Equal(2, _hub.Devices.Count);
    }
}
