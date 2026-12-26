using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Songless.Hub.Client;
using Songless.Hub.Protocol;

namespace Songless.Hub.Tests.Support;

/// <summary>A line to a hub that carries so many bytes a second, each way for itself.</summary>
internal sealed class SlowLine : IDisposable
{
    /// <summary>64 kbit/s: what a used-up data plan leaves.</summary>
    public const int Thin = 8 * 1024;

    /// <summary>How many times faster than real everything runs, the line and the heartbeat alike. <c>SONGLESS_REAL_LINE=1</c>
    /// runs it at real speed.</summary>
    public static readonly int Speed = Environment.GetEnvironmentVariable("SONGLESS_REAL_LINE") == "1" ? 1 : 15;
    public static TimeSpan Real(double seconds) => TimeSpan.FromSeconds(seconds / Speed);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    /// <summary>Held, so that they stay open.</summary>
    private readonly ConcurrentBag<TcpClient> _ends = [];
    private readonly int _port, _bytesPerSecond;
    private volatile bool _dead;
    private long _up, _down;

    /// <param name="taken">How many bytes the line takes from the client at once, before they are through. Little: who sends
    /// notices how fast the line is. Much: the client's system takes whole messages and says nothing more.</param>
    public SlowLine(int port, int bytesPerSecond, int taken = 4 * 1024)
    {
        (_port, _bytesPerSecond) = (port, bytesPerSecond * Speed);
        _listener.Server.ReceiveBufferSize = taken;
        _listener.Start();
        _ = AcceptAsync();
    }

    public Uri Url => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
    public int Connections { get; private set; }
    public long Up => Interlocked.Read(ref _up);
    public long Down => Interlocked.Read(ref _down);

    /// <summary>The connections stay open and nothing passes any more.</summary>
    public void Die() => _dead = true;

    /// <summary>A hub on loopback, its times as fast as the line.</summary>
    public static HubOptions Hub(string directory) => new()
    {
        DataDirectory = directory, Port = 0, BindAddress = "127.0.0.1", Mdns = false, PairingCodeWhenEmpty = false, Party = false,
        HeartbeatInterval = Real(15), PresenceTimeout = Real(45), SweepInterval = Real(1),
    };

    public HubClientOptions Client() => new()
    {
        RequestTimeout = Real(30), ConnectTimeout = TimeSpan.FromSeconds(10), PaceSpeed = Speed,
        MinReconnectDelay = Real(0.5), MaxReconnectDelay = Real(30),
    };

    /// <summary>Pairs a phone over the fast way and connects it over this one.</summary>
    public async Task<HubClient> PhoneAsync(SonglessHub hub, List<string> said)
    {
        var credentials = await HubPairing.PairAsync(new Uri($"http://127.0.0.1:{_port}"), hub.CreatePairingCode().Code, new DeviceInfo { Name = "Phone", Kind = DeviceKinds.IPhone });
        var phone = new HubClient(credentials with { HubUrl = Url }, Client());
        phone.Diagnostic += line =>
        {
            lock (said) said.Add(line);
        };
        phone.Start();
        await phone.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(20));
        return phone;
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var near = await _listener.AcceptTcpClientAsync(_stop.Token);
                Connections++;
                var far = new TcpClient { ReceiveBufferSize = 4 * 1024 };
                await far.ConnectAsync(IPAddress.Loopback, _port, _stop.Token);
                _ends.Add(near);
                _ends.Add(far);
                _ = PassAsync(near, far, up: true);
                _ = PassAsync(far, near, up: false);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task PassAsync(TcpClient from, TcpClient to, bool up)
    {
        var piece = new byte[1024];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var free = TimeSpan.Zero;
        try
        {
            while (await from.GetStream().ReadAsync(piece, _stop.Token) is > 0 and var count)
            {
                // The line is busy with these bytes from when it is free on. A timer that woke up late costs no speed.
                var now = clock.Elapsed - TimeSpan.FromMilliseconds(50);
                free = (free > now ? free : now) + TimeSpan.FromSeconds((double)count / _bytesPerSecond);
                if (free - clock.Elapsed is { TotalMilliseconds: > 15 } wait) await Task.Delay(wait, _stop.Token);
                if (_dead) await Task.Delay(Timeout.Infinite, _stop.Token);
                await to.GetStream().WriteAsync(piece.AsMemory(0, count), _stop.Token);
                Interlocked.Add(ref up ? ref _up : ref _down, count);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
        from.Dispose();
        to.Dispose();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        foreach (var end in _ends) end.Dispose();
    }
}
