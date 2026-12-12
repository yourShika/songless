using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Songless.Hub.Protocol;
using Songless.Hub.Protocol.Dns;

namespace Songless.Hub.Client;

/// <summary>A hub found on the LAN.</summary>
public sealed record DiscoveredHub
{
    public string InstanceName { get; init; } = "";
    public string? HubId { get; init; }
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public bool Tls { get; init; }
    /// <summary>The certificate pin the hub advertises. A hint only: mDNS isn't authenticated, so pair with the pin
    /// from the pairing link or compare it with the hub's console.</summary>
    public string? Fingerprint { get; init; }
    public List<IPAddress> Addresses { get; init; } = [];

    /// <summary>The hub's URL by its first address (or its .local name when no address came with the answer).</summary>
    public Uri Url => new($"{(Tls ? "https" : "http")}://{(Addresses.Count > 0 ? Addresses[0].ToString() : Host)}:{Port}");
}

/// <summary>
/// Finds hubs over mDNS (<c>_songless._tcp.local</c>) with a one-shot query from an ephemeral port ("legacy unicast",
/// RFC 6762 §6.7), so it never needs UDP 5353 and works next to the system's responder.
/// </summary>
public static class HubDiscovery
{
    public static async Task<IReadOnlyList<DiscoveredHub>> BrowseAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var query = new DnsMessage { Id = (ushort)Random.Shared.Next(1, ushort.MaxValue) };
        query.Questions.Add(new DnsQuestion(DnsSd.ServiceName, DnsType.Ptr));
        var packet = query.Encode();
        var records = new List<DnsRecord>();

        var sockets = new List<Socket>();
        try
        {
            foreach (var local in LocalIPv4())
            {
                try
                {
                    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    socket.Bind(new IPEndPoint(local, 0));
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
                    sockets.Add(socket);
                }
                catch (SocketException)
                {
                }
            }
            if (sockets.Count == 0)
            {
                var any = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                any.Bind(new IPEndPoint(IPAddress.Any, 0));
                sockets.Add(any);
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            var receivers = sockets.Select(socket => ReceiveAsync(socket, query.Id, records, deadline.Token)).ToList();
            foreach (var socket in sockets)
            {
                try
                {
                    await socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(DnsSd.MulticastV4, DnsSd.Port), cancellationToken).ConfigureAwait(false);
                }
                catch (SocketException)
                {
                }
            }
            await Task.WhenAll(receivers).ConfigureAwait(false);
        }
        finally
        {
            foreach (var socket in sockets) socket.Dispose();
        }
        cancellationToken.ThrowIfCancellationRequested();
        lock (records) return Assemble(records);
    }

    /// <summary>
    /// Finds a paired hub again by its id, after its address changed. mDNS proves nothing, so the hub behind the address
    /// has to show the key this device pinned when it paired; without a pinned key nothing is looked for. Null when it
    /// isn't here.
    /// </summary>
    public static async Task<Uri?> FindAsync(HubCredentials credentials, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (credentials.Fingerprint is null) return null;
        var hubs = await BrowseAsync(timeout, cancellationToken).ConfigureAwait(false);
        return await VerifiedAsync(hubs, credentials, HubPairing.GetInfoAsync, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<Uri?> VerifiedAsync(IEnumerable<DiscoveredHub> hubs, HubCredentials credentials,
        Func<Uri, string?, CancellationToken, Task<HubInfoResponse>> info, CancellationToken cancellationToken)
    {
        if (credentials.Fingerprint is not { } pin) return null;
        foreach (var hub in hubs.Where(h => h.HubId == credentials.HubId && h.Tls))
        {
            // Several addresses: one per network the hub is on; the one this device shares answers.
            foreach (var host in hub.Addresses.Count > 0 ? hub.Addresses.Select(a => a.ToString()) : [hub.Host])
            {
                var url = new Uri($"https://{host}:{hub.Port}");
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    limit.CancelAfter(TimeSpan.FromSeconds(5));
                    if ((await info(url, pin, limit.Token).ConfigureAwait(false)).Id == credentials.HubId) return url;
                }
                catch (Exception e) when (e is HttpRequestException or HubException or OperationCanceledException or System.Text.Json.JsonException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
        }
        return null;
    }

    private static async Task ReceiveAsync(Socket socket, ushort id, List<DnsRecord> into, CancellationToken cancellation)
    {
        var buffer = new byte[9000];
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), cancellation).ConfigureAwait(false);
                var message = DnsMessage.Decode(buffer.AsSpan(0, received.ReceivedBytes));
                if (!message.IsResponse) continue;
                lock (into)
                {
                    into.AddRange(message.Answers);
                    into.AddRange(message.Additionals);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (FormatException)
            {
            }
            catch (SocketException)
            {
                return;
            }
        }
    }

    /// <summary>Joins PTR, SRV, TXT and A records into hubs.</summary>
    internal static List<DiscoveredHub> Assemble(IReadOnlyList<DnsRecord> records)
    {
        var hubs = new List<DiscoveredHub>();
        var instances = records.Where(r => r.Type == DnsType.Ptr && DnsSd.NameEquals(r.Name, DnsSd.ServiceName) && r.Target is not null && r.Ttl > 0)
            .Select(r => r.Target!).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var instance in instances)
        {
            var srv = records.FirstOrDefault(r => r.Type == DnsType.Srv && DnsSd.NameEquals(r.Name, instance));
            if (srv?.Host is null) continue;
            var txt = records.Where(r => r.Type == DnsType.Txt && DnsSd.NameEquals(r.Name, instance)).SelectMany(r => r.Text ?? []).ToList();
            var values = txt.Select(t => t.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1]);
            var addresses = records.Where(r => r.Type == DnsType.A && DnsSd.NameEquals(r.Name, srv.Host) && r.Address is not null)
                .Select(r => r.Address!).Distinct().ToList();
            var label = instance.EndsWith("." + DnsSd.ServiceName, StringComparison.OrdinalIgnoreCase) ? instance[..^(DnsSd.ServiceName.Length + 1)] : instance;
            hubs.Add(new DiscoveredHub
            {
                InstanceName = label,
                HubId = values.GetValueOrDefault("id"),
                Host = srv.Host,
                Port = srv.Port,
                Tls = values.GetValueOrDefault("tls") == "1",
                Fingerprint = values.GetValueOrDefault("fp"),
                Addresses = addresses,
            });
        }
        return hubs.GroupBy(h => h.HubId ?? h.InstanceName).Select(g => g.First()).ToList();
    }

    private static IEnumerable<IPAddress> LocalIPv4()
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
            if (nic.OperationalStatus != OperationalStatus.Up || !nic.SupportsMulticast) continue;
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                    yield return unicast.Address;
        }
    }
}
