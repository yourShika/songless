using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Threading.Channels;
using Songless.Hub.Client;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>The real Kestrel host and the client library, over loopback.</summary>
public sealed class EndToEndTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly List<string> _directories = [];

    private string TempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));
        _directories.Add(directory);
        return directory;
    }

    public void Dispose()
    {
        foreach (var directory in _directories)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static HubOptions Options(string directory, HubTlsMode tls = HubTlsMode.None, int port = 0) => new()
    {
        DataDirectory = directory,
        Port = port,
        BindAddress = "127.0.0.1",
        Tls = tls,
        Mdns = false,
        PairingCodeWhenEmpty = false,
        PublicUrl = null,
    };

    /// <summary>A fake player: records commands, answers with <see cref="Answer"/>.</summary>
    private sealed class FakePlayer
    {
        public Channel<CommandData> Commands { get; } = Channel.CreateUnbounded<CommandData>();
        public Func<CommandData, CommandResultData> Answer { get; set; } = _ => new CommandResultData { Ok = true };
        public HubClient Client { get; }
        public TaskCompletionSource<string> Revoked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakePlayer(HubCredentials credentials, string kind)
        {
            Client = new HubClient(credentials, new HubClientOptions
            {
                Device = new DeviceInfo { Kind = kind, AppVersion = "test" },
                MinReconnectDelay = TimeSpan.FromMilliseconds(100),
                MaxReconnectDelay = TimeSpan.FromMilliseconds(500),
                CommandHandler = (command, _) =>
                {
                    Commands.Writer.TryWrite(command);
                    return Task.FromResult(Answer(command));
                },
            });
            Client.Revoked += reason => Revoked.TrySetResult(reason);
        }

        public async Task<CommandData> NextCommandAsync()
        {
            using var cts = new CancellationTokenSource(Wait);
            return await Commands.Reader.ReadAsync(cts.Token);
        }
    }

    private static async Task<FakePlayer> PairAsync(SonglessHub hub, Uri url, string name, string kind, string? fingerprint = null)
    {
        var code = hub.CreatePairingCode().Code;
        var credentials = await HubPairing.PairAsync(url, code, new DeviceInfo { Name = name, Kind = kind }, fingerprint);
        var player = new FakePlayer(credentials, kind);
        player.Client.Start();
        await player.Client.WaitUntilConnectedAsync().WaitAsync(Wait);
        return player;
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met in time");
            await Task.Delay(20);
        }
    }

    /// <summary>Passes bytes on until it goes silent: the connections stay open and nothing arrives any more, as after a
    /// computer slept.</summary>
    private sealed class Cable : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private volatile CancellationTokenSource _line = new();
        private readonly int _port;
        /// <summary>Held, so that a silent connection stays open: one nobody holds is closed with the next garbage collection.</summary>
        private readonly System.Collections.Concurrent.ConcurrentBag<TcpClient> _ends = [];

        public Cable(int port)
        {
            _port = port;
            _listener.Start();
            _ = AcceptAsync();
        }

        public Uri Url => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        public int Connections { get; private set; }

        /// <summary>Every connection so far is dead; new ones work.</summary>
        public void GoSilent() => Interlocked.Exchange(ref _line, new CancellationTokenSource()).Cancel();

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var near = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Connections++;
                    var far = new TcpClient();
                    await far.ConnectAsync(IPAddress.Loopback, _port, _stop.Token);
                    _ends.Add(near);
                    _ends.Add(far);
                    var line = _line.Token;
                    _ = PassAsync(near, far, line);
                    _ = PassAsync(far, near, line);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
        }

        private static async Task PassAsync(TcpClient from, TcpClient to, CancellationToken line)
        {
            try
            {
                await from.GetStream().CopyToAsync(to.GetStream(), line);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _line.Cancel();
            _listener.Stop();
            foreach (var end in _ends) end.Dispose();
        }
    }

    [Fact]
    public async Task A_dead_connection_is_noticed_and_replaced_when_asked()
    {
        await using var hub = await SonglessHub.StartAsync(Options(TempDirectory()));
        using var cable = new Cable(hub.Port);
        var phone = await PairAsync(hub, hub.LocalUrl, "Phone", DeviceKinds.IPhone);
        var pc = await PairAsync(hub, cable.Url, "PC", DeviceKinds.Pc);
        try
        {
            var before = cable.Connections;
            // It works: nothing is connected again.
            await pc.Client.EnsureConnectedAsync(Wait).WaitAsync(Wait);
            Assert.Equal(before, cable.Connections);

            await phone.Client.PublishStateAsync(Samples.Playing(position: 1_000));
            await UntilAsync(() => pc.Client.ActiveDeviceId == phone.Client.DeviceId);
            cable.GoSilent();
            await phone.Client.PublishStateAsync(Samples.Playing(position: 9_000, playing: false));
            await Task.Delay(100);
            // The old picture, and the client believes it.
            Assert.Equal(HubConnectionState.Connected, pc.Client.State);
            Assert.True(pc.Client.States[phone.Client.DeviceId].IsPlaying);

            await pc.Client.EnsureConnectedAsync(TimeSpan.FromMilliseconds(300)).WaitAsync(Wait);
            Assert.Equal(HubConnectionState.Connected, pc.Client.State);
            Assert.Equal(before + 1, cable.Connections);
            Assert.False(pc.Client.States[phone.Client.DeviceId].IsPlaying);
        }
        finally
        {
            await phone.Client.DisposeAsync();
            await pc.Client.DisposeAsync();
        }
    }

    [Fact]
    public async Task Waiting_for_the_connection_ends_the_wait_before_the_next_try()
    {
        await using var hub = await SonglessHub.StartAsync(Options(TempDirectory()));
        using var cable = new Cable(hub.Port);
        var credentials = await HubPairing.PairAsync(cable.Url, hub.CreatePairingCode().Code, new DeviceInfo { Name = "PC", Kind = DeviceKinds.Pc }, null);
        await using var client = new HubClient(credentials, new HubClientOptions { MinReconnectDelay = TimeSpan.FromMinutes(5), MaxReconnectDelay = TimeSpan.FromMinutes(5) });
        client.Start();
        await client.WaitUntilConnectedAsync().WaitAsync(Wait);
        cable.GoSilent();
        // Without it the client would sit out the minutes after noticing.
        await client.EnsureConnectedAsync(TimeSpan.FromMilliseconds(200)).WaitAsync(Wait);
        Assert.Equal(HubConnectionState.Connected, client.State);
        await client.StopAsync();
        await Assert.ThrowsAsync<HubException>(() => client.EnsureConnectedAsync(Wait).WaitAsync(Wait));
    }

    [Fact]
    public async Task Stopping_ends_what_still_waits_for_an_answer()
    {
        await using var hub = await SonglessHub.StartAsync(Options(TempDirectory()));
        using var cable = new Cable(hub.Port);
        var pc = await PairAsync(hub, cable.Url, "PC", DeviceKinds.Pc);
        cable.GoSilent();
        Task[] open =
        [
            pc.Client.LibrarySyncAsync(0),
            pc.Client.PublishStateAsync(Samples.Playing(position: 1_000)),
            pc.Client.PauseAsync("another"),
        ];
        await Task.Delay(100);
        Assert.All(open, request => Assert.False(request.IsCompleted));

        await pc.Client.DisposeAsync();
        foreach (var request in open)
        {
            // At once, not after the 30 s an answer may take, and as for any connection that ended.
            var error = await Assert.ThrowsAsync<HubException>(() => request.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(HubException.Disconnected, error.Code);
        }
        Assert.Equal(HubException.Disconnected, (await Assert.ThrowsAsync<HubException>(() => pc.Client.LibrarySyncAsync(0))).Code);
    }

    [Fact]
    public async Task A_device_that_vanished_while_playing_may_come_back()
    {
        await using var hub = await SonglessHub.StartAsync(Options(TempDirectory()));
        var phone = await PairAsync(hub, hub.LocalUrl, "Phone", DeviceKinds.IPhone);
        var tablet = await PairAsync(hub, hub.LocalUrl, "Tablet", DeviceKinds.IPhone);
        var pc = await PairAsync(hub, hub.LocalUrl, "PC", DeviceKinds.Pc);
        try
        {
            await phone.Client.PublishStateAsync(Samples.Playing(position: 1_000));
            // Paused first, then put away.
            await tablet.Client.PublishStateAsync(Samples.Playing(position: 1_000, playing: false));
            await Task.Delay(50);
            Assert.False(pc.Client.MayComeBack(phone.Client.DeviceId)); // it is there
            await phone.Client.DisposeAsync();
            await tablet.Client.DisposeAsync();
            await UntilAsync(() => pc.Client.Devices.Count(d => d.Online) == 1);
            Assert.True(pc.Client.MayComeBack(phone.Client.DeviceId));
            Assert.False(pc.Client.MayComeBack(tablet.Client.DeviceId));
            // Its music can still be brought here.
            await pc.Client.TransferAsync(tablet.Client.DeviceId, pc.Client.DeviceId);
            Assert.Equal(CommandKinds.PlayTrack, (await pc.NextCommandAsync()).Command.Kind);
        }
        finally
        {
            await pc.Client.DisposeAsync();
        }
    }

    [Fact]
    public async Task Two_devices_pair_share_state_send_commands_and_transfer()
    {
        var directory = TempDirectory();
        await using var hub = await SonglessHub.StartAsync(Options(directory));
        var phone = await PairAsync(hub, hub.LocalUrl, "Phone", DeviceKinds.IPhone);
        var pc = await PairAsync(hub, hub.LocalUrl, "PC", DeviceKinds.Pc);
        try
        {
            Assert.Equal(2, hub.Devices.Count);
            await UntilAsync(() => phone.Client.Devices.Count == 2 && phone.Client.Devices.All(d => d.Online));
            Assert.Equal("test", hub.Devices.Single(d => d.Name == "PC").AppVersion);

            // State fan-out.
            var seen = new TaskCompletionSource<PlaybackState>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.Client.PlaybackChanged += (id, state) => { if (id == phone.Client.DeviceId && state is not null) seen.TrySetResult(state); };
            await phone.Client.PublishStateAsync(Samples.Playing(position: 42_000));
            var state = await seen.Task.WaitAsync(Wait);
            Assert.Equal("Never Gonna Give You Up", state.Track!.Title);
            Assert.InRange(pc.Client.LivePositionMs(state), 42_000, 52_000);
            await UntilAsync(() => pc.Client.ActiveDeviceId == phone.Client.DeviceId);

            // A remote command.
            await pc.Client.SeekAsync(phone.Client.DeviceId, 60_000);
            var seek = await phone.NextCommandAsync();
            Assert.Equal(CommandKinds.Seek, seek.Command.Kind);
            Assert.Equal(60_000, seek.Command.PositionMs);
            Assert.Equal(pc.Client.DeviceId, seek.From);

            // A failing command surfaces the target's reason.
            phone.Answer = _ => new CommandResultData { Ok = false, Reason = CommandFailureReasons.ProviderUnavailable, Message = "Spotify isn't signed in" };
            var failure = await Assert.ThrowsAsync<HubException>(() => pc.Client.PlayTrackAsync(phone.Client.DeviceId, Samples.Track()));
            Assert.Equal(ErrorCodes.CommandFailed, failure.Code);
            Assert.Equal(CommandFailureReasons.ProviderUnavailable, failure.Reason);
            await phone.NextCommandAsync();
            phone.Answer = _ => new CommandResultData { Ok = true };

            // Transfer: the PC pulls what the phone plays.
            var transfer = pc.Client.TransferAsync(phone.Client.DeviceId, pc.Client.DeviceId);
            var start = await pc.NextCommandAsync();
            Assert.Equal(CommandKinds.PlayTrack, start.Command.Kind);
            Assert.InRange(pc.Client.StartPositionMs(start.Command), 42_000, 52_000);
            var pause = await phone.NextCommandAsync();
            Assert.Equal(CommandKinds.Pause, pause.Command.Kind);
            var result = await transfer.WaitAsync(Wait);
            Assert.True(result.SourcePaused);
            await UntilAsync(() => phone.Client.ActiveDeviceId == pc.Client.DeviceId);

            // Removing the phone from the PC revokes it.
            await pc.Client.RemoveDeviceAsync(phone.Client.DeviceId);
            await phone.Revoked.Task.WaitAsync(Wait);
            await UntilAsync(() => phone.Client.State == HubConnectionState.Stopped);
            Assert.Equal(CloseCodes.Revoked, phone.Client.StopCode);
            await UntilAsync(() => pc.Client.Devices.Count == 1);
        }
        finally
        {
            await phone.Client.DisposeAsync();
            await pc.Client.DisposeAsync();
        }
    }

    [Fact]
    public async Task Clients_reconnect_after_a_hub_restart_and_publish_again()
    {
        var directory = TempDirectory();
        var port = FreePort();
        var hub = await SonglessHub.StartAsync(Options(directory, port: port));
        var phone = await PairAsync(hub, hub.LocalUrl, "Phone", DeviceKinds.IPhone);
        var pc = await PairAsync(hub, hub.LocalUrl, "PC", DeviceKinds.Pc);
        try
        {
            await phone.Client.PublishStateAsync(Samples.Playing());
            await UntilAsync(() => pc.Client.States.ContainsKey(phone.Client.DeviceId));

            await hub.DisposeAsync();
            await UntilAsync(() => pc.Client.State != HubConnectionState.Connected);
            hub = await SonglessHub.StartAsync(Options(directory, port: port));

            // The new hub knows nothing about playback until the phone republishes it on its own after the welcome.
            await phone.Client.WaitUntilConnectedAsync().WaitAsync(Wait);
            await pc.Client.WaitUntilConnectedAsync().WaitAsync(Wait);
            await UntilAsync(() => pc.Client.States.TryGetValue(phone.Client.DeviceId, out var s) && s.Track?.Id == "dQw4w9WgXcQ");
            Assert.Equal(2, hub.Devices.Count(d => d.Online));
        }
        finally
        {
            await phone.Client.DisposeAsync();
            await pc.Client.DisposeAsync();
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task Self_signed_tls_with_pinning()
    {
        var directory = TempDirectory();
        await using var hub = await SonglessHub.StartAsync(Options(directory, HubTlsMode.SelfSigned));
        Assert.True(hub.UsesTls);
        Assert.NotNull(hub.Fingerprint);
        var url = new Uri($"https://127.0.0.1:{hub.Port}");

        Assert.Equal(hub.Fingerprint, await HubPairing.FetchPinAsync(url));
        var info = await HubPairing.GetInfoAsync(url, hub.Fingerprint);
        Assert.True(info.Tls);
        Assert.Equal(hub.Fingerprint, info.Fingerprint);

        // Without the pin the self-signed certificate is not trusted; with another pin neither.
        await Assert.ThrowsAsync<HttpRequestException>(() => HubPairing.GetInfoAsync(url));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            HubPairing.PairAsync(url, hub.CreatePairingCode().Code, new DeviceInfo { Name = "MITM victim" }, Convert.ToBase64String(new byte[32])));
        Assert.Empty(hub.Devices); // the code never reached a hub with the wrong pin

        var phone = await PairAsync(hub, url, "Phone", DeviceKinds.IPhone, hub.Fingerprint);
        await phone.Client.PublishStateAsync(Samples.Playing());
        Assert.Equal(HubConnectionState.Connected, phone.Client.State);
        await phone.Client.DisposeAsync();

        // A restart keeps the certificate and so the pin.
        var pin = hub.Fingerprint;
        await hub.StopAsync();
        await using var again = await SonglessHub.StartAsync(Options(directory, HubTlsMode.SelfSigned));
        Assert.Equal(pin, again.Fingerprint);
    }

    [Fact]
    public async Task Http_pairing_errors_and_admin_endpoints()
    {
        var directory = TempDirectory();
        await using var hub = await SonglessHub.StartAsync(Options(directory));
        var code = hub.CreatePairingCode().Code;
        var wrong = code == "00000000" ? "00000001" : "00000000";
        var device = new DeviceInfo { Name = "Guesser" };

        var refused = await Assert.ThrowsAsync<HubException>(() => HubPairing.PairAsync(hub.LocalUrl, wrong, device));
        Assert.Equal(ErrorCodes.InvalidCode, refused.Code);
        for (var i = 0; i < 4; i++) await Assert.ThrowsAsync<HubException>(() => HubPairing.PairAsync(hub.LocalUrl, wrong, device));
        var limited = await Assert.ThrowsAsync<HubException>(() => HubPairing.PairAsync(hub.LocalUrl, code, device));
        Assert.Equal(ErrorCodes.RateLimited, limited.Code);
        Assert.NotNull(limited.RetryAfterMs);

        using var http = new HttpClient();
        var url = new Uri(hub.LocalUrl, HubProtocol.AdminDevicesPath);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(url)).StatusCode);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(url)).StatusCode);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", hub.AdminKey);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(url)).StatusCode);
        var created = await (await http.PostAsync(new Uri(hub.LocalUrl, HubProtocol.AdminPairingCodePath), null)).Content.ReadFromJsonAsync<PairingCodeData>(HubProtocol.Json);
        Assert.Matches("^[0-9]{8}$", created!.Code);
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync(new Uri(hub.LocalUrl, HubProtocol.AdminDevicesPath + "/nope"))).StatusCode);

        // A plain GET on the WebSocket path says what it wants.
        Assert.Equal((HttpStatusCode)426, (await new HttpClient().GetAsync(new Uri(hub.LocalUrl, HubProtocol.WebSocketPath))).StatusCode);
    }

    [Fact]
    public async Task A_bad_token_stops_the_client_for_good()
    {
        var directory = TempDirectory();
        await using var hub = await SonglessHub.StartAsync(Options(directory));
        var stranger = new FakePlayer(new HubCredentials { HubUrl = hub.LocalUrl, DeviceId = "x", Token = HubProtocol.TokenPrefix + "forged" }, DeviceKinds.Pc);
        stranger.Client.Start();
        await Assert.ThrowsAnyAsync<HubException>(() => stranger.Client.WaitUntilConnectedAsync().WaitAsync(Wait));
        await stranger.Revoked.Task.WaitAsync(Wait);
        Assert.Equal(CloseCodes.Unauthorized, stranger.Client.StopCode);
        Assert.Equal(HubConnectionState.Stopped, stranger.Client.State);
        await stranger.Client.DisposeAsync();
    }

    [Fact]
    public async Task The_library_syncs_in_pages_and_changes_reach_the_other_device()
    {
        var directory = TempDirectory();
        await using var hub = await SonglessHub.StartAsync(Options(directory));
        var phone = await PairAsync(hub, hub.LocalUrl, "Phone", DeviceKinds.IPhone);
        var pc = await PairAsync(hub, hub.LocalUrl, "PC", DeviceKinds.Pc);
        try
        {
            Assert.True(phone.Client.HasLibrary);
            Assert.True(pc.Client.HasLibrary);
            var changes = Channel.CreateUnbounded<LibraryChangedData>();
            pc.Client.LibraryChanged += change => changes.Writer.TryWrite(change);

            static LibraryRecord Play(int i) => new()
            {
                Collection = "play",
                Id = $"spotify:t{i}@{1_765_396_795 + i}",
                UpdatedAt = (1_765_396_795L + i) * 1000,
                Data = System.Text.Json.JsonDocument.Parse($$"""{"at":{{(1_765_396_795L + i) * 1000}},"seconds":180}""").RootElement.Clone(),
            };
            var put = await phone.Client.LibraryPutAsync([.. Enumerable.Range(0, 5).Select(Play)]);
            Assert.Equal(5, put.Applied);
            Assert.Equal(0, (await phone.Client.LibraryPutAsync([Play(0)])).Applied); // the same record again is dropped

            using (var cts = new CancellationTokenSource(Wait))
            {
                var seen = 0;
                while (seen < 5)
                {
                    var change = await changes.Reader.ReadAsync(cts.Token);
                    seen += change.Records.Count;
                    Assert.All(change.Records, r => Assert.Equal(phone.Client.DeviceId, r.DeviceId));
                }
            }

            // Catching up from 0 in pages of two.
            var ids = new List<string>();
            long since = 0;
            for (var pages = 0; ; pages++)
            {
                Assert.True(pages < 5);
                var page = await pc.Client.LibrarySyncAsync(since, limit: 2);
                ids.AddRange(page.Records.Select(r => r.Id));
                since = page.Revision;
                if (!page.More) break;
            }
            Assert.Equal(Enumerable.Range(0, 5).Select(i => Play(i).Id), ids);
            Assert.Equal(put.Revision, since);
        }
        finally
        {
            await phone.Client.DisposeAsync();
            await pc.Client.DisposeAsync();
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
