using System.Net;
using System.Net.Sockets;

namespace Songless.Hub.Protocol;

/// <summary>Tailscale's private network: its addresses (100.64.0.0/10 and fd7a:115c:a1e0::/48) and its MagicDNS names
/// (<c>*.ts.net</c>). Only the owner's own devices are in it, and it is encrypted end to end, so a hub reached there counts
/// as the own network, also away from home (PROTOCOL.md section 3, <c>awayUrls</c>). Swift: <c>HubAddress.isTailnet</c>.</summary>
public static class Tailnet
{
    public static bool Contains(IPAddress? address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => b[0] == 100 && (b[1] & 0xC0) == 64,
            AddressFamily.InterNetworkV6 => b[0] == 0xfd && b[1] == 0x7a && b[2] == 0x11 && b[3] == 0x5c && b[4] == 0xa1 && b[5] == 0xe0,
            _ => false,
        };
    }

    /// <summary>An address of the tailnet, or one of its MagicDNS names.</summary>
    public static bool IsHost(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        host = host.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        return IPAddress.TryParse(host, out var address) ? Contains(address) : host.EndsWith(".ts.net", StringComparison.Ordinal) && host.Length > ".ts.net".Length;
    }
}
