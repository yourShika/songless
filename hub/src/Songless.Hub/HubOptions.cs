using System.Net;
using Songless.Hub.Protocol;

namespace Songless.Hub;

public enum HubTlsMode
{
    /// <summary>Plain HTTP/WS. For a reverse proxy (Tailscale Serve, Caddy, nginx) or a trusted LAN.</summary>
    None,
    /// <summary>HTTPS/WSS with a certificate the hub makes on first run; clients pin its public key.</summary>
    SelfSigned,
    /// <summary>HTTPS/WSS with a PKCS#12 file you provide (for example from <c>tailscale cert</c>).</summary>
    Certificate,
}

/// <summary>Everything the hub can be configured with. The defaults suit a home server.</summary>
public sealed class HubOptions
{
    /// <summary>Where hub.json, hub.secret and tls.pfx live. Created if missing.</summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>TCP port. 0 picks a free one (tests).</summary>
    public int Port { get; set; } = HubProtocol.DefaultPort;

    /// <summary><c>*</c> (every interface, IPv4 and IPv6), <c>localhost</c>, or an IP address such as <c>127.0.0.1</c>.</summary>
    public string BindAddress { get; set; } = "*";

    public HubTlsMode Tls { get; set; } = HubTlsMode.None;
    public string? CertificatePath { get; set; }
    public string? CertificatePassword { get; set; }

    /// <summary>The hub's display name. Default: the machine name. Stored on first run.</summary>
    public string? Name { get; set; }

    /// <summary>The URL devices use to reach the hub (put in pairing links). Default: the first private IPv4 address.</summary>
    public Uri? PublicUrl { get; set; }

    /// <summary>The URL devices use away from home (<see cref="Songless.Hub.Protocol.WelcomeData.AwayUrls"/>). Default: the
    /// machine's Tailscale addresses, when it is in a tailnet; name it for a hub in a container, which doesn't see them.</summary>
    public Uri? AwayUrl { get; set; }

    /// <summary>The hub's https address on the internet, through a proxy or tunnel in front of <see cref="InternetPort"/>. Null:
    /// there is none, and the port stays closed.</summary>
    public Uri? InternetUrl { get; set; }

    /// <summary>Plain HTTP for that proxy and nobody else: signing in and the WebSocket, nothing more. 0 picks a free one (tests).</summary>
    public int InternetPort { get; set; } = HubProtocol.DefaultInternetPort;

    /// <summary>As <see cref="BindAddress"/>. Default: every interface in a container (the proxy is another one), else only this machine.</summary>
    public string? InternetBindAddress { get; set; }

    /// <summary>Devices may also control playback from the internet. Off, they only sync the library there.</summary>
    public bool InternetControl { get; set; }

    /// <summary>Where the daily backups go. Null: none are made.</summary>
    public string? BackupDirectory { get; set; }

    /// <summary>How many backups stay.</summary>
    public int BackupKeep { get; set; } = 14;

    /// <summary>Advertise <c>_songless._tcp</c> over mDNS.</summary>
    public bool Mdns { get; set; } = true;

    /// <summary>Devices that can't serve a page themselves (the iPhone) may open a party on this hub: guests in the same
    /// network wish for songs on a page it serves, on <see cref="PartyPort"/>, while the party runs.</summary>
    public bool Party { get; set; } = true;

    /// <summary>The hub runs in a container: the addresses it sees are the container's, so a party's page names only the one in
    /// <see cref="PublicUrl"/>, when there is one.</summary>
    public bool InContainer { get; set; }

    /// <summary>The port of a party's page; taken, the next few are tried.</summary>
    public int PartyPort { get; set; } = Songless.Hub.Party.PartyServer.DefaultPort;

    /// <summary>When no device is paired yet, keep a pairing code ready and log it.</summary>
    public bool PairingCodeWhenEmpty { get; set; } = true;

    /// <summary>Proxies whose X-Forwarded-For / X-Forwarded-Proto headers are trusted, in addition to loopback.</summary>
    public List<IPAddress> TrustedProxies { get; } = [];

    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan PresenceTimeout { get; set; } = TimeSpan.FromSeconds(45);
    public TimeSpan HelloTimeout { get; set; } = TimeSpan.FromSeconds(10);
    internal TimeSpan InternetHelloTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(20);
    public TimeSpan PairingCodeLifetime { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(1);

    public int MaxDevices { get; set; } = 64;

    /// <summary>The machine's LAN addresses, the likeliest first. Tests name them themselves (also for a hub bound to loopback).</summary>
    internal Func<IReadOnlyList<IPAddress>>? LocalAddresses { get; set; }

    /// <summary>Tests hash with fewer, or each sign-in takes them a quarter of a second.</summary>
    internal int PasswordIterations { get; set; } = Accounts.PasswordHash.Iterations;

    /// <summary>Why this can't be <see cref="InternetUrl"/>; null when it can.</summary>
    public static string? InternetUrlProblem(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url is { AbsolutePath: "/", Query: "", Fragment: "", UserInfo: "" }
            ? null : "the internet address must be https:// and a name, without a path";
    }

    /// <summary>Tests: a party's page only on this machine.</summary>
    internal bool PartyOnLoopback { get; set; }

    /// <summary>The clock. Tests swap it.</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;
}
