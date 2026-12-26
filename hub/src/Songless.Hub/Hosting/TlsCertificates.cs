using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;

namespace Songless.Hub.Hosting;

/// <summary>
/// The hub's TLS certificate. Self-signed mode keeps an ECDSA P-256 key in <c>tls.pfx</c> and renews the certificate
/// with the same key when it nears expiry, so the pin (SHA-256 of the public key) never changes.
/// </summary>
public static class TlsCertificates
{
    public const string SelfSignedFile = "tls.pfx";
    private static readonly TimeSpan Validity = TimeSpan.FromDays(825);   // Apple's limit for TLS server certificates
    private static readonly TimeSpan RenewBefore = TimeSpan.FromDays(30);

    /// <summary>Base64 SHA-256 of the certificate's SubjectPublicKeyInfo (HPKP <c>pin-sha256</c>).</summary>
    public static string Pin(X509Certificate2 certificate) =>
        Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    internal static X509Certificate2 LoadOrCreateSelfSigned(HubStore store, ILogger log)
    {
        var path = Path.Combine(store.Directory, SelfSignedFile);
        var password = store.CertificatePassword;
        ECDsa? key = null;
        if (File.Exists(path))
        {
            var existing = Load(path, password);
            if (existing.NotAfter.ToUniversalTime() - DateTime.UtcNow > RenewBefore) return existing;
            key = existing.GetECDsaPrivateKey();
            log.LogInformation("Renewing the self-signed certificate (same key, the pin stays {Pin})", Pin(existing));
        }
        key ??= ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var name = store.Data.Name;
        var request = new CertificateRequest($"CN={EscapeCn(name)}, O=Songless Hub", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        var host = Environment.MachineName.ToLowerInvariant();
        if (!string.IsNullOrEmpty(host))
        {
            san.AddDnsName(host);
            san.AddDnsName(host + ".local");
        }
        san.AddDnsName(MdnsHostLabel(store.Data.HubId) + ".local");
        foreach (var address in LocalAddresses()) san.AddIpAddress(address);
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        var now = DateTimeOffset.UtcNow;
        using var created = request.CreateSelfSigned(now.AddDays(-1), now + Validity);
        // Round-trip through PKCS#12 so the key is usable by SslStream on Windows (an ephemeral key isn't).
        var pfx = created.Export(X509ContentType.Pkcs12, password);
        HubStore.WritePrivateFile(path, pfx);
        var certificate = Load(path, password);
        log.LogInformation("Made a self-signed certificate, valid until {NotAfter:yyyy-MM-dd}", certificate.NotAfter);
        return certificate;
    }

    private static X509KeyStorageFlags KeyStorage =>
        OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable : X509KeyStorageFlags.Exportable;

    internal static X509Certificate2 Load(string path, string? password) => X509CertificateLoader.LoadPkcs12FromFile(path, password, KeyStorage);

    /// <summary>Whether this is a <c>tls.pfx</c> that opens with the password.</summary>
    internal static bool CanLoad(byte[] pfx, string password)
    {
        try
        {
            using var certificate = X509CertificateLoader.LoadPkcs12(pfx, password, KeyStorage);
            return certificate.HasPrivateKey;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    internal static string MdnsHostLabel(string hubId) => "songless-" + hubId[..Math.Min(8, hubId.Length)];

    /// <summary>Up, non-loopback unicast IPv4 addresses, the likeliest LAN address first (192.168/16, 10/8, then the rest;
    /// Tailscale's and container bridges such as docker0 last).</summary>
    internal static List<IPAddress> LocalAddresses()
    {
        var result = new List<(IPAddress Address, int Rank)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var bridge = nic.Name.StartsWith("docker", StringComparison.OrdinalIgnoreCase) ||
                             nic.Name.StartsWith("br-", StringComparison.OrdinalIgnoreCase) ||
                             nic.Name.StartsWith("veth", StringComparison.OrdinalIgnoreCase) ||
                             nic.Name.Contains("vEthernet", StringComparison.OrdinalIgnoreCase);
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) continue;
                    var b = address.GetAddressBytes();
                    if (b[0] == 169 && b[1] == 254) continue; // link-local
                    // A Tailscale address is for away from home (SonglessHub.AwayUrls), not the pairing link's.
                    var rank = bridge ? 9 : Tailnet.Contains(address) ? 8 : b[0] == 192 && b[1] == 168 ? 0 : b[0] == 10 ? 1 : IsPrivate(address) ? 2 : 3;
                    result.Add((address, rank));
                }
            }
        }
        catch (NetworkInformationException)
        {
        }
        return result.OrderBy(r => r.Rank).Select(r => r.Address).Distinct().ToList();
    }

    internal static bool IsPrivate(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork &&
               (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168));
    }

    private static string EscapeCn(string name) =>
        new(name.Where(c => c is not (',' or '=' or '+' or '<' or '>' or '#' or ';' or '"' or '\\') && !char.IsControl(c)).Take(60).ToArray());
}
