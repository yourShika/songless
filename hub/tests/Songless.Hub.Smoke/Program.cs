// End-to-end smoke test against the real server binary.
//
//   dotnet Songless.Hub.Smoke.dll --server path/to/Songless.Hub.Server.dll [--tls] [--skip-mdns]
//
// Starts the hub on a free port (with --skip-mdns only on loopback) with a fresh data directory, makes two pairing codes with the `pair` command, pairs two
// fake devices with the client library, publishes state, sends commands, transfers playback, checks mDNS discovery and
// the `devices` / `remove` commands, then stops the hub. Exit code 0 when every step passed.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Songless.Hub.Client;
using Songless.Hub.Protocol;

var server = Arg("--server") ?? throw new ArgumentException("--server PATH is required");
var tls = args.Contains("--tls");
var skipMdns = args.Contains("--skip-mdns");
var data = Path.Combine(Path.GetTempPath(), "songless-hub-smoke-" + Guid.NewGuid().ToString("N")[..8]);
var port = FreePort();
var failures = 0;
var started = Stopwatch.StartNew();

void Check(bool ok, string what)
{
    Console.WriteLine($"[{started.Elapsed.TotalSeconds,6:F2}s] {(ok ? "PASS" : "FAIL")}  {what}");
    if (!ok) failures++;
}

var runArgs = new List<string> { "run", "--data", data, "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--name", "Smoke Hub" };
if (tls) runArgs.AddRange(["--tls", "self-signed"]);
// Nothing to be found then, so nobody else in the network needs to reach it either.
if (skipMdns) runArgs.AddRange(["--no-mdns", "--bind", "127.0.0.1"]);
using var hub = Start(server, runArgs, redirect: true);
var hubLog = new List<string>();
hub.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (hubLog) hubLog.Add(e.Data); };
hub.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (hubLog) hubLog.Add(e.Data); };
hub.BeginOutputReadLine();
hub.BeginErrorReadLine();

FakePlayer? phone = null, pc = null;
try
{
    var baseUrl = new Uri($"{(tls ? "https" : "http")}://127.0.0.1:{port}");
    var up = await WaitForAsync(async () =>
    {
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true } });
            return (await http.GetAsync(new Uri(baseUrl, "/healthz"))).IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }, TimeSpan.FromSeconds(20));
    Check(up, $"hub answers on {baseUrl}");
    if (!up) return Finish();
    lock (hubLog) Check(hubLog.Any(l => l.Contains("Pairing code", StringComparison.Ordinal)), "an empty hub logs a pairing code on start");

    var (code1, pin) = await PairCodeAsync();
    var (code2, _) = await PairCodeAsync();
    Check(code1 is not null && code2 is not null && code1 != code2, $"`pair` makes one-time codes ({code1}, {code2})");
    Check(!tls || pin is not null, "`pair` shows the certificate pin with TLS");
    if (tls) Check(pin == await HubPairing.FetchPinAsync(baseUrl), "the pin matches the certificate the hub presents");

    var info = await HubPairing.GetInfoAsync(baseUrl, pin);
    Check(info.Name == "Smoke Hub" && info.Tls == tls && info.Protocols.Contains(HubProtocol.Version), $"/v1/info: {info.Name} {info.Version}, tls={info.Tls}");

    var wrong = await Catch(() => HubPairing.PairAsync(baseUrl, "00000000", new DeviceInfo { Name = "Intruder" }, pin));
    Check(wrong?.Code == ErrorCodes.InvalidCode, $"a wrong code is refused ({wrong?.Code})");

    var phoneCredentials = await HubPairing.PairAsync(baseUrl, code1!, new DeviceInfo { Name = "Smoke iPhone", Kind = DeviceKinds.IPhone, AppVersion = "smoke" }, pin);
    var pcCredentials = await HubPairing.PairAsync(baseUrl, code2!, new DeviceInfo { Name = "Smoke PC", Kind = DeviceKinds.Pc, AppVersion = "smoke" }, pin);
    Check(phoneCredentials.Token.StartsWith(HubProtocol.TokenPrefix, StringComparison.Ordinal) && pcCredentials.DeviceId.Length == 32, "two devices paired");
    var reuse = await Catch(() => HubPairing.PairAsync(baseUrl, code1!, new DeviceInfo { Name = "Again" }, pin));
    Check(reuse?.Code == ErrorCodes.InvalidCode, "a used code doesn't work twice");

    phone = new FakePlayer(phoneCredentials, DeviceKinds.IPhone);
    pc = new FakePlayer(pcCredentials, DeviceKinds.Pc);
    phone.Client.Start();
    pc.Client.Start();
    await phone.Client.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(10));
    await pc.Client.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(10));
    Check(await WaitForAsync(() => Task.FromResult(pc.Client.Devices.Count == 2 && pc.Client.Devices.All(d => d.Online)), TimeSpan.FromSeconds(5)),
        "both clients connected and see each other online");

    var track = new Track
    {
        Id = "4uLU6hMCjMI75M1A2tKUQC",
        Provider = Providers.Spotify,
        Title = "Get Lucky",
        Artists = [new ArtistRef { Name = "Daft Punk" }, new ArtistRef { Name = "Pharrell Williams" }],
        Album = new AlbumRef { Title = "Random Access Memories" },
        ArtworkUrl = "https://i.scdn.co/image/ab67616d0000b273",
        DurationMs = 369_000,
    };
    var stateSeen = pc.WaitForState(phone.Client.DeviceId);
    var sent = Stopwatch.StartNew();
    await phone.Client.PublishStateAsync(new PlaybackState
    {
        Track = track,
        PositionMs = 133_000,
        IsPlaying = true,
        Volume = 0.8,
        Queue = new QueueSnapshot { Tracks = [track], Index = 0, Total = 1 },
    });
    var state = await stateSeen.WaitAsync(TimeSpan.FromSeconds(5));
    Check(state.Track?.Title == "Get Lucky", $"state fan-out phone -> PC in {sent.ElapsedMilliseconds} ms");
    Check(await WaitForAsync(() => Task.FromResult(pc.Client.ActiveDeviceId == phone.Client.DeviceId), TimeSpan.FromSeconds(5)), "the playing phone is the active device");

    sent.Restart();
    await pc.Client.PauseAsync(phone.Client.DeviceId);
    var pause = await phone.NextCommandAsync();
    Check(pause.Command.Kind == CommandKinds.Pause && pause.From == pc.Client.DeviceId, $"PC -> phone pause routed and acked in {sent.ElapsedMilliseconds} ms");

    await pc.Client.SetVolumeAsync(phone.Client.DeviceId, 0.25);
    var volume = await phone.NextCommandAsync();
    Check(volume.Command.Volume is 0.25, "setVolume carries its value");

    phone.Answer = _ => new CommandResultData { Ok = false, Reason = CommandFailureReasons.ProviderUnavailable, Message = "Spotify isn't signed in on Smoke iPhone" };
    var refusedCommand = await Catch(() => pc.Client.NextAsync(phone.Client.DeviceId));
    await phone.NextCommandAsync();
    Check(refusedCommand?.Code == ErrorCodes.CommandFailed && refusedCommand.Reason == CommandFailureReasons.ProviderUnavailable,
        "a target's failure comes back with its reason");
    phone.Answer = _ => new CommandResultData { Ok = true };

    // The phone resumes, then the PC pulls playback over.
    await phone.Client.PublishStateAsync(state with { PositionAt = null, IsPlaying = true });
    sent.Restart();
    var transfer = pc.Client.TransferAsync(phone.Client.DeviceId, pc.Client.DeviceId);
    var start = await pc.NextCommandAsync();
    var position = pc.Client.StartPositionMs(start.Command);
    var sourcePause = await phone.NextCommandAsync();
    var result = await transfer.WaitAsync(TimeSpan.FromSeconds(10));
    Check(start.Command.Kind == CommandKinds.PlayTrack && start.Command.Track?.Id == track.Id && position is >= 133_000 and < 140_000,
        $"transfer: the PC got playTrack at {position} ms");
    Check(sourcePause.Command.Kind == CommandKinds.Pause && result.SourcePaused, $"transfer: the phone paused; done in {sent.ElapsedMilliseconds} ms");
    Check(await WaitForAsync(() => Task.FromResult(phone.Client.ActiveDeviceId == pc.Client.DeviceId), TimeSpan.FromSeconds(5)), "the PC is now the active device");

    await pc.Client.RenameDeviceAsync(pc.Client.DeviceId, "Smoke Desktop");
    Check(await WaitForAsync(() => Task.FromResult(phone.Client.Devices.Any(d => d.Name == "Smoke Desktop")), TimeSpan.FromSeconds(5)), "a rename reaches the other device");

    var code3 = await pc.Client.CreatePairingCodeAsync();
    Check(PairingCodes.IsWellFormed(code3.Code), $"a paired device can make a pairing code ({PairingCodes.Format(code3.Code)})");

    if (!skipMdns)
    {
        var found = await HubDiscovery.BrowseAsync(TimeSpan.FromSeconds(3));
        var self = found.FirstOrDefault(h => h.HubId == info.Id);
        Check(self is not null && self.Port == port && self.Tls == tls, self is null
            ? $"mDNS: hub not found ({found.Count} other hubs)"
            : $"mDNS: found \"{self.InstanceName}\" at {self.Url} via {self.Host}");
    }

    var (devicesExit, devicesOut) = await RunCliAsync(["devices", "--data", data]);
    Check(devicesExit == 0 && devicesOut.Contains("online", StringComparison.Ordinal) && devicesOut.Contains("Smoke Desktop", StringComparison.Ordinal),
        "`devices` lists the paired devices");

    var (removeExit, _) = await RunCliAsync(["remove", phone.Client.DeviceId, "--data", data]);
    var revoked = await phone.Revoked.Task.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(t => t.IsCompletedSuccessfully);
    Check(removeExit == 0 && revoked && phone.Client.StopCode == CloseCodes.Revoked, "`remove` revokes the phone, which stops for good");
    Check(await WaitForAsync(() => Task.FromResult(pc.Client.Devices.Count == 1), TimeSpan.FromSeconds(5)), "the PC sees the phone gone");
}
catch (Exception e)
{
    Check(false, $"unexpected {e.GetType().Name}: {e.Message}");
}
finally
{
    if (phone is not null) await phone.Client.DisposeAsync();
    if (pc is not null) await pc.Client.DisposeAsync();
    await StopAsync(hub);
    try
    {
        Directory.Delete(data, recursive: true);
    }
    catch (IOException)
    {
    }
}
return Finish();

int Finish()
{
    if (failures > 0)
    {
        Console.WriteLine("--- hub log ---");
        lock (hubLog) foreach (var line in hubLog) Console.WriteLine(line);
    }
    Console.WriteLine(failures == 0 ? "SMOKE PASSED" : $"SMOKE FAILED ({failures} step(s))");
    return failures == 0 ? 0 : 1;
}

string? Arg(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

async Task<(string? Code, string? Pin)> PairCodeAsync()
{
    var (exit, output) = await RunCliAsync(["pair", "--data", data]);
    var code = Regex.Match(output, @"Pairing code: (\d{4} \d{4})");
    var pinMatch = Regex.Match(output, @"\(pin ([A-Za-z0-9+/=]+)\)");
    return (exit == 0 && code.Success ? code.Groups[1].Value : null, pinMatch.Success ? pinMatch.Groups[1].Value : null);
}

async Task<(int Exit, string Output)> RunCliAsync(List<string> cliArgs)
{
    using var process = Start(server, cliArgs, redirect: true);
    var output = await process.StandardOutput.ReadToEndAsync();
    var error = await process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    return (process.ExitCode, output + error);
}

static Process Start(string server, List<string> arguments, bool redirect)
{
    var dll = server.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
    var info = new ProcessStartInfo(dll ? "dotnet" : server)
    {
        RedirectStandardOutput = redirect,
        RedirectStandardError = redirect,
        UseShellExecute = false,
    };
    if (dll) info.ArgumentList.Add(server);
    foreach (var argument in arguments) info.ArgumentList.Add(argument);
    return Process.Start(info) ?? throw new InvalidOperationException("couldn't start " + server);
}

static async Task StopAsync(Process process)
{
    if (process.HasExited) return;
    if (!OperatingSystem.IsWindows())
    {
        using var kill = Process.Start("kill", ["-TERM", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        await kill.WaitForExitAsync();
        using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(grace.Token);
            Console.WriteLine($"hub stopped on SIGTERM with exit code {process.ExitCode}");
            return;
        }
        catch (OperationCanceledException)
        {
        }
    }
    process.Kill(entireProcessTree: true);
    await process.WaitForExitAsync();
}

static async Task<bool> WaitForAsync(Func<Task<bool>> condition, TimeSpan timeout)
{
    var deadline = Stopwatch.StartNew();
    while (deadline.Elapsed < timeout)
    {
        if (await condition()) return true;
        await Task.Delay(100);
    }
    return false;
}

static async Task<HubException?> Catch(Func<Task> action)
{
    try
    {
        await action();
        return null;
    }
    catch (HubException e)
    {
        return e;
    }
}

static int FreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}

internal sealed class FakePlayer
{
    private readonly Channel<CommandData> _commands = Channel.CreateUnbounded<CommandData>();
    public Func<CommandData, CommandResultData> Answer { get; set; } = _ => new CommandResultData { Ok = true };
    public HubClient Client { get; }
    public TaskCompletionSource<string> Revoked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakePlayer(HubCredentials credentials, string kind)
    {
        Client = new HubClient(credentials, new HubClientOptions
        {
            Device = new DeviceInfo { Kind = kind, AppVersion = "smoke" },
            CommandHandler = (command, _) =>
            {
                _commands.Writer.TryWrite(command);
                return Task.FromResult(Answer(command));
            },
        });
        Client.Revoked += reason => Revoked.TrySetResult(reason);
    }

    public async Task<CommandData> NextCommandAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await _commands.Reader.ReadAsync(cts.Token);
    }

    public Task<PlaybackState> WaitForState(string deviceId)
    {
        var seen = new TaskCompletionSource<PlaybackState>(TaskCreationOptions.RunContinuationsAsynchronously);
        Client.PlaybackChanged += (id, state) => { if (id == deviceId && state is not null) seen.TrySetResult(state); };
        return seen.Task;
    }
}
