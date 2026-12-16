using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Songless.Hub.Protocol;

namespace Songless.Hub.Client;

/// <summary>
/// What a paired device keeps: where the hub is, its own id and token, and the certificate pin (when the hub uses its
/// own certificate). The token is a secret: store it in the OS credential store (Windows: PasswordVault / DPAPI).
/// </summary>
public sealed record HubCredentials
{
    public Uri HubUrl { get; init; } = new("http://localhost:7843");
    public string DeviceId { get; init; } = "";
    public string Token { get; init; } = "";
    /// <summary>Base64 SHA-256 of the hub certificate's public key. Null: normal certificate validation (or plain HTTP).</summary>
    public string? Fingerprint { get; init; }
    public string HubId { get; init; } = "";
    public string HubName { get; init; } = "";
    /// <summary>Where the hub was found on the local network since, when <see cref="HubUrl"/> stopped answering (its
    /// address changed). Both are tried.</summary>
    public Uri? FoundUrl { get; init; }
    /// <summary>Where the hub answers away from home (<see cref="WelcomeData.AwayUrls"/>), such as its Tailscale address,
    /// as it said when this device last connected. Tried after the others.</summary>
    public Uri? AwayUrl { get; init; }

    public override string ToString() => $"HubCredentials {{ HubUrl = {HubUrl}, DeviceId = {DeviceId}, Token = <redacted> }}";
}

/// <summary>An error the hub reported (or a transport failure, code <c>disconnected</c>).</summary>
public sealed class HubException(string code, string? message, string? reason = null, long? retryAfterMs = null)
    : Exception(message ?? code)
{
    public const string Disconnected = "disconnected";

    public string Code { get; } = code;
    /// <summary>For <c>commandFailed</c>: the target's reason (<c>providerUnavailable</c>, <c>playbackFailed</c>, …).</summary>
    public string? Reason { get; } = reason;
    public long? RetryAfterMs { get; } = retryAfterMs;
}

/// <summary>Pairing a new device and reading a hub's certificate pin.</summary>
public static class HubPairing
{
    /// <summary>
    /// Pairs this device with a one-time code. With <paramref name="fingerprint"/> the hub's certificate must match that pin
    /// (self-signed hubs); without it the system validates the certificate (reverse proxy, Tailscale) or the URL is http.
    /// </summary>
    public static async Task<HubCredentials> PairAsync(Uri hubUrl, string code, DeviceInfo device, string? fingerprint = null,
        CancellationToken cancellationToken = default)
    {
        using var http = CreateHttpClient(fingerprint);
        using var response = await http.PostAsJsonAsync(new Uri(hubUrl, HubProtocol.PairPath),
            new PairRequest { Code = PairingCodes.Normalize(code), Device = device }, HubProtocol.Json, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await ErrorFromAsync(response, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadFromJsonAsync<PairResponse>(HubProtocol.Json, cancellationToken).ConfigureAwait(false)
                   ?? throw new HubException(ErrorCodes.Internal, "empty pairing response");
        return new HubCredentials
        {
            HubUrl = hubUrl,
            DeviceId = body.DeviceId,
            Token = body.Token,
            Fingerprint = fingerprint,
            HubId = body.Hub.Id,
            HubName = body.Hub.Name,
        };
    }

    /// <summary>Pairs from a <c>songless://pair?…</c> link (QR code); the pin comes with the link.</summary>
    public static Task<HubCredentials> PairAsync(PairingUri link, DeviceInfo device, CancellationToken cancellationToken = default) =>
        PairAsync(link.HubUrl, link.Code, device, link.Fingerprint, cancellationToken);

    /// <summary>GET /v1/info. With a pin, only a matching certificate is accepted.</summary>
    public static async Task<HubInfoResponse> GetInfoAsync(Uri hubUrl, string? fingerprint = null, CancellationToken cancellationToken = default)
    {
        using var http = CreateHttpClient(fingerprint);
        using var response = await http.GetAsync(new Uri(hubUrl, HubProtocol.InfoPath), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await ErrorFromAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<HubInfoResponse>(HubProtocol.Json, cancellationToken).ConfigureAwait(false)
               ?? throw new HubException(ErrorCodes.Internal, "empty info response");
    }

    /// <summary>
    /// Connects to an https hub without validating its certificate and returns the pin of the one it presented. Show
    /// <see cref="Fingerprints.Short"/> of it next to the code so the user can compare it with the hub's console before pairing
    /// (trust on first use). Prefer the pin from a pairing link, which needs no comparing.
    /// </summary>
    public static async Task<string> FetchPinAsync(Uri hubUrl, CancellationToken cancellationToken = default)
    {
        if (hubUrl.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("only https hubs have a certificate", nameof(hubUrl));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(hubUrl.Host, hubUrl.Port, cancellationToken).ConfigureAwait(false);
        string? pin = null;
        await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, certificate, _, _) =>
        {
            if (certificate is not null) pin = Pin(certificate);
            return true;
        });
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = hubUrl.IdnHost }, cancellationToken).ConfigureAwait(false);
        return pin ?? throw new HubException(ErrorCodes.Internal, "the hub presented no certificate");
    }

    /// <summary>Base64 SHA-256 of the certificate's SubjectPublicKeyInfo.</summary>
    public static string Pin(X509Certificate certificate)
    {
        if (certificate is X509Certificate2 full) return PinOf(full);
        using var loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return PinOf(loaded);

        static string PinOf(X509Certificate2 c) => Convert.ToBase64String(SHA256.HashData(c.PublicKey.ExportSubjectPublicKeyInfo()));
    }

    /// <summary>A validation callback: with a pin, the presented certificate must carry that public key (name and chain
    /// don't matter); without, the system's verdict stands.</summary>
    public static RemoteCertificateValidationCallback Validator(string? fingerprint) => (_, certificate, _, errors) =>
        fingerprint is null
            ? errors == SslPolicyErrors.None
            : certificate is not null && CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(Pin(certificate)), System.Text.Encoding.ASCII.GetBytes(fingerprint));

    internal static HttpClient CreateHttpClient(string? fingerprint)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = Validator(fingerprint) },
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    private static async Task<HubException> ErrorFromAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<HttpError>(HubProtocol.Json, cancellationToken).ConfigureAwait(false);
            if (body?.Error is { Code.Length: > 0 } error) return new HubException(error.Code, error.Message, error.Reason, error.RetryAfterMs);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or NotSupportedException or HttpRequestException)
        {
        }
        return new HubException(response.StatusCode == HttpStatusCode.TooManyRequests ? ErrorCodes.RateLimited : ErrorCodes.Internal,
            $"HTTP {(int)response.StatusCode}");
    }
}
