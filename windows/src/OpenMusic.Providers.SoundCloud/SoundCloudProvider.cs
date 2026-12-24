using System.ComponentModel;
using System.Globalization;
using System.Text;
using OpenMusic.Core;
using Auth = OpenMusic.Providers.SoundCloud.SoundCloudClient.Auth;

namespace OpenMusic.Providers.SoundCloud;

/// <summary>Where the SoundCloud sign-in is kept: the web session's token and the account it belongs to.</summary>
public interface ISoundCloudCredentialStore
{
    string? LoadToken();
    /// <summary>Saves (or with null deletes) the token; false when it couldn't.</summary>
    bool SaveToken(string? token);
    AccountInfo? LoadAccount();
    void SaveAccount(AccountInfo? account);
    string? LoadClientId();
    void SaveClientId(string clientId);
}

public sealed class SoundCloudProviderOptions
{
    public ISoundCloudCredentialStore? Store { get; init; }
    public LrcLibClient? LrcLib { get; init; }
    /// <summary>Makes the engine that plays SoundCloud tracks from the stream resolver (the app passes its shared engine).</summary>
    public Func<SoundCloudStreamResolver, IPlaybackEngine>? PlaybackEngineFactory { get; init; }
    /// <summary>Signs the sign-in web view out too (WebView2: clears its profile), so the next sign-in can pick another account.</summary>
    public Func<Task>? ClearWebSignIn { get; init; }
    public Action<string>? Log { get; init; }
    /// <summary>Where the songs SoundCloud can't play are remembered (<see cref="SoundCloudUnavailable.Memory"/>); null: in
    /// memory only.</summary>
    public string? UnavailablePath { get; init; }
    public HttpMessageHandler? Handler { get; init; }
}

/// <summary>
/// SoundCloud through api-v2 (Swift: <c>SoundCloudProvider</c>). Signed out it searches, opens playlists, albums and
/// artists (SoundCloud users), and plays. Signed in (the web session's token, from the sign-in window) it adds the
/// listener's likes, playlists and follows, and liking. <see cref="PropertyChanged"/> is raised on the
/// <see cref="SynchronizationContext"/> the provider was made on (the UI thread).
/// </summary>
public sealed class SoundCloudProvider : IMusicProvider
{
    /// <summary>How many tracks of a playlist load at once; the rest come as PlaylistTracksAsync pages.</summary>
    internal const int PageSize = 50;

    private readonly SoundCloudClient _client;
    private readonly ISoundCloudCredentialStore? _store;
    private readonly LrcLibClient _lrcLib;
    private readonly Func<Task>? _clearWebSignIn;
    private readonly Action<string>? _log;
    private readonly SynchronizationContext? _context;
    private AuthStatus _status = AuthStatus.SignedOut;
    private ProviderSession _session = new(0, SessionIdentity.SignedOut);
    /// <summary>The signed-in listener's user id: likes and playlists live under /users/{id}.</summary>
    private string? _userId;
    /// <summary>Liked track ids, read once per session for the heart and kept up to date by SetLikedAsync.</summary>
    private HashSet<string>? _likedIds;
    /// <summary>Bumped by each sign-in and sign-out, so a slow sign-in that was overtaken doesn't land afterwards.</summary>
    private int _generation;
    private bool _checkingToken;

    public SoundCloudProvider(SoundCloudProviderOptions? options = null)
    {
        options ??= new();
        _store = options.Store;
        _log = options.Log;
        _clearWebSignIn = options.ClearWebSignIn;
        _lrcLib = options.LrcLib ?? new LrcLibClient();
        _context = SynchronizationContext.Current;
        _client = new SoundCloudClient(clientId: _store?.LoadClientId(), saveClientId: id => _store?.SaveClientId(id), log: _log, handler: options.Handler);
        var loops = new LoopCheck(options.Handler, _log);
        SCMap.Listed = loops.Later;
        StreamResolver = new SoundCloudStreamResolver(_client, loops, _log, new SoundCloudUnavailable.Memory(options.UnavailablePath));
        PlaybackEngine = options.PlaybackEngineFactory?.Invoke(StreamResolver) ?? new NoPlaybackEngine();
        _client.TokenRefused = () => Post(() => _ = TokenRefusedAsync());
    }

    public ProviderId Id => ProviderId.SoundCloud;
    public SoundCloudStreamResolver StreamResolver { get; }
    public IPlaybackEngine PlaybackEngine { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ProviderCapabilities Capabilities
    {
        get
        {
            var caps = ProviderCapabilities.Search | ProviderCapabilities.Home | ProviderCapabilities.Explore | ProviderCapabilities.Radio
                | ProviderCapabilities.Lyrics | ProviderCapabilities.Playback;
            if (_status.IsSignedIn) caps |= ProviderCapabilities.Library | ProviderCapabilities.Like | ProviderCapabilities.Follow;
            return caps;
        }
    }

    public AuthStatus AuthStatus => _status;
    public ProviderSession Session => _session;

    private void Post(Action action)
    {
        if (_context is null || SynchronizationContext.Current == _context) action();
        else _context.Post(_ => action(), null);
    }

    private void SetStatus(AuthStatus status)
    {
        var identity = status.State switch
        {
            AuthState.SignedIn => SessionIdentity.ForAccount(status.Account?.Id),
            AuthState.SigningIn => SessionIdentity.Changing,
            _ => SessionIdentity.SignedOut,
        };
        // The status itself changes at once (callers read it right after); the notification goes to the UI thread.
        _status = status;
        if (_session.Identity != identity) _session = _session.Next(identity);
        Post(() =>
        {
            PropertyChanged?.Invoke(this, new(nameof(AuthStatus)));
            PropertyChanged?.Invoke(this, new(nameof(Session)));
            PropertyChanged?.Invoke(this, new(nameof(Capabilities)));
        });
    }

    // MARK: Account

    public async Task RestoreSessionAsync(CancellationToken ct = default)
    {
        if (_store?.LoadToken() is not { Length: > 0 } token) return;
        _client.Token = token;
        var cached = _store.LoadAccount();
        if (cached is not null)
        {
            _userId = cached.Id;
            SetStatus(AuthStatus.SignedIn(cached));
        }
        try
        {
            var info = Account(await _client.MeAsync(ct).ConfigureAwait(false));
            _userId = info.Id;
            _store.SaveAccount(info);
            SetStatus(AuthStatus.SignedIn(info));
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotSignedIn)
        {
            // The session ended on SoundCloud (signed out on the web, password changed).
            _log?.Invoke("soundcloud: the saved sign-in was refused at launch; signed out");
            await ForgetSignInAsync().ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Offline at launch: keep the saved account so the library stays.
            if (cached is null) SetStatus(AuthStatus.SignedIn(new AccountInfo("SoundCloud")));
        }
    }

    /// <summary>Checks the token from the sign-in page with /me, then saves it. Throws, leaving the session as it was,
    /// when SoundCloud doesn't take it or it couldn't be saved.</summary>
    public async Task<AccountInfo> SignInAsync(string token, CancellationToken ct = default)
    {
        var generation = Interlocked.Increment(ref _generation);
        var previous = _status;
        SetStatus(AuthStatus.SigningIn);
        try
        {
            SCUser me;
            try
            {
                me = await new SoundCloudClient(token, _store?.LoadClientId(), log: _log).MeAsync(ct).ConfigureAwait(false);
            }
            catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotSignedIn)
            {
                throw new InvalidOperationException("SoundCloud didn't accept this sign-in. Sign in again.");
            }
            if (generation != Volatile.Read(ref _generation) || ct.IsCancellationRequested) throw new OperationCanceledException();
            if (_store is not null && !_store.SaveToken(token)) throw new InvalidOperationException("Windows couldn't save the sign-in.");
            _client.Token = token;
            var info = Account(me);
            _userId = info.Id;
            _likedIds = null;
            _store?.SaveAccount(info);
            SetStatus(AuthStatus.SignedIn(info));
            return info;
        }
        catch (Exception e)
        {
            if (generation == Volatile.Read(ref _generation))
                SetStatus(previous.IsSignedIn ? previous : e is OperationCanceledException ? AuthStatus.SignedOut : AuthStatus.Failed(e.Message));
            if (e is not InvalidOperationException) _log?.Invoke($"soundcloud: sign-in failed: {e.Message}");
            throw;
        }
    }

    public async Task SignOutAsync()
    {
        try { await TrySignOutAsync().ConfigureAwait(false); }
        catch (InvalidOperationException) { }
    }

    /// <summary>Deletes the saved token first: if that fails, this throws and the session stays.</summary>
    public async Task TrySignOutAsync()
    {
        if (_store is not null && !_store.SaveToken(null)) throw new InvalidOperationException("Windows couldn't delete the saved sign-in.");
        await ForgetSignInAsync().ConfigureAwait(false);
    }

    private async Task ForgetSignInAsync()
    {
        Interlocked.Increment(ref _generation);
        _store?.SaveToken(null);
        _store?.SaveAccount(null);
        _client.Token = null;
        _userId = null;
        _likedIds = null;
        SetStatus(AuthStatus.SignedOut);
        // The web view's session too, so the next sign-in can pick another account.
        if (_clearWebSignIn is not null)
        {
            try { await _clearWebSignIn().ConfigureAwait(false); }
            catch (Exception e) { _log?.Invoke($"soundcloud: clearing the sign-in web view failed: {e.Message}"); }
        }
    }

    /// <summary>A request came back refused with the token (it then went through signed out). Signs out only when /me
    /// confirms the session is over, not for one odd answer.</summary>
    private async Task TokenRefusedAsync()
    {
        if (!_status.IsSignedIn || _checkingToken) return;
        _checkingToken = true;
        try
        {
            await _client.MeAsync().ConfigureAwait(false);
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotSignedIn)
        {
            _log?.Invoke("soundcloud: SoundCloud no longer accepts the saved sign-in; signed out");
            await ForgetSignInAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Offline or odd: keep the sign-in.
        }
        finally
        {
            _checkingToken = false;
        }
    }

    internal static AccountInfo Account(SCUser me) =>
        new(me.Username ?? me.FullName ?? "SoundCloud", SCMap.Artwork(me.AvatarUrl)?.Url(300),
            me.Permalink is { } p ? $"soundcloud.com/{p}" : null, me.Id);

    private string SignedInUser() => _status.IsSignedIn && _userId is { } uid ? uid : throw ProviderException.NotSignedIn();

    // MARK: Browse

    private static async Task<T?> Try<T>(Task<T> task) where T : class
    {
        try { return await task.ConfigureAwait(false); }
        catch (ProviderException) { return null; }
    }

    private static List<MediaItem> Tracks(IEnumerable<SCLike> likes) =>
        likes.Select(l => l.Track is { } t ? SCMap.Track(t) : null).OfType<Track>().Select(MediaItem.Of).ToList();

    private static List<Track> Tracks(IEnumerable<SCTrack> tracks) => tracks.Select(SCMap.Track).OfType<Track>().ToList();

    public async Task<IReadOnlyList<Shelf>> HomeAsync(CancellationToken ct = default)
    {
        var trending = Try(_client.TrendingAsync(20, ct: ct));
        var selections = Try(_client.SelectionsAsync(ct));
        var shelves = new List<Shelf>();
        if (_status.IsSignedIn && _userId is { } uid && await Try(_client.LikesAsync($"/users/{uid}/track_likes", 20, Auth.Required, ct)).ConfigureAwait(false) is { } likes)
        {
            var items = Tracks(likes.Items);
            if (items.Count > 0) shelves.Add(new Shelf("soundcloud-likes", "Your Likes", ShelfStyle.TrackList, items) { Subtitle = "SoundCloud", MoreToken = "likes" });
        }
        var charts = await trending.ConfigureAwait(false);
        if (charts is { Count: > 0 }) shelves.Add(TrendingShelf(charts));
        // One of SoundCloud's own rows: Home already has the main service's picks.
        if ((await selections.ConfigureAwait(false) ?? []).Select(SelectionShelf).OfType<Shelf>().FirstOrDefault() is { } first) shelves.Add(first);
        if (shelves.Count == 0 && charts is null) throw ProviderException.Network("SoundCloud didn't answer.");
        return shelves;
    }

    public async Task<IReadOnlyList<Shelf>> ExploreAsync(CancellationToken ct = default)
    {
        var trending = Try(_client.TrendingAsync(30, ct: ct));
        var selections = Try(_client.SelectionsAsync(ct));
        var shelves = new List<Shelf>();
        var charts = await trending.ConfigureAwait(false);
        if (charts is { Count: > 0 }) shelves.Add(TrendingShelf(charts));
        shelves.AddRange((await selections.ConfigureAwait(false) ?? []).Select(SelectionShelf).OfType<Shelf>());
        if (shelves.Count == 0 && charts is null) throw ProviderException.Network("SoundCloud didn't answer.");
        return shelves;
    }

    public async Task<Shelf> ShelfAsync(string moreToken, CancellationToken ct = default)
    {
        switch (moreToken)
        {
            case "trending":
                return TrendingShelf(await _client.TrendingAsync(50, ct: ct).ConfigureAwait(false));
            case "likes":
                var likes = await _client.LikesAsync($"/users/{SignedInUser()}/track_likes", 100, Auth.Required, ct).ConfigureAwait(false);
                return new Shelf("soundcloud-likes", "Your Likes", ShelfStyle.TrackList, Tracks(likes.Items)) { Subtitle = "SoundCloud" };
            default:
                throw ProviderException.NotFound();
        }
    }

    private static Shelf TrendingShelf(IEnumerable<SCTrack> tracks) =>
        new("soundcloud-trending", "Trending on SoundCloud", ShelfStyle.TrackList, Tracks(tracks).Select(MediaItem.Of).ToList()) { MoreToken = "trending" };

    private static Shelf? SelectionShelf(SCSelection selection)
    {
        var items = selection.Items.Where(p => p.Kind is "playlist" or "system-playlist").Select(SCMap.Item).ToList();
        return items.Count == 0 ? null
            : new Shelf("soundcloud-" + (selection.Urn ?? selection.Title ?? "selection"), selection.Title ?? "SoundCloud", ShelfStyle.Carousel, items) { Subtitle = "SoundCloud" };
    }

    // MARK: Search

    public async Task<SearchResults> SearchAsync(string query, SearchScope scope, CancellationToken ct = default)
    {
        var q = query.Trim();
        if (q.Length == 0) return new SearchResults();
        switch (scope)
        {
            case SearchScope.Songs:
                return new SearchResults { Tracks = Tracks((await _client.SearchTracksAsync(q, 50, ct).ConfigureAwait(false)).Items) };
            case SearchScope.Artists:
                return new SearchResults { Artists = (await _client.SearchUsersAsync(q, 30, ct).ConfigureAwait(false)).Items.Select(SCMap.Artist).ToList() };
            case SearchScope.Playlists:
                return new SearchResults { Playlists = (await _client.SearchPlaylistsAsync(q, false, 30, ct).ConfigureAwait(false)).Items.Select(SCMap.Playlist).ToList() };
            case SearchScope.Albums:
                return new SearchResults { Albums = (await _client.SearchPlaylistsAsync(q, true, 30, ct).ConfigureAwait(false)).Items.Select(SCMap.Album).ToList() };
        }
        var tracksTask = _client.SearchTracksAsync(q, 20, ct);
        var users = Try(_client.SearchUsersAsync(q, 6, ct));
        var playlists = Try(_client.SearchPlaylistsAsync(q, false, 10, ct));
        var albums = Try(_client.SearchPlaylistsAsync(q, true, 8, ct));
        // Each part on its own: one failing list doesn't cost the others.
        var t = await Try(tracksTask).ConfigureAwait(false);
        var u = await users.ConfigureAwait(false);
        var p = await playlists.ConfigureAwait(false);
        var a = await albums.ConfigureAwait(false);
        // All four failed: report why the songs did.
        if (t is null && u is null && p is null && a is null) await tracksTask.ConfigureAwait(false);
        var artists = (u?.Items ?? []).Select(SCMap.Artist).ToList();
        return new SearchResults
        {
            Tracks = Tracks(t?.Items ?? []),
            Albums = (a?.Items ?? []).Select(SCMap.Album).ToList(),
            Artists = artists,
            Playlists = (p?.Items ?? []).Select(SCMap.Playlist).ToList(),
            // The top result only when an artist is exactly what was typed.
            Top = artists.FirstOrDefault() is { } first && Fold(first.Name) == Fold(q) ? MediaItem.Of(first) : null,
        };
    }

    private static string Fold(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && !char.IsWhiteSpace(c)) b.Append(char.ToLowerInvariant(c));
        return b.ToString();
    }

    public async Task<IReadOnlyList<string>> SearchSuggestionsAsync(string query, CancellationToken ct = default)
    {
        var q = query.Trim();
        return q.Length == 0 ? [] : await _client.SuggestionsAsync(q, ct).ConfigureAwait(false);
    }

    // MARK: Entities

    public async Task<Track> TrackAsync(string id, CancellationToken ct = default) =>
        SCMap.Track(await _client.TrackAsync(id, ct).ConfigureAwait(false)) ?? throw ProviderException.NotFound();

    /// <summary>What a soundcloud.com link points at: a song, a playlist or album, or an artist.</summary>
    public Task<MediaItem> ResolveLinkAsync(Uri link, CancellationToken ct = default) => _client.ResolveAsync(link, ct);

    public async Task<AlbumDetail> AlbumAsync(string id, CancellationToken ct = default)
    {
        var set = await _client.PlaylistAsync(id, ct).ConfigureAwait(false);
        var tracks = await ResolveAsync(set.Tracks ?? [], ct).ConfigureAwait(false);
        var minutes = (int)Math.Round(tracks.Sum(t => t.Duration ?? 0) / 60);
        var footnote = OpenMusic.Core.Support.AlbumFootnote.Songs(tracks.Count);
        if (minutes > 0) footnote += ", " + OpenMusic.Core.Support.AlbumFootnote.Minutes(minutes);
        if (SCMap.Year(set.ReleaseDate ?? set.DisplayDate) is { } year) footnote += $" · {year}";
        return new AlbumDetail(SCMap.Album(set), tracks, set.Description is { Length: > 0 } d ? d : null, footnote);
    }

    /// <summary>Albums and single uploads: on SoundCloud most songs come out alone. Two requests.</summary>
    public async Task<IReadOnlyList<OpenMusic.Core.Suggestions.ArtistRelease>> NewReleasesAsync(string artistId, CancellationToken ct = default)
    {
        var sets = Try(_client.UserPlaylistsAsync($"/users/{artistId}/albums", 10, ct));
        var songs = await _client.UserTracksAsync($"/users/{artistId}/tracks", 20, ct).ConfigureAwait(false);
        var albums = ((await sets.ConfigureAwait(false))?.Items ?? [])
            .Select(s => new OpenMusic.Core.Suggestions.ArtistRelease(MediaItem.Of(SCMap.Album(s)), s.ReleaseDate ?? s.DisplayDate));
        return albums.Concat(songs.Items.Where(s => !s.IsStub).SelectMany(s => Tracks([s])
            .Select(t => new OpenMusic.Core.Suggestions.ArtistRelease(MediaItem.Of(t), s.ReleaseDate ?? s.DisplayDate)))).ToList();
    }

    public async Task<ArtistDetail> ArtistAsync(string id, CancellationToken ct = default)
    {
        var user = _client.UserAsync(id, ct);
        var top = Try(_client.UserTracksAsync($"/users/{id}/toptracks", 20, ct));
        var latest = Try(_client.UserTracksAsync($"/users/{id}/tracks", 20, ct));
        var sets = Try(_client.UserPlaylistsAsync($"/users/{id}/albums", 30, ct));
        var playlists = Try(_client.UserPlaylistsAsync($"/users/{id}/playlists_without_albums", 20, ct));
        var related = Try(_client.UsersAsync($"/users/{id}/relatedartists", 12, ct: ct));
        var u = await user.ConfigureAwait(false);
        // Top tracks when SoundCloud ranks them; else the latest uploads (smaller artists have no ranking).
        var tracks = Tracks((await top.ConfigureAwait(false))?.Items ?? []);
        if (tracks.Count == 0) tracks = Tracks((await latest.ConfigureAwait(false))?.Items ?? []);
        var albums = ((await sets.ConfigureAwait(false))?.Items ?? []).Select(SCMap.Album).ToList();
        return new ArtistDetail(SCMap.Artist(u))
        {
            TopTracks = tracks,
            Albums = albums.Where(a => a.Kind is AlbumKind.Album or AlbumKind.Compilation).ToList(),
            Singles = albums.Where(a => a.Kind is AlbumKind.Single or AlbumKind.Ep).ToList(),
            Playlists = ((await playlists.ConfigureAwait(false))?.Items ?? []).Select(SCMap.Playlist).ToList(),
            Related = ((await related.ConfigureAwait(false))?.Items ?? []).Select(SCMap.Artist).ToList(),
            Bio = u.Description is { Length: > 0 } bio ? bio : null,
            RadioSeed = "user:" + id,
        };
    }

    /// <summary>The first PageSize tracks; the rest by id in the continuation (<c>ids:1,2,3</c>), fetched a page at a time.</summary>
    public async Task<PlaylistDetail> PlaylistAsync(string id, CancellationToken ct = default)
    {
        var set = await _client.PlaylistAsync(id, ct).ConfigureAwait(false);
        var entries = set.Tracks ?? [];
        var first = await ResolveAsync(entries.Take(PageSize).ToList(), ct).ConfigureAwait(false);
        var playlist = SCMap.Playlist(set);
        if (playlist.Artwork is null && first.FirstOrDefault(t => t.Artwork is not null) is { } withArt) playlist = playlist with { Artwork = withArt.Artwork };
        return new PlaylistDetail(playlist, first) { Continuation = Continuation(entries.Skip(PageSize).Select(e => e.Id).ToList()) };
    }

    public async Task<Page<Track>> PlaylistTracksAsync(string continuation, CancellationToken ct = default)
    {
        if (!continuation.StartsWith("ids:", StringComparison.Ordinal)) throw ProviderException.NotFound();
        var ids = continuation[4..].Split(',', StringSplitOptions.RemoveEmptyEntries);
        var page = Tracks(await _client.TracksAsync(ids.Take(PageSize).ToList(), ct).ConfigureAwait(false));
        return new Page<Track>(page) { Continuation = Continuation(ids.Skip(PageSize).ToList()) };
    }

    private static string? Continuation(IReadOnlyList<string> ids) => ids.Count == 0 ? null : "ids:" + string.Join(',', ids);

    /// <summary>A set's entries as tracks, in order: the full ones as they are, the stubs (<c>{id}</c> only) fetched.</summary>
    private async Task<List<Track>> ResolveAsync(IReadOnlyList<SCTrack> entries, CancellationToken ct)
    {
        var stubs = entries.Where(e => e.IsStub).Select(e => e.Id).ToList();
        var fetched = stubs.Count == 0 ? new Dictionary<string, SCTrack>()
            : (await _client.TracksAsync(stubs, ct).ConfigureAwait(false)).DistinctBy(t => t.Id).ToDictionary(t => t.Id, StringComparer.Ordinal);
        return Tracks(entries.Select(e => e.IsStub ? fetched.GetValueOrDefault(e.Id) : e).OfType<SCTrack>());
    }

    // MARK: Library

    public async Task<Page<MediaItem>> LibraryAsync(LibraryKind kind, string? continuation, CancellationToken ct = default)
    {
        var uid = SignedInUser();
        switch (kind)
        {
            case LibraryKind.LikedSongs:
            {
                var page = await _client.LikesAsync(continuation ?? $"/users/{uid}/track_likes", 50, Auth.Required, ct).ConfigureAwait(false);
                return new Page<MediaItem>(Tracks(page.Items)) { Continuation = page.NextHref };
            }
            case LibraryKind.Playlists:
            {
                // The listener's own playlists (first page only, up to 200), then the ones they liked, page by page.
                var items = new List<MediaItem>();
                if (continuation is null)
                    items.AddRange((await _client.UserPlaylistsAsync($"/users/{uid}/playlists_without_albums", 200, ct).ConfigureAwait(false)).Items.Select(p => MediaItem.Of(SCMap.Playlist(p))));
                var liked = await _client.LikesAsync(continuation ?? $"/users/{uid}/playlist_likes", 50, Auth.Required, ct).ConfigureAwait(false);
                items.AddRange(liked.Items.Select(l => l.Playlist).OfType<SCPlaylist>().Where(p => !SCMap.IsAlbum(p)).Select(p => MediaItem.Of(SCMap.Playlist(p))));
                return new Page<MediaItem>(items) { Continuation = liked.NextHref };
            }
            case LibraryKind.Albums:
            {
                var liked = await _client.LikesAsync(continuation ?? $"/users/{uid}/playlist_likes", 50, Auth.Required, ct).ConfigureAwait(false);
                return new Page<MediaItem>(liked.Items.Select(l => l.Playlist).OfType<SCPlaylist>().Where(SCMap.IsAlbum).Select(p => MediaItem.Of(SCMap.Album(p))).ToList())
                { Continuation = liked.NextHref };
            }
            case LibraryKind.Artists:
            {
                var page = await _client.UsersAsync(continuation ?? $"/users/{uid}/followings", 50, Auth.Required, ct).ConfigureAwait(false);
                return new Page<MediaItem>(page.Items.Select(u => MediaItem.Of(SCMap.Artist(u))).ToList()) { Continuation = page.NextHref };
            }
            case LibraryKind.RecentlyPlayed:
            {
                // Best effort: History on this PC covers it when SoundCloud's own isn't readable.
                if (continuation is not null || await Try(_client.LikesAsync("/me/play-history/tracks", 25, Auth.Required, ct)).ConfigureAwait(false) is not { } page)
                    return new Page<MediaItem>([]);
                return new Page<MediaItem>(Tracks(page.Items));
            }
            default:
                // SoundCloud has no library of saved songs apart from likes (Liked Songs).
                return new Page<MediaItem>([]);
        }
    }

    public async Task SetLikedAsync(Track track, bool liked, CancellationToken ct = default)
    {
        var uid = SignedInUser();
        await _client.WriteAsync(liked ? "PUT" : "DELETE", $"/users/{uid}/track_likes/{track.ProviderID}", ct).ConfigureAwait(false);
        if (liked) _likedIds?.Add(track.ProviderID);
        else _likedIds?.Remove(track.ProviderID);
    }

    public async Task<bool> IsLikedAsync(Track track, CancellationToken ct = default)
    {
        if (!_status.IsSignedIn || _userId is not { } uid) return false;
        if (_likedIds is { } known) return known.Contains(track.ProviderID);
        HashSet<string> ids;
        try
        {
            ids = await _client.LikedTrackIdsAsync(ct).ConfigureAwait(false);
        }
        catch (ProviderException)
        {
            // The id list isn't readable: the latest likes are the next best thing.
            var page = await _client.LikesAsync($"/users/{uid}/track_likes", 200, Auth.Required, ct).ConfigureAwait(false);
            ids = page.Items.Select(l => l.Track?.Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
        }
        _likedIds = ids;
        return ids.Contains(track.ProviderID);
    }

    /// <summary>Songs are liked, playlists and albums liked, artists followed.</summary>
    public async Task SetSavedAsync(MediaItem item, bool saved, CancellationToken ct = default)
    {
        var uid = SignedInUser();
        switch (item)
        {
            case MediaItem.TrackItem t:
                await SetLikedAsync(t.Track, saved, ct).ConfigureAwait(false);
                break;
            case MediaItem.PlaylistItem p when !p.Playlist.ProviderID.StartsWith("soundcloud:", StringComparison.Ordinal):
                await _client.WriteAsync(saved ? "PUT" : "DELETE", $"/users/{uid}/playlist_likes/{p.Playlist.ProviderID}", ct).ConfigureAwait(false);
                break;
            case MediaItem.AlbumItem a:
                await _client.WriteAsync(saved ? "PUT" : "DELETE", $"/users/{uid}/playlist_likes/{a.Album.ProviderID}", ct).ConfigureAwait(false);
                break;
            case MediaItem.ArtistItem a:
                await _client.WriteAsync(saved ? "POST" : "DELETE", $"/me/followings/{a.Artist.ProviderID}", ct).ConfigureAwait(false);
                break;
            default:
                throw ProviderException.NotSupported("Saving SoundCloud's own mixes");
        }
    }

    public Task<Playlist> CreatePlaylistAsync(string title, string? description, CancellationToken ct = default) =>
        throw ProviderException.NotSupported("Making SoundCloud playlists");

    public Task AddAsync(IReadOnlyList<Track> tracks, string playlistId, CancellationToken ct = default) =>
        throw ProviderException.NotSupported("Editing SoundCloud playlists");

    public Task RemoveAsync(IReadOnlyList<Track> tracks, string playlistId, CancellationToken ct = default) =>
        throw ProviderException.NotSupported("Editing SoundCloud playlists");

    // MARK: Playback support

    /// <summary>SoundCloud's related tracks: what its own autoplay continues with.</summary>
    public async Task<IReadOnlyList<Track>> RadioAsync(Track seed, CancellationToken ct = default) =>
        Tracks(await _client.RelatedAsync(seed.ProviderID, 30, ct).ConfigureAwait(false)).Where(t => t.IsPlayable).ToList();

    /// <summary><c>user:{id}</c> (an artist's radio): their top tracks, then what's related to the first. A bare id is a track.</summary>
    public async Task<IReadOnlyList<Track>> RadioAsync(string seedId, CancellationToken ct = default)
    {
        if (!seedId.StartsWith("user:", StringComparison.Ordinal))
            return Tracks(await _client.RelatedAsync(seedId, 30, ct).ConfigureAwait(false)).Where(t => t.IsPlayable).ToList();
        var id = seedId[5..];
        var tracks = Tracks((await _client.UserTracksAsync($"/users/{id}/toptracks", 20, ct).ConfigureAwait(false)).Items);
        if (tracks.Count == 0) tracks = Tracks((await _client.UserTracksAsync($"/users/{id}/tracks", 20, ct).ConfigureAwait(false)).Items);
        if (tracks.FirstOrDefault() is { } first && await Try(_client.RelatedAsync(first.ProviderID, 20, ct)).ConfigureAwait(false) is { } more)
        {
            var seen = tracks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            tracks.AddRange(Tracks(more).Where(t => !seen.Contains(t.Id)));
        }
        return tracks.Where(t => t.IsPlayable).ToList();
    }

    /// <summary>SoundCloud has no lyrics; LRCLIB may, when the track names a known artist and song.</summary>
    public async Task<Lyrics?> LyricsAsync(Track track, CancellationToken ct = default)
    {
        if (track.Artists.FirstOrDefault()?.Name is not { } artist) return null;
        // Uploads often read "Artist - Song": search for the song part.
        var title = track.Title;
        var dash = title.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && title[..dash].Contains(artist, StringComparison.OrdinalIgnoreCase)) title = title[(dash + 3)..];
        return await _lrcLib.LyricsAsync(title, artist, track.Album?.Title, track.Duration, ct).ConfigureAwait(false);
    }

    /// <summary>Used only when no engine factory was given (tools, tests): plays nothing.</summary>
    private sealed class NoPlaybackEngine : IPlaybackEngine
    {
        public Action<PlaybackEvent>? OnEvent { get; set; }
        public Task LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct) => throw ProviderException.NotSupported("Playing SoundCloud here");
        public void Play() { }
        public void Pause() { }
        public void Stop() { }
        public void Seek(double seconds) { }
        public float Volume { get; set; } = 1;
        public double CurrentTime => 0;
        public double? Duration => null;
        public void PrepareNext(Track? track) { }
    }
}
