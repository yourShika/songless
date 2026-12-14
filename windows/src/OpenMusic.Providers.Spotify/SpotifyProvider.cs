using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenMusic.Core;
using static OpenMusic.Providers.Spotify.SpotifyApi;

namespace OpenMusic.Providers.Spotify;

public sealed class SpotifyProviderOptions
{
    public ISpotifyTokenStore? Store { get; init; }
    public LrcLibClient? LrcLib { get; init; }
    /// <summary>How Spotify songs play (see <see cref="SpotifyConnectEngine"/>): a fresh read of the setting each time.</summary>
    public Func<bool>? UseConnect { get; init; }
    public Action<string>? Log { get; init; }
    public HttpMessageHandler? Handler { get; init; }
    /// <summary>Opens the Spotify app on this PC on a <c>spotify:track:…</c> link, so it joins Connect when no device is
    /// active (iOS <c>SpotifyWaker</c>). True when it opened.</summary>
    public Func<string, Task<bool>>? WakeApp { get; init; }
    /// <summary>The app that was opened is in Connect, or wasn't in time: Songless may come back to the front.</summary>
    public Action? Woken { get; init; }
    /// <summary>This device, as Connect lists its Spotify app.</summary>
    public SpotifyConnectEngine.Place Here { get; init; } = new(Environment.MachineName);
    /// <summary>The id of the Connect device the listener chose; null: whichever is active, else this one.</summary>
    public Func<string?>? ChosenDevice { get; init; }
}

/// <summary>
/// Spotify through the Web API (Swift: <c>SpotifyProvider</c> + <c>SpotifyService</c>), written against the API as it
/// stands for development-mode apps after the February 2026 changes: no <c>/browse/*</c>, top tracks, recommendations
/// or related artists for new apps (tried once per session, then left alone; artist top songs come from an
/// artist-filtered search, radio from searches); library writes through <c>/me/library?uris=</c>; playlist items readable
/// only for playlists the listener owns or collaborates on; search gives 10 items per type per page.
/// <para>Signs in with the listener's own Client ID (PKCE, loopback redirect <see cref="SpotifyAuth.RedirectUri"/>).
/// Plays through Spotify Connect (<see cref="SpotifyConnectEngine"/>); the app plays a YouTube Music stand-in when that
/// can't.</para>
/// </summary>
public sealed class SpotifyProvider : IMusicProvider
{
    internal const int SearchPageSize = 10;
    private static readonly string[] ExploreGenres = ["pop", "hip-hop", "rock", "electronic", "indie", "r&b"];

    private readonly ISpotifyTokenStore? _store;
    private readonly LrcLibClient _lrcLib;
    private readonly Action<string>? _log;
    private readonly SynchronizationContext? _context;
    private AuthStatus _status = AuthStatus.SignedOut;
    private ProviderSession _session = new(0, SessionIdentity.SignedOut);
    private int _signIn;

    public SpotifyProvider(SpotifyProviderOptions? options = null)
    {
        options ??= new();
        _store = options.Store;
        _log = options.Log;
        _lrcLib = options.LrcLib ?? new LrcLibClient();
        (WakeApp, Woken, Here, ChosenDevice) = (options.WakeApp, options.Woken, options.Here, options.ChosenDevice);
        _context = SynchronizationContext.Current;
        Api = new SpotifyApi(_store, _log, options.Handler);
        Api.Revoked = () => SetStatus(AuthStatus.SignedOut);
        Engine = new SpotifyConnectEngine(this, options.UseConnect ?? (() => true), _log);
    }

    public ProviderId Id => ProviderId.Spotify;
    public SpotifyApi Api { get; }
    internal Func<string, Task<bool>>? WakeApp { get; }
    internal Action? Woken { get; }
    internal SpotifyConnectEngine.Place Here { get; }
    internal Func<string?>? ChosenDevice { get; }
    public SpotifyConnectEngine Engine { get; }
    public IPlaybackEngine PlaybackEngine => Engine;
    public event PropertyChangedEventHandler? PropertyChanged;
    public AuthStatus AuthStatus => _status;
    public ProviderSession Session => _session;

    public ProviderCapabilities Capabilities => _status.IsSignedIn
        ? ProviderCapabilities.Search | ProviderCapabilities.Home | ProviderCapabilities.Explore | ProviderCapabilities.Library | ProviderCapabilities.Lyrics
          | ProviderCapabilities.SyncedLyrics | ProviderCapabilities.Radio | ProviderCapabilities.Like | ProviderCapabilities.PlaylistEditing
          | ProviderCapabilities.Follow | ProviderCapabilities.Playback | ProviderCapabilities.PlaylistInsert | ProviderCapabilities.PlaylistReorder
        : ProviderCapabilities.None;

    public int? PlaylistEditBatchSize => 100;

    private void Log(string text) => _log?.Invoke("spotify: " + text);

    private void SetStatus(AuthStatus status)
    {
        var identity = status.State switch
        {
            AuthState.SignedIn => SessionIdentity.ForAccount(status.Account?.Id),
            AuthState.SigningIn => SessionIdentity.Changing,
            _ => SessionIdentity.SignedOut,
        };
        _status = status;
        if (_session.Identity != identity) _session = _session.Next(identity);
        void Raise()
        {
            PropertyChanged?.Invoke(this, new(nameof(AuthStatus)));
            PropertyChanged?.Invoke(this, new(nameof(Session)));
            PropertyChanged?.Invoke(this, new(nameof(Capabilities)));
        }
        if (_context is null || SynchronizationContext.Current == _context) Raise();
        else _context.Post(_ => Raise(), null);
    }

    // MARK: Account

    public async Task RestoreSessionAsync(CancellationToken ct = default)
    {
        if (!Api.HasToken) return;
        var cached = _store?.LoadAccount();
        if (cached is not null)
        {
            Api.UserId = cached.Id;
            SetStatus(AuthStatus.SignedIn(cached));
        }
        try
        {
            var info = await MeAsync(ct).ConfigureAwait(false);
            _store?.SaveAccount(info);
            SetStatus(AuthStatus.SignedIn(info));
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotSignedIn)
        {
            Log("the saved sign-in was refused at launch; signed out");
            await SignOutAsync().ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Offline at launch: keep the saved account.
            if (cached is null) SetStatus(AuthStatus.SignedIn(new AccountInfo("Spotify")));
        }
    }

    private async Task<AccountInfo> MeAsync(CancellationToken ct)
    {
        var user = await Api.GetAsync("me", ct: ct).ConfigureAwait(false);
        var info = SpotifyMapping.Account(user);
        Api.UserId = info.Id;
        return info;
    }

    /// <summary>
    /// Signs in with the listener's own Client ID: listens on <see cref="SpotifyAuth.RedirectUri"/>, has
    /// <paramref name="openBrowser"/> open Spotify's consent page, exchanges the code it sends back, and saves the token.
    /// Gives up after five minutes. Throws (leaving the session as it was) on refusal or a busy port.
    /// </summary>
    public async Task<AccountInfo> SignInAsync(string clientId, Func<Uri, Task> openBrowser, string doneHtml, CancellationToken ct = default)
    {
        clientId = clientId.Trim();
        if (clientId.Length != 32 || !clientId.All(char.IsAsciiHexDigit)) throw new ArgumentException("A Spotify Client ID is 32 letters and digits, from developer.spotify.com/dashboard.");
        var attempt = Interlocked.Increment(ref _signIn);
        var previous = _status;
        var pkce = SpotifyAuth.Pkce.Create();
        var state = SpotifyAuth.RandomState();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            using var receiver = new LoopbackReceiver(SpotifyAuth.LoopbackPort);
            SetStatus(AuthStatus.SigningIn);
            await openBrowser(SpotifyAuth.AuthorizeUrl(clientId, pkce, state, showDialog: previous.IsSignedIn)).ConfigureAwait(false);
            var answer = await receiver.WaitAsync(SpotifyAuth.LoopbackPath, doneHtml, timeout.Token).ConfigureAwait(false);
            if (answer.GetValueOrDefault("state") != state) throw new InvalidOperationException("The answer from Spotify didn't belong to this sign-in. Try again.");
            if (answer.TryGetValue("error", out var error))
                throw new InvalidOperationException(error == "access_denied" ? "You didn't allow Songless on Spotify." : $"Spotify refused the sign-in ({error}).");
            var code = answer.GetValueOrDefault("code") ?? throw new InvalidOperationException("Spotify sent no sign-in code.");
            var token = await SpotifyAuth.ExchangeAsync(Api.Http, clientId, code, pkce, timeout.Token).ConfigureAwait(false);
            if (attempt != Volatile.Read(ref _signIn)) throw new OperationCanceledException();
            Api.SetToken(token);
            var info = await MeAsync(timeout.Token).ConfigureAwait(false);
            _store?.SaveAccount(info);
            SetStatus(AuthStatus.SignedIn(info));
            Log($"signed in ({info.Detail ?? "plan unknown"})");
            return info;
        }
        catch (Exception e)
        {
            if (attempt == Volatile.Read(ref _signIn))
                SetStatus(previous.IsSignedIn && Api.HasToken ? previous : e is OperationCanceledException ? AuthStatus.SignedOut : AuthStatus.Failed(e.Message));
            if (e is OperationCanceledException && !ct.IsCancellationRequested) throw new TimeoutException("The Spotify sign-in timed out. Try again.");
            throw;
        }
    }

    /// <summary>Stops a sign-in waiting for the browser.</summary>
    public void CancelSignIn()
    {
        Interlocked.Increment(ref _signIn);
        if (_status.State == AuthState.SigningIn) SetStatus(Api.HasToken && _store?.LoadAccount() is { } a ? AuthStatus.SignedIn(a) : AuthStatus.SignedOut);
    }

    public Task SignOutAsync()
    {
        try { return TrySignOutAsync(); }
        catch (InvalidOperationException) { return Task.CompletedTask; }
    }

    public Task TrySignOutAsync()
    {
        Interlocked.Increment(ref _signIn);
        Api.SetToken(null);
        _store?.SaveAccount(null);
        SetStatus(AuthStatus.SignedOut);
        return Task.CompletedTask;
    }

    // MARK: Helpers

    private static Dictionary<string, string> Q(params (string, string)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2, StringComparer.Ordinal);

    private static async Task<T?> Attempt<T>(Func<Task<T>> body) where T : class
    {
        try { return await body().ConfigureAwait(false); }
        catch (ProviderException) { return null; }
    }

    private static List<T> Items<T>(JsonElement? paging, Func<JsonElement, T?> read) where T : class => paging?.Prop("items").Lossy(read) ?? [];

    private static List<T> Unique<T>(IEnumerable<T> items, Func<T, string> key)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return items.Where(i => seen.Add(key(i))).ToList();
    }

    private static List<Track> Dedupe(IEnumerable<Track> tracks) => Unique(tracks, t => t.ProviderID);

    internal static string Normalize(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) b.Append(char.ToLowerInvariant(c));
        return b.ToString().Trim();
    }

    private Task<JsonElement> FetchAsync(string path, Dictionary<string, string> query, string? next, CancellationToken ct) =>
        next is not null ? Api.GetAsync(next, ct: ct) : Api.GetAsync(path, query, ct);

    // MARK: Home & explore

    public async Task<IReadOnlyList<Shelf>> HomeAsync(CancellationToken ct = default)
    {
        const int n = 20;
        var me = Api.UserId;
        var recent = Attempt(() => RecentlyPlayedAsync(50, ct));
        var topTracks = Attempt(() => TopTracksAsync(n, ct));
        var topArtists = Attempt(() => TopArtistsAsync(n, ct));
        var albums = Attempt(() => SavedAlbumsAsync(n, null, ct));
        var playlists = Attempt(() => MyPlaylistsAsync(n, null, me, ct));
        var releases = Attempt(async () => await NewReleasesAsync(n, ct).ConfigureAwait(false) ?? []);
        var shelves = new List<Shelf>();
        var recentTracks = await recent.ConfigureAwait(false) ?? [];
        if (recentTracks.Count > 0)
        {
            var jumpBack = Unique(recentTracks.Where(t => t.Album?.Id is not null).Select(t => t.Album!.Id!), id => id).Take(n).ToList();
            var items = Dedupe(recentTracks).Take(n).Select(MediaItem.Of).ToList();
            shelves.Add(new Shelf("spotify-recent", "Recently Played", ShelfStyle.TrackList, items) { Subtitle = "Spotify", MoreToken = "recent" });
        }
        if (await topTracks.ConfigureAwait(false) is { Count: > 0 } top)
            shelves.Add(new Shelf("spotify-top", "Your Top Songs", ShelfStyle.TrackList, top.Select(MediaItem.Of).ToList()) { Subtitle = "Spotify" });
        if (await playlists.ConfigureAwait(false) is { Items.Count: > 0 } mine)
            shelves.Add(new Shelf("spotify-playlists", "Your Playlists", ShelfStyle.Carousel, mine.Items.Select(MediaItem.Of).ToList()) { Subtitle = "Spotify" });
        if (await topArtists.ConfigureAwait(false) is { Count: > 0 } artists)
            shelves.Add(new Shelf("spotify-artists", "Your Top Artists", ShelfStyle.Artists, artists.Select(MediaItem.Of).ToList()) { Subtitle = "Spotify" });
        if (await albums.ConfigureAwait(false) is { Items.Count: > 0 } saved)
            shelves.Add(new Shelf("spotify-albums", "Your Albums", ShelfStyle.Carousel, saved.Items.Select(MediaItem.Of).ToList()) { Subtitle = "Spotify" });
        if (await releases.ConfigureAwait(false) is { Count: > 0 } fresh)
            shelves.Add(new Shelf("spotify-new", "New Releases", ShelfStyle.Carousel, fresh.Select(MediaItem.Of).ToList()) { Subtitle = "Spotify" });
        if (shelves.Count == 0 && !_status.IsSignedIn) throw ProviderException.NotSignedIn();
        return shelves;
    }

    public async Task<IReadOnlyList<Shelf>> ExploreAsync(CancellationToken ct = default)
    {
        var year = DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture);
        var releases = Attempt(() => NewReleasesOrSearchAsync(2, ct));
        var fresh = Attempt(() => SearchTracksAsync("year:" + year, 2, ct));
        var genres = ExploreGenres.Select(g => Attempt(() => SearchTracksAsync($"genre:\"{g}\" year:{year}", 1, ct))).ToList();
        var shelves = new List<Shelf>();
        if (await releases.ConfigureAwait(false) is { Count: > 0 } albums)
            shelves.Add(new Shelf("spotify-new", "New Releases", ShelfStyle.Carousel, albums.Select(MediaItem.Of).ToList()) { Subtitle = "Spotify" });
        if (await fresh.ConfigureAwait(false) is { Count: > 0 } tracks)
            shelves.Add(new Shelf("spotify-fresh", $"Fresh in {year}", ShelfStyle.TrackList, tracks.Select(MediaItem.Of).ToList()) { Subtitle = "Spotify", MoreToken = "year:" + year });
        for (var i = 0; i < genres.Count; i++)
            if (await genres[i].ConfigureAwait(false) is { Count: > 0 } g)
                shelves.Add(new Shelf("spotify-genre-" + ExploreGenres[i], GenreTitle(ExploreGenres[i]), ShelfStyle.TrackList, g.Select(MediaItem.Of).ToList())
                { Subtitle = "Spotify", MoreToken = "genre:" + ExploreGenres[i] });
        return shelves;
    }

    private static string GenreTitle(string genre) => genre switch
    {
        "hip-hop" => "Hip-Hop",
        "r&b" => "R&B",
        _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(genre),
    };

    public async Task<Shelf> ShelfAsync(string moreToken, CancellationToken ct = default)
    {
        var parts = moreToken.Split(':', 2);
        switch (parts[0])
        {
            case "recent":
                return new Shelf("spotify-recent", "Recently Played", ShelfStyle.TrackList, Dedupe(await RecentlyPlayedAsync(50, ct).ConfigureAwait(false)).Select(MediaItem.Of).ToList());
            case "year" when parts.Length == 2:
                return new Shelf("spotify-fresh", $"Fresh in {parts[1]}", ShelfStyle.TrackList, (await SearchTracksAsync("year:" + parts[1], 5, ct).ConfigureAwait(false)).Select(MediaItem.Of).ToList());
            case "genre" when parts.Length == 2:
                var year = DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture);
                return new Shelf("spotify-genre-" + parts[1], GenreTitle(parts[1]), ShelfStyle.TrackList,
                    (await SearchTracksAsync($"genre:\"{parts[1]}\" year:{year}", 5, ct).ConfigureAwait(false)).Select(MediaItem.Of).ToList());
            default:
                throw ProviderException.NotFound();
        }
    }

    // MARK: Search

    public async Task<SearchResults> SearchAsync(string query, SearchScope scope, CancellationToken ct = default)
    {
        var q = query.Trim();
        if (q.Length == 0) return new SearchResults();
        var me = Api.UserId;
        var type = scope switch
        {
            SearchScope.Songs => "track",
            SearchScope.Albums => "album",
            SearchScope.Artists => "artist",
            SearchScope.Playlists => "playlist",
            _ => "track,album,artist,playlist",
        };
        var pages = scope == SearchScope.All ? 1 : 2;
        var responses = await Task.WhenAll(Enumerable.Range(0, pages).Select(page => Api.GetAsync("search", Q(("q", q), ("type", type),
            ("limit", N(SearchPageSize)), ("offset", N(page * SearchPageSize)), ("market", "from_token")), ct))).ConfigureAwait(false);
        var tracks = Dedupe(responses.SelectMany(r => Items(r.Prop("tracks"), x => SpotifyMapping.Track(x))));
        var albums = Unique(responses.SelectMany(r => Items(r.Prop("albums"), SpotifyMapping.Album)), a => a.ProviderID);
        var artists = Unique(responses.SelectMany(r => Items(r.Prop("artists"), SpotifyMapping.Artist)), a => a.ProviderID);
        var playlists = Unique(responses.SelectMany(r => Items(r.Prop("playlists"), p => SpotifyMapping.Playlist(p, me))), p => p.ProviderID);
        return new SearchResults
        {
            Top = scope == SearchScope.All ? TopResult(q, tracks, albums, artists, playlists) : null,
            Tracks = tracks, Albums = albums, Artists = artists, Playlists = playlists,
        };
    }

    internal static MediaItem? TopResult(string query, List<Track> tracks, List<Album> albums, List<Artist> artists, List<Playlist> playlists)
    {
        var q = Normalize(query);
        if (artists.FirstOrDefault(a => Normalize(a.Name) == q) is { } exact) return MediaItem.Of(exact);
        if (albums.Take(3).FirstOrDefault(a => Normalize(a.Title) == q) is { } album) return MediaItem.Of(album);
        if (tracks.Take(3).FirstOrDefault(t => Normalize(t.Title) == q) is { } track) return MediaItem.Of(track);
        if (artists.FirstOrDefault() is { } first && (q.StartsWith(Normalize(first.Name), StringComparison.Ordinal) || Normalize(first.Name).StartsWith(q, StringComparison.Ordinal)))
            return MediaItem.Of(first);
        if (tracks.FirstOrDefault() is { } t) return MediaItem.Of(t);
        if (artists.FirstOrDefault() is { } ar) return MediaItem.Of(ar);
        if (albums.FirstOrDefault() is { } al) return MediaItem.Of(al);
        return playlists.FirstOrDefault() is { } p ? MediaItem.Of(p) : null;
    }

    public async Task<IReadOnlyList<string>> SearchSuggestionsAsync(string query, CancellationToken ct = default)
    {
        var q = query.Trim();
        if (q.Length < 2 || !_status.IsSignedIn) return [];
        var r = await Api.GetAsync("search", Q(("q", q), ("type", "artist,track"), ("limit", "5")), ct).ConfigureAwait(false);
        var names = Items(r.Prop("artists"), a => a.Str("name")).Concat(Items(r.Prop("tracks"), t => t.Str("name")));
        return Unique(names, Normalize);
    }

    // MARK: Entities

    public async Task<AlbumDetail> AlbumAsync(string id, CancellationToken ct = default)
    {
        var album = await Api.GetAsync("albums/" + id, Q(("market", "from_token")), ct).ConfigureAwait(false);
        var trackObjects = new List<JsonElement>();
        var page = album.Prop("tracks");
        for (var pages = 0; page is { } p && pages < 11; pages++)
        {
            if (p.Prop("items") is { ValueKind: JsonValueKind.Array } items) trackObjects.AddRange(items.EnumerateArray());
            page = p.Str("next") is { } next ? await Api.GetAsync(next, ct: ct).ConfigureAwait(false) : null;
        }
        var tracks = trackObjects.Select(t => SpotifyMapping.Track(t, album)).OfType<Track>().ToList();
        var model = SpotifyMapping.Album(album) ?? throw ProviderException.Decoding("album");
        var more = new List<Album>();
        if (album.Prop("artists") is { ValueKind: JsonValueKind.Array } artists && artists.GetArrayLength() > 0 && artists[0].Str("id") is { } artistId)
            more = (await Attempt(() => ArtistAlbumsAsync(artistId, "album,single", 10, 1, ct)).ConfigureAwait(false) ?? []).Where(a => a.ProviderID != id).ToList();
        var copyrights = album.Prop("copyrights").Lossy(c => c.Str("text") is { } text ? (Text: text, Type: c.Str("type")).ToTuple() : null);
        var copyright = copyrights.FirstOrDefault(c => c.Item2 == "P")?.Item1 ?? copyrights.FirstOrDefault()?.Item1;
        if (copyright is not null && !copyright.StartsWith('℗') && !copyright.StartsWith('©')) copyright = "℗ " + copyright;
        var footnote = SpotifyMapping.AlbumFootnote(album.Int("total_tracks") ?? tracks.Count, tracks.Sum(t => t.Duration ?? 0), album.Str("release_date"), copyright);
        return new AlbumDetail(model, tracks, null, footnote, more);
    }

    public async Task<ArtistDetail> ArtistAsync(string id, CancellationToken ct = default)
    {
        var raw = await Api.GetAsync("artists/" + id, ct: ct).ConfigureAwait(false);
        var artist = SpotifyMapping.Artist(raw) ?? throw ProviderException.Decoding("artist");
        var top = Attempt(() => ArtistTopTracksAsync(id, artist.Name, 10, ct));
        var related = Attempt(() => RelatedArtistsAsync(id, ct));
        var albums = Attempt(() => ArtistAlbumsAsync(id, "album", 10, 2, ct));
        var singles = Attempt(() => ArtistAlbumsAsync(id, "single", 10, 2, ct));
        var appearsOn = Attempt(() => ArtistAlbumsAsync(id, "appears_on", 10, 1, ct));
        var followed = Attempt(async () => (await ContainsAsync(["spotify:artist:" + id], ct).ConfigureAwait(false)).FirstOrDefault().ToString());
        return new ArtistDetail(artist)
        {
            TopTracks = await top.ConfigureAwait(false) ?? [],
            Albums = await albums.ConfigureAwait(false) ?? [],
            Singles = await singles.ConfigureAwait(false) ?? [],
            Related = await related.ConfigureAwait(false) ?? [],
            AppearsOn = await appearsOn.ConfigureAwait(false) ?? [],
            RadioSeed = "artist:" + id,
            IsFollowed = await followed.ConfigureAwait(false) is { } f ? f == bool.TrueString : null,
        };
    }

    private async Task<List<Track>> ArtistTopTracksAsync(string id, string name, int limit, CancellationToken ct)
    {
        if (await Api.OptionalAsync($"artists/{id}/top-tracks", "artists/top-tracks", Q(("market", "from_token")), ct).ConfigureAwait(false) is { } r
            && r.Prop("tracks").Lossy(t => SpotifyMapping.Track(t)) is { Count: > 0 } top)
            return top.Take(limit).ToList();
        var tracks = await SearchTracksAsync($"artist:\"{name}\"", 2, ct).ConfigureAwait(false);
        var credited = tracks.Where(t => t.Artists.Any(a => a.Id == id)).ToList();
        return (credited.Count == 0 ? tracks : credited).Take(limit).ToList();
    }

    private async Task<List<Artist>> RelatedArtistsAsync(string id, CancellationToken ct) =>
        (await Api.OptionalAsync($"artists/{id}/related-artists", "artists/related-artists", null, ct).ConfigureAwait(false))?.Prop("artists").Lossy(SpotifyMapping.Artist).Take(20).ToList() ?? [];

    /// <summary>The newest singles and albums. Asked for apart: together Spotify lists all albums before the first single, so
    /// an artist's new single would be on a later page. Two small requests.</summary>
    public async Task<IReadOnlyList<OpenMusic.Core.Suggestions.ArtistRelease>> NewReleasesAsync(string artistId, CancellationToken ct = default)
    {
        var both = await Task.WhenAll(ArtistAlbumsAsync(artistId, "single", 10, 1, ct), ArtistAlbumsAsync(artistId, "album", 5, 1, ct)).ConfigureAwait(false);
        return both.SelectMany(a => a).Select(OpenMusic.Core.Suggestions.ArtistRelease.Of).OrderByDescending(r => r.Date ?? "", StringComparer.Ordinal).ToList();
    }

    private async Task<List<Album>> ArtistAlbumsAsync(string id, string groups, int limit, int pages, CancellationToken ct)
    {
        var page = await Api.GetAsync($"artists/{id}/albums", Q(("include_groups", groups), ("limit", N(limit)), ("market", "from_token")), ct).ConfigureAwait(false);
        var output = Items(page, SpotifyMapping.Album);
        for (var fetched = 1; fetched < pages && page.Str("next") is { } next; fetched++)
        {
            page = await Api.GetAsync(next, ct: ct).ConfigureAwait(false);
            output.AddRange(Items(page, SpotifyMapping.Album));
        }
        return Unique(output, a => a.ProviderID);
    }

    public Task<PlaylistDetail> PlaylistAsync(string id, CancellationToken ct = default) => PlaylistAsync(id, ct, fresh: false);

    public Task<PlaylistDetail> UncachedPlaylistAsync(string id, CancellationToken ct = default) => PlaylistAsync(id, ct, fresh: true);

    private async Task<PlaylistDetail> PlaylistAsync(string id, CancellationToken ct, bool fresh)
    {
        _ = fresh; // No response cache here: every read is fresh.
        var me = Api.UserId ?? (await Attempt(() => MeAsync(ct)).ConfigureAwait(false))?.Id;
        var raw = await Api.GetAsync("playlists/" + id, Q(("market", "from_token"), ("additional_types", "track")), ct).ConfigureAwait(false);
        var model = SpotifyMapping.Playlist(raw, me) ?? throw ProviderException.Decoding("playlist");
        if ((raw.Prop("items") ?? raw.Prop("tracks")) is not { } contents || contents.Prop("items") is null)
        {
            // Development-mode apps only see the items of playlists the listener owns or collaborates on.
            var extra = new Dictionary<string, string>(model.Extra) { ["itemsUnavailable"] = "true" };
            return new PlaylistDetail(model with { Extra = extra }, []);
        }
        if (model.TrackCount is null) model = model with { TrackCount = contents.Int("total") };
        var (tracks, positions, count, unlisted) = Entries(contents);
        return new PlaylistDetail(model, tracks) { Continuation = contents.Str("next"), Positions = positions, EntryCount = count, UnlistedEntries = unlisted };
    }

    public async Task<Page<Track>> PlaylistTracksAsync(string continuation, CancellationToken ct = default)
    {
        var page = await Api.GetAsync(continuation, ct: ct).ConfigureAwait(false);
        var (tracks, positions, count, unlisted) = Entries(page);
        return new Page<Track>(tracks) { Continuation = page.Str("next"), Positions = positions, EntryCount = count, UnlistedEntries = unlisted };
    }

    /// <summary>A page of playlist entries: the tracks, each one's place in the whole playlist, how many entries the page
    /// listed, and the entries left out (episodes, local files) that Spotify still identifies.</summary>
    internal static (List<Track>, List<int>, int, Dictionary<int, string>) Entries(JsonElement page)
    {
        var offset = page.Int("offset") ?? 0;
        var tracks = new List<Track>();
        var positions = new List<int>();
        var unlisted = new Dictionary<int, string>();
        var count = 0;
        if (page.Prop("items") is { ValueKind: JsonValueKind.Array } items)
            foreach (var item in items.EnumerateArray())
            {
                var index = count++;
                var content = item.Prop("item") ?? item.Prop("track");
                if (content is { } c && SpotifyMapping.Track(c) is { } track)
                {
                    tracks.Add(track);
                    positions.Add(offset + index);
                }
                else if (content?.Str("uri") is { Length: > 0 } uri) unlisted[offset + index] = uri;
            }
        return (tracks, positions, count, unlisted);
    }

    // MARK: Library

    public async Task<Page<MediaItem>> LibraryAsync(LibraryKind kind, string? continuation, CancellationToken ct = default)
    {
        var me = Api.UserId;
        switch (kind)
        {
            case LibraryKind.LikedSongs or LibraryKind.Songs:
            {
                var page = await FetchAsync("me/tracks", Q(("limit", "50"), ("market", "from_token")), continuation, ct).ConfigureAwait(false);
                return new Page<MediaItem>(Items(page, i => i.Prop("track") is { } t ? SpotifyMapping.Track(t) : null).Select(MediaItem.Of).ToList()) { Continuation = page.Str("next") };
            }
            case LibraryKind.Albums:
            {
                var page = await SavedAlbumsAsync(50, continuation, ct).ConfigureAwait(false);
                return new Page<MediaItem>(page.Items.Select(MediaItem.Of).ToList()) { Continuation = page.Continuation };
            }
            case LibraryKind.Artists:
            {
                var r = await FetchAsync("me/following", Q(("type", "artist"), ("limit", "50")), continuation, ct).ConfigureAwait(false);
                var artists = r.Prop("artists");
                return new Page<MediaItem>(Items(artists, SpotifyMapping.Artist).Select(MediaItem.Of).ToList()) { Continuation = artists?.Str("next") };
            }
            case LibraryKind.Playlists:
            {
                var page = await MyPlaylistsAsync(50, continuation, me, ct).ConfigureAwait(false);
                return new Page<MediaItem>(page.Items.Select(MediaItem.Of).ToList()) { Continuation = page.Continuation };
            }
            default:
            {
                var page = await FetchAsync("me/player/recently-played", Q(("limit", "50")), continuation, ct).ConfigureAwait(false);
                return new Page<MediaItem>(Items(page, i => i.Prop("track") is { } t ? SpotifyMapping.Track(t) : null).Select(MediaItem.Of).ToList()) { Continuation = page.Str("next") };
            }
        }
    }

    private async Task<List<bool>> ContainsAsync(IReadOnlyList<string> uris, CancellationToken ct)
    {
        var output = new List<bool>();
        foreach (var chunk in uris.Chunk(40))
        {
            var r = await Api.GetAsync("me/library/contains", Q(("uris", string.Join(',', chunk))), ct).ConfigureAwait(false);
            if (r.ValueKind == JsonValueKind.Array) output.AddRange(r.EnumerateArray().Select(b => b.ValueKind == JsonValueKind.True));
        }
        return output;
    }

    private async Task SetInLibraryAsync(IReadOnlyList<string> uris, bool saved, CancellationToken ct)
    {
        foreach (var chunk in uris.Chunk(40))
            await Api.SendAsync(saved ? HttpMethod.Put : HttpMethod.Delete, "me/library", Q(("uris", string.Join(',', chunk))), ct: ct).ConfigureAwait(false);
    }

    public Task SetLikedAsync(Track track, bool liked, CancellationToken ct = default) => SetInLibraryAsync([SpotifyMapping.Uri(track)], liked, ct);

    public Task SetLikedAsync(Track track, bool liked, PlaylistWriteAccount account, CancellationToken ct = default)
    {
        Check(account);
        return SetLikedAsync(track, liked, ct);
    }

    public async Task<bool> IsLikedAsync(Track track, CancellationToken ct = default) =>
        _status.IsSignedIn && (await ContainsAsync([SpotifyMapping.Uri(track)], ct).ConfigureAwait(false)).FirstOrDefault();

    public Task SetSavedAsync(MediaItem item, bool saved, CancellationToken ct = default) => SetInLibraryAsync([SpotifyMapping.Uri(item)], saved, ct);

    /// <summary>A write bound to the account the menu was opened for: nothing goes out when that's no longer this one.</summary>
    private void Check(PlaylistWriteAccount account)
    {
        if (!_status.IsSignedIn || account.AccountId != _status.Account?.Id) throw PlaylistEditException.AccountChanged();
    }

    public async Task<Playlist> CreatePlaylistAsync(string title, string? description, CancellationToken ct = default)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("name", title);
            w.WriteBoolean("public", false);
            if (!string.IsNullOrEmpty(description)) w.WriteString("description", description);
            w.WriteEndObject();
        }
        var body = await Api.SendAsync(HttpMethod.Post, "me/playlists", json: Encoding.UTF8.GetString(stream.ToArray()), ct: ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var playlist = SpotifyMapping.Playlist(doc.RootElement, Api.UserId) ?? throw ProviderException.Decoding("created playlist");
        return playlist with { IsEditable = true };
    }

    public Task<Playlist> CreatePlaylistAsync(string title, string? description, PlaylistWriteAccount account, CancellationToken ct = default)
    {
        Check(account);
        return CreatePlaylistAsync(title, description, ct);
    }

    /// <summary>Spotify has no delete: taking an own playlist out of the library is what its own apps do.</summary>
    public Task DeletePlaylistAsync(string playlistId, PlaylistWriteAccount account, CancellationToken ct = default)
    {
        Check(account);
        return SetInLibraryAsync([$"spotify:playlist:{playlistId}"], false, ct);
    }

    private static string UrisJson(IEnumerable<string> uris, int? position = null)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("uris");
            foreach (var u in uris) w.WriteStringValue(u);
            w.WriteEndArray();
            if (position is { } p) w.WriteNumber("position", p);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public async Task AddAsync(IReadOnlyList<Track> tracks, string playlistId, CancellationToken ct = default)
    {
        foreach (var chunk in tracks.Select(SpotifyMapping.Uri).Chunk(100))
            await Api.SendAsync(HttpMethod.Post, $"playlists/{playlistId}/items", json: UrisJson(chunk), ct: ct).ConfigureAwait(false);
    }

    public Task AddAsync(IReadOnlyList<Track> tracks, string playlistId, PlaylistWriteAccount account, CancellationToken ct = default)
    {
        Check(account);
        return AddAsync(tracks, playlistId, ct);
    }

    public async Task InsertAsync(IReadOnlyList<Track> tracks, string playlistId, int position, CancellationToken ct = default)
    {
        var offset = 0;
        foreach (var chunk in tracks.Select(SpotifyMapping.Uri).Chunk(100))
        {
            await Api.SendAsync(HttpMethod.Post, $"playlists/{playlistId}/items", json: UrisJson(chunk, position + offset), ct: ct).ConfigureAwait(false);
            offset += chunk.Length;
        }
    }

    public Task InsertAsync(IReadOnlyList<Track> tracks, string playlistId, int position, PlaylistWriteAccount account, CancellationToken ct = default)
    {
        Check(account);
        return InsertAsync(tracks, playlistId, position, ct);
    }

    /// <summary>Moves the song at <paramref name="from"/> to end up at <paramref name="to"/>, after checking it's still
    /// <paramref name="track"/> there (one item read).</summary>
    public async Task MoveAsync(Track track, string playlistId, int from, int to, CancellationToken ct = default)
    {
        if (from == to) return;
        var here = await Api.GetAsync($"playlists/{playlistId}/items",
            Q(("offset", from.ToString(CultureInfo.InvariantCulture)), ("limit", "1"), ("fields", "items(item(uri),track(uri))")), ct).ConfigureAwait(false);
        JsonElement? first = null;
        if (here.Prop("items") is { ValueKind: JsonValueKind.Array } items)
            foreach (var i in items.EnumerateArray()) { first = i; break; }
        var uri = first is { ValueKind: JsonValueKind.Object } f ? (f.Prop("item") ?? f.Prop("track"))?.Str("uri") : null;
        if (uri != SpotifyMapping.Uri(track)) throw PlaylistEditException.Changed();
        // insert_before counts in the list before the move.
        var json = $"{{\"range_start\":{from},\"range_length\":1,\"insert_before\":{(to > from ? to + 1 : to)}}}";
        await Api.SendAsync(HttpMethod.Put, $"playlists/{playlistId}/items", json: json, ct: ct).ConfigureAwait(false);
    }

    public async Task RemoveAsync(IReadOnlyList<Track> tracks, string playlistId, CancellationToken ct = default)
    {
        foreach (var chunk in tracks.Select(SpotifyMapping.Uri).Distinct().Order(StringComparer.Ordinal).Chunk(100))
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteStartArray("items");
                foreach (var u in chunk)
                {
                    w.WriteStartObject();
                    w.WriteString("uri", u);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            await Api.SendAsync(HttpMethod.Delete, $"playlists/{playlistId}/items", json: Encoding.UTF8.GetString(stream.ToArray()), ct: ct).ConfigureAwait(false);
        }
    }

    public Task RemoveAsync(IReadOnlyList<Track> tracks, string playlistId, PlaylistWriteAccount account, CancellationToken ct = default)
    {
        Check(account);
        return RemoveAsync(tracks, playlistId, ct);
    }

    // MARK: Radio

    /// <summary>Spotify gives new apps no recommendations: a radio is the seed's artists' top songs and songs of their
    /// genre, mixed (Swift: <c>RadioMixer</c>).</summary>
    public async Task<IReadOnlyList<Track>> RadioAsync(Track seed, CancellationToken ct = default) => await RadioAsync(seed, 30, ct).ConfigureAwait(false);

    private async Task<List<Track>> RadioAsync(Track seed, int limit, CancellationToken ct)
    {
        var groups = new List<Task<List<Track>?>>();
        foreach (var artist in seed.Artists.Take(2))
            groups.Add(artist.Id is { } id
                ? Attempt(() => ArtistTopTracksAsync(id, artist.Name, 20, ct))
                : Attempt(() => SearchTracksAsync($"artist:\"{artist.Name}\"", 1, ct)));
        if (seed.Artists.FirstOrDefault()?.Id is { } first) groups.Add(Attempt(() => GenreTracksAsync(first, ct)));
        var lists = (await Task.WhenAll(groups).ConfigureAwait(false)).Select(l => l ?? []).ToList();
        if (lists.Sum(l => l.Count) < limit) lists.Add(await Attempt(() => TopTracksAsync(30, ct)).ConfigureAwait(false) ?? []);
        return Mix(lists, seed, limit);
    }

    public async Task<IReadOnlyList<Track>> RadioAsync(string seedId, CancellationToken ct = default)
    {
        const int limit = 30;
        var parts = seedId.Split(':');
        var (kind, id) = parts.Length == 3 && parts[0] == "spotify" ? (parts[1], parts[2]) : parts.Length == 2 ? (parts[0], parts[1]) : ("playlist", seedId);
        switch (kind)
        {
            case "artist":
            {
                var raw = await Api.GetAsync("artists/" + id, ct: ct).ConfigureAwait(false);
                var name = raw.Str("name") ?? "";
                var top = Attempt(() => ArtistTopTracksAsync(id, name, 20, ct));
                var genre = Attempt(() => GenreTracksAsync(id, ct));
                var albums = Attempt(() => ArtistAlbumsAsync(id, "album", 5, 1, ct));
                var lists = new List<List<Track>> { await top.ConfigureAwait(false) ?? [], await genre.ConfigureAwait(false) ?? [] };
                foreach (var album in (await albums.ConfigureAwait(false) ?? []).Take(2))
                    if (await Attempt(() => AlbumAsync(album.ProviderID, ct)).ConfigureAwait(false) is { } detail) lists.Add([.. detail.Tracks]);
                var tracks = Mix(lists, null, limit);
                return tracks.Count == 0 ? throw ProviderException.NotFound() : tracks;
            }
            case "album":
            {
                var detail = await AlbumAsync(id, ct).ConfigureAwait(false);
                var first = detail.Tracks.FirstOrDefault() ?? throw ProviderException.NotFound();
                return Mix([[.. detail.Tracks], await RadioAsync(first, limit, ct).ConfigureAwait(false)], null, limit);
            }
            case "track":
            {
                var raw = await Api.GetAsync("tracks/" + id, Q(("market", "from_token")), ct).ConfigureAwait(false);
                return await RadioAsync(SpotifyMapping.Track(raw) ?? throw ProviderException.NotFound(), limit, ct).ConfigureAwait(false);
            }
            default:
            {
                var detail = await PlaylistAsync(id, ct).ConfigureAwait(false);
                var tracks = detail.Tracks.Where(t => t.IsPlayable).OrderBy(_ => Random.Shared.Next()).ToList();
                if (tracks.Count == 0) throw ProviderException.NotSupported("Radio from playlists you don't own");
                if (tracks.Count >= limit) return tracks.Take(limit).ToList();
                return Mix([tracks, await RadioAsync(tracks[0], limit - tracks.Count, ct).ConfigureAwait(false)], null, limit);
            }
        }
    }

    private async Task<List<Track>> GenreTracksAsync(string artistId, CancellationToken ct)
    {
        var artist = await Api.GetAsync("artists/" + artistId, ct: ct).ConfigureAwait(false);
        var genre = artist.Prop("genres").Lossy(g => g.GetString()).FirstOrDefault();
        return genre is null ? [] : await SearchTracksAsync($"genre:\"{genre}\"", 2, ct).ConfigureAwait(false);
    }

    /// <summary>Shuffles each group, then deals from them in turn, leaving out the seed, repeats and unplayable songs.</summary>
    internal static List<Track> Mix(IReadOnlyList<List<Track>> groups, Track? seed, int limit)
    {
        var queues = groups.Select(g => new Queue<Track>(g.OrderBy(_ => Random.Shared.Next()))).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (seed is not null) seen.Add(seed.ProviderID);
        var output = new List<Track>();
        while (output.Count < limit && queues.Any(q => q.Count > 0))
            foreach (var q in queues)
                if (q.TryDequeue(out var t) && t.IsPlayable && seen.Add(t.ProviderID) && output.Count < limit) output.Add(t);
        return output;
    }

    public async Task<Lyrics?> LyricsAsync(Track track, CancellationToken ct = default)
    {
        if (track.Artists.FirstOrDefault()?.Name is not { } artist) return null;
        return await _lrcLib.LyricsAsync(track.Title, artist, track.Album?.Title, track.Duration, ct).ConfigureAwait(false);
    }

    public async Task<Track> TrackAsync(string id, CancellationToken ct = default) =>
        SpotifyMapping.Track(await Api.GetAsync("tracks/" + id, Q(("market", "from_token")), ct).ConfigureAwait(false)) ?? throw ProviderException.NotFound();

    /// <summary>Spotify's recently played songs with when each played (Swift: <c>recentPlays</c>), for History.</summary>
    public async Task<IReadOnlyList<PlayedTrack>> RecentPlaysAsync(int limit = 50, CancellationToken ct = default)
    {
        var page = await Api.GetAsync("me/player/recently-played", Q(("limit", N(limit))), ct).ConfigureAwait(false);
        return Items(page, i => i.Prop("track") is { } t && SpotifyMapping.Track(t) is { } track && i.Str("played_at") is { } text
            && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            ? new PlayedTrack { Track = track, PlayedAt = at } : null);
    }

    // MARK: Building blocks

    private async Task<List<Track>> RecentlyPlayedAsync(int limit, CancellationToken ct) =>
        Items(await Api.GetAsync("me/player/recently-played", Q(("limit", N(limit))), ct).ConfigureAwait(false), i => i.Prop("track") is { } t ? SpotifyMapping.Track(t) : null);

    private async Task<List<Track>> TopTracksAsync(int limit, CancellationToken ct) =>
        Items(await Api.GetAsync("me/top/tracks", Q(("limit", N(limit)), ("time_range", "short_term")), ct).ConfigureAwait(false), t => SpotifyMapping.Track(t));

    private async Task<List<Artist>> TopArtistsAsync(int limit, CancellationToken ct) =>
        Items(await Api.GetAsync("me/top/artists", Q(("limit", N(limit)), ("time_range", "medium_term")), ct).ConfigureAwait(false), SpotifyMapping.Artist);

    private async Task<Page<Album>> SavedAlbumsAsync(int limit, string? next, CancellationToken ct)
    {
        var page = await FetchAsync("me/albums", Q(("limit", N(limit)), ("market", "from_token")), next, ct).ConfigureAwait(false);
        return new Page<Album>(Items(page, i => i.Prop("album") is { } a ? SpotifyMapping.Album(a) : null)) { Continuation = page.Str("next") };
    }

    private async Task<Page<Playlist>> MyPlaylistsAsync(int limit, string? next, string? me, CancellationToken ct)
    {
        var page = await FetchAsync("me/playlists", Q(("limit", N(limit))), next, ct).ConfigureAwait(false);
        return new Page<Playlist>(Items(page, p => SpotifyMapping.Playlist(p, me))) { Continuation = page.Str("next") };
    }

    private async Task<List<Album>?> NewReleasesAsync(int limit, CancellationToken ct) =>
        (await Api.OptionalAsync("browse/new-releases", "browse/new-releases", Q(("limit", N(limit))), ct).ConfigureAwait(false))?.Prop("albums") is { } albums
            ? Items(albums, SpotifyMapping.Album) : null;

    private async Task<List<Album>> NewReleasesOrSearchAsync(int pages, CancellationToken ct)
    {
        if (await NewReleasesAsync(Math.Min(50, pages * 10), ct).ConfigureAwait(false) is { Count: > 0 } albums) return albums;
        var output = new List<Album>();
        for (var page = 0; page < pages; page++)
        {
            var r = await Api.GetAsync("search", Q(("q", "tag:new"), ("type", "album"), ("limit", N(SearchPageSize)), ("offset", N(page * SearchPageSize))), ct).ConfigureAwait(false);
            var items = Items(r.Prop("albums"), SpotifyMapping.Album);
            output.AddRange(items);
            if (items.Count < SearchPageSize) break;
        }
        return Unique(output, a => a.ProviderID);
    }

    internal async Task<List<Track>> SearchTracksAsync(string q, int pages, CancellationToken ct)
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, pages).Select(page => Api.GetAsync("search", Q(("q", q), ("type", "track"),
            ("limit", N(SearchPageSize)), ("offset", N(page * SearchPageSize)), ("market", "from_token")), ct))).ConfigureAwait(false);
        return Dedupe(responses.SelectMany(r => Items(r.Prop("tracks"), t => SpotifyMapping.Track(t))));
    }
}
