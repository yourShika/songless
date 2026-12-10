using Songless.Hub.Pairing;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

public class PairingTests
{
    private static PairRequest Request(string code, string name = "Phone") =>
        new() { Code = code, Device = new DeviceInfo { Name = name, Kind = DeviceKinds.IPhone } };

    private static string WrongCode(string right) => right == "00000000" ? "00000001" : "00000000";

    [Fact]
    public void A_code_pairs_once_and_the_token_is_stored_only_hashed()
    {
        using var hub = new EngineHarness();
        var code = hub.Engine.CreatePairingCode("test");
        Assert.Matches("^[0-9]{8}$", code.Code);
        Assert.Equal(hub.Time.NowMs + 300_000, code.ExpiresAt);
        Assert.StartsWith("songless://pair?hub=http%3A%2F%2F192.168.1.2%3A7843&code=" + code.Code, code.Uri);

        var paired = hub.Engine.Pair(Request(PairingCodes.Format(code.Code)), "10.0.0.1");
        Assert.Equal(200, paired.Status);
        Assert.StartsWith(HubProtocol.TokenPrefix, paired.Response!.Token);
        Assert.Equal(32, paired.Response.DeviceId.Length);
        Assert.Equal(hub.Store.Data.HubId, paired.Response.Hub.Id);

        var stored = File.ReadAllText(Path.Combine(hub.Directory, "hub.json"));
        Assert.DoesNotContain(paired.Response.Token, stored);
        Assert.Contains(hub.Store.HashToken(paired.Response.Token), stored);

        var again = hub.Engine.Pair(Request(code.Code), "10.0.0.1");
        Assert.Equal(403, again.Status);
        Assert.Equal(ErrorCodes.InvalidCode, again.Error!.Code);
    }

    [Fact]
    public void A_wrong_code_is_refused()
    {
        using var hub = new EngineHarness();
        var code = hub.Engine.CreatePairingCode("test").Code;
        var outcome = hub.Engine.Pair(Request(WrongCode(code)), "10.0.0.1");
        Assert.Equal(403, outcome.Status);
        Assert.Equal(ErrorCodes.InvalidCode, outcome.Error!.Code);
        Assert.Equal(400, hub.Engine.Pair(Request(code, name: "   "), "10.0.0.1").Status);
        Assert.Equal(400, hub.Engine.Pair(null, "10.0.0.1").Status);
        Assert.Equal(200, hub.Engine.Pair(Request(code), "10.0.0.1").Status); // the right code still works
    }

    [Fact]
    public void A_code_expires_after_five_minutes()
    {
        using var hub = new EngineHarness();
        var code = hub.Engine.CreatePairingCode("test").Code;
        hub.Time.Advance(TimeSpan.FromMinutes(5));
        var outcome = hub.Engine.Pair(Request(code), "10.0.0.1");
        Assert.Equal(403, outcome.Status);
        Assert.Equal(ErrorCodes.InvalidCode, outcome.Error!.Code);
    }

    [Fact]
    public void One_source_is_limited_to_five_failures_a_minute()
    {
        using var hub = new EngineHarness();
        var code = hub.Engine.CreatePairingCode("test").Code;
        for (var i = 0; i < PairingManager.FailuresPerSource; i++)
            Assert.Equal(403, hub.Engine.Pair(Request(WrongCode(code)), "10.0.0.66").Status);

        var limited = hub.Engine.Pair(Request(code), "10.0.0.66"); // even the right code: not looked at
        Assert.Equal(429, limited.Status);
        Assert.Equal(ErrorCodes.RateLimited, limited.Error!.Code);
        Assert.Equal(60_000, limited.Error.RetryAfterMs);

        hub.Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(200, hub.Engine.Pair(Request(code), "10.0.0.66").Status);
    }

    [Fact]
    public void A_code_is_withdrawn_after_ten_wrong_attempts()
    {
        using var hub = new EngineHarness();
        var code = hub.Engine.CreatePairingCode("test").Code;
        for (var i = 0; i < PairingManager.FailuresPerCode; i++)
            Assert.Equal(403, hub.Engine.Pair(Request(WrongCode(code)), $"10.0.1.{i}").Status);
        Assert.Equal(403, hub.Engine.Pair(Request(code), "10.0.0.1").Status);
    }

    [Fact]
    public void Many_failures_from_anywhere_lock_pairing()
    {
        using var hub = new EngineHarness();
        for (var i = 0; i <= PairingManager.GlobalFailures; i++)
            hub.Engine.Pair(Request("99999999"), $"10.0.2.{i}");
        var code = hub.Engine.CreatePairingCode("test").Code;
        var locked = hub.Engine.Pair(Request(code), "10.0.0.1");
        Assert.Equal(429, locked.Status);
        hub.Time.Advance(TimeSpan.FromMinutes(10));
        code = hub.Engine.CreatePairingCode("test").Code;
        Assert.Equal(200, hub.Engine.Pair(Request(code), "10.0.0.1").Status);
    }

    [Fact]
    public void An_empty_hub_keeps_a_code_ready()
    {
        using var hub = new EngineHarness(o => o.PairingCodeWhenEmpty = true);
        hub.Engine.Sweep();
        var first = Assert.Single(hub.CodesCreated);
        hub.Engine.Sweep();
        Assert.Single(hub.CodesCreated);           // still valid: no new one
        hub.Time.Advance(TimeSpan.FromMinutes(5));
        hub.Engine.Sweep();
        Assert.Equal(2, hub.CodesCreated.Count);   // expired: a fresh one
        Assert.Equal(200, hub.Engine.Pair(Request(hub.CodesCreated[1].Code), "10.0.0.1").Status);
        hub.Time.Advance(TimeSpan.FromMinutes(5));
        hub.Engine.Sweep();
        Assert.Equal(2, hub.CodesCreated.Count);   // a device is paired: no more automatic codes
        Assert.NotEqual(first.Code, hub.CodesCreated[1].Code);
    }

    [Fact]
    public void The_device_limit_holds()
    {
        using var hub = new EngineHarness(o => o.MaxDevices = 2);
        hub.Pair("A");
        hub.Pair("B");
        var code = hub.Engine.CreatePairingCode("test").Code;
        var outcome = hub.Engine.Pair(Request(code), "10.0.0.1");
        Assert.Equal(409, outcome.Status);
        Assert.Equal(ErrorCodes.TooManyDevices, outcome.Error!.Code);
    }

    [Fact]
    public async Task Paired_devices_survive_a_restart()
    {
        using var hub = new EngineHarness();
        var (id, token) = hub.Pair("PC", DeviceKinds.Pc);
        hub.Restart();
        var device = await hub.ConnectExistingAsync(id, token);
        var self = device.Welcome!.Snapshot.Devices.Single(d => d.Id == id);
        Assert.Equal("PC", self.Name);
        Assert.Equal(DeviceKinds.Pc, self.Kind);
        Assert.True(self.Online);
    }

    [Fact]
    public async Task A_paired_device_can_make_a_code()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        phone.Send(MessageTypes.PairingCreate, id: "p");
        var reply = await phone.ReplyAsync("p");
        Assert.Equal(MessageTypes.Ok, reply.Type);
        var code = reply.Data<PairingCodeData>();
        Assert.Equal(200, hub.Engine.Pair(Request(code.Code, "PC"), "10.0.0.2").Status);
    }
}
