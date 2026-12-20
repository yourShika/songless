using System.Text.RegularExpressions;

namespace OpenMusic.Core.Support;

/// <summary>What must not reach the log file or a message on screen: tokens, cookies, and a hub's pairing code and link
/// (either lets a device join the hub while the code is valid).</summary>
public static partial class LogRedaction
{
    /// <summary>
    /// Server errors can carry the request back in their text (Convex's validation errors echo every argument, the
    /// device token included), and exception text reaches the log and InfoBars: strip anything shaped like a secret.
    /// </summary>
    public static string Redact(string text)
    {
        if (text.Length == 0) return text;
        text = SecretArg().Replace(text, m => $"{m.Groups[1].Value}<redacted>{m.Groups[3].Value}");
        text = UrlToken().Replace(text, "$1<redacted>");
        text = Bearer().Replace(text, "Bearer <redacted>");
        text = Cookie().Replace(text, m => $"{m.Groups[1].Value}=<redacted>");
        text = PairLink().Replace(text, "$1?<redacted>");
        text = PairCode().Replace(text, "$1 <redacted>");
        // Convex's "Object: {…}" echo of the arguments: nothing in it is needed to understand the error.
        return ObjectEcho().Replace(text, "Object: <arguments left out>");
    }

    /// <summary>The titles and artists of songs heard in a Private Session: each occurrence becomes "(private)", so the
    /// log doesn't keep what was heard then. Names under three characters stay, they would hide too much.</summary>
    public static string HideNames(string text, IEnumerable<string> names)
    {
        if (text.Length == 0) return text;
        foreach (var name in names.Where(n => n.Trim().Length >= 3).OrderByDescending(n => n.Length))
            text = text.Replace(name, "(private)", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    [GeneratedRegex(@"(""?(?:token|jwt|sealed|secret|key|cookie|refreshToken|accessToken|clientToken|deviceKey|proposedKey)""?\s*[:=]\s*"")([^""]*)("")", RegexOptions.IgnoreCase)]
    private static partial Regex SecretArg();

    /// <summary>The local interface's token in an address: ?token=…</summary>
    [GeneratedRegex(@"([?&#]token=)[^&\s""#]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlToken();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/=]+")]
    private static partial Regex Bearer();

    [GeneratedRegex(@"\b(SAPISID|APISID|SID|HSID|SSID|LOGIN_INFO|__Secure-[0-9A-Za-z-]+)=[^;\s""]+")]
    private static partial Regex Cookie();

    /// <summary>songless://pair?hub=…&amp;code=…</summary>
    [GeneratedRegex(@"\b(songless://pair)/?\?[^\s""]+", RegexOptions.IgnoreCase)]
    private static partial Regex PairLink();

    /// <summary>"Pairing code 1234 5678", as the hub logs it.</summary>
    [GeneratedRegex(@"\b(pairing code:?)\s+\d{4}[\s -]?\d{4}\b", RegexOptions.IgnoreCase)]
    private static partial Regex PairCode();

    [GeneratedRegex(@"Object: \{.*?\}\s*(?=\r?\nValidator:|$)", RegexOptions.Singleline)]
    private static partial Regex ObjectEcho();
}
