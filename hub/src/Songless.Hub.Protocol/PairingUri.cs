using System.Text;

namespace Songless.Hub.Protocol;

/// <summary>
/// <c>songless://pair?hub=&lt;url&gt;&amp;code=&lt;code&gt;&amp;fp=&lt;fingerprint&gt;&amp;name=&lt;hub name&gt;</c>: everything a new device
/// needs to pair, for a QR code or a link. <c>fp</c> is present when the hub terminates TLS with its own certificate.
/// </summary>
public sealed record PairingUri(Uri HubUrl, string Code, string? Fingerprint, string? HubName)
{
    public const string Scheme = "songless";

    public override string ToString()
    {
        var sb = new StringBuilder($"{Scheme}://pair?hub=").Append(Uri.EscapeDataString(HubUrl.ToString().TrimEnd('/')));
        sb.Append("&code=").Append(Uri.EscapeDataString(Code));
        if (Fingerprint is not null) sb.Append("&fp=").Append(Uri.EscapeDataString(Fingerprint));
        if (HubName is not null) sb.Append("&name=").Append(Uri.EscapeDataString(HubName));
        return sb.ToString();
    }

    public static bool TryParse(string text, out PairingUri? result)
    {
        result = null;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Scheme || uri.Host != "pair") return false;
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            query[part[..eq]] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        if (!query.TryGetValue("hub", out var hub) || !query.TryGetValue("code", out var code)) return false;
        if (!Uri.TryCreate(hub, UriKind.Absolute, out var hubUrl) || (hubUrl.Scheme != "http" && hubUrl.Scheme != "https")) return false;
        result = new PairingUri(hubUrl, PairingCodes.Normalize(code), query.GetValueOrDefault("fp"), query.GetValueOrDefault("name"));
        return true;
    }
}

/// <summary>Pairing codes: 8 digits, shown as <c>1234 5678</c>; spaces and dashes are ignored on input.</summary>
public static class PairingCodes
{
    public const int Length = 8;

    public static string Normalize(string code)
    {
        var sb = new StringBuilder(code.Length);
        foreach (var c in code)
            if (c is not (' ' or '-' or ' ')) sb.Append(c);
        return sb.ToString();
    }

    public static string Format(string code) => code.Length == Length ? $"{code[..4]} {code[4..]}" : code;

    public static bool IsWellFormed(string normalized) => normalized.Length == Length && normalized.All(char.IsAsciiDigit);
}

/// <summary>Certificate pin: base64 of SHA-256 over the certificate's SubjectPublicKeyInfo (as in HPKP's pin-sha256).</summary>
public static class Fingerprints
{
    /// <summary>The first 8 bytes in hex groups (<c>AB12 CD34 EF56 7890</c>), for people to compare by eye.</summary>
    public static string Short(string base64Pin)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64Pin);
            var hex = Convert.ToHexString(bytes, 0, Math.Min(8, bytes.Length));
            return string.Join(' ', Enumerable.Range(0, hex.Length / 4).Select(i => hex.Substring(i * 4, 4)));
        }
        catch (FormatException)
        {
            return base64Pin;
        }
    }
}
