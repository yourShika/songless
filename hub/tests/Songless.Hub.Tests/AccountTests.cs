using System.Text.Json;
using Songless.Hub.Accounts;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>The hub's account and signing in with it (PROTOCOL.md section 4a), without the network.</summary>
public class AccountTests
{
    private const string Password = "made-up-password-1";
    private const string InstallId = "0123456789abcdef0123456789abcdef";

    private static EngineHarness WithAccount(Action<HubOptions>? configure = null)
    {
        var hub = new EngineHarness(configure);
        hub.Engine.AddAccount("anna", Password);
        return hub;
    }

    private static LoginRequest Request(string name = "anna", string password = Password, string? installId = InstallId, string device = "Phone") =>
        new() { Name = name, Password = password, Device = new DeviceInfo { Name = device, Kind = DeviceKinds.IPhone, Model = "Model2", AppVersion = "2.0", InstallId = installId } };

    private static Task<LoginOutcome> LoginAsync(EngineHarness hub, LoginRequest? request = null, HubDoor door = HubDoor.Home, string source = "192.168.1.20") =>
        hub.Engine.LoginAsync(request ?? Request(), door, source, CancellationToken.None);

    private static string CodeOf(Action action) => Assert.Throws<HubRequestException>(action).Code;

    // ---- the account

    [Theory]
    [InlineData("anna", "made-up-password", true)]
    [InlineData("a.b_c-1", "twelve chars", true)]
    [InlineData("", "made-up-password", false)]
    [InlineData("anna maria", "made-up-password", false)]
    [InlineData("änna", "made-up-password", false)]
    [InlineData("anna", "elevenchars", false)]
    [InlineData("anna", "with-an-ümlaut", false)]
    [InlineData("anna", "with\ttab-inside", false)]
    [InlineData("annaannaanna", "AnnaAnnaAnna", false)]
    public void Names_and_passwords_have_rules(string name, string password, bool good) => Assert.Equal(good, PasswordHash.Problem(name, password) is null);

    [Fact]
    public void Lengths_end_somewhere()
    {
        Assert.Null(PasswordHash.Problem(new string('a', 32), new string('p', 128)));
        Assert.NotNull(PasswordHash.Problem(new string('a', 33), new string('p', 128)));
        Assert.NotNull(PasswordHash.Problem("anna", new string('p', 129)));
    }

    [Fact]
    public void Made_up_passwords_follow_the_rules_and_differ()
    {
        var made = Enumerable.Range(0, 100).Select(_ => PasswordHash.Generate()).ToList();
        Assert.Equal(100, made.Distinct().Count());
        Assert.All(made, p =>
        {
            Assert.Null(PasswordHash.Problem("anna", p));
            Assert.Matches("^[a-hjkmnp-z2-9]{5}(-[a-hjkmnp-z2-9]{5}){3}$", p);
        });
    }

    /// <summary>The one test with the real number of rounds.</summary>
    [Fact]
    public void A_hash_fits_its_password_alone()
    {
        var (salt, hash) = PasswordHash.Create(Password);
        Assert.Equal((16, 32), (Convert.FromBase64String(salt).Length, Convert.FromBase64String(hash).Length));
        Assert.True(PasswordHash.Verify(Password, salt, 600_000, hash));
        Assert.False(PasswordHash.Verify(Password + "x", salt, 600_000, hash));
        Assert.NotEqual(hash, PasswordHash.Create(Password).Hash);
    }

    [Fact]
    public async Task There_is_one_account()
    {
        using var hub = new EngineHarness();
        Assert.False(hub.Engine.HasAccount);
        Assert.Equal(ErrorCodes.BadRequest, CodeOf(() => hub.Engine.AddAccount("anna", "short")));
        hub.Engine.AddAccount(" Anna ", Password);
        Assert.True(hub.Engine.HasAccount);
        Assert.Equal(ErrorCodes.AccountExists, CodeOf(() => hub.Engine.AddAccount("bert", Password)));
        Assert.Equal(ErrorCodes.NotFound, CodeOf(() => hub.Engine.SetPassword("bert", Password)));

        await LoginAsync(hub);
        hub.Pair("PC");
        var account = Assert.Single(hub.Engine.Accounts);
        Assert.Equal(("anna", 1, hub.Time.NowMs), (account.Name, account.Devices, account.CreatedAt));
        hub.Restart();
        Assert.Equal("anna", Assert.Single(hub.Engine.Accounts).Name);
        Assert.Equal(200, (await LoginAsync(hub)).Status);
    }

    [Fact]
    public async Task A_new_password_signs_nobody_out()
    {
        using var hub = WithAccount();
        var phone = (await LoginAsync(hub)).Response!;
        hub.Engine.SetPassword("anna", "another-password");
        await hub.ConnectExistingAsync(phone.DeviceId, phone.Token);
        Assert.Equal(403, (await LoginAsync(hub)).Status);
        Assert.Equal(200, (await LoginAsync(hub, Request(password: "another-password"))).Status);
    }

    [Fact]
    public async Task Signing_everybody_out_takes_the_paired_ones_too()
    {
        using var hub = WithAccount();
        var signedIn = (await LoginAsync(hub, door: HubDoor.Internet, source: "internet")).Response!;
        var phone = await hub.ConnectExistingAsync(HubDoor.Internet, signedIn.DeviceId, signedIn.Token);
        var pc = await hub.ConnectAsync("PC");
        hub.Engine.LogoutAll("anna");
        Assert.Empty(hub.Engine.Devices);
        foreach (var device in new[] { phone, pc })
        {
            await device.NextAsync(MessageTypes.Revoked);
            Assert.Equal(CloseCodes.Revoked, device.Peer.CloseCode);
        }
        Assert.True(hub.Engine.HasAccount);
        Assert.Equal(200, (await LoginAsync(hub)).Status);
    }

    [Fact]
    public async Task Without_the_account_its_devices_go_and_the_paired_ones_stay()
    {
        using var hub = WithAccount();
        await LoginAsync(hub);
        var (pc, _) = hub.Pair("PC");
        hub.Engine.RemoveAccount("anna");
        Assert.Equal(pc, Assert.Single(hub.Engine.Devices).Id);
        Assert.False(hub.Engine.HasAccount);
        Assert.Equal(403, (await LoginAsync(hub)).Status);
        hub.Engine.AddAccount("bert", Password);
    }

    [Fact]
    public async Task Nothing_secret_is_written_anywhere()
    {
        using var hub = WithAccount();
        var phone = (await LoginAsync(hub)).Response!;
        await LoginAsync(hub, Request(name: "typed-in-the-wrong-field"));
        hub.Engine.Sweep();
        var written = File.ReadAllText(Path.Combine(hub.Directory, HubStore.StateFile)) + string.Join('\n', hub.Log.Lines) + Request() + phone;
        Assert.DoesNotContain(Password, written);
        Assert.DoesNotContain(phone.Token, written);
        Assert.DoesNotContain("wrong-field", written);
        Assert.Contains(hub.Log.Lines, l => l.StartsWith("Signed in Phone", StringComparison.Ordinal) && l.EndsWith("through home", StringComparison.Ordinal));
        Assert.DoesNotContain(hub.Log.Lines, l => l.Contains("anna", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_old_hash_gets_more_rounds_when_the_password_was_right()
    {
        using var hub = WithAccount();
        var before = hub.Store.Data.Accounts![0].Hash;
        hub.Options.PasswordIterations = 300;
        Assert.Equal(403, (await LoginAsync(hub, Request(password: "wrong-password-1"))).Status);
        Assert.Equal((before, 100), (hub.Store.Data.Accounts[0].Hash, hub.Store.Data.Accounts[0].Iterations));
        Assert.Equal(200, (await LoginAsync(hub)).Status);
        Assert.Equal(300, hub.Store.Data.Accounts[0].Iterations);
        Assert.NotEqual(before, hub.Store.Data.Accounts[0].Hash);
        Assert.Equal(200, (await LoginAsync(hub)).Status);
    }

    // ---- signing in

    [Fact]
    public async Task Every_wrong_answer_is_the_same()
    {
        using var hub = WithAccount();
        using var without = new EngineHarness();
        var answers = new List<string>();
        foreach (var outcome in new[]
                 {
                     await LoginAsync(hub, Request(password: "wrong-password-1")), await LoginAsync(hub, Request(name: "bert")),
                     await LoginAsync(without), await LoginAsync(hub, Request(name: "bert"), HubDoor.Internet, "internet"),
                 })
        {
            Assert.Equal(403, outcome.Status);
            answers.Add(JsonSerializer.Serialize(new HttpError { Error = outcome.Error! }, HubProtocol.Json));
        }
        Assert.Equal("""{"error":{"code":"invalidCredentials","message":"wrong name or password"}}""", Assert.Single(answers.Distinct()));
    }

    [Fact]
    public async Task What_isnt_a_request_is_said_before_the_password_counts()
    {
        using var hub = WithAccount();
        foreach (var request in new[]
                 {
                     null, Request(name: " "), Request(password: ""), Request(password: new string('p', 129)), Request() with { Device = null },
                     Request(device: ""), Request(installId: "short"), new LoginRequest { Name = null!, Password = null!, Device = null },
                 })
        {
            var outcome = await hub.Engine.LoginAsync(request, HubDoor.Home, "192.168.1.20", CancellationToken.None);
            Assert.Equal((400, ErrorCodes.BadRequest), (outcome.Status, outcome.Error!.Code));
        }
        Assert.Equal(0, hub.Engine.Status(null).RefusedHome);
        Assert.Equal(200, (await LoginAsync(hub, Request(name: " ANNA "))).Status);
    }

    [Fact]
    public async Task Signing_in_gives_a_device_like_pairing_does()
    {
        using var hub = WithAccount();
        var pc = await hub.ConnectAsync("PC");
        var answer = (await LoginAsync(hub)).Response!;
        Assert.StartsWith(HubProtocol.TokenPrefix, answer.Token, StringComparison.Ordinal);
        Assert.Null(answer.Internet);
        Assert.Null(answer.Access);
        Assert.Null(answer.Home);
        var told = (await pc.NextAsync(MessageTypes.DeviceUpdated)).Data<DeviceUpdatedData>().Device;
        Assert.Equal((answer.DeviceId, "Phone", "Model2", "2.0"), (told.Id, told.Name, told.Model, told.AppVersion));
        var phone = await hub.ConnectExistingAsync(answer.DeviceId, answer.Token);
        Assert.Null(phone.Welcome!.Internet);
        Assert.Contains(HubFeatures.Sync, phone.Welcome.Features!);
        Assert.Equal(("Phone", hub.Time.NowMs), (hub.Engine.Status(null).LastSignInDevice, hub.Engine.Status(null).LastSignInAt));
    }

    [Fact]
    public async Task The_same_installation_keeps_its_entry_and_loses_its_old_token()
    {
        using var hub = WithAccount();
        var first = (await LoginAsync(hub)).Response!;
        var phone = await hub.ConnectExistingAsync(first.DeviceId, first.Token);
        phone.Send(MessageTypes.DeviceRename, new DeviceRenameData { DeviceId = first.DeviceId, Name = "Kitchen" });
        var pairedAt = hub.Engine.Devices[0].PairedAt;
        hub.Time.Advance(TimeSpan.FromHours(1));

        var second = (await LoginAsync(hub, Request(device: "Other") with { })).Response!;
        var device = Assert.Single(hub.Engine.Devices);
        Assert.Equal((first.DeviceId, "Kitchen", pairedAt), (device.Id, device.Name, device.PairedAt));
        Assert.Equal(first.DeviceId, second.DeviceId);
        Assert.NotEqual(first.Token, second.Token);

        // Its connection stays until the new one is there, so it never hears 4401.
        Assert.Null(phone.Peer.CloseCode);
        await hub.ConnectExistingAsync(second.DeviceId, second.Token);
        Assert.Equal(CloseCodes.Replaced, phone.Peer.CloseCode);
        var old = hub.Open();
        old.Send(MessageTypes.Hello, new HelloData { Token = first.Token, Protocol = 1 });
        Assert.Equal(CloseCodes.Unauthorized, old.Peer.CloseCode);
    }

    [Fact]
    public async Task A_paired_device_that_signs_in_stays_one_device()
    {
        using var hub = WithAccount();
        var (id, token) = hub.Pair();
        var before = hub.Open();
        before.Send(MessageTypes.Hello, new HelloData { Token = token, Protocol = 1, Device = new DeviceInfo { InstallId = InstallId } });
        await before.NextAsync(MessageTypes.Welcome);

        var answer = (await LoginAsync(hub)).Response!;
        Assert.Equal(id, answer.DeviceId);
        Assert.Equal(id, Assert.Single(hub.Engine.Devices).Id);
        Assert.Equal(1, Assert.Single(hub.Engine.Accounts).Devices);
        await hub.ConnectExistingAsync(id, answer.Token);
        Assert.Equal(CloseCodes.Replaced, before.Peer.CloseCode);
    }

    [Fact]
    public async Task A_hello_with_a_strange_install_id_is_still_a_hello()
    {
        using var hub = WithAccount();
        var (_, token) = hub.Pair();
        var device = hub.Open();
        device.Send(MessageTypes.Hello, new HelloData { Token = token, Protocol = 1, Device = new DeviceInfo { InstallId = "no" } });
        await device.NextAsync(MessageTypes.Welcome);
        Assert.Null(hub.Store.Data.Devices[0].InstallId);
    }

    [Fact]
    public async Task A_full_hub_takes_back_a_device_it_knows()
    {
        using var hub = WithAccount(o => o.MaxDevices = 2);
        var first = (await LoginAsync(hub)).Response!;
        hub.Pair("PC");
        var refused = await LoginAsync(hub, Request(installId: "another-install-id"));
        Assert.Equal((409, ErrorCodes.TooManyDevices), (refused.Status, refused.Error!.Code));
        Assert.Equal(first.DeviceId, (await LoginAsync(hub)).Response!.DeviceId);
    }

    [Fact]
    public async Task A_password_changed_while_it_was_checked_doesnt_count()
    {
        using var hub = WithAccount();
        hub.Engine.AfterHash = () =>
        {
            hub.Engine.AfterHash = null;
            hub.Engine.SetPassword("anna", "another-password");
        };
        Assert.Equal((403, ErrorCodes.InvalidCredentials), ((await LoginAsync(hub)) is var outcome ? outcome.Status : 0, outcome.Error!.Code));
        Assert.Empty(hub.Engine.Devices);
    }

    [Fact]
    public async Task Many_at_once_dont_slip_past_the_limit()
    {
        using var hub = WithAccount();
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Task.Run(() => LoginAsync(hub, Request(password: "wrong-password-1"), HubDoor.Internet, "internet"))));
        Assert.True(outcomes.Count(o => o.Status == 403) <= 5);
        Assert.All(outcomes, o => Assert.True(o.Status is 403 or 429));
        // Refused for the name now, also with the right password; at home it goes on.
        for (var i = 0; i < 5; i++) await LoginAsync(hub, Request(password: "wrong-password-1"), HubDoor.Internet, "internet");
        var refused = await LoginAsync(hub, door: HubDoor.Internet, source: "internet");
        Assert.Equal((429, ErrorCodes.RateLimited), (refused.Status, refused.Error!.Code));
        Assert.InRange(refused.Error.RetryAfterMs!.Value, 1, 30_000);
        Assert.Equal(200, (await LoginAsync(hub)).Status);
        hub.Engine.Unlock("Anna");
        Assert.Equal(200, (await LoginAsync(hub, door: HubDoor.Internet, source: "internet")).Status);
    }

    [Fact]
    public async Task Whoever_has_a_token_isnt_held_up()
    {
        using var hub = WithAccount();
        var phone = (await LoginAsync(hub)).Response!;
        for (var i = 0; i < 80; i++) await LoginAsync(hub, Request(name: $"name{i}"), HubDoor.Internet, "internet");
        for (var i = 0; i < 30; i++) await LoginAsync(hub, Request(name: $"name{i}"));
        Assert.Equal(429, (await LoginAsync(hub)).Status);
        await hub.ConnectExistingAsync(HubDoor.Internet, phone.DeviceId, phone.Token);
        await hub.ConnectExistingAsync(phone.DeviceId, phone.Token);
    }

    [Fact]
    public async Task With_every_place_taken_from_outside_home_still_gets_in()
    {
        using var hub = WithAccount(o => o.PasswordIterations = 3_000_000);
        var outside = Enumerable.Range(0, 1 + HubEngine.WaitingFromInternet)
            .Select(i => LoginAsync(hub, Request(name: $"name{i}"), HubDoor.Internet, "internet")).ToList();
        // No place: the try doesn't count, however often.
        for (var i = 0; i < 20; i++)
        {
            var refused = await LoginAsync(hub, door: HubDoor.Internet, source: "internet");
            Assert.Equal((429, 1000L), (refused.Status, refused.Error!.RetryAfterMs));
        }
        Assert.False(outside[^1].IsCompleted);
        Assert.Equal(200, (await LoginAsync(hub)).Status);
        Assert.All(await Task.WhenAll(outside), o => Assert.Equal(403, o.Status));
        Assert.Equal(200, (await LoginAsync(hub, door: HubDoor.Internet, source: "internet")).Status);
    }

    [Fact]
    public async Task Hanging_up_while_waiting_leaves_no_trace()
    {
        using var hub = WithAccount(o => o.PasswordIterations = 2_000_000);
        var first = LoginAsync(hub, Request(name: "bert"));
        using var stop = new CancellationTokenSource();
        var waiting = hub.Engine.LoginAsync(Request(password: "wrong-password-1"), HubDoor.Home, "192.168.1.20", stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        await first;
        for (var i = 0; i < HubEngine.WaitingAtHome; i++) Assert.Equal(200, (await LoginAsync(hub)).Status);
    }

    [Fact]
    public async Task A_stranger_doesnt_fill_the_log()
    {
        using var hub = WithAccount();
        for (var i = 0; i < 1000; i++)
        {
            var stranger = hub.Open("internet", HubDoor.Internet);
            stranger.Send(MessageTypes.Hello, new HelloData { Token = "slh1_wrong", Protocol = 1 });
            stranger.Disconnect();
            if (i % 10 == 0) await LoginAsync(hub, Request(name: $"name{i}"), HubDoor.Internet, "internet");
            hub.Time.Advance(TimeSpan.FromMilliseconds(180)); // three minutes in all
            hub.Engine.Sweep();
        }
        hub.Time.Advance(TimeSpan.FromMinutes(1));
        hub.Engine.Sweep();
        var tokens = hub.Log.Lines.Where(l => l.Contains("unknown token", StringComparison.Ordinal)).ToList();
        var signIns = hub.Log.Lines.Where(l => l.StartsWith("Sign-in refused", StringComparison.Ordinal)).ToList();
        Assert.InRange(tokens.Count, 3, 5);
        Assert.InRange(signIns.Count, 3, 5);
        Assert.Equal(1000, tokens.Sum(l => int.Parse(l.Split(", ")[1].Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(100, hub.Engine.Status(null).RefusedInternet);
        Assert.Equal(0, hub.Engine.Status(null).RefusedHome);
    }
}
