using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube.Json;
using OpenMusic.Providers.YouTube.Parsing;
using OpenMusic.Providers.YouTube.Playback;

namespace OpenMusic.Providers.YouTube.InnerTube;

/// <summary>A playlist write (Swift: <c>PlaylistEdit</c>).</summary>
public abstract record PlaylistEdit
{
    public sealed record Add(string VideoId) : PlaylistEdit;
    public sealed record Remove(string VideoId, string SetVideoId) : PlaylistEdit;
    /// <summary>The entry goes in front of <paramref name="Before"/> (another entry's <c>setVideoId</c>), or to the end when null.</summary>
    public sealed record Move(string SetVideoId, string? Before) : PlaylistEdit;
}

/// <summary>YouTube Music operations (Swift: InnerTubeClient+Music.swift). Raw JSON stays here; only models leave.</summary>
public sealed partial class InnerTubeClient
{
    // MARK: Browse

    public async Task<IReadOnlyList<Shelf>> HomeAsync(CancellationToken ct = default)
    {
        var root = await BrowseAsync("FEmusic_home", cancellationToken: ct).ConfigureAwait(false);
        var shelves = PageParser.Shelves(root);
        var unreadable = YouTubePageCheck.IsUnreadable(root, shelves.Count, "home");
        var token = PageParser.SectionsContinuation(root);
        var pages = 0;
        // Signed-out home is short; signed-in home pages in more shelves on scroll. Load a few pages up front.
        while (token != null && pages < 4 && shelves.Count < 18)
        {
            root = await BrowseContinuationAsync(token, cancellationToken: ct).ConfigureAwait(false);
            var more = PageParser.Shelves(root);
            unreadable |= YouTubePageCheck.IsUnreadable(root, more.Count, "home");
            shelves.AddRange(more);
            token = PageParser.SectionsContinuation(root);
            pages++;
        }
        if (shelves.Count == 0 && unreadable) throw new YouTubeChangedException();
        return UniqueIds(shelves, "home");
    }

    public async Task<IReadOnlyList<Shelf>> ExploreAsync(CancellationToken ct = default)
    {
        var explorePage = ShelvesAsync("FEmusic_explore", Skip, ct);
        var chartsPage = ShelvesAsync("FEmusic_charts", Skip, ct);
        static bool Skip(Shelf shelf)
        {
            var t = shelf.Title.ToLowerInvariant();
            // The untitled grid at the top only links to New releases / Charts / Moods / Podcasts.
            return t.Length == 0 || t.Contains("podcast", StringComparison.Ordinal) || t.Contains("episode", StringComparison.Ordinal);
        }
        (List<Shelf> Shelves, bool Unreadable) charts;
        try { charts = await chartsPage.ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException) { charts = ([], false); }
        var (shelves, unreadable) = await explorePage.ConfigureAwait(false);
        shelves.AddRange(charts.Shelves);
        if (unreadable || charts.Unreadable)
        {
            if (shelves.Count == 0) throw new YouTubeChangedException();
            // One of the two pages still reads: shown, and said that the other is missing.
            YouTubePageCheck.Tell();
        }
        return UniqueIds(shelves, "explore");
    }

    async Task<(List<Shelf> Shelves, bool Unreadable)> ShelvesAsync(string browseId, Predicate<Shelf> skip, CancellationToken ct)
    {
        var root = await BrowseAsync(browseId, cancellationToken: ct).ConfigureAwait(false);
        var shelves = PageParser.Shelves(root).Where(s => !skip(s)).ToList();
        return (shelves, YouTubePageCheck.IsUnreadable(root, shelves.Count, browseId));
    }

    /// <summary>Throws when YouTube sent content and none of it could be read: an error, not an empty page.</summary>
    static void Check(JsonObject root, int read, string page)
    {
        if (YouTubePageCheck.IsUnreadable(root, read, page)) throw new YouTubeChangedException();
    }

    public async Task<Shelf> ShelfAsync(string moreToken, CancellationToken ct = default)
    {
        if (MoreToken.Parse(moreToken) is not { } token) throw ProviderException.NotFound();
        if (token.BrowseId.StartsWith("VL", StringComparison.Ordinal))
        {
            var detail = await PlaylistAsync(ItemParser.PlaylistIdFromBrowseId(token.BrowseId), ct: ct).ConfigureAwait(false);
            return new Shelf("more-" + moreToken, detail.Playlist.Title, ShelfStyle.TrackList,
                detail.Tracks.Select(t => (MediaItem)new MediaItem.TrackItem(t)).ToList());
        }
        var root = await BrowseAsync(token.BrowseId, token.Params, cancellationToken: ct).ConfigureAwait(false);
        var shelf = PageParser.ExpandedShelf(root, moreToken);
        Check(root, shelf.Items.Count, "see all");
        return shelf;
    }

    internal static List<Shelf> UniqueIds(IReadOnlyList<Shelf> shelves, string prefix) =>
        shelves.Select((shelf, i) => shelf with { Id = $"{prefix}-{i}-{shelf.Title}" }).ToList();

    // MARK: Search

    public static string? SearchParams(SearchScope scope) => scope switch
    {
        SearchScope.Songs => "EgWKAQIIAWoMEA4QChADEAQQCRAF",
        SearchScope.Albums => "EgWKAQIYAWoMEA4QChADEAQQCRAF",
        SearchScope.Artists => "EgWKAQIgAWoMEA4QChADEAQQCRAF",
        SearchScope.Playlists => "Eg-KAQwIABAAGAAgACgBMABqChAEEAMQCRAFEAo%3D",
        _ => null,
    };

    public async Task<SearchResults> SearchAsync(string query, SearchScope scope, CancellationToken ct = default)
    {
        var body = new JsonObject { ["query"] = query };
        if (SearchParams(scope) is { } p) body["params"] = p;
        var root = await PostAsync("search", body, cacheable: true, cancellationToken: ct).ConfigureAwait(false);
        var results = PageParser.Search(root, scope);
        Check(root, results.IsEmpty ? 0 : 1, "search");
        return results;
    }

    public async Task<SearchSuggestions> SuggestionsAsync(string query, CancellationToken ct = default)
    {
        var root = await PostAsync("music/get_search_suggestions", new JsonObject { ["input"] = query }, cacheable: true, cancellationToken: ct).ConfigureAwait(false);
        return new SearchSuggestions(PageParser.Suggestions(root), PageParser.SuggestionItems(root));
    }

    /// <summary>The song as the watch queue describes it, whose byline links the artist and the album.</summary>
    public async Task<Track?> LinkedTrackAsync(string videoId, CancellationToken ct = default)
    {
        var root = await PostAsync("next", new JsonObject { ["videoId"] = videoId, ["isAudioOnly"] = true }, authenticated: false, cacheable: true, cancellationToken: ct).ConfigureAwait(false);
        return PageParser.ParseWatchNext(root).Tracks.FirstOrDefault(t => t.ProviderID == videoId);
    }

    // MARK: Entities

    public async Task<AlbumDetail> AlbumAsync(string id, CancellationToken ct = default) =>
        PageParser.Album(await BrowseAsync(id, cancellationToken: ct).ConfigureAwait(false), id);

    public async Task<ArtistDetail> ArtistAsync(string id, CancellationToken ct = default)
    {
        var browseId = ItemParser.NormalizeArtistId(id);
        return PageParser.Artist(await BrowseAsync(browseId, cancellationToken: ct).ConfigureAwait(false), browseId);
    }

    /// <param name="uncached">Never read from or written to the response cache (the reads a playlist edit compares).</param>
    public async Task<PlaylistDetail> PlaylistAsync(string id, bool uncached = false, CancellationToken ct = default)
    {
        if (id.StartsWith("category:", StringComparison.Ordinal)) return await CategoryPlaylistAsync(id["category:".Length..], ct).ConfigureAwait(false);
        var playlistId = ItemParser.PlaylistIdFromBrowseId(id);
        var cacheable = !uncached && !IsSignedIn;
        if (!playlistId.StartsWith("RD", StringComparison.Ordinal))
        {
            return PlaylistPage(await BrowseAsync("VL" + playlistId, cacheable: cacheable, cancellationToken: ct).ConfigureAwait(false), playlistId);
        }
        // Generated mixes (RDTMAK…, RDCLAK…) sometimes come back empty for a given visitor id; retry once without it,
        // then fall back to reading the mix as a watch queue.
        bool[] attempts = [true, false, false];
        for (var attempt = 0; attempt < attempts.Length; attempt++)
        {
            if (attempt == 2) await Task.Delay(400, ct).ConfigureAwait(false);
            try
            {
                var detail = PageParser.Playlist(await BrowseAsync("VL" + playlistId, cacheable: cacheable, sendVisitor: attempts[attempt], cancellationToken: ct).ConfigureAwait(false), playlistId);
                if (detail.Tracks.Count > 0) return detail;
            }
            catch (Exception e) when (e is ProviderException)
            {
            }
            if (IsSignedIn) break; // signed-in mixes are personal; the visitor id isn't the problem
        }
        var queue = await WatchQueueAsync(null, playlistId, null, ct).ConfigureAwait(false);
        if (queue.Count == 0) queue = await WatchQueueAsync(null, playlistId, "wAEB", ct).ConfigureAwait(false);
        // YouTube occasionally generates nothing for a mix; report it so the UI can offer a retry.
        if (queue.Count == 0) throw ProviderException.Network("YouTube Music returned an empty mix. Try again.");
        var playlist = new Playlist
        {
            ProviderID = playlistId, Provider = ProviderId.YouTubeMusic, Title = "Mix", Owner = "YouTube Music", Artwork = queue[0].Artwork, TrackCount = queue.Count,
        };
        return new PlaylistDetail(playlist, queue);
    }

    /// <summary>Moods &amp; genres: the category's first playlist; the full list is available via <see cref="ShelfAsync"/>.</summary>
    async Task<PlaylistDetail> CategoryPlaylistAsync(string token, CancellationToken ct)
    {
        var shelf = await ShelfAsync(token, ct).ConfigureAwait(false);
        var first = shelf.Items.OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist).FirstOrDefault(p => !p.Extra.ContainsKey("category"))
            ?? throw ProviderException.NotFound();
        return await PlaylistAsync(first.ProviderID, ct: ct).ConfigureAwait(false);
    }

    /// <summary>A playlist's first page, checked: songs Songless can't read are an error, and the pages after it are
    /// counted.</summary>
    PlaylistDetail PlaylistPage(JsonObject root, string playlistId)
    {
        var detail = PageParser.Playlist(root, playlistId);
        // The header's own number; without one ("No songs") there is nothing to compare with.
        var total = PageParser.TrackCount(detail.Playlist.Extra.GetValueOrDefault("stats"));
        if (total > 0 || detail.Tracks.Count > 0) Check(root, detail.Tracks.Count, "playlist");
        if (total is { } count) NotePlaylistPage(root, 1, detail.Tracks.Count, 0, count, detail.Continuation);
        return detail;
    }

    /// <summary>For the next page of a playlist, by its continuation token: which page it is, how many songs came before it
    /// and how many the playlist counts. The newest 50. Under itself.</summary>
    readonly Dictionary<string, (int Page, int Loaded, int Total)> _playlistProgress = new(StringComparer.Ordinal);
    readonly Queue<string> _playlistProgressOrder = new();

    /// <summary>A page of a playlist was read: remembers the count for the next one, or checks it at the end.</summary>
    void NotePlaylistPage(JsonObject root, int page, int songs, int loaded, int total, string? next)
    {
        if (next == null)
        {
            YouTubePageCheck.NoteEnd(page, songs, loaded + songs, total, root);
            return;
        }
        lock (_playlistProgress)
        {
            if (!_playlistProgress.ContainsKey(next)) _playlistProgressOrder.Enqueue(next);
            _playlistProgress[next] = (page + 1, loaded + songs, total);
            while (_playlistProgressOrder.Count > 50) _playlistProgress.Remove(_playlistProgressOrder.Dequeue());
        }
    }

    void NotePlaylistPageAfter(string continuation, JsonObject root, int songs, string? next)
    {
        (int Page, int Loaded, int Total) before;
        lock (_playlistProgress)
        {
            if (!_playlistProgress.TryGetValue(continuation, out before)) return;
        }
        NotePlaylistPage(root, before.Page, songs, before.Loaded, before.Total, next);
    }

    public async Task<Page<Track>> PlaylistTracksAsync(string continuation, bool uncached = false, CancellationToken ct = default)
    {
        var root = await BrowseContinuationAsync(continuation, cacheable: !uncached && !IsSignedIn, cancellationToken: ct).ConfigureAwait(false);
        var (items, next) = PageParser.ContinuationItems(root);
        Check(root, items.Count, "playlist, next page");
        var tracks = items.OfType<MediaItem.TrackItem>().Select(t => t.Track).ToList();
        NotePlaylistPageAfter(continuation, root, tracks.Count, next);
        return new Page<Track>(tracks) { Continuation = next };
    }

    // MARK: Library

    public static string LibraryBrowseId(LibraryKind kind) => kind switch
    {
        LibraryKind.LikedSongs => "VLLM",
        LibraryKind.Songs => "FEmusic_liked_videos",
        LibraryKind.Albums => "FEmusic_liked_albums",
        LibraryKind.Artists => "FEmusic_library_corpus_track_artists",
        LibraryKind.Playlists => "FEmusic_liked_playlists",
        LibraryKind.RecentlyPlayed => "FEmusic_history",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public async Task<Page<MediaItem>> LibraryAsync(LibraryKind kind, string? continuation, CancellationToken ct = default)
    {
        if (!IsSignedIn) throw ProviderException.NotSignedIn();
        if (continuation != null)
        {
            var croot = await BrowseContinuationAsync(continuation, cacheable: false, cancellationToken: ct).ConfigureAwait(false);
            var (items, next) = PageParser.ContinuationItems(croot);
            Check(croot, items.Count, "library, next page");
            if (kind == LibraryKind.LikedSongs) NotePlaylistPageAfter(continuation, croot, items.Count, next);
            return new Page<MediaItem>(items) { Continuation = next };
        }
        var root = await BrowseAsync(LibraryBrowseId(kind), cacheable: false, cancellationToken: ct).ConfigureAwait(false);
        if (kind == LibraryKind.LikedSongs)
        {
            var detail = PlaylistPage(root, "LM");
            return new Page<MediaItem>(detail.Tracks.Select(t => (MediaItem)new MediaItem.TrackItem(t)).ToList()) { Continuation = detail.Continuation };
        }
        var page = PageParser.LibraryPage(root);
        Check(root, page.Items.Count, $"library, {kind}");
        if (kind == LibraryKind.Playlists)
        {
            // Drop the "New playlist" tile and keep real playlists.
            page = page with { Items = page.Items.Where(i => i is MediaItem.PlaylistItem).ToList() };
        }
        return page;
    }

    // MARK: Mutations (signed in)

    async Task<JsonObject> MutateAsync(string endpoint, JsonObject body, WriteBinding? binding, CancellationToken ct)
    {
        if (!IsSignedIn) throw ProviderException.NotSignedIn();
        var result = await PostAsync(endpoint, body, binding: binding, idempotent: false, cancellationToken: ct).ConfigureAwait(false);
        ClearCache();
        return result;
    }

    /// <param name="binding">Sent only with the credentials it names (<see cref="CheckWriteBinding"/>); null: whatever is current.</param>
    public async Task RateVideoAsync(string videoId, bool like, WriteBinding? binding = null, CancellationToken ct = default) =>
        await MutateAsync(like ? "like/like" : "like/removelike", new JsonObject { ["target"] = new JsonObject { ["videoId"] = videoId } }, binding, ct).ConfigureAwait(false);

    public async Task RatePlaylistAsync(string playlistId, bool like, WriteBinding? binding = null, CancellationToken ct = default) =>
        await MutateAsync(like ? "like/like" : "like/removelike", new JsonObject { ["target"] = new JsonObject { ["playlistId"] = playlistId } }, binding, ct).ConfigureAwait(false);

    public async Task SubscribeAsync(string channelId, bool subscribe, WriteBinding? binding = null, CancellationToken ct = default) =>
        await MutateAsync(subscribe ? "subscription/subscribe" : "subscription/unsubscribe", new JsonObject { ["channelIds"] = new JsonArray(channelId) }, binding, ct).ConfigureAwait(false);

    public async Task<bool> IsLikedAsync(string videoId, CancellationToken ct = default)
    {
        if (!IsSignedIn) throw ProviderException.NotSignedIn();
        // The lyrics ask the same of YouTube when the song starts: they take it from this answer.
        var answer = WatchAsync(PostAsync("next", new JsonObject { ["videoId"] = videoId, ["isAudioOnly"] = true }, cancellationToken: ct));
        if (_lyricsIds.Count > 100) _lyricsIds.Clear();
        _lyricsIds[videoId] = LyricsIdAsync(answer);
        return (await answer.ConfigureAwait(false)).LikeStatus == "LIKE";
    }

    /// <summary>Where each song's lyrics are, as the answer about its like says. The inner null: the song has none.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<(bool Known, string? Id)>> _lyricsIds = new(StringComparer.Ordinal);

    private static async Task<PageParser.WatchNext> WatchAsync(Task<JsonObject> asked) => PageParser.ParseWatchNext(await asked.ConfigureAwait(false));

    private static async Task<(bool Known, string? Id)> LyricsIdAsync(Task<PageParser.WatchNext> answer)
    {
        try { return (true, (await answer.ConfigureAwait(false)).LyricsBrowseId); }
        catch (Exception) { return default; } // Whoever asked hears about it; the lyrics ask for themselves.
    }

    public async Task<string> CreatePlaylistAsync(string title, string? description, IReadOnlyList<string>? videoIds = null, WriteBinding? binding = null, CancellationToken ct = default)
    {
        var body = new JsonObject { ["title"] = title, ["description"] = description ?? "", ["privacyStatus"] = "PRIVATE" };
        if (videoIds is { Count: > 0 }) body["videoIds"] = new JsonArray(videoIds.Select(v => (JsonNode?)v).ToArray());
        var root = await MutateAsync("playlist/create", body, binding, ct).ConfigureAwait(false);
        return root.S("playlistId") ?? throw ProviderException.Decoding("playlist/create returned no id");
    }

    public async Task DeletePlaylistAsync(string playlistId, WriteBinding? binding = null, CancellationToken ct = default) =>
        await MutateAsync("playlist/delete", new JsonObject { ["playlistId"] = ItemParser.PlaylistIdFromBrowseId(playlistId) }, binding, ct).ConfigureAwait(false);

    /// <summary><paramref name="binding"/>: sent only with the cookies of the account it was checked for.</summary>
    public async Task EditPlaylistAsync(string playlistId, IReadOnlyList<PlaylistEdit> edits, WriteBinding? binding = null, CancellationToken ct = default)
    {
        var actions = new JsonArray();
        foreach (var edit in edits)
        {
            actions.Add((JsonNode)(edit switch
            {
                PlaylistEdit.Add a => new JsonObject { ["action"] = "ACTION_ADD_VIDEO", ["addedVideoId"] = a.VideoId, ["dedupeOption"] = "DEDUPE_OPTION_SKIP" },
                PlaylistEdit.Remove r => new JsonObject { ["action"] = "ACTION_REMOVE_VIDEO", ["removedVideoId"] = r.VideoId, ["setVideoId"] = r.SetVideoId },
                PlaylistEdit.Move { Before: { } before } m => new JsonObject { ["action"] = "ACTION_MOVE_VIDEO_BEFORE", ["setVideoId"] = m.SetVideoId, ["movedSetVideoIdSuccessor"] = before },
                PlaylistEdit.Move m => new JsonObject { ["action"] = "ACTION_MOVE_VIDEO_BEFORE", ["setVideoId"] = m.SetVideoId },
                _ => throw new ArgumentException("unknown edit", nameof(edits)),
            }));
        }
        var root = await MutateAsync("browse/edit_playlist",
            new JsonObject { ["playlistId"] = ItemParser.PlaylistIdFromBrowseId(playlistId), ["actions"] = actions }, binding, ct).ConfigureAwait(false);
        if (root.S("status") is { } status && status != "STATUS_SUCCEEDED") throw ProviderException.Server(200, status);
    }

    // MARK: Watch next: radio, lyrics

    public async Task<List<Track>> WatchQueueAsync(string? videoId, string? playlistId, string? @params, CancellationToken ct = default)
    {
        var body = new JsonObject { ["isAudioOnly"] = true, ["enablePersistentPlaylistPanel"] = true, ["tunerSettingValue"] = "AUTOMIX_SETTING_NORMAL" };
        if (videoId != null) body["videoId"] = videoId;
        if (playlistId != null) body["playlistId"] = playlistId;
        if (@params != null) body["params"] = @params;
        var root = await PostAsync("next", body, cacheable: true, cancellationToken: ct).ConfigureAwait(false);
        return PageParser.ParseWatchNext(root).Tracks;
    }

    /// <summary>"Up next" for a song: its radio (<c>RDAMVM&lt;videoId&gt;</c>), without the seed itself.</summary>
    public async Task<IReadOnlyList<Track>> RadioForVideoAsync(string videoId, CancellationToken ct = default)
    {
        var tracks = await WatchQueueAsync(videoId, "RDAMVM" + videoId, "wAEB", ct).ConfigureAwait(false);
        return tracks.Where(t => t.ProviderID != videoId).ToList();
    }

    /// <summary>Radio from an artist (<c>UC…</c> or its <c>RDEM…</c> seed) or a playlist id.</summary>
    public async Task<IReadOnlyList<Track>> RadioForSeedAsync(string seedId, CancellationToken ct = default)
    {
        var playlistId = seedId;
        if (seedId.StartsWith("UC", StringComparison.Ordinal) || seedId.StartsWith("MPLA", StringComparison.Ordinal))
        {
            playlistId = (await ArtistAsync(seedId, ct).ConfigureAwait(false)).RadioSeed ?? throw ProviderException.NotFound();
        }
        else if (seedId.StartsWith("VL", StringComparison.Ordinal))
        {
            playlistId = "RDAMPL" + seedId[2..];
        }
        else if (!seedId.StartsWith("RD", StringComparison.Ordinal))
        {
            playlistId = "RDAMPL" + seedId;
        }
        return await WatchQueueAsync(null, playlistId, "wAEB", ct).ConfigureAwait(false);
    }

    /// <summary>YouTube's own lyrics: timed from the Android client when it has them, else the web client's plain text.</summary>
    public async Task<Lyrics?> LyricsAsync(string videoId, CancellationToken ct = default)
    {
        var (known, id) = _lyricsIds.TryGetValue(videoId, out var liked) ? await liked.WaitAsync(ct).ConfigureAwait(false) : default;
        if (!known)
        {
            var next = await PostAsync("next", new JsonObject { ["videoId"] = videoId, ["isAudioOnly"] = true }, authenticated: false, cacheable: true, cancellationToken: ct).ConfigureAwait(false);
            id = PageParser.ParseWatchNext(next).LyricsBrowseId;
        }
        if (id is not { } browseId) return null;
        // The Android app gets timed lyrics for the same browse id; the web client only gets plain text.
        try
        {
            var timed = await PostAsync("browse", new JsonObject { ["browseId"] = browseId }, InnerTubeProfile.AndroidMusic, authenticated: false, cacheable: true, cancellationToken: ct).ConfigureAwait(false);
            if (PageParser.Lyrics(timed) is { IsSynced: true } lyrics) return lyrics;
        }
        catch (ProviderException)
        {
        }
        var plain = await PostAsync("browse", new JsonObject { ["browseId"] = browseId }, authenticated: false, cacheable: true, cancellationToken: ct).ConfigureAwait(false);
        return PageParser.Lyrics(plain);
    }

    // MARK: Account

    public async Task<AccountInfo> AccountAsync(CancellationToken ct = default)
    {
        if (!IsSignedIn) throw ProviderException.NotSignedIn();
        var root = await PostAsync("account/account_menu", new JsonObject(), cancellationToken: ct).ConfigureAwait(false);
        return PageParser.Account(root) ?? throw ProviderException.NotSignedIn();
    }

    /// <summary>What YouTube says about the saved sign-in: an account, a clear sign-out, or neither
    /// (<paramref name="Unclear"/>, the reason for the log). <paramref name="Unreadable"/>: it answered, but not with an
    /// account Songless finds, so signing in again would end the same way.</summary>
    internal sealed record AccountCheck(AccountInfo? Account, bool SignedOut = false, string? Unclear = null, bool Unreadable = false);

    /// <summary>
    /// Asks for the account the saved sign-in belongs to. Unlike <see cref="AccountAsync"/> it tells a sign-out (401, or an
    /// answer that itself says nobody is signed in, asked twice) from an answer that is none (403, not readable), so one
    /// refused request never costs the sign-in. Throws when nothing answered (offline, a 5xx, a 429).
    /// </summary>
    internal async Task<AccountCheck> CheckAccountAsync(CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            JsonObject root;
            try
            {
                root = await PostAsync("account/account_menu", new JsonObject(), refusalIsSignOut: false, cancellationToken: ct).ConfigureAwait(false);
            }
            catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotSignedIn) { return new(null, SignedOut: true); }
            catch (ProviderException e) when (e is { Kind: ProviderErrorKind.Server, StatusCode: 403 }) { return new(null, Unclear: "HTTP 403"); }
            catch (Exception e) when (e is JsonException or ProviderException { Kind: ProviderErrorKind.Decoding }) { return new(null, Unclear: "no JSON object"); }
            if (PageParser.Account(root) is { } info) return new(info);
            if (!SignInAnswer.SaysSignedOut(root)) return new(null, Unclear: "no account in the answer", Unreadable: true);
            if (attempt == 0) await Task.Delay(SignedOutRetryDelay, ct).ConfigureAwait(false);
        }
        return new(null, SignedOut: true);
    }

    /// <summary>Between the two answers that say nobody is signed in. A seam for tests.</summary>
    internal TimeSpan SignedOutRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    // MARK: Diagnostics

    public async Task<string> RawRequestAsync(string endpoint, string bodyJson, CancellationToken ct = default)
    {
        JsonObject body;
        try { body = JsonNav.Parse(bodyJson) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { body = new JsonObject(); }
        var root = await PostAsync(endpoint, body, cancellationToken: ct).ConfigureAwait(false);
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    // MARK: Player

    public async Task<PlayerInfo> PlayerAsync(string videoId, InnerTubeProfile profile, CancellationToken ct = default)
    {
        var root = await PostAsync("player", new JsonObject { ["videoId"] = videoId, ["contentCheckOk"] = true, ["racyCheckOk"] = true },
            profile, authenticated: false, cancellationToken: ct).ConfigureAwait(false);
        var info = new PlayerInfo(root);
        // A long set lists its songs there: nothing more is asked for.
        TracklistStore.Note(info.Description, info.LengthSeconds, $"{ProviderId.YouTubeMusic.RawValue()}:{videoId}");
        if (info.Status == "OK")
        {
            lock (_answers)
            {
                _answers[$"{profile.ClientName}|{videoId}"] = (_time.GetUtcNow(), info);
                if (_answers.Count > 24) _answers.Remove(_answers.MinBy(a => a.Value.At).Key);
            }
        }
        return info;
    }

    readonly Dictionary<string, (DateTimeOffset At, PlayerInfo Info)> _answers = new(StringComparer.Ordinal);

    /// <summary>What the player said about the video within the last hour (its links hold about six), without asking
    /// again: the song that plays was just looked up, and its Canvas is often cut from the same video.</summary>
    internal PlayerInfo? RecentPlayer(string videoId, InnerTubeProfile profile)
    {
        lock (_answers)
            return _answers.TryGetValue($"{profile.ClientName}|{videoId}", out var known) && _time.GetUtcNow() - known.At < TimeSpan.FromHours(1) ? known.Info : null;
    }
}

public sealed partial class InnerTubeClient
{
    /// <summary>Search limited to videos (official music videos and uploads).</summary>
    public async Task<IReadOnlyList<Track>> SearchVideosAsync(string query, CancellationToken ct = default)
    {
        var body = new JsonObject { ["query"] = query, ["params"] = "EgWKAQIQAWoMEA4QChADEAQQCRAF" };
        var root = await PostAsync("search", body, cacheable: true, cancellationToken: ct).ConfigureAwait(false);
        return PageParser.Search(root, SearchScope.Songs).Tracks;
    }
}
