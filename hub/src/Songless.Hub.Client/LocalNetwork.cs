using System.Net;
using System.Net.Sockets;
using Songless.Hub.Protocol;

namespace Songless.Hub.Client;

/// <summary>Whether a hub is reached over the own network (<c>HubAddress.isLocal</c> in Swift, the same rules): the local
/// network, or the owner's Tailscale network (<see cref="Tailnet"/>), which reaches home from anywhere. What is too much for
/// somebody else's line waits for that.</summary>
public static class LocalNetwork
{
    /// <summary>Loopback, private and link-local addresses, <c>.local</c> names and names without a dot, and Tailscale's
    /// addresses and names.</summary>
    public static bool IsLocal(string host)
    {
        host = host.Trim('[', ']').ToLowerInvariant();
        if (Tailnet.IsHost(host)) return true;
        if (host == "localhost" || host.EndsWith(".local", StringComparison.Ordinal) || host.EndsWith(".local.", StringComparison.Ordinal)) return true;
        if (IPAddress.TryParse(host, out var address) && (address.AddressFamily == AddressFamily.InterNetworkV6 || host.Count(c => c == '.') == 3))
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return true;
            if (address.AddressFamily == AddressFamily.InterNetworkV6) return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
            var b = address.GetAddressBytes();
            return b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] is >= 16 and <= 31;
        }
        return host.Length > 0 && host.All(c => char.IsLetterOrDigit(c) || c == '-');
    }

    public static bool IsLocal(Uri? hub) => hub is not null && IsLocal(hub.Host);
}
