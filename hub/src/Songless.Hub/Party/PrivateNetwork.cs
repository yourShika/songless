using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Songless.Hub.Party;

/// <summary>The addresses of home networks and of this machine. The party page talks to nothing else.</summary>
public static class PrivateNetwork
{
    /// <summary>10/8, 172.16/12, 192.168/16, 169.254/16, loopback, and IPv6's fc00::/7, fe80::/10 and ::1.</summary>
    public static bool Contains(IPAddress? address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        var b = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254),
            AddressFamily.InterNetworkV6 => (b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80),
            _ => false,
        };
    }

    /// <summary>The Host header names a private address itself, with this port. Never a name: a page elsewhere could point
    /// one of its own at this machine.</summary>
    public static bool IsHost(string? host, int port)
    {
        if (string.IsNullOrEmpty(host)) return false;
        var end = ":" + port.ToString(CultureInfo.InvariantCulture);
        if (!host.EndsWith(end, StringComparison.Ordinal)) return false;
        var name = host[..^end.Length];
        if (name.StartsWith('[') && name.EndsWith(']')) return IPAddress.TryParse(name[1..^1], out var six) && six.AddressFamily == AddressFamily.InterNetworkV6 && Contains(six);
        // Four numbers, as browsers write it ("10.1" and "0x0a000001" mean addresses too).
        return IPAddress.TryParse(name, out var four) && four.AddressFamily == AddressFamily.InterNetwork && four.ToString() == name && Contains(four);
    }
}
