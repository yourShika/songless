using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenMusic.Core;

namespace OpenMusic.Providers.SoundCloud;

/// <summary>
/// api-v2.soundcloud.com, the API soundcloud.com itself uses (Swift: <c>SoundCloudClient</c>). SoundCloud gives no API
/// keys to new apps, so requests carry the web app's own <c>client_id</c>, read from soundcloud.com's scripts and kept
/// until SoundCloud refuses it (then read again). Signed in, requests also carry the web session's token
/// (<c>Authorization: OAuth …</c>). Thread-safe.
/// </summary>
public sealed partial class SoundCloudClient
{
    public const string ApiBase = "https://api-v2.soundcloud.com";
    /// <summary>A desktop browser: with a phone's user agent soundcloud.com serves its mobile site, whose scripts are elsewhere.</summary>
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";

    internal enum Auth
    {
        /// <summary>Never send the token.</summary>
        None,
        /// <summary>Send it when signed in (Go+ streams, private playlists); read signed out if SoundCloud refuses it.</summary>
        Optional,
        /// <summary>Only with the token; throws NotSignedIn without one.</summary>
        Required,
    }

    private readonly HttpClient _http;
    private readonly Action<string>? _log;
    private readonly Action<string>? _saveClientId;
    private readonly Lock _lock = new();
    private string? _clientId;
    private Task<string>? _scrape;
    private DateTimeOffset? _lastScrape;
    private volatile string? _token;

    /// <summary>Called when SoundCloud refused the token on a request that then went through without it.</summary>
    public Action? TokenRefused { get; set; }

    public SoundCloudClient(string? token = null, string? clientId = null, Action<string>? saveClientId = null,
        Action<string>? log = null, HttpMessageHandler? handler = null)
    {
        _token = token;
        _clientId = string.IsNullOrEmpty(clientId) ? null : clientId;
        _saveClientId = saveClientId;
        _log = log;
        _http = handler is null ? new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    public string? Token { get => _token; set => _token = value; }
    public bool HasToken => _token is not null;

    private void Log(string text) => _log?.Invoke("soundcloud: " + text);

    // MARK: Requests

    /// <summary>Sends a request and returns the body. <paramref name="path"/> is an api-v2 path ("/tracks/1") or a full
    /// URL (a <c>next_href</c>, a transcoding's URL), whose own query is kept as it is: SoundCloud refuses a
    /// <c>next_href</c> offset re-encoded.</summary>
    internal async Task<byte[]> DataAsync(string method, string path, IReadOnlyDictionary<string, string>? query = null,
        Auth auth = Auth.Optional, CancellationToken ct = default)
    {
        if (auth == Auth.Required && _token is null) throw ProviderException.NotSignedIn();
        var withToken = auth != Auth.None && _token is not null;
        var refreshedClientId = false;
        while (true)
        {
            var cid = await CurrentClientIdAsync(ct).ConfigureAwait(false);
            var url = BuildUrl(path, query ?? new Dictionary<string, string>(), cid);
            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            if (withToken && _token is { } token) request.Headers.TryAddWithoutValidation("Authorization", "OAuth " + token);
            int status;
            byte[] body;
            try
            {
                using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                status = (int)response.StatusCode;
                body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                Log($"{method} {url.AbsolutePath} failed: {e.Message}");
                throw ProviderException.Network(e.Message, e);
            }
            switch (status)
            {
                case >= 200 and < 300:
                    return body;
                case 401 or 403:
                    // Usually a client_id SoundCloud retired: read the current one and try once more.
                    if (!refreshedClientId && await RefreshClientIdAsync(cid, ct).ConfigureAwait(false))
                    {
                        refreshedClientId = true;
                        continue;
                    }
                    // A token SoundCloud no longer takes fails every request, public ones too: read signed out.
                    if (withToken && auth == Auth.Optional)
                    {
                        Log($"{method} {url.AbsolutePath} → {status} with the sign-in; retrying signed out");
                        withToken = false;
                        TokenRefused?.Invoke();
                        continue;
                    }
                    Log($"{method} {url.AbsolutePath} → {status}");
                    throw ProviderException.NotSignedIn();
                case 404:
                    Log($"{method} {url.AbsolutePath} → 404");
                    throw ProviderException.NotFound();
                case 429:
                    Log($"{method} {url.AbsolutePath} → 429");
                    throw ProviderException.RateLimited();
                default:
                    var text = System.Text.Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, 200));
                    Log($"{method} {url.AbsolutePath} → {status} {text}");
                    throw ProviderException.Server(status, text);
            }
        }
    }

    internal async Task<T> GetAsync<T>(string path, Func<JsonElement, T> read, IReadOnlyDictionary<string, string>? query = null,
        Auth auth = Auth.Optional, CancellationToken ct = default)
    {
        var body = await DataAsync("GET", path, query, auth, ct).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            return read(doc.RootElement.Clone());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            Log($"unexpected JSON from {path.Split('?')[0]}: {e.Message}");
            throw ProviderException.Decoding("SoundCloud sent something unexpected.");
        }
    }

    /// <summary>The request URL: the path's own query byte for byte, only the client_id and the new parameters (re)written.</summary>
    internal static Uri BuildUrl(string path, IReadOnlyDictionary<string, string> query, string clientId)
    {
        var full = path.StartsWith("https://", StringComparison.Ordinal) ? path : ApiBase + path;
        var q = full.IndexOf('?', StringComparison.Ordinal);
        var head = q < 0 ? full : full[..q];
        var parts = (q < 0 ? "" : full[(q + 1)..]).Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
        var replaced = new HashSet<string>(query.Keys, StringComparer.Ordinal) { "client_id" };
        parts.RemoveAll(p => replaced.Contains(p.Split('=', 2)[0]));
        foreach (var (name, value) in query.OrderBy(k => k.Key, StringComparer.Ordinal)) parts.Add($"{Uri.EscapeDataString(name)}={Uri.EscapeDataString(value)}");
        parts.Add("client_id=" + Uri.EscapeDataString(clientId));
        return new Uri(head + "?" + string.Join('&', parts));
    }

    // MARK: client_id

    private Task<string> CurrentClientIdAsync(CancellationToken ct) => _clientId is { } id ? Task.FromResult(id) : ScrapeClientIdAsync(ct);

    /// <summary>After a 401/403 with <paramref name="rejected"/>: true when there is now another client_id to try. Reads
    /// soundcloud.com at most once a minute, so a request refused for another reason doesn't fetch the page each time.</summary>
    private async Task<bool> RefreshClientIdAsync(string rejected, CancellationToken ct)
    {
        if (_clientId is { } current && current != rejected) return true;
        if (_lastScrape is { } last && DateTimeOffset.UtcNow - last < TimeSpan.FromMinutes(1)) return false;
        try
        {
            lock (_lock) if (_clientId == rejected) _clientId = null;
            return await ScrapeClientIdAsync(ct).ConfigureAwait(false) != rejected;
        }
        catch (ProviderException)
        {
            // soundcloud.com couldn't be read: keep the old id (unless a request meanwhile put another), so the
            // signed-out retry of a refused sign-in still has one to send.
            lock (_lock) _clientId ??= rejected;
            return false;
        }
    }

    /// <summary>One read at a time; callers arriving meanwhile wait for it.</summary>
    private Task<string> ScrapeClientIdAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_scrape is { IsCompleted: false } running) return running;
            _scrape = Task.Run(async () =>
            {
                try
                {
                    var id = await FindClientIdAsync().ConfigureAwait(false);
                    _lastScrape = DateTimeOffset.UtcNow;
                    lock (_lock) _clientId = id;
                    _saveClientId?.Invoke(id);
                    return id;
                }
                catch (Exception e)
                {
                    _lastScrape = DateTimeOffset.UtcNow;
                    Log($"couldn't read a client_id from soundcloud.com: {e.Message}");
                    throw e as ProviderException ?? ProviderException.Network(e.Message, e);
                }
            }, CancellationToken.None);
            return _scrape;
        }
    }

    [GeneratedRegex("<script[^>]+src=\"(https://a-v2\\.sndcdn\\.com/assets/[^\"]+\\.js)\"")]
    private static partial Regex ScriptPattern();

    [GeneratedRegex("client_id\\s*[:=]\\s*\"?([0-9A-Za-z]{20,40})")]
    private static partial Regex ClientIdPattern();

    /// <summary>soundcloud.com lists its app bundles as <c>&lt;script src="https://a-v2.sndcdn.com/assets/….js"&gt;</c>;
    /// one of the last sets <c>client_id:"…"</c>.</summary>
    private async Task<string> FindClientIdAsync()
    {
        var home = await TextAsync(new Uri("https://soundcloud.com/")).ConfigureAwait(false);
        var scripts = ScriptPattern().Matches(home).Select(m => m.Groups[1].Value).ToList();
        if (scripts.Count == 0) throw ProviderException.Decoding("soundcloud.com lists no app scripts");
        for (var i = scripts.Count - 1; i >= 0; i--)
        {
            string js;
            try { js = await TextAsync(new Uri(scripts[i])).ConfigureAwait(false); }
            catch (HttpRequestException) { continue; }
            if (ClientIdPattern().Match(js) is { Success: true } m)
            {
                Log($"read a new client_id from {Path.GetFileName(new Uri(scripts[i]).AbsolutePath)}");
                return m.Groups[1].Value;
            }
        }
        throw ProviderException.Decoding("no client_id in soundcloud.com's scripts");
    }

    private async Task<string> TextAsync(Uri url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        using var response = await _http.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
    }

    // MARK: Endpoints

    private static Dictionary<string, string> Q(params (string, string)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2, StringComparer.Ordinal);
    private static string N(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal Task<SCUser> MeAsync(CancellationToken ct = default) =>
        GetAsync("/me", e => SCUser.From(e) ?? throw new FormatException("no user"), auth: Auth.Required, ct: ct);

    internal Task<SCCollection<SCTrack>> SearchTracksAsync(string q, int limit, CancellationToken ct = default) =>
        GetAsync("/search/tracks", e => SCCollection<SCTrack>.From(e, SCTrack.From), Q(("q", q), ("limit", N(limit))), ct: ct);

    internal Task<SCCollection<SCUser>> SearchUsersAsync(string q, int limit, CancellationToken ct = default) =>
        GetAsync("/search/users", e => SCCollection<SCUser>.From(e, SCUser.From), Q(("q", q), ("limit", N(limit))), ct: ct);

    internal Task<SCCollection<SCPlaylist>> SearchPlaylistsAsync(string q, bool albums, int limit, CancellationToken ct = default) =>
        GetAsync(albums ? "/search/albums" : "/search/playlists_without_albums", e => SCCollection<SCPlaylist>.From(e, SCPlaylist.From),
            Q(("q", q), ("limit", N(limit))), ct: ct);

    internal Task<List<string>> SuggestionsAsync(string q, CancellationToken ct = default) =>
        GetAsync("/search/queries", e => e.Prop("collection").Lossy(x => x.Str("output") ?? x.Str("query")), Q(("q", q), ("limit", "8")), ct: ct);

    /// <summary>A soundcloud.com page (song, set or profile) as what it shows (Swift: <c>resolve(_:)</c>).</summary>
    internal Task<MediaItem> ResolveAsync(Uri link, CancellationToken ct = default) =>
        GetAsync("/resolve", e => e.Str("kind") switch
        {
            "track" => SCTrack.From(e) is { } t && SCMap.Track(t) is { } track ? MediaItem.Of(track) : throw ProviderException.NotFound(),
            "playlist" => SCPlaylist.From(e) is { } p ? SCMap.Item(p) : throw ProviderException.NotFound(),
            "user" => SCUser.From(e) is { } u ? MediaItem.Of(SCMap.Artist(u)) : throw ProviderException.NotFound(),
            _ => throw ProviderException.NotFound(),
        }, Q(("url", link.AbsoluteUri)), ct: ct);

    internal Task<SCTrack> TrackAsync(string id, CancellationToken ct = default) =>
        GetAsync("/tracks/" + id, e => SCTrack.From(e) ?? throw new FormatException("no track"), ct: ct);

    /// <summary>Full tracks for <paramref name="ids"/>, in the order asked, 50 a request. Ids SoundCloud doesn't return
    /// (removed, blocked here) are left out.</summary>
    internal async Task<List<SCTrack>> TracksAsync(IReadOnlyList<string> ids, CancellationToken ct = default)
    {
        var byId = new Dictionary<string, SCTrack>(StringComparer.Ordinal);
        for (var start = 0; start < ids.Count; start += 50)
        {
            var batch = string.Join(',', ids.Skip(start).Take(50));
            var found = await GetAsync("/tracks", e => ((JsonElement?)e).Lossy(SCTrack.From), Q(("ids", batch)), ct: ct).ConfigureAwait(false);
            foreach (var t in found) byId[t.Id] = t;
        }
        return ids.Select(id => byId.GetValueOrDefault(id)).OfType<SCTrack>().ToList();
    }

    /// <summary>A playlist or album by numeric id, or one of SoundCloud's own (<c>soundcloud:system-playlists:…</c>).</summary>
    internal Task<SCPlaylist> PlaylistAsync(string id, CancellationToken ct = default) =>
        GetAsync(id.StartsWith("soundcloud:", StringComparison.Ordinal) ? "/system-playlists/" + Uri.EscapeDataString(id) : "/playlists/" + id,
            e => SCPlaylist.From(e) ?? throw new FormatException("no playlist"), ct: ct);

    internal Task<SCUser> UserAsync(string id, CancellationToken ct = default) =>
        GetAsync("/users/" + id, e => SCUser.From(e) ?? throw new FormatException("no user"), ct: ct);

    internal Task<SCCollection<SCTrack>> UserTracksAsync(string path, int limit, CancellationToken ct = default) =>
        GetAsync(path, e => SCCollection<SCTrack>.From(e, SCTrack.From), Q(("limit", N(limit))), ct: ct);

    internal Task<SCCollection<SCPlaylist>> UserPlaylistsAsync(string path, int limit, CancellationToken ct = default) =>
        GetAsync(path, e => SCCollection<SCPlaylist>.From(e, SCPlaylist.From), Q(("limit", N(limit))), ct: ct);

    internal Task<SCCollection<SCUser>> UsersAsync(string path, int limit, Auth auth = Auth.Optional, CancellationToken ct = default) =>
        GetAsync(path, e => SCCollection<SCUser>.From(e, SCUser.From), path.StartsWith("https://", StringComparison.Ordinal) ? Q() : Q(("limit", N(limit))), auth, ct);

    /// <summary><c>/users/{id}/track_likes</c>, <c>/playlist_likes</c>, or a <c>next_href</c> of one of them.</summary>
    internal Task<SCCollection<SCLike>> LikesAsync(string path, int limit, Auth auth = Auth.Optional, CancellationToken ct = default) =>
        GetAsync(path, e => SCCollection<SCLike>.From(e, SCLike.From), path.StartsWith("https://", StringComparison.Ordinal) ? Q() : Q(("limit", N(limit))), auth, ct);

    internal async Task<List<SCTrack>> RelatedAsync(string trackId, int limit, CancellationToken ct = default) =>
        [.. (await GetAsync($"/tracks/{trackId}/related", e => SCCollection<SCTrack>.From(e, SCTrack.From), Q(("limit", N(limit))), ct: ct).ConfigureAwait(false)).Items];

    /// <summary><c>/charts?kind=trending</c>: what's rising on SoundCloud.</summary>
    internal async Task<List<SCTrack>> TrendingAsync(int limit, string genre = "soundcloud:genres:all-music", CancellationToken ct = default) =>
        [.. (await GetAsync("/charts", e => SCCollection<SCTrack>.From(e, x => x.Prop("track") is { } t ? SCTrack.From(t) : null),
            Q(("kind", "trending"), ("genre", genre), ("limit", N(limit))), ct: ct).ConfigureAwait(false)).Items];

    /// <summary>SoundCloud's own home rows ("Curated by SoundCloud", "Trending by genre"), each a list of playlists.</summary>
    internal async Task<List<SCSelection>> SelectionsAsync(CancellationToken ct = default) =>
        [.. (await GetAsync("/mixed-selections", e => SCCollection<SCSelection>.From(e, SCSelection.From), Q(("limit", "10")), ct: ct).ConfigureAwait(false)).Items];

    /// <summary>The signed-in listener's liked track ids (for the heart), as many as SoundCloud gives in one request.</summary>
    internal async Task<HashSet<string>> LikedTrackIdsAsync(CancellationToken ct = default)
    {
        var body = await DataAsync("GET", "/me/track_likes/ids", Q(("limit", "5000")), Auth.Required, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var list = root.ValueKind == JsonValueKind.Array ? root : root.Prop("collection") ?? default;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (list.ValueKind != JsonValueKind.Array) return ids;
        foreach (var item in list.EnumerateArray())
        {
            switch (item.ValueKind)
            {
                case JsonValueKind.Number: ids.Add(item.GetRawText()); break;
                case JsonValueKind.String: ids.Add(item.GetString()!); break;
                case JsonValueKind.Object when item.Id() is { } id: ids.Add(id); break;
            }
        }
        return ids;
    }

    /// <summary>PUT / DELETE / POST that needs the sign-in (likes, follows).</summary>
    internal Task WriteAsync(string method, string path, CancellationToken ct = default) => DataAsync(method, path, null, Auth.Required, ct);

    /// <summary>The playable URL behind one of a track's transcodings.</summary>
    internal async Task<Uri> StreamUrlAsync(SCTranscoding transcoding, string? trackAuthorization, CancellationToken ct = default)
    {
        var query = trackAuthorization is null ? Q() : Q(("track_authorization", trackAuthorization));
        var url = await GetAsync(transcoding.Url, e => e.Str("url"), query, ct: ct).ConfigureAwait(false);
        return Uri.TryCreate(url, UriKind.Absolute, out var u) ? u : throw ProviderException.Decoding("SoundCloud sent no stream URL.");
    }
}
