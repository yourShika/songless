using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using Songless.Hub.Protocol;

namespace Songless.Hub.Client;

/// <summary>
/// Signing in to a hub with its account: find the hub behind what was typed, then send the password there. It ends with the
/// same credentials as pairing. Every failure is a <see cref="HubException"/> (or an <see cref="OperationCanceledException"/>
/// when the caller stopped it). The same as HubSignIn in SonglessHubKit; the cases are shared (server-sign-in.json).
/// </summary>
public static class HubSignIn
{
    // Codes of HubException beyond the hub's own.
    /// <summary>What was typed is no address.</summary>
    public const string BadAddress = "badAddress";
    /// <summary>No hub answers there.</summary>
    public const string Unreachable = "unreachable";
    /// <summary>Something answered with a certificate nobody vouches for. The password wasn't sent.</summary>
    public const string UntrustedCertificate = "untrustedCertificate";
    /// <summary>The hub has no account yet.</summary>
    public const string NoAccount = "noAccount";
    /// <summary>A hub from before accounts.</summary>
    public const string Unsupported = "signInUnsupported";

    private static readonly TimeSpan FindTimeout = TimeSpan.FromSeconds(8), SignInTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Where a hub was found.</summary>
    /// <param name="Pin">Set when the hub has its own certificate: show <see cref="Fingerprints.Short"/> of it, and go on only
    /// when the listener confirmed it.</param>
    /// <param name="HubName">Null at the internet address, which says it only after the right password.</param>
    public sealed record Place(Uri Url, string? Pin, string? HubName);

    /// <summary>The addresses to try for what was typed, in order. Plain http only for this machine.</summary>
    public static IReadOnlyList<Uri> Candidates(string typed)
    {
        var text = typed.Trim();
        string? scheme = null;
        if (text.IndexOf("://", StringComparison.Ordinal) is >= 0 and var end)
        {
            scheme = text[..end].ToLowerInvariant();
            text = text[(end + 3)..];
        }
        var path = text.IndexOfAny(['/', '\\', '?', '#']);
        var authority = path < 0 ? text : text[..path];
        if (scheme is not (null or "http" or "https") || authority.Length == 0 || authority.Any(c => c == '@' || char.IsWhiteSpace(c))
            || !Uri.TryCreate($"{scheme ?? "https"}://{authority}", UriKind.Absolute, out var url) || url.Host.Length == 0)
            throw new HubException(BadAddress, "that is no address");

        var loopback = IsLoopback(url);
        if (scheme == "http" && !loopback) throw Insecure();

        // Uri drops a port that is the scheme's own, and it makes a difference whether it was typed.
        var tail = authority[(authority.LastIndexOf(']') + 1)..];
        var named = tail.IndexOf(':') is >= 0 and var colon && colon < tail.Length - 1;
        int[] ports = named ? [url.Port]
            : !LocalNetwork.IsLocal(url.Host) ? [443]
            // Tailscale's name for the machine: the hub's own port in the tailnet, or Funnel's.
            : Tailnet.IsHost(url.Host) && !IPAddress.TryParse(url.Host.Trim('[', ']'), out _) ? [HubProtocol.DefaultPort, 443]
            : [HubProtocol.DefaultPort];
        string[] schemes = scheme is not null ? [scheme] : loopback ? ["https", "http"] : ["https"];
        return [.. from s in schemes from port in ports select new UriBuilder(s, url.Host, port).Uri];
    }

    /// <summary>Finds the hub behind what was typed. Sends no password; <see cref="SignInAsync(Place, string, string, DeviceInfo, CancellationToken)"/>
    /// goes only to a place found here.</summary>
    public static Task<Place> FindAsync(string typed, CancellationToken stop = default) => FindAsync(typed, null, stop);

    /// <param name="isLocal">Tests: they can only serve on this machine, and need an address from outside too.</param>
    internal static async Task<Place> FindAsync(string typed, RemoteCertificateValidationCallback? system, CancellationToken stop, Func<Uri, bool>? isLocal = null)
    {
        foreach (var url in Candidates(typed))
        {
            string? pin = null;
            var answer = await AskAsync(url, HubProtocol.InfoPath, null, system, FindTimeout, stop).ConfigureAwait(false);
            if (answer.Untrusted)
            {
                // At home a hub has its own certificate; anywhere else nobody could tell it from somebody in between.
                if (!(isLocal ?? LocalNetwork.IsLocal)(url)) throw Untrusted(url);
                pin = await ReadPinAsync(url, stop).ConfigureAwait(false);
                if (pin is null) continue;
                answer = await AskAsync(url, HubProtocol.InfoPath, pin, system, FindTimeout, stop).ConfigureAwait(false);
            }
            if (answer.Status == HttpStatusCode.OK && Read<HubInfoResponse>(answer.Body) is { Id.Length: > 0 } info)
                return info.SignIn switch
                {
                    true => new Place(url, pin, info.Name),
                    false => throw new HubException(NoAccount, "the hub has no account yet"),
                    null => throw new HubException(Unsupported, "the hub is from before accounts"),
                };
            // The internet port says nothing about itself but this.
            if (answer.Status == HttpStatusCode.NotFound
                && (await AskAsync(url, HubProtocol.LoginPath, pin, system, FindTimeout, stop).ConfigureAwait(false)).Status == HttpStatusCode.NoContent)
                return new Place(url, pin, null);
        }
        throw new HubException(Unreachable, "no hub answers at this address");
    }

    /// <summary>Signs this device in. The caller keeps the password nowhere.</summary>
    public static Task<HubCredentials> SignInAsync(Place place, string name, string password, DeviceInfo device, CancellationToken stop = default) =>
        SignInAsync(place, name, password, device, null, stop);

    internal static async Task<HubCredentials> SignInAsync(Place place, string name, string password, DeviceInfo device,
        RemoteCertificateValidationCallback? system, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(place);
        if (place.Url.Scheme != Uri.UriSchemeHttps && !IsLoopback(place.Url)) throw Insecure();
        var untrusted = false;
        using var http = HubPairing.CreateHttpClient(Watched(place.Pin, system, () => untrusted = true), redirects: false);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(SignInTimeout);
            using var response = await http.PostAsJsonAsync(new Uri(place.Url, HubProtocol.LoginPath),
                new LoginRequest { Name = AccountName(name), Password = password, Device = device }, HubProtocol.Json, limit.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return Read<LoginResponse>(body) is { DeviceId.Length: > 0, Token.Length: > 0, Hub.Id.Length: > 0 } reply
                    ? ToCredentials(place, name, reply)
                    : throw new HubException(Unreachable, "the answer isn't a hub's");
            throw Refused(response, body);
        }
        catch (Exception e) when (IsNoAnswer(e))
        {
            stop.ThrowIfCancellationRequested();
            throw untrusted ? Untrusted(place.Url) : new HubException(Unreachable, "the hub didn't answer");
        }
    }

    /// <summary>What a device keeps after signing in at <paramref name="place"/>. Through the internet port the hub names its
    /// address at home, which becomes the first one.</summary>
    public static HubCredentials ToCredentials(Place place, string name, LoginResponse reply)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(reply);
        var outside = reply.Internet == true;
        var home = outside ? HubCredentials.Home(reply.Home) : null;
        return new HubCredentials
        {
            HubUrl = home?.Url ?? place.Url,
            Fingerprint = outside ? home?.Pin : place.Pin,
            InternetUrl = outside ? place.Url : HubCredentials.Internet(reply.InternetUrl),
            AwayUrl = HubCredentials.Away(reply.AwayUrls),
            Account = AccountName(name),
            DeviceId = reply.DeviceId,
            Token = reply.Token,
            HubId = reply.Hub.Id,
            HubName = reply.Hub.Name,
        };
    }

    /// <summary>For <see cref="DeviceInfo.InstallId"/>: made once per installation, never part of a backup.</summary>
    public static string NewInstallId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>GET /v1/info without a token; null when nobody answers in time, or no hub does.</summary>
    internal static async Task<HubInfoResponse?> InfoAsync(Uri url, string? pin, RemoteCertificateValidationCallback? system, TimeSpan limit, CancellationToken stop)
    {
        var answer = await AskAsync(url, HubProtocol.InfoPath, pin, system, limit, stop).ConfigureAwait(false);
        return answer.Status == HttpStatusCode.OK ? Read<HubInfoResponse>(answer.Body) : null;
    }

    private static string AccountName(string name) => name.Trim().ToLowerInvariant();

    /// <summary>This machine itself: nothing on the way could read along.</summary>
    private static bool IsLoopback(Uri url) =>
        url.Host == "localhost" || IPAddress.TryParse(url.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);

    private readonly record struct Answer(HttpStatusCode? Status, byte[] Body, bool Untrusted);

    /// <summary>One GET. Without a status nobody answered; <see cref="Answer.Untrusted"/> when that was because of the certificate.</summary>
    private static async Task<Answer> AskAsync(Uri url, string path, string? pin, RemoteCertificateValidationCallback? system, TimeSpan limit, CancellationToken stop)
    {
        var untrusted = false;
        using var http = HubPairing.CreateHttpClient(Watched(pin, system, () => untrusted = true), redirects: false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(limit);
        try
        {
            using var response = await http.GetAsync(new Uri(url, path), timeout.Token).ConfigureAwait(false);
            return new Answer(response.StatusCode, await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false), false);
        }
        catch (Exception e) when (IsNoAnswer(e))
        {
            stop.ThrowIfCancellationRequested();
            return new Answer(null, [], untrusted);
        }
    }

    private static async Task<string?> ReadPinAsync(Uri url, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(FindTimeout);
        try
        {
            return await HubPairing.FetchPinAsync(url, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (IsNoAnswer(e) || e is HubException)
        {
            stop.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool IsNoAnswer(Exception e) =>
        e is HttpRequestException or IOException or SocketException or AuthenticationException or OperationCanceledException;

    private static RemoteCertificateValidationCallback Watched(string? pin, RemoteCertificateValidationCallback? system, Action refused)
    {
        var check = HubPairing.Validator(pin, system);
        return (sender, certificate, chain, errors) =>
        {
            if (check(sender, certificate, chain, errors)) return true;
            refused();
            return false;
        };
    }

    private static HubException Refused(HttpResponseMessage response, byte[] body)
    {
        var error = Read<HttpError>(body)?.Error;
        var wait = error?.RetryAfterMs ?? (long?)response.Headers.RetryAfter?.Delta?.TotalMilliseconds;
        // A proxy in front answers 5xx for a hub that is off.
        if ((int)response.StatusCode >= 500) return new HubException(Unreachable, $"HTTP {(int)response.StatusCode}");
        if (error is { Code.Length: > 0 }) return new HubException(error.Code, error.Message, error.Reason, wait);
        return new HubException(response.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => ErrorCodes.RateLimited,
            HttpStatusCode.RequestEntityTooLarge => ErrorCodes.BadRequest,
            _ => Unreachable,
        }, $"HTTP {(int)response.StatusCode}", retryAfterMs: wait);
    }

    private static T? Read<T>(byte[] body) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body, HubProtocol.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static HubException Insecure() => new(ErrorCodes.InsecureAddress, "a password only goes over https");
    private static HubException Untrusted(Uri url) => new(UntrustedCertificate, $"the certificate of {url.Host} isn't trusted");
}
