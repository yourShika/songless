using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Songless.Hub.Protocol.Dns;

namespace Songless.Hub.Discovery;

/// <summary>What the hub advertises: <c>&lt;instance&gt;._songless._tcp.local</c> → <c>&lt;host&gt;.local:port</c> with a TXT record.</summary>
internal sealed record MdnsService(string InstanceName, string HostLabel, int Port, IReadOnlyList<string> Txt);

/// <summary>
/// A minimal mDNS / DNS-SD responder (RFC 6762/6763) for one service, IPv4 only. Answers PTR, SRV, TXT and A questions
/// for its names, including legacy unicast queries (from a port other than 5353), and announces itself on start and
/// with TTL 0 on stop. It shares UDP 5353 with the system's responder (Avahi, Windows' DNS client, Bonjour).
/// </summary>
internal sealed class MdnsResponder : IAsyncDisposable
{
    private const uint ServiceTtl = 4500;
    private const uint HostTtl = 120;
    private const uint LegacyTtl = 10;

    private readonly MdnsService _service;
    private readonly ILogger _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly string _instance;
    private readonly string _host;
    private readonly SemaphoreSlim _announcing = new(1, 1);
    private Socket? _socket;
    private Task? _loop;

    public MdnsResponder(MdnsService service, ILogger log)
    {
        _service = service;
        _log = log;
        _instance = $"{DnsSd.InstanceLabel(service.InstanceName)}.{DnsSd.ServiceName}";
        _host = $"{service.HostLabel}.{DnsSd.Domain}";
    }

    public string InstanceFullName => _instance;
    public string HostFullName => _host;

    /// <summary>Binds UDP 5353 and starts answering. Returns false (and logs) when that isn't possible.</summary>
    public bool Start()
    {
        try
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, DnsSd.Port));
            if (Join(socket) == 0)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(DnsSd.MulticastV4));
                }
                catch (SocketException e)
                {
                    // No network yet: NetworkChangedAsync joins once there is one.
                    _log.LogDebug("mDNS: no network to join on yet ({Message})", e.Message);
                }
            }
            _socket = socket;
        }
        catch (SocketException e)
        {
            _log.LogWarning("mDNS discovery is off: couldn't bind UDP {Port} ({Message}). Devices can still use the hub's address.", DnsSd.Port, e.Message);
            return false;
        }
        _loop = Task.Run(() => RunAsync(_stop.Token));
        _log.LogInformation("Advertising {Instance} on {Host}:{Port} over mDNS", _instance, _host, _service.Port);
        return true;
    }

    /// <summary>Joins the multicast group on every interface; the number of them.</summary>
    private int Join(Socket socket)
    {
        var joined = 0;
        foreach (var (_, address) in Interfaces())
        {
            try
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(DnsSd.MulticastV4, address));
                joined++;
            }
            catch (SocketException e)
            {
                _log.LogDebug("mDNS: couldn't join the group on {Address}: {Message}", address, e.Message);
            }
        }
        return joined;
    }

    /// <summary>The machine's addresses changed (another network, a new DHCP lease, back from sleep): joins the group
    /// again, because memberships go with the interface, and announces the hub where it is now.</summary>
    public async Task NetworkChangedAsync(CancellationToken cancellation)
    {
        if (_socket is not { } socket)
        {
            Start();
            return;
        }
        foreach (var (_, address) in Interfaces())
        {
            try
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.DropMembership, new MulticastOption(DnsSd.MulticastV4, address));
            }
            catch (SocketException)
            {
                // It wasn't joined on this one.
            }
        }
        Join(socket);
        await AnnounceTwiceAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Announces twice, a second apart (RFC 6762 §8.3).</summary>
    private async Task AnnounceTwiceAsync(CancellationToken cancellation)
    {
        for (var i = 0; i < 2 && !cancellation.IsCancellationRequested; i++)
        {
            await AnnounceAsync(ttlZero: false).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(1), cancellation).ConfigureAwait(false);
        }
    }

    private async Task RunAsync(CancellationToken cancellation)
    {
        _ = Task.Run(() => AnnounceTwiceAsync(cancellation), cancellation);

        var buffer = new byte[9000];
        while (!cancellation.IsCancellationRequested && _socket is { } socket)
        {
            SocketReceiveMessageFromResult received;
            try
            {
                received = await socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException e)
            {
                _log.LogDebug("mDNS receive failed: {Message}", e.Message);
                continue;
            }
            try
            {
                var query = DnsMessage.Decode(buffer.AsSpan(0, received.ReceivedBytes));
                if (query.IsResponse || query.Questions.Count == 0) continue;
                var from = (IPEndPoint)received.RemoteEndPoint;
                var legacy = from.Port != DnsSd.Port;
                var response = BuildResponse(query, AddressesFor(received.PacketInformation.Interface), legacy);
                if (response is null) continue;
                var bytes = response.Encode();
                var unicast = legacy || query.Questions.Any(q => q.UnicastResponse);
                var target = unicast ? from : new IPEndPoint(DnsSd.MulticastV4, DnsSd.Port);
                await socket.SendToAsync(bytes, SocketFlags.None, target, cancellation).ConfigureAwait(false);
            }
            catch (FormatException)
            {
                // Not a DNS message we can read.
            }
            catch (SocketException e)
            {
                _log.LogDebug("mDNS send failed: {Message}", e.Message);
            }
        }
    }

    /// <summary>The answer to a query, or null when it asks nothing about this service.</summary>
    internal DnsMessage? BuildResponse(DnsMessage query, IReadOnlyList<IPAddress> addresses, bool legacyUnicast)
    {
        var answers = new List<DnsRecord>();
        var wantsInstanceRecords = false;
        var wantsAddresses = false;
        foreach (var q in query.Questions)
        {
            var any = q.Type == DnsType.Any;
            if (DnsSd.NameEquals(q.Name, DnsSd.ServiceName) && (any || q.Type == DnsType.Ptr))
            {
                answers.Add(Ptr());
                wantsInstanceRecords = true;
            }
            else if (DnsSd.NameEquals(q.Name, DnsSd.ServicesEnumeration) && (any || q.Type == DnsType.Ptr))
            {
                answers.Add(new DnsRecord(DnsSd.ServicesEnumeration, DnsType.Ptr, ServiceTtl) { Target = DnsSd.ServiceName });
            }
            else if (DnsSd.NameEquals(q.Name, _instance))
            {
                if (any || q.Type == DnsType.Srv) { answers.Add(Srv()); wantsAddresses = true; }
                if (any || q.Type == DnsType.Txt) answers.Add(Txt());
            }
            else if (DnsSd.NameEquals(q.Name, _host) && (any || q.Type == DnsType.A))
            {
                answers.AddRange(A(addresses));
            }
        }
        if (answers.Count == 0) return null;

        var response = new DnsMessage { IsResponse = true, Authoritative = true, Id = legacyUnicast ? query.Id : (ushort)0 };
        if (legacyUnicast) response.Questions.AddRange(query.Questions);
        response.Answers.AddRange(answers);
        if (wantsInstanceRecords)
        {
            response.Additionals.Add(Srv());
            response.Additionals.Add(Txt());
            wantsAddresses = true;
        }
        if (wantsAddresses && !answers.Any(a => a.Type == DnsType.A)) response.Additionals.AddRange(A(addresses));
        if (legacyUnicast)
        {
            // Legacy resolvers get short TTLs and no cache-flush bits (RFC 6762 §6.7).
            Normalize(response.Answers);
            Normalize(response.Additionals);
        }
        return response;

        static void Normalize(List<DnsRecord> records)
        {
            for (var i = 0; i < records.Count; i++)
                records[i] = records[i] with { Ttl = Math.Min(records[i].Ttl, LegacyTtl), CacheFlush = false };
        }
    }

    private DnsRecord Ptr(uint? ttl = null) => new(DnsSd.ServiceName, DnsType.Ptr, ttl ?? ServiceTtl) { Target = _instance };
    private DnsRecord Srv(uint? ttl = null) => new(_instance, DnsType.Srv, ttl ?? HostTtl, CacheFlush: true) { Port = (ushort)_service.Port, Host = _host };
    private DnsRecord Txt(uint? ttl = null) => new(_instance, DnsType.Txt, ttl ?? ServiceTtl, CacheFlush: true) { Text = _service.Txt };
    private IEnumerable<DnsRecord> A(IReadOnlyList<IPAddress> addresses, uint? ttl = null) =>
        addresses.Select(a => new DnsRecord(_host, DnsType.A, ttl ?? HostTtl, CacheFlush: true) { Address = a });

    private async Task AnnounceAsync(bool ttlZero)
    {
        if (_socket is not { } socket) return;
        // One at a time: the outgoing interface is a setting of the socket.
        await _announcing.WaitAsync().ConfigureAwait(false);
        try
        {
            await AnnounceAsync(socket, ttlZero).ConfigureAwait(false);
        }
        finally
        {
            _announcing.Release();
        }
    }

    private async Task AnnounceAsync(Socket socket, bool ttlZero)
    {
        foreach (var (index, address) in Interfaces())
        {
            uint? ttl = ttlZero ? 0 : null;
            var message = new DnsMessage { IsResponse = true, Authoritative = true };
            message.Answers.Add(Ptr(ttl));
            message.Answers.Add(Srv(ttl));
            message.Answers.Add(Txt(ttl));
            message.Answers.AddRange(A(AddressesFor(index), ttl));
            try
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
                await socket.SendToAsync(message.Encode(), SocketFlags.None, new IPEndPoint(DnsSd.MulticastV4, DnsSd.Port)).ConfigureAwait(false);
            }
            catch (SocketException e)
            {
                _log.LogDebug("mDNS announce on {Address} failed: {Message}", address, e.Message);
            }
        }
    }

    /// <summary>IPv4 addresses of the interface a query came in on (all of them when unknown).</summary>
    private static IReadOnlyList<IPAddress> AddressesFor(int interfaceIndex)
    {
        var all = Interfaces().ToList();
        var matching = all.Where(i => i.Index == interfaceIndex).Select(i => i.Address).ToList();
        return matching.Count > 0 ? matching : all.Select(i => i.Address).Distinct().ToList();
    }

    private static IEnumerable<(int Index, IPAddress Address)> Interfaces()
    {
        NetworkInterface[] nics;
        try
        {
            nics = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            yield break;
        }
        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || !nic.SupportsMulticast || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties properties;
            int index;
            try
            {
                properties = nic.GetIPProperties();
                index = properties.GetIPv4Properties()?.Index ?? -1;
            }
            catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException)
            {
                continue;
            }
            foreach (var unicast in properties.UnicastAddresses)
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(unicast.Address))
                    yield return (index, unicast.Address);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket is null) return;
        try
        {
            await AnnounceAsync(ttlZero: true).ConfigureAwait(false); // goodbye
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
        }
        await _stop.CancelAsync().ConfigureAwait(false);
        _socket.Dispose();
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        _stop.Dispose();
    }
}
