using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using Songless.Devices;

namespace Songless.Mobile.App;

public sealed partial class AppModel
{
    // MARK: What was loaded (pages open at once when they come back)

    private readonly Dictionary<string, (object Value, DateTime At)> _cache = [];

    /// <summary>Goes up whenever an account changes and the cache is emptied: an answer asked for before belongs to the old
    /// account and isn't kept (audit 2026-12-20, BUG-32).</summary>
    private int _cacheGeneration;

    public T? Cached<T>(string key) where T : class => _cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(30) ? hit.Value as T : null;

    public async Task<T> CachedAsync<T>(string key, Func<Task<T>> load, bool force = false) where T : class
    {
        if (!force && Cached<T>(key) is { } hit) return hit;
        var generation = _cacheGeneration;
        return Keep(key, await load(), generation);
    }

    /// <summary>Keeps <paramref name="value"/>, asked for at <paramref name="generation"/> (read before asking). An answer
    /// for an account that changed meanwhile is neither kept nor shown: quiet (Report leaves cancellations alone), the page
    /// reloads for the new account.</summary>
    private T Keep<T>(string key, T value, int generation) where T : class
    {
        if (!SameAccounts(generation)) throw new OperationCanceledException("The account changed during the request.");
        _cache[key] = (value, DateTime.UtcNow);
        if (_cache.Count > 80) _cache.Remove(_cache.MinBy(p => p.Value.At).Key);
        return value;
    }

    private bool SameAccounts(int generation) => generation == _cacheGeneration;

    public void Forget(string prefix)
    {
        foreach (var key in _cache.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) _cache.Remove(key);
        // Changed here: the copy on disk goes as well.
        if (prefix.StartsWith("playlist:", StringComparison.Ordinal)) KeptPages.Shared?.Forget(prefix);
    }

    /// <summary>The services' shelves one after another (the Main Service's first, or it alone), without what a service before
    /// shows (<see cref="ShelfMerge"/>); one service failing leaves the others'.</summary>
    public async Task<IReadOnlyList<(ProviderId Service, Shelf Shelf)>> ShelvesAsync(ProviderCapabilities what)
    {
        await ReadyAsync();
        var tasks = SuggestingProviders(what).Select(p => (p.Id, Task: what == ProviderCapabilities.Home ? p.HomeAsync() : p.ExploreAsync())).ToList();
        var answers = new List<(ProviderId Id, IReadOnlyList<Shelf> Shelves)>();
        Exception? first = null;
        foreach (var (id, task) in tasks)
        {
            try { answers.Add((id, await task)); }
            catch (Exception e) { first ??= e; Log.Error("shelves " + id.RawValue(), e); }
        }
        // Hundreds of names: not on the UI thread.
        var shelves = await Task.Run(() => ShelfMerge.Merge([.. answers.Select(a => a.Shelves)]));
        if (shelves.Count == 0 && first is not null) throw first;
        return [.. shelves.Select(s => (answers[s.Service].Id, s.Shelf))];
    }

    // MARK: Playing

    /// <summary>Plays a list; Now Playing stays where it is, as on the iPhone: the mini player shows it.</summary>
    public void Play(IReadOnlyList<Track> tracks, PlaybackContext? context, int? startAt = null, bool? shuffled = null)
    {
        if (tracks.Count == 0) return;
        if (startAt is { } i && !tracks[i].IsPlayable)
        {
            Show(L.F("%@ isn't available.", tracks[i].DisplayTitle), "nosign");
            return;
        }
        if (startAt is { } own && IsLost(tracks[own])) return;
        if (NeedsConnection(tracks, startAt)) return;
        Player.Play(tracks, startAt, shuffled, context);
    }

    public void Play(Mix mix, int? startAt = null, bool? shuffled = null) => Play(mix.Tracks, mix.Context, startAt, shuffled);

    /// <summary>Plays a playlist from its loaded songs and brings the later ones after them, while it is still what plays
    /// (<see cref="PlaylistPlayback"/>, as on Windows); shuffled from the start, every page loads first. A song that can't
    /// play leaves the queue as it was. When pages don't come, a note says so and Try Again brings the rest.</summary>
    public Task PlayPlaylistAsync(PlaylistDetail detail, int? startAt = null, bool? shuffled = null)
    {
        var tracks = detail.Tracks;
        if (startAt is { } i && (i < 0 || i >= tracks.Count)) startAt = null;
        if (startAt is { } at && !tracks[at].IsPlayable)
        {
            Show(L.F("%@ isn't available.", tracks[at].DisplayTitle), "nosign");
            return Task.CompletedTask;
        }
        if (tracks.Count > 0 && NeedsConnection(tracks, startAt)) return Task.CompletedTask;
        if (Provider(detail.Playlist.Provider) is not { } provider) return Task.CompletedTask;
        var context = PlaybackContext.ForPlaylist(detail.Playlist);
        var pager = new PlaylistPager(tracks, detail.Continuation, detail.Playlist.TrackCount);
        Task<Page<Track>> Fetch(string token, CancellationToken ct) => provider.KeptTracksAsync(token, ct);
        return RunAsync();

        async Task RunAsync()
        {
            try
            {
                var result = await PlaylistPlayback.PlayAsync(Player, pager, Fetch, context, tracks, startAt, shuffled);
                Partly(result);
            }
            catch (Exception e)
            {
                Report(e);
            }
        }

        // What's there plays; Try Again adds the rest to it.
        void Partly(PlaylistPlayback.Outcome result)
        {
            if (result.Result != PlaylistPlayback.Result.Partial) return;
            Log.Info($"playlist: {pager.Tracks.Count} of {pager.EntryTotal} songs loaded: {pager.Error}");
            Show(new TrackList(pager.Tracks, context, true, pager.KnownTotal).Note, "exclamationmark.triangle", L.T("Try Again"), async () =>
            {
                try { Partly(await PlaylistPlayback.ContinueAsync(Player, pager, Fetch, context, result)); }
                catch (Exception e) { Report(e); }
            });
        }
    }

    public async void PlayPlaylist(PlaylistDetail detail, int? startAt = null, bool? shuffled = null) => await PlayPlaylistAsync(detail, startAt, shuffled);

    public async void Play(MediaItem item, bool shuffled = false)
    {
        if (item is MediaItem.TrackItem t) { Play([t.Track], null); return; }
        var ticket = Player.BeginStart();
        try
        {
            // A playlist plays whole, its later pages too (iPhone: allTracks(for:), Windows: PlayPlaylistAsync).
            if (item is MediaItem.PlaylistItem { Playlist: var playlist })
            {
                var provider = Provider(item.Provider) ?? throw ProviderException.NotFound();
                var detail = await CachedAsync("playlist:" + playlist.Id, () => provider.KeptPlaylistAsync(playlist.ProviderID));
                if (!Player.IsLatestStart(ticket)) return;
                await PlayPlaylistAsync(detail, shuffled: shuffled ? true : null);
                return;
            }
            var (tracks, context) = await TracksAsync(item);
            if (!Player.IsLatestStart(ticket)) return;
            Play(tracks, context, shuffled: shuffled ? true : null);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    /// <summary>The songs a card stands for, as far as one request brings them.</summary>
    public async Task<(IReadOnlyList<Track> Tracks, PlaybackContext? Context)> TracksAsync(MediaItem item)
    {
        if (item is MediaItem.TrackItem { Track: var one }) return ([one], null);
        if (item.Provider == ProviderId.Local) return OwnTracks(item);
        var provider = Provider(item.Provider) ?? throw ProviderException.NotFound();
        switch (item)
        {
            case MediaItem.AlbumItem a:
                var album = await CachedAsync("album:" + a.Album.Id, () => provider.KeptAlbumAsync(a.Album.ProviderID));
                return (album.Tracks, PlaybackContext.ForAlbum(album.Album));
            case MediaItem.PlaylistItem p:
                var playlist = await CachedAsync("playlist:" + p.Playlist.Id, () => provider.KeptPlaylistAsync(p.Playlist.ProviderID));
                return (playlist.Tracks, PlaybackContext.ForPlaylist(playlist.Playlist));
            case MediaItem.ArtistItem a:
                var artist = await CachedAsync("artist:" + a.Artist.Id, () => provider.ArtistAsync(a.Artist.ProviderID));
                return (artist.TopTracks, PlaybackContext.ForArtist(artist.Artist));
            default: throw ProviderException.NotFound();
        }
    }

    public async void PlayNext(MediaItem item) => await QueueAsync(item, tracks => Player.PlayNext(tracks), "Playing Next", "text.line.first.and.arrowtriangle.forward");
    public async void AddToQueue(MediaItem item) => await QueueAsync(item, tracks => Player.AddToQueue(tracks), "Added to Queue", "text.append");

    private async Task QueueAsync(MediaItem item, Func<IReadOnlyList<Track>, IReadOnlyList<Guid>> add, string said, string symbol)
    {
        try
        {
            // A playlist with all its pages; a part only when the listener takes it.
            IReadOnlyList<Track> tracks;
            if (item is MediaItem.PlaylistItem)
            {
                if (await AllTracksAsync(item) is not { } list || !await ConfirmedAsync(list)) return;
                tracks = list.Tracks;
            }
            else (tracks, _) = await TracksAsync(item);
            if (tracks.Count == 0) return;
            var added = add(tracks);
            Show(L.T(said), symbol, () => Player.Unqueue(added));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    public async void StartRadio(Track seed)
    {
        try { await Player.PlayRadioAsync(seed); } catch (Exception e) { Report(e); }
    }

    public async void StartRadio(string seedId, ProviderId provider, string title)
    {
        try { await Player.PlayRadioAsync(seedId, provider, title); } catch (Exception e) { Report(e); }
    }

    /// <summary>The song whose audio plays for a Spotify song.</summary>
    public Task<Track?> StandInForAsync(Track track) => StandInAsync(track, ProviderException.Unplayable(FromYouTube));

    private const string FromYouTube = "plays from YouTube Music";

    /// <summary>Spotify songs are asked of the Spotify app (Settings › Spotify), not played from YouTube Music at once.</summary>
    public bool SpotifyPlaysItself => Settings.SpotifyPlayback != "youtube";

    /// <summary>Its service only shows songs here: Spotify set to Always YouTube Music, or SoundCloud the same.</summary>
    public bool ShownOnly(Track track) => track.Provider switch
    {
        ProviderId.Spotify => !SpotifyPlaysItself,
        ProviderId.SoundCloud => Settings.SoundCloudAlwaysYouTube,
        _ => false,
    };

    private DateTime _toldWhy;

    /// <summary>Why a Spotify song comes from YouTube Music although Spotify should play it; now and then, not with every song.</summary>
    private void TellWhy(Exception error)
    {
        if (!SpotifyPlaysItself || error is not ProviderException { Kind: ProviderErrorKind.Unplayable } e || e.Detail == FromYouTube
            || DateTime.UtcNow - _toldWhy < TimeSpan.FromMinutes(10)) return;
        _toldWhy = DateTime.UtcNow;
        Show(L.F("From YouTube Music. %@.", SpotifyTrouble(e.Detail ?? e.Message)), "arrow.triangle.swap");
    }

    internal static string SpotifyTrouble(string why) => L.T(why switch
    {
        _ when why.Contains("Premium", StringComparison.Ordinal) => "Spotify Connect needs Spotify Premium",
        _ when why.Contains("signed in", StringComparison.Ordinal) => "Not signed in to Spotify",
        _ when why.Contains("didn't answer", StringComparison.Ordinal) => "The Spotify app didn't answer",
        _ when why.Contains("open", StringComparison.OrdinalIgnoreCase) || why.Contains("No active", StringComparison.Ordinal) => "Spotify isn't open on any device",
        _ => "Spotify can't play this song",
    });

    /// <summary>A Spotify song, or a SoundCloud preview, from YouTube Music instead: matched by title, artist and length.</summary>
    private async Task<Track?> StandInAsync(Track track, Exception error)
    {
        // A file is never looked for: its match plays, or nothing.
        if (track.IsOwn) return await OwnStandInAsync(track);
        if (Downloads.StandInFor(track) is { } saved) return saved;
        // Asked for in the settings: no note, the copy simply plays.
        if (error is PlaysElsewhereException) return PlaysFrom(track) is { } from ? await CopyElsewhereAsync(track, from) : null;
        if (track.Provider == ProviderId.YouTubeMusic) return await SoundCloudCopyAsync(track, error);
        // Where Spotify songs always come from YouTube Music there is nothing to fall back from.
        if (!Settings.YouTubeStandIn && !ShownOnly(track)) return null;
        if (error is ProviderException { Kind: ProviderErrorKind.NotSignedIn or ProviderErrorKind.Network }) return null;
        if (track.Provider == ProviderId.Spotify) TellWhy(error);
        return await YouTubeCopyAsync(track);
    }

    /// <summary>The YouTube Music copy of a song from another service; throws when YouTube Music couldn't be asked.</summary>
    private async Task<Track?> YouTubeCopyAsync(Track track)
    {
        if (YouTube is { } youtube) return await youtube.MatchSongAsync(track, throwOffline: true);
        var results = await Provider(ProviderId.YouTubeMusic)!.SearchAsync($"{track.Artists.FirstOrDefault()?.Name} {track.Title}", SearchScope.Songs);
        return SongMatcher.Best(results.Tracks, track, 10, minimum: 4) is not { } hit ? null : hit with
        {
            Title = track.Title, Artwork = track.Artwork ?? hit.Artwork,
            Extra = new Dictionary<string, string>(hit.Extra) { ["substituteFor"] = track.Id, ["substituteFrom"] = track.Provider.RawValue() },
        };
    }

    // MARK: Likes

    private readonly Dictionary<string, bool> _likes = [];

    /// <summary>The song a heart stands for: a stand-in's is its original.</summary>
    private static string LikeKey(Track track) => SongKey.Of(track);

    public bool IsLiked(Track track) => _likes.GetValueOrDefault(LikeKey(track));

    /// <summary>A file of the listener's has no service to like it on, also while its match plays for it.</summary>
    public bool CanLike(Track track) => !OwnShare.IsOwnOrFor(track) && ProviderOfLike(track) is { IsSignedIn: true } p && p.Capabilities.HasFlag(ProviderCapabilities.Like);

    private IMusicProvider? ProviderOfLike(Track track)
    {
        var key = LikeKey(track);
        return ProviderIdExtensions.Parse(key[..Math.Max(0, key.IndexOf(':'))]) is { } id ? Provider(id) : null;
    }

    private static Track Original(Track track)
    {
        var key = LikeKey(track);
        if (key == track.Id || key.IndexOf(':') is not (> 0 and var colon) || ProviderIdExtensions.Parse(key[..colon]) is not { } id) return track;
        return track with { Provider = id, ProviderID = key[(colon + 1)..] };
    }

    public async Task CheckLikedAsync(Track track)
    {
        if (_likes.ContainsKey(LikeKey(track)) || !CanLike(track)) return;
        try
        {
            var liked = await ProviderOfLike(track)!.IsLikedAsync(Original(track));
            _likes[LikeKey(track)] = liked;
            LikeChanged?.Invoke(track.Id);
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException or OperationCanceledException) { }
    }

    public async void ToggleLike(Track track)
    {
        if (!CanLike(track))
        {
            Show(L.F("Sign in to %@ to like songs.", track.Provider.DisplayName()), "person.crop.circle");
            return;
        }
        var key = LikeKey(track);
        var liked = !IsLiked(track);
        _likes[key] = liked;
        LikeChanged?.Invoke(track.Id);
        Haptics.Impact();
        try
        {
            await ProviderOfLike(track)!.SetLikedAsync(Original(track), liked);
            // One row of Liked Songs for a song liked on several services: it goes from all of them.
            if (!liked) await UnlikeCopiesAsync(Original(track));
            if (liked) Downloads.Liked(Original(track));
            if (liked) Suggestions.Added([track]);
            Forget("library:");
            _ = Smart.Liked.NoteAsync(SmartLibrary.Chosen(track), liked);
            NoteEdit(MediaItem.Of(SmartLibrary.Chosen(track)), liked);
        }
        catch (Exception e)
        {
            _likes[key] = !liked;
            LikeChanged?.Invoke(track.Id);
            Report(e);
        }
    }

    /// <summary>The same song on the other services a row of Liked Songs stood for (<see cref="SameSongs.OneRow"/>): taken
    /// out there too, where signed in. One that fails stays (logged); the row's own change counts.</summary>
    private async Task UnlikeCopiesAsync(Track track)
    {
        foreach (var copy in SameSongs.Copies(track))
        {
            if (!CanLike(copy)) continue;
            try
            {
                await Provider(copy.Provider)!.SetLikedAsync(copy, false);
                _likes[LikeKey(copy)] = false;
                NoteEdit(MediaItem.Of(copy), false);
            }
            catch (Exception e) when (e is ProviderException or HttpRequestException or OperationCanceledException)
            {
                Log.Error("unlike the same song on " + copy.Provider.RawValue(), e);
            }
        }
    }

    /// <summary>Kept for this run: what was added to or taken from the library here.</summary>
    private readonly Dictionary<string, bool> _saved = [];
    public bool? IsSaved(MediaItem item) => _saved.TryGetValue(item.Id, out var saved) ? saved : null;

    public async void SetSaved(MediaItem item, bool saved) => await SetSavedAsync(item, saved);

    public async Task<bool> SetSavedAsync(MediaItem item, bool saved)
    {
        try
        {
            await (Provider(item.Provider) ?? throw ProviderException.NotFound()).SetSavedAsync(item, saved);
            KeptPages.Shared?.Forget(item);
            _saved[item.Id] = saved;
            Forget("library:");
            NoteEdit(item, saved);
            if (item is MediaItem.ArtistItem { Artist: var artist })
                Show(L.F(saved ? "Following %@" : "Unfollowed %@", artist.Name), saved ? "person.crop.circle.badge.checkmark" : "person.crop.circle.badge.minus");
            else Show(L.T(saved ? "Added to Library" : "Removed from Library"), saved ? "checkmark.circle.fill" : "minus.circle.fill");
            return true;
        }
        catch (Exception e)
        {
            Report(e);
            return false;
        }
    }

    // MARK: Own playlists

    public void CreateMix(string title, IReadOnlyList<Track> tracks)
    {
        var mix = Mixes.Create(title, tracks);
        Suggestions.Added(tracks);
        Show(L.F("Saved as %@", mix.Title), "text.badge.plus");
    }

    public void AddToMix(MediaItem item, Mix mix) => Add(item, mix.Id);
    public void AddToPlaylist(MediaItem item, Playlist playlist) => Add(item, playlist);

    /// <summary>The listener's playlists on the services that take songs.</summary>
    public async Task<IReadOnlyList<Playlist>> EditablePlaylistsAsync()
    {
        var found = new List<Playlist>();
        foreach (var provider in LibraryProviders.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.PlaylistEditing)))
        {
            try
            {
                var page = await CachedAsync($"library:playlists:{provider.Id.RawValue()}", () => provider.LibraryAsync(LibraryKind.Playlists, null));
                found.AddRange(page.Items.OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist).Where(p => p.IsEditable && !p.IsLikedSongs));
            }
            catch (Exception e) { Log.Error("editable playlists", e); }
        }
        return found;
    }

    // MARK: Search

    public void RememberSearch(string query)
    {
        var list = Settings.RecentSearches;
        list.RemoveAll(q => string.Equals(q, query, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, query);
        if (list.Count > 12) list.RemoveRange(12, list.Count - 12);
        Settings.Save();
    }

    /// <summary>Every service searched at once (or the Main Service alone). The results take turns, so no service hides the
    /// others, and a song several have is one row (<see cref="SearchMerge"/>). A service that
    /// failed while nothing was found shows its error instead of "No Results" (iPhone: search(_:scope:)), and a result
    /// with a failed service isn't kept: the same search asks it again. An account that changed while the services were
    /// asked (signed out, another one) had them answer for the old one: searched again for the new one, and only that is
    /// kept (BUG-32).</summary>
    /// <param name="quiet">A guest's search: only the kind of a failure goes to the log, its text could hold the words.</param>
    public Task<SearchResults> SearchAsync(string query, SearchScope scope, bool quiet = false) => SearchAsync(query, scope, tries: 3, quiet);

    /// <param name="tries">A sign-in changes the account twice (signing in, then signed in): asked again twice at most,
    /// then quiet, as <see cref="CachedAsync"/> is.</param>
    private async Task<SearchResults> SearchAsync(string query, SearchScope scope, int tries, bool quiet)
    {
        await ReadyAsync();
        var key = $"search:{scope}:{query.ToLowerInvariant()}";
        if (Cached<SearchResults>(key) is { } hit) return hit;
        var generation = _cacheGeneration;
        var tasks = SuggestingProviders(ProviderCapabilities.Search).Select(p => p.SearchAsync(query, scope)).ToList();
        var all = new List<SearchResults>();
        Exception? first = null;
        foreach (var task in tasks)
        {
            try { all.Add(await task); }
            catch (Exception e)
            {
                first ??= e;
                if (quiet) Log.Info($"search: {e.GetType().Name}");
                else Log.Error("search", e);
            }
        }
        if (!SameAccounts(generation))
            return tries > 1 ? await SearchAsync(query, scope, tries - 1, quiet) : throw new OperationCanceledException("The account changed during the request.");
        if (all.Count == 0 && first is not null) throw first;
        var merged = SearchMerge.Merge(all);
        if (first is not null && merged.Top is null && merged.Tracks.Count == 0 && merged.Albums.Count == 0 && merged.Artists.Count == 0 && merged.Playlists.Count == 0) throw first;
        return first is null ? Keep(key, merged, generation) : merged;
    }

    public async Task<SearchSuggestions> SuggestionsAsync(string query)
    {
        try
        {
            return await (MainService.Only ? SuggestingProviders(ProviderCapabilities.Search) : BrowseProviders(ProviderCapabilities.Search)).First().RichSearchSuggestionsAsync(query);
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException or OperationCanceledException)
        {
            return SearchSuggestions.Empty;
        }
    }

    // MARK: Demo

    private void SeedDemo()
    {
        var mocks = Providers.OfType<MockProvider>().ToList();
        mocks.First(p => p.Id == ProviderId.Spotify).MirrorArtists(mocks[0], "Olivia Rodrigo", "Taylor Swift");
        mocks[0].MirrorArtists(mocks.First(p => p.Id == ProviderId.Spotify), "Kendrick Lamar");
        var own = mocks[0].SampleTracks(24);
        var other = mocks[1].SampleTracks(24);
        var mixed = own.Select((t, i) => i % 4 == 1 && i < other.Count ? other[i] : t).ToList();
        var now = DateTimeOffset.UtcNow;
        Mixes.Seed([
            new Mix { Id = Guid.Parse("6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162"), Title = "Late Night Drive", Tracks = [.. mixed.Take(12)], Created = now.AddDays(-12), Updated = now.AddHours(-3) },
            new Mix { Id = Guid.Parse("0C9B8A7F-6E5D-4C3B-2A19-08F7E6D5C4B3"), Title = "Sunday Morning", Tracks = [.. mixed.Skip(12).Take(9)], Created = now.AddDays(-30), Updated = now.AddDays(-2) },
        ]);
        var random = new Random(26);
        var songs = mocks.SelectMany(p => p.SampleTracks(30)).ToList();
        int[] hours = [7, 8, 12, 13, 17, 18, 19, 20, 21, 21, 22, 22, 23, 23, 0];
        var plays = new List<PlayLog.Play>();
        for (var day = 400; day >= 0; day--)
        {
            if (random.NextDouble() < 0.18) continue;
            var count = day == 0 ? 6 : 2 + random.Next(9);
            for (var i = 0; i < count; i++)
            {
                var track = songs[Math.Min((int)(Math.Pow(random.NextDouble(), 2.2) * songs.Count), songs.Count - 1)];
                var at = new DateTimeOffset(DateTime.Today.AddDays(-day).AddHours(hours[random.Next(hours.Length)]).AddMinutes(random.Next(60)));
                if (at < DateTimeOffset.Now) plays.Add(new PlayLog.Play { Track = track, At = at, Seconds = Math.Min(600, track.Duration ?? 180) });
            }
        }
        PlayLog.MergeRemote(plays.OrderBy(p => p.At));
        SeedDiscover(own, other);
        Player.MergeHistory(plays.OrderByDescending(p => p.At).Take(60).Select(DemoPlayed));
        Player.MergeHistory(plays.OrderByDescending(p => p.At).Take(60).Select(p => new PlayedTrack(p.Track, p.At)));
        SeedLists(mixed);
    }
}
