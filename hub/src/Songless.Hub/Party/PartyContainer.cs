using System.Net;

namespace Songless.Hub.Party;

/// <summary>Whether a hub in a container may offer parties. Seen from inside it always could, but guests only get to the page
/// when its port is published and the hub knows its machine's address. So there it is off until somebody says so.</summary>
public static class PartyContainer
{
    /// <summary>Why not, for the log; null when it may.</summary>
    /// <param name="setting"><c>SONGLESS_HUB_PARTY</c>.</param>
    /// <param name="publicUrl">The configured one. None: the container has its machine's network.</param>
    public static string? WhyNot(string? setting, Uri? publicUrl)
    {
        if (setting is not ("1" or "true"))
            return "No parties for guests: this hub runs in a container. To have them, publish port 7847 too and set SONGLESS_HUB_PARTY=1 (see compose.yaml)";
        if (publicUrl is not null && !(IPAddress.TryParse(publicUrl.Host.Trim('[', ']'), out var address) && PrivateNetwork.Contains(address) && !IPAddress.IsLoopback(address)))
            return $"No parties for guests: they need this machine's own address in the network, and SONGLESS_HUB_PUBLIC_URL names {publicUrl.Host}. Put the address there, such as https://192.168.1.10:7843";
        return null;
    }
}
