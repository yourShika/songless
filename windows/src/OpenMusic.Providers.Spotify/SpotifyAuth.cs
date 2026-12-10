using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenMusic.Core;

namespace OpenMusic.Providers.Spotify;

/// <summary>A Spotify sign-in: the access token, the refresh token Spotify rotates on every refresh, and the Client ID
/// that issued them (a refresh must use the same one).</summary>
public sealed record SpotifyToken(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt, string? Scope, string? ClientId)
{
    /// <summary>Refresh a minute early, so a request never goes out with a token about to lapse.</summary>
    public bool NeedsRefresh(DateTimeOffset now) => ExpiresAt - now < TimeSpan.FromMinutes(1);

    public byte[] ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("accessToken", AccessToken);
            if (RefreshToken is { } r) w.WriteString("refreshToken", r);
            w.WriteNumber("expiresAt", ExpiresAt.ToUnixTimeSeconds());
            if (Scope is { } s) w.WriteString("scope", s);
            if (ClientId is { } c) w.WriteString("clientID", c);
            w.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static SpotifyToken? FromJson(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            return new SpotifyToken(r.GetProperty("accessToken").GetString()!, r.Str("refreshToken"),
                DateTimeOffset.FromUnixTimeSeconds(r.GetProperty("expiresAt").GetInt64()), r.Str("scope"), r.Str("clientID"));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or NullReferenceException)
        {
            return null;
        }
    }
}

/// <summary>Where the Spotify sign-in is kept (the app: DPAPI).</summary>
public interface ISpotifyTokenStore
{
    SpotifyToken? Load();
    /// <summary>Saves (or with null deletes) the token; false when it couldn't.</summary>
    bool Save(SpotifyToken? token);
    AccountInfo? LoadAccount();
    void SaveAccount(AccountInfo? account);
}

/// <summary>OAuth 2.0 Authorization Code with PKCE for a public client (no client secret), with a loopback redirect
/// (RFC 8252): Spotify's documented choice for desktop apps (Swift: <c>SpotifyAuthService</c>).</summary>
public static class SpotifyAuth
{
    public const string AuthorizeEndpoint = "https://accounts.spotify.com/authorize";
    public const string TokenEndpoint = "https://accounts.spotify.com/api/token";
    /// <summary>The port and path of the redirect the listener's own Spotify app must have registered, the same as on
    /// the iPhone, so one Spotify app serves both.</summary>
    public const int LoopbackPort = 43827;
    public const string LoopbackPath = "/callback";
    public static string RedirectUri => $"http://127.0.0.1:{LoopbackPort}{LoopbackPath}";

    /// <summary>Everything Songless reads or changes. Spotify shows these on the consent screen.</summary>
    public static readonly string[] Scopes =
    [
        "user-read-private", "user-library-read", "user-library-modify", "user-follow-read", "user-follow-modify", "user-top-read",
        "user-read-recently-played", "playlist-read-private", "playlist-read-collaborative", "playlist-modify-public",
        "playlist-modify-private", "user-read-playback-state", "user-modify-playback-state", "user-read-currently-playing",
    ];

    public sealed record Pkce(string Verifier, string Challenge)
    {
        public static Pkce Create()
        {
            const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~";
            var verifier = new string(RandomNumberGenerator.GetItems<char>(chars, 64));
            return new Pkce(verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
        }
    }

    internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string RandomState() => Base64Url(RandomNumberGenerator.GetBytes(16));

    public static Uri AuthorizeUrl(string clientId, Pkce pkce, string state, bool showDialog = false)
    {
        var items = new List<(string, string)>
        {
            ("client_id", clientId), ("response_type", "code"), ("redirect_uri", RedirectUri), ("code_challenge_method", "S256"),
            ("code_challenge", pkce.Challenge), ("state", state), ("scope", string.Join(' ', Scopes)),
        };
        if (showDialog) items.Add(("show_dialog", "true"));
        return new Uri(AuthorizeEndpoint + "?" + string.Join('&', items.Select(i => $"{i.Item1}={Uri.EscapeDataString(i.Item2)}")));
    }

    public static Task<SpotifyToken> ExchangeAsync(HttpClient http, string clientId, string code, Pkce pkce, CancellationToken ct) =>
        TokenRequestAsync(http, clientId, null, ct,
            ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", RedirectUri), ("client_id", clientId), ("code_verifier", pkce.Verifier));

    /// <summary>Throws NotSignedIn when Spotify refuses the refresh token (revoked, or rotated by another refresh).</summary>
    public static Task<SpotifyToken> RefreshAsync(HttpClient http, SpotifyToken token, string clientId, CancellationToken ct) =>
        TokenRequestAsync(http, clientId, token.RefreshToken, ct,
            ("grant_type", "refresh_token"), ("refresh_token", token.RefreshToken ?? throw ProviderException.NotSignedIn()), ("client_id", clientId));

    private static async Task<SpotifyToken> TokenRequestAsync(HttpClient http, string clientId, string? previousRefresh, CancellationToken ct, params (string, string)[] fields)
    {
        using var content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(TokenEndpoint, content, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw ProviderException.Network(e.Message, e);
        }
        using (response)
        {
            var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body.Length == 0 ? "{}"u8.ToArray() : body);
            var r = doc.RootElement;
            if (!response.IsSuccessStatusCode)
            {
                var error = r.Str("error");
                var description = r.Str("error_description") ?? error ?? $"HTTP {(int)response.StatusCode}";
                if (error == "invalid_grant" && fields.Any(f => f is ("grant_type", "refresh_token"))) throw ProviderException.NotSignedIn();
                if (error == "invalid_client") throw new InvalidOperationException($"Spotify doesn't know this Client ID ({description}).");
                throw ProviderException.Server((int)response.StatusCode, description);
            }
            var access = r.Str("access_token") ?? throw ProviderException.Decoding("Spotify sent no access token.");
            var expires = r.Prop("expires_in") is { ValueKind: JsonValueKind.Number } e2 ? e2.GetInt32() : 3600;
            return new SpotifyToken(access, r.Str("refresh_token") ?? previousRefresh, DateTimeOffset.UtcNow.AddSeconds(expires), r.Str("scope"), clientId);
        }
    }
}

/// <summary>A one-shot HTTP listener on 127.0.0.1 that catches the OAuth redirect. A plain socket, not HttpListener: that
/// would need a URL reservation (admin) for 127.0.0.1.</summary>
public sealed class LoopbackReceiver : IDisposable
{
    private readonly TcpListener _listener;

    public LoopbackReceiver(int port)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            _listener.Start();
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            throw new InvalidOperationException($"Port {port} on this PC is in use, so Spotify can't send the sign-in back. Close the program using it and try again.");
        }
    }

    /// <summary>The port listened on (the one asked for; any free one for 0).</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Waits for the redirect to <paramref name="path"/> and returns its query parameters; answers the browser
    /// with a short page. Other requests (a favicon) get a 404 and the wait goes on.</summary>
    public async Task<IReadOnlyDictionary<string, string>> WaitAsync(string path, string doneHtml, CancellationToken ct)
    {
        while (true)
        {
            using var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            using var stream = client.GetStream();
            var buffer = new byte[8192];
            var read = 0;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    while (read < buffer.Length)
                    {
                        var n = await stream.ReadAsync(buffer.AsMemory(read), timeout.Token).ConfigureAwait(false);
                        if (n == 0) break;
                        read += n;
                        if (Encoding.ASCII.GetString(buffer, 0, read).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    continue;
                }
            }
            var head = Encoding.ASCII.GetString(buffer, 0, read);
            var line = head.Split("\r\n", 2)[0].Split(' ');
            var target = line.Length >= 2 ? line[1] : "";
            var q = target.IndexOf('?', StringComparison.Ordinal);
            var targetPath = q < 0 ? target : target[..q];
            if (line[0] != "GET" || targetPath != path)
            {
                await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), ct).ConfigureAwait(false);
                continue;
            }
            var html = Encoding.UTF8.GetBytes(doneHtml);
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {html.Length.ToString(CultureInfo.InvariantCulture)}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, ct).ConfigureAwait(false);
            await stream.WriteAsync(html, ct).ConfigureAwait(false);
            var query = new Dictionary<string, string>(StringComparer.Ordinal);
            if (q >= 0)
                foreach (var part in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = part.Split('=', 2);
                    query[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
                }
            return query;
        }
    }

    public void Dispose() => _listener.Stop();
}
