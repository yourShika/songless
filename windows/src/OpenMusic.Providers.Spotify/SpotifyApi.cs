using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OpenMusic.Core;

namespace OpenMusic.Providers.Spotify;

/// <summary>
/// Token-authorized Spotify Web API client (Swift: <c>SpotifyAPI</c>). Refreshes the access token shortly before it
/// expires and once more on a 401, waits out a 429's Retry-After (up to 20 s), retries a GET once on a 5xx. Thread-safe.
/// Every account change starts a new session: answers to requests from an older one are dropped.
/// </summary>
public sealed class SpotifyApi
{
    public const string BaseUrl = "https://api.spotify.com/v1/";

    private readonly HttpClient _http;
    private readonly ISpotifyTokenStore? _store;
    private readonly Action<string>? _log;
    private readonly Lock _lock = new();
    private readonly HashSet<string> _unavailable = new(StringComparer.Ordinal);
    private SpotifyToken? _token;
    private Task<SpotifyToken>? _refresh;
    private int _session;

    /// <summary>Called when a refresh found the sign-in revoked (the token is gone).</summary>
    public Action? Revoked { get; set; }

    public SpotifyApi(ISpotifyTokenStore? store, Action<string>? log, HttpMessageHandler? handler = null)
    {
        _store = store;
        _log = log;
        _http = handler is null
            ? new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(30);
        _token = store?.Load();
    }

    internal HttpClient Http => _http;
    public bool HasToken => _token is not null;
    /// <summary>The signed-in account's Spotify user id, learned from /me.</summary>
    public string? UserId { get; set; }
    public int Session => Volatile.Read(ref _session);

    private void Log(string text) => _log?.Invoke("spotify: " + text);

    /// <summary>Replaces the session (sign-in, sign-out). Saves or deletes the token first: when that fails, this throws
    /// and the session stays as it was.</summary>
    public void SetToken(SpotifyToken? token, string? userId = null)
    {
        if (_store is not null && !_store.Save(token)) throw new InvalidOperationException("Windows couldn't save the Spotify sign-in.");
        lock (_lock)
        {
            _session++;
            _token = token;
            _refresh = null;
            UserId = token is null ? null : userId;
            _unavailable.Clear();
        }
    }

    internal bool IsUnavailable(string family) { lock (_lock) return _unavailable.Contains(family); }

    internal void MarkUnavailable(string family, int session)
    {
        lock (_lock) if (session == _session) _unavailable.Add(family);
    }

    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        var token = _token ?? throw ProviderException.NotSignedIn();
        return token.NeedsRefresh(DateTimeOffset.UtcNow) ? (await RefreshAsync(ct).ConfigureAwait(false)).AccessToken : token.AccessToken;
    }

    /// <summary>Refreshes once even when many requests ask at the same time.</summary>
    private Task<SpotifyToken> RefreshAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_refresh is { IsCompleted: false } running) return running;
            var current = _token ?? throw ProviderException.NotSignedIn();
            var clientId = current.ClientId ?? throw ProviderException.NotSignedIn();
            var session = _session;
            _refresh = Task.Run(async () =>
            {
                try
                {
                    var fresh = await SpotifyAuth.RefreshAsync(_http, current, clientId, CancellationToken.None).ConfigureAwait(false);
                    lock (_lock)
                    {
                        // The account changed while Spotify answered: never save the old account's token over the new one.
                        if (session != _session) throw new OperationCanceledException();
                        _token = fresh;
                    }
                    _store?.Save(fresh);
                    return fresh;
                }
                catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotSignedIn)
                {
                    lock (_lock)
                    {
                        if (session != _session) throw new OperationCanceledException();
                        _token = null;
                    }
                    Log("the refresh token was refused; signed out");
                    _store?.Save(null);
                    Revoked?.Invoke();
                    throw;
                }
            }, CancellationToken.None);
            return _refresh;
        }
    }

    // MARK: Requests

    internal static Uri Url(string path, IReadOnlyDictionary<string, string>? query = null)
    {
        if (path.StartsWith("https://", StringComparison.Ordinal))
        {
            var absolute = new Uri(path);
            if (absolute.Host != "api.spotify.com" || !absolute.AbsolutePath.StartsWith("/v1/", StringComparison.Ordinal)) throw ProviderException.Decoding("unexpected page link");
            return absolute;
        }
        var url = BaseUrl + path;
        if (query is { Count: > 0 })
            url += "?" + string.Join('&', query.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{Uri.EscapeDataString(k.Key)}={Uri.EscapeDataString(k.Value)}"));
        return new Uri(url);
    }

    /// <summary>GET and parse. A path under /v1, or an absolute api.spotify.com link Spotify handed back (<c>next</c>).</summary>
    internal async Task<JsonElement> GetAsync(string path, IReadOnlyDictionary<string, string>? query = null, CancellationToken ct = default)
    {
        var body = await SendAsync(HttpMethod.Get, Url(path, query), null, ct).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body.Length == 0 ? "null"u8.ToArray() : body);
            return doc.RootElement.Clone();
        }
        catch (JsonException e)
        {
            throw ProviderException.Decoding($"{path.Split('?')[0]}: {e.Message}");
        }
    }

    /// <summary>A GET for an endpoint Spotify may have removed for this app (top tracks, related artists, new releases):
    /// tried once per session, then left alone after a 403/404/410.</summary>
    internal async Task<JsonElement?> OptionalAsync(string path, string family, IReadOnlyDictionary<string, string>? query = null, CancellationToken ct = default)
    {
        if (IsUnavailable(family)) return null;
        var session = Session;
        try
        {
            return await GetAsync(path, query, ct).ConfigureAwait(false);
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotFound || e.StatusCode is 403 or 410)
        {
            MarkUnavailable(family, session);
            return null;
        }
    }

    internal Task<byte[]> SendAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string>? query = null, string? json = null, CancellationToken ct = default) =>
        SendAsync(method, Url(path, query), json, ct);

    private async Task<byte[]> SendAsync(HttpMethod method, Uri url, string? json, CancellationToken ct)
    {
        var session = Session;
        var refreshed = false;
        var rateLimited = 0;
        var serverRetries = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var bearer = await AccessTokenAsync(ct).ConfigureAwait(false);
            if (session != Session) throw new OperationCanceledException();
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            else if (method == HttpMethod.Put || method == HttpMethod.Post) request.Content = new ByteArrayContent([]);
            int status;
            byte[] body;
            TimeSpan? retryAfter;
            try
            {
                using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                status = (int)response.StatusCode;
                body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                retryAfter = response.Headers.RetryAfter?.Delta;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                Log($"{method} {url.AbsolutePath} failed: {e.Message}");
                throw ProviderException.Network(e.Message, e);
            }
            // Signed out or switched accounts while this was in flight: the answer belongs to the old session.
            if (session != Session) throw new OperationCanceledException();
            // Playback calls always, everything else only when it fails. The path only: the query can carry ids, never secrets.
            if (url.AbsolutePath.Contains("/me/player", StringComparison.Ordinal) || status is < 200 or >= 300)
                Log($"{method} {url.AbsolutePath} → {status}{(status is >= 200 and < 300 ? "" : " " + Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, 300)))}");
            switch (status)
            {
                case >= 200 and < 300:
                    return body;
                case 401 when !refreshed:
                    refreshed = true;
                    await RefreshAsync(ct).ConfigureAwait(false);
                    continue;
                case 401:
                    throw ProviderException.NotSignedIn();
                case 429:
                    var wait = retryAfter ?? TimeSpan.FromSeconds(1);
                    if (rateLimited >= 3 || wait > TimeSpan.FromSeconds(20)) throw ProviderException.RateLimited();
                    rateLimited++;
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                    continue;
                case 500 or 502 or 503 or 504 when method == HttpMethod.Get && serverRetries < 1:
                    serverRetries++;
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    continue;
                default:
                    throw Error(status, body);
            }
        }
    }

    internal static ProviderException Error(int status, byte[] body)
    {
        string? message = null, reason = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.Prop("error") is { ValueKind: JsonValueKind.Object } e)
            {
                message = e.Str("message");
                reason = e.Str("reason");
            }
        }
        catch (JsonException)
        {
        }
        message ??= Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, 200));
        return (status, reason) switch
        {
            (403, "PREMIUM_REQUIRED") => ProviderException.Unplayable("Spotify Connect playback needs Spotify Premium."),
            (404, "NO_ACTIVE_DEVICE") => ProviderException.Unplayable("No active Spotify device. Open Spotify on this PC."),
            (_, "NO_ACTIVE_DEVICE") => ProviderException.Unplayable("No active Spotify device."),
            (404, _) => ProviderException.NotFound(),
            (429, _) => ProviderException.RateLimited(),
            _ => ProviderException.Server(status, message),
        };
    }

    internal static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
}
