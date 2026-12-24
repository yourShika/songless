using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Songless.Devices;

namespace OpenMusic.App.ViewModels;

// One view model per screen. Each loads through BrowseCache, so coming back to a screen draws it at once with no
// spinner. Home and New also come from the disk cache at launch and refresh behind it. A load that fails says so in
// the shell's InfoBar (with Try Again, or Sign In for library pages), never in a dialog. All run on the UI thread.

public abstract partial class PageViewModel : ObservableObject
{
    protected static AppServices Services => App.Services;
    protected static IMusicProvider Provider => App.Services.Provider;

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    /// <summary>The page needs a YouTube Music sign-in to show anything.</summary>
    [ObservableProperty] public partial bool NeedsSignIn { get; set; }

    /// <summary>What Try Again runs: the page's last load.</summary>
    protected Func<Task>? Retry { get; set; }

    /// <param name="service">The service asked, for what an error says (null: the main one).
    /// An error that says which service it's from (<see cref="From"/>) goes before this.</param>
    protected async Task Run(Func<Task> load, string what, ProviderId? service = null)
    {
        Retry = () => Run(load, what, service);
        Error = null;
        NeedsSignIn = false;
        IsLoading = true;
        try
        {
            await load();
            ShellPage.Current?.ClearPageError();
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotSignedIn)
        {
            NeedsSignIn = true;
            ShowSignIn(AskedService(e, service), what);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Error = e.Message;
            Log.Error($"page load ({what}): {e.GetType().Name}: {e.Message}");
            ShellPage.Current?.ShowPageError(Strings.F("Couldn't load {0}", what), Friendly(e, service), Strings.T("Try Again"), Retry);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Says on the error which service it's from: a page that asked several knows it only where it asked.</summary>
    public static Exception From(ProviderId service, Exception e)
    {
        e.Data["service"] = service;
        return e;
    }

    /// <summary>The service an error is from: as <see cref="From"/> noted, else <paramref name="service"/>, else the main one.</summary>
    public static ProviderId AskedService(Exception e, ProviderId? service = null) => e.Data["service"] is ProviderId noted ? noted : service ?? Provider.Id;

    /// <summary>"Sign in to Spotify" with the button that leads there: YouTube has its sign-in window, every other
    /// service's account is in Settings › Services.</summary>
    public static void ShowSignIn(ProviderId asked, string what)
    {
        var isYouTube = asked == ProviderId.YouTubeMusic;
        ShellPage.Current?.ShowPageError(isYouTube ? Strings.T("Sign in to YouTube Music") : Strings.F("Sign in to {0}", asked.DisplayName()),
            Strings.F("Sign in to see {0}.", what), isYouTube ? Strings.T("Sign In") : Strings.T("Open Settings"), () =>
            {
                if (isYouTube) ShellPage.Current.SignInToYouTube();
                else ShellPage.Current.Navigate("settings", "services");
                return Task.CompletedTask;
            });
    }

    /// <param name="service">The service that was asked, when the error doesn't say (null: the main one).</param>
    public static string Friendly(Exception e, ProviderId? service = null) => e switch
    {
        ProviderException { Kind: ProviderErrorKind.Network } or HttpRequestException => Strings.T("Check your internet connection."),
        ProviderException { Kind: ProviderErrorKind.RateLimited } => Strings.F("{0} asked {1} to slow down. Try again in a minute.", AskedService(e, service).DisplayName(), ProductInfo.Name),
        YouTubeChangedException => Strings.T("YouTube changed something. Songless needs an update."),
        _ => e.Message,
    };

    protected static bool SignedOutLibrary => !Provider.IsSignedIn;
}

/// <summary>Home and New: a column of shelves, drawn from the cache first and refreshed behind it.</summary>
public sealed partial class ShelvesViewModel : PageViewModel
{
    [ObservableProperty] public partial IReadOnlyList<ShelfModel> Shelves { get; set; } = [];
    /// <summary>The shelves shown came from disk and a refresh is running.</summary>
    [ObservableProperty] public partial bool IsRefreshing { get; set; }

    private int _request;

    /// <summary>The services Home (or New) merges: every one that browses for the listener, signed in or working signed out,
    /// the Main Service first or it alone.</summary>
    public static IReadOnlyList<IMusicProvider> ServicesFor(string kind) =>
        ServiceSets.Suggesting(kind == "home" ? ProviderCapabilities.Home : ProviderCapabilities.Explore);

    /// <summary>The playlists on Home as it was shown last (nothing is asked for).</summary>
    internal static IReadOnlyList<Playlist> KnownHomePlaylists() =>
        Services.Cache.TryGet<List<ShelfModel>>(Key("home"), out var shelves)
            ? shelves.SelectMany(s => s.Shelf.Items).OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist).ToList()
            : [];

    /// <summary>Home as it was shown last; null: not in this run, or for other services.</summary>
    internal static IReadOnlyList<ShelfModel>? KnownHome => Services.Cache.TryGet<List<ShelfModel>>(Key("home"), out var shelves) ? shelves : null;

    /// <summary>Home was shown before in this run.</summary>
    internal static bool IsHomeKnown => Services.Cache.TryGet<List<ShelfModel>>(Key("home"), out _);

    /// <summary>The playlists on Home, asked for now (a link that started the app is here before Home is). A service that
    /// doesn't answer is left out.</summary>
    internal static async Task<IReadOnlyList<Playlist>> AskHomePlaylistsAsync()
    {
        var found = new List<Playlist>();
        foreach (var ask in ServicesFor("home").Select(p => p.HomeAsync()).ToList())
        {
            try { found.AddRange((await ask).SelectMany(s => s.Items).OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist)); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Info($"home playlists: {Log.Redact(e.Message)}"); }
        }
        return found;
    }

    /// <summary>Changes when the merged services or any of their accounts do: the page loads again then.</summary>
    public static string Signature(string kind) => ServiceSets.Accounts(ServicesFor(kind == "browse" ? "new" : kind));

    /// <summary>Shelves from every service that browses, asked side by side and shown in the services' order, as the
    /// iPhone's Home and New &amp; Charts. Each service's are saved on disk under its own account and drawn from there
    /// first; one service failing leaves the others (and its saved shelves) showing. Shelves kept too long show at once
    /// and are asked for again behind them; <paramref name="refresh"/> (F5) asks whatever their age.</summary>
    /// <param name="again">The page shows this kind already: that stays until the new shelves are there.</param>
    public Task LoadAsync(string kind, bool refresh = false, bool again = false) => Run(async () =>
    {
        // Search's browse view shows what New shows (the providers' explore shelves).
        if (kind == "browse") kind = "new";
        var request = ++_request;
        var services = ServicesFor(kind);
        var key = Key(kind);
        var kept = Services.Cache.TryGet<List<ShelfModel>>(key, out var memory);
        var shown = kept || (again && Shelves.Count > 0);
        var quiet = shown && !refresh;
        if (kept)
        {
            Shelves = memory!;
            if (!refresh && !Refresh.IsDue(key)) return;
            // Asked now: a failure isn't tried again at every visit.
            Services.Cache.Touch(key);
        }
        var sessions = services.Select(p => p.Session).ToList();
        var page = kind == "new" ? "new" : "home";
        // From disk at once (off the UI thread: it's a few hundred kB of JSON per service).
        var cache = Services.DiskCache;
        var saved = await Task.Run(() =>
        {
            var lists = services.Select((p, i) => cache.Load(page, p.Id, sessions[i])).ToList();
            LearnSongs(lists);
            return lists;
        });
        if (request != _request) return;
        var stillCurrent = services.Select((p, i) => p.Session == sessions[i]).ToList();
        if (!shown && saved.Where((s, i) => s is not null && stillCurrent[i]).Any())
        {
            Shelves = Merge(saved.Select((s, i) => stillCurrent[i] ? s : null));
            IsRefreshing = true;
        }
        try
        {
            // Side by side: each service's answer (or failure) on its own.
            var asks = services.Select(p => kind == "new" ? p.ExploreAsync() : p.HomeAsync()).ToList();
            var fresh = new IReadOnlyList<Shelf>?[services.Count];
            Exception? failure = null, changed = null;
            for (var i = 0; i < asks.Count; i++)
            {
                try { fresh[i] = await asks[i]; }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    failure ??= From(services[i].Id, e);
                    if (e is YouTubeChangedException) changed = e;
                    Log.Error($"shelves ({kind}, {services[i].Id.DisplayName()}): {e.GetType().Name}: {e.Message}");
                }
            }
            await Task.Run(() => LearnSongs(fresh));
            if (request != _request) return;
            // Not kept, so the next visit asks again, but not at once.
            if (failure is not null && !kept) Refresh.Missed(key);
            if (failure is not null && fresh.All(f => f is null)) throw changed ?? failure;
            YouTubePageCheck.TellIf(changed);
            // Keep only what came back for accounts that are still current; a service that failed shows what was saved.
            var lists = new List<IReadOnlyList<Shelf>?>();
            var complete = failure is null;
            for (var i = 0; i < services.Count; i++)
            {
                var current = services[i].Session == sessions[i] && sessions[i].Identity.Kind != SessionIdentityKind.Changing;
                if (!current) complete = false;
                lists.Add(current ? fresh[i] ?? saved[i] : null);
            }
            var models = Merge(lists);
            // Kept ones stay kept, with the services that answered.
            if (complete || kept) Services.Cache.Set(key, models);
            if (!SameShelves(Shelves.Select(s => s.Shelf).ToList(), models.Select(s => s.Shelf).ToList())) Shelves = models;
            // Saved under the session each came back for; a session that ended meanwhile writes nothing (its files are gone).
            for (var i = 0; i < services.Count; i++)
            {
                if (fresh[i] is not { } list) continue;
                var (provider, session) = (services[i], sessions[i]);
                _ = Task.Run(() =>
                {
                    if (provider.Session == session) cache.Save(page, provider.Id, session, list);
                });
            }
        }
        catch (Exception e) when (shown || saved.Any(s => s is not null))
        {
            // Nobody asked for this refresh: what's shown stays, without a word.
            if (quiet)
            {
                YouTubePageCheck.TellIf(e as YouTubeChangedException);
                throw new OperationCanceledException();
            }
            // A sign-in that ended: Run says where.
            if (e is ProviderException { Kind: ProviderErrorKind.NotSignedIn }) throw;
            // Offline (or YouTube changed) with something saved: keep showing it, and say it may be old.
            ShellPage.Current?.ShowPageError(Strings.F("Couldn't refresh {0}", kind == "new" ? Strings.T("New Releases") : Strings.T("Home")),
                e is YouTubeChangedException ? Friendly(e) : Strings.T("Showing what was saved. Check your internet connection."), Strings.T("Try Again"), Retry);
            throw new OperationCanceledException();
        }
        finally
        {
            if (request == _request) IsRefreshing = false;
        }
    }, kind == "home" ? Strings.T("Home") : Strings.T("New Releases"));

    private static string Key(string kind) => $"shelves:{(kind == "browse" ? "new" : kind)}:{ServiceSets.Accounts(ServicesFor(kind == "browse" ? "new" : kind))}";

    /// <summary>For the page that shows <paramref name="kind"/> already: its shelves are old enough to ask again, or not
    /// all services answered last time.</summary>
    public bool IsDue(string kind) => !IsLoading && Refresh.IsDue(Key(kind), orMissing: true);

    /// <summary>The services' shelves one after another, without empty ones and without what a service before shows.</summary>
    private static List<ShelfModel> Merge(IEnumerable<IReadOnlyList<Shelf>?> lists) =>
        ShelfMerge.Merge([.. lists.Select(l => l ?? [])]).Select(s => new ShelfModel(s.Shelf)).ToList();

    /// <summary>Hundreds of names, which <see cref="Merge"/> compares: worked out before it, off the UI thread.</summary>
    private static void LearnSongs(IEnumerable<IReadOnlyList<Shelf>?> lists) =>
        OpenMusic.Core.Library.SameSongs.Learn([.. lists.SelectMany(l => l ?? []).SelectMany(s => s.Items).OfType<MediaItem.TrackItem>().Select(t => t.Track)]);

    private static bool SameShelves(IReadOnlyList<Shelf> a, IReadOnlyList<Shelf> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Title == p.Second.Title && p.First.Items.Count == p.Second.Items.Count
            && p.First.Items.Zip(p.Second.Items).All(i => i.First.Id == i.Second.Id));
}

/// <summary>A playlist: the first page at once, the rest through <see cref="PlaylistPager"/> (each song once).</summary>
public sealed partial class PlaylistViewModel : PageViewModel
{
    [ObservableProperty] public partial Playlist? Playlist { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Owner { get; set; } = "";
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial string Meta { get; set; } = "";
    [ObservableProperty] public partial Uri? Artwork { get; set; }
    [ObservableProperty] public partial bool IsLoadingMore { get; set; }

    /// <summary>The rows, appended to as pages arrive (the list is bound to it).</summary>
    public System.Collections.ObjectModel.ObservableCollection<TrackRow> Tracks { get; } = [];

    private PlaylistPager? _pager;
    private string? _id;
    private int _generation;
    /// <summary>How many of the pager's songs have rows.</summary>
    private int _listed;
    private bool _adding;

    /// <summary>The songs in the order the page shows them, while it's sorted by a column; null: the playlist's.</summary>
    internal Func<IReadOnlyList<Track>?>? SortedOrder { get; set; }

    public PlaybackContext? Context => Playlist is { } p ? PlaybackContext.ForPlaylist(p) : null;

    /// <summary>The header's Play / Pause button.</summary>
    public ListPlayState PlayState { get; }

    public PlaylistViewModel()
    {
        PlayState = new ListPlayState(() => Tracks.Select(t => t.Track.Id).ToHashSet(), Play);
        Tracks.CollectionChanged += (_, _) => { if (!_adding) PlayState.Update(); };
    }

    private ProviderId Service => _id is { } id ? Services.Resolve(id).Provider.Id : Provider.Id;

    /// <summary>The rows follow the pager, whoever loads its pages (this page, or the player for the whole playlist).</summary>
    private void Attach(PlaylistPager? pager)
    {
        if (_pager is { } old) old.Added -= AddRows;
        _pager = pager;
        if (pager is not null) pager.Added += AddRows;
    }

    /// <summary>The page was left: the pager outlives it (it's kept for the next visit).</summary>
    public void Detach()
    {
        _generation++;
        Attach(null);
    }

    private void AddRows()
    {
        if (_pager is not { } pager) return;
        _adding = true;
        for (; _listed < pager.Tracks.Count; _listed++) Tracks.Add(Row(pager.Tracks[_listed], _listed));
        _adding = false;
        PlayState.Update();
        UpdateMeta();
    }

    private TrackRow Row(Track track, int index) => new(track, index) { HidesLiked = Playlist?.IsLikedSongs == true };

    public Task LoadAsync(string id) => Run(async () =>
    {
        var generation = ++_generation;
        _id = id;
        var due = Refresh.IsDue($"playlist:{id}");
        var (info, pager) = await Services.Cache.GetAsync($"playlist:{id}", async () =>
        {
            var (service, raw) = Services.Resolve(id);
            var detail = await service.KeptPlaylistAsync(raw);
            return (detail.Playlist, new PlaylistPager(detail));
        });
        if (generation != _generation) return;
        Attach(pager);
        Apply(info);
        Tracks.Clear();
        _listed = 0;
        AddRows();
        // Kept too long: shown as it is, and compared with the service behind it.
        if (due) _ = RefreshAsync(quiet: true);
        // Short playlists load whole (a few requests) so the header can give their length.
        while (generation == _generation && (pager.WantsEagerPage || pager.WantsEmptyPage))
            await LoadMoreCore(eager: pager.WantsEagerPage, empty: pager.WantsEmptyPage);
    }, Strings.T("this playlist"), Services.Resolve(id).Provider.Id);

    private bool _refreshing;

    /// <summary>The playlist as the service has it now, with as many pages as are loaded; only the rows that differ change.
    /// What's shown stays until then, and when it fails. <paramref name="quiet"/>: nobody asked; one request tells whether
    /// anything changed, and only then the rest is loaded.</summary>
    public async Task RefreshAsync(bool quiet = false)
    {
        if (_id is not { } id || _refreshing) return;
        if (_pager is not { } old)
        {
            await LoadAsync(id);
            return;
        }
        _refreshing = true;
        var generation = _generation;
        var key = $"playlist:{id}";
        var (service, raw) = Services.Resolve(id);
        var session = service.Session;
        Services.Cache.Touch(key);
        try
        {
            var detail = await service.KeptPlaylistAsync(raw, fresh: true);
            var fresh = new PlaylistPager(detail);
            if (quiet && Playlist is { } p && p.Title == detail.Playlist.Title && p.Summary == detail.Playlist.Summary && old.KnownTotal == fresh.KnownTotal
                && old.Tracks.Take(fresh.Tracks.Count).Select(t => t.Id).SequenceEqual(fresh.Tracks.Select(t => t.Id))) return;
            // The player may be loading the rest of it (more rows than when this began): as much as there is now.
            // (One that was kept came as a single page, whatever its length.)
            while (generation == _generation && fresh.HasMore && (fresh.PagesLoaded < old.PagesLoaded || fresh.Tracks.Count < old.FirstPageCount))
                await fresh.LoadNextAsync((token, ct) => service.KeptTracksAsync(token, ct));
            if (generation != _generation || service.Session != session) return;
            if (fresh.Error is { } error) throw new IOException(error);
            Services.Cache.Set(key, (detail.Playlist, fresh));
            Attach(fresh);
            Apply(detail.Playlist);
            ListSync.Apply(Tracks, fresh.Tracks, r => r.Track.Id, t => t.Id, SameSong, Row);
            _listed = fresh.Tracks.Count;
            UpdateMeta();
            if (!quiet) ShellPage.Current?.ClearPageError();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Info($"playlist: couldn't refresh: {Log.Redact(e.Message)}");
            if (!quiet && generation == _generation)
                ShellPage.Current?.ShowPageError(Strings.F("Couldn't refresh {0}", Strings.T("this playlist")), Friendly(e, service.Id), Strings.T("Try Again"), () => RefreshAsync());
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>The row says what <paramref name="track"/> says now.</summary>
    internal static bool SameSong(TrackRow row, Track track) =>
        ReferenceEquals(row.Track, track) || (row.Track.Title == track.Title && row.Track.ArtistLine == track.ArtistLine
            && row.Track.Album?.Title == track.Album?.Title && row.Track.IsPlayable == track.IsPlayable && row.Track.Artwork?.Url(120) == track.Artwork?.Url(120));

    private void Apply(Playlist p)
    {
        Playlist = p;
        Title = p.Title;
        Owner = p.Owner ?? "";
        Summary = p.Summary ?? "";
        Artwork = p.Artwork?.Url(600);
        OnPropertyChanged(nameof(Context));
    }

    private void UpdateMeta()
    {
        if (_pager is not { } pager) return;
        var seconds = pager.Tracks.Sum(t => (t.Duration ?? 0) * pager.Copies.GetValueOrDefault(t.Id, 1));
        Meta = pager.IsComplete || pager.KnownTotal is null
            ? Format.Songs(pager.EntryTotal, seconds)
            : Format.SongCount(pager.EntryTotal);
    }

    /// <summary>The list scrolled near its end: the next page.</summary>
    public async Task LoadMoreAsync()
    {
        if (_pager is not { HasMore: true, IsLoading: false }) return;
        await LoadMoreCore(eager: false, empty: false);
    }

    private async Task LoadMoreCore(bool eager, bool empty)
    {
        if (_pager is not { } pager) return;
        var generation = _generation;
        IsLoadingMore = true;
        var service = _id is { } pageId ? Services.Resolve(pageId).Provider : Provider;
        await pager.LoadNextSharedAsync((token, ct) => service.KeptTracksAsync(token, ct), eager, empty);
        IsLoadingMore = false;
        if (generation == _generation && pager.Error is { } error) ShowLoadError(pager, error, LoadMoreAsync);
    }

    private static void ShowLoadError(PlaylistPager pager, string error, Func<Task> retry) =>
        ShellPage.Current?.ShowPageError(Strings.T("Couldn't load more of this playlist"), error, Strings.T("Try Again"), async () =>
        {
            pager.ClearError();
            await retry();
        });

    /// <summary>Every page left (the rows get sorted).</summary>
    public async Task LoadAllAsync()
    {
        if (_pager is not { HasMore: true } pager) return;
        var generation = _generation;
        var service = Services.ProviderFor(Service);
        IsLoadingMore = true;
        await pager.LoadRestAsync((token, ct) => service.KeptTracksAsync(token, ct), goOn: () => generation == _generation);
        IsLoadingMore = false;
        if (generation == _generation && pager.Error is { } error) ShowLoadError(pager, error, LoadAllAsync);
    }

    /// <summary>After Remove from Playlist: the playlist as the service has it now.</summary>
    public async Task ReloadAsync()
    {
        if (_id is not { } id) return;
        Services.Cache.Remove($"playlist:{id}");
        await LoadAsync(id);
    }

    [RelayCommand]
    public void Play()
    {
        // Sorted by a column: in that order. Else the whole playlist, as its card and its menu play it.
        if (SortedOrder?.Invoke() is not null)
            PlaySorted(() => (SortedOrder() ?? Tracks.Select(t => t.Track).ToList(), null), all: true, shuffled: false);
        else PlayFrom(null, null, shuffled: false);
    }

    [RelayCommand]
    public void Shuffle() => PlayFrom(null, null, shuffled: true);

    /// <summary>Plays the playlist, the pages not loaded yet too (<see cref="MediaMenus.PlayPagesAsync"/>).</summary>
    /// <param name="shown">The songs as listed; null: every row.</param>
    public void PlayFrom(IReadOnlyList<Track>? shown, int? startAt, bool? shuffled = null)
    {
        if (Playlist is { } playlist && _pager is { } pager)
            _ = MediaMenus.PlayPagesAsync(playlist, pager, shown ?? Tracks.Select(t => t.Track).ToList(), startAt, shuffled);
    }

    /// <summary>Plays the playlist in the order of a column: the pages not loaded yet are loaded first, since their songs
    /// belong in between.</summary>
    /// <param name="sorted">The songs loaded by then in that order, and the one to start with.</param>
    /// <param name="all">They are the whole list, not what a filter leaves of it.</param>
    public void PlaySorted(Func<(IReadOnlyList<Track> Tracks, int? StartAt)> sorted, bool all, bool? shuffled = null)
    {
        if (Playlist is not { } playlist || _pager is not { } pager) return;
        _ = MediaMenus.PlayPagesAsync(playlist, pager, shuffled: shuffled, sorted: () =>
        {
            var (list, startAt) = sorted();
            if (!all || list.Count >= pager.Tracks.Count) return (list, startAt);
            // The page was left meanwhile, so its rows didn't follow: the later songs go after them.
            var listed = list.Select(t => t.Id).ToHashSet();
            return ([.. list, .. pager.Tracks.Where(t => !listed.Contains(t.Id))], startAt);
        });
    }

    [RelayCommand]
    public async Task Radio()
    {
        if (Playlist is { } p) await MediaMenus.StartSeedRadioAsync(p.ProviderID, p.Title, p.Artwork?.Url(300), provider: p.Provider);
    }
}

public sealed partial class SearchViewModel : PageViewModel
{
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial CardItem? Top { get; set; }
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Songs { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ShelfModel> Shelves { get; set; } = [];
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    /// <summary>The service the search asks (the search page's service switch); the Main Service by default.</summary>
    public ProviderId Service { get; set; } = Pages.SearchPage.DefaultService;

    /// <summary>The songs as the service sent them.</summary>
    public IReadOnlyList<Track> Found { get; private set; } = [];

    private int _request;

    /// <summary>The service a load of <paramref name="query"/> asks: the chosen one, or the one a shelf is from.</summary>
    private ProviderId Asked(string query) =>
        query.StartsWith("shelf:", StringComparison.Ordinal) ? Services.Resolve(query["shelf:".Length..]).Provider.Id : Service;

    /// <summary>What's kept for the search, or (F5: <paramref name="again"/>) its answer now; a failure leaves what's kept.</summary>
    private static Task<T> Get<T>(string key, bool again, Func<Task<T>> load) where T : notnull =>
        again ? Services.Cache.LoadAsync(key, load) : Services.Cache.GetAsync(key, load);

    private string Key(string query, SearchScope scope) => $"search:{Services.ProviderFor(Service).Id.RawValue()}:{scope}:{query}";

    /// <param name="again">F5: asks the service whatever is kept. What's shown stays until it answers.</param>
    /// <param name="own">The listener's own songs for these words: a service's song that is one of them isn't listed twice.</param>
    public Task LoadAsync(string query, SearchScope scope, bool again = false, IReadOnlyList<OpenMusic.Core.Library.OwnHit>? own = null) => Run(async () =>
    {
        var request = ++_request;
        if (!again) Query = query;
        // "shelf:<token>": a shelf's See All, or a mood's playlists.
        if (query.StartsWith("shelf:", StringComparison.Ordinal))
        {
            var (owner, token) = Services.Resolve(query["shelf:".Length..]);
            var shelf = await Get(query, again, () => owner.ShelfAsync(token));
            if (request != _request) return;
            Query = Controls.ShelfView.Localized(shelf.Title);
            Top = null;
            if (shelf.Style == ShelfStyle.TrackList)
            {
                Songs = shelf.Items.OfType<MediaItem.TrackItem>().Select((t, i) => new TrackRow(t.Track, i)).ToList();
                Shelves = [];
            }
            else
            {
                Songs = [];
                Shelves = [new ShelfModel(shelf)];
            }
            IsEmpty = shelf.Items.Count == 0;
            return;
        }
        var started = System.Diagnostics.Stopwatch.StartNew();
        var searcher = Services.ProviderFor(Service);
        var results = await Get(Key(query, scope), again, () => searcher.SearchAsync(query, scope));
        if (request != _request) return;
        Log.Info($"timing: search ({scope}) answered in {started.ElapsedMilliseconds} ms");
        Top = results.Top is { } top && scope == SearchScope.All ? new CardItem(top) : null;
        Found = results.Tracks;
        var tracks = own is { Count: > 0 } ? OpenMusic.Core.Library.OwnSearch.Join(own, results.Tracks).Services : results.Tracks;
        Songs = tracks.Take(scope == SearchScope.Songs ? 50 : 8).Select((t, i) => new TrackRow(t, i)).ToList();
        var shelves = new List<ShelfModel>();
        if (results.Artists.Count > 0) shelves.Add(ShelfModel.Of("artists", Strings.T("Artists"), ShelfStyle.Artists, results.Artists.Select(MediaItem.Of)));
        if (results.Albums.Count > 0) shelves.Add(ShelfModel.Of("albums", Strings.T("Albums"), ShelfStyle.Carousel, results.Albums.Select(MediaItem.Of)));
        if (results.Playlists.Count > 0) shelves.Add(ShelfModel.Of("playlists", Strings.T("Playlists"), ShelfStyle.Carousel, results.Playlists.Select(MediaItem.Of)));
        Shelves = shelves;
        IsEmpty = results.IsEmpty;
    }, Strings.T("the results"), Asked(query));
}

/// <summary>How a library list is ordered (the iPhone's Sort By).</summary>
public enum LibrarySort { Recent, Title, Artist }

/// <summary>
/// Library lists: songs, liked songs, albums, artists, recently added, merged across every signed-in service with a
/// library (LibraryPages.swift's <c>LibraryListPage</c>). Find, sort and the one service to show apply here; the list
/// itself stays as the services sent it.
/// </summary>
public sealed partial class LibraryViewModel : PageViewModel
{
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Songs { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<CardItem> Cards { get; set; } = [];
    [ObservableProperty] public partial string Summary { get; set; } = "";
    /// <summary>The services the shown items come from, for the header's marks.</summary>
    [ObservableProperty] public partial IReadOnlyList<ProviderId> ShownServices { get; set; } = [];

    /// <summary>Every item, from every service, in the services' own order.</summary>
    private List<MediaItem> _items = [];
    private LibraryKind _kind;
    private bool _cards;

    /// <summary>Find: title or the line under it.</summary>
    public string Filter { get; private set; } = "";
    public LibrarySort Sort { get; private set; } = LibrarySort.Recent;
    /// <summary>Only this service's items; null: every service's.</summary>
    public ProviderId? OnlyService { get; private set; }

    /// <summary>The services that have items here (the Service choice is offered when there are two or more).</summary>
    public IReadOnlyList<ProviderId> AllServices =>
        ProviderIdExtensions.Every.Where(id => _items.Any(i => i.Provider == id)).ToList();

    public LibraryKind Kind => _kind;
    /// <summary>Find, sort or a service is chosen (the button shows it).</summary>
    public bool IsNarrowed => Sort != LibrarySort.Recent || OnlyService is not null;

    private static string Noun(LibraryKind kind) => kind switch
    {
        LibraryKind.LikedSongs => Strings.T("liked songs"),
        LibraryKind.Songs => Strings.T("songs"),
        LibraryKind.Albums => Strings.T("albums"),
        LibraryKind.Artists => Strings.T("artists"),
        _ => Strings.T("library"),
    };

    /// <summary>Changes when the library services or any of their accounts do, or the Main Service: the page loads again
    /// then.</summary>
    public static string Signature => $"{ServiceSets.Accounts(ServiceSets.Library)}|{App.Services.MainService.Main?.RawValue()}";

    public Task LoadSongsAsync(LibraryKind kind) => Load(kind, cards: false, newestFirst: false);

    public Task LoadCardsAsync(LibraryKind kind, bool newestFirst = false) => Load(kind, cards: true, newestFirst);

    private bool _newestFirst;
    private int _request;
    /// <summary>The list being put in is the one shown, loaded again: the page keeps its place in it.</summary>
    public bool IsSameList { get; private set; }

    /// <summary>F5: every service's list anew; the old one shows until it's there.</summary>
    public Task RefreshAsync() => Load(_kind, _cards, _newestFirst, again: true);

    /// <summary>Lists kept too long: one request per service tells whether the newest items changed, and only then the
    /// list is loaded again, behind the one shown. Failures stay quiet.</summary>
    /// <param name="shown">The page came back as it was left: a list forgotten since (a song was liked), or one that never
    /// came, is loaded too.</param>
    public async Task FreshenAsync(bool shown = false)
    {
        var request = _request;
        var kind = _kind;
        if (shown && (IsLoading || _freshening == kind)) return;
        if (shown && _failed)
        {
            // Nothing came at all last time: loaded like a new page.
            await Load(kind, _cards, _newestFirst);
            return;
        }
        _freshening = kind;
        try
        {
            var changed = false;
            foreach (var service in ServiceSets.Library)
                if (Refresh.IsDue(Key(kind, service), orMissing: shown)) changed |= await FreshenAsync(service, kind);
            if (changed && request == _request) await Load(kind, _cards, _newestFirst, keep: true);
        }
        finally
        {
            _freshening = null;
        }
    }

    private LibraryKind? _freshening;
    /// <summary>The last load brought nothing: no service answered.</summary>
    private bool _failed;

    /// <summary>Asks for one service's list again. Returns whether it's another one now.</summary>
    private static async Task<bool> FreshenAsync(IMusicProvider service, LibraryKind kind)
    {
        var key = Key(kind, service);
        try
        {
            if (Services.Cache.TryGet<List<MediaItem>>(key, out var kept))
            {
                Services.Cache.Touch(key);
                var session = service.Session;
                var first = await service.LibraryAsync(kind, null);
                if (service.Session != session) return false;
                var ids = first.Items.Select(i => i.Id).Distinct().ToList();
                if (ids.SequenceEqual(kept!.Take(ids.Count).Select(i => i.Id)) && (first.Continuation is not null || ids.Count == kept!.Count)) return false;
                await LoadAll(service, kind, first);
            }
            else await LoadAll(service, kind);
            return true;
        }
        catch (Exception e)
        {
            Refresh.Missed(key);
            Log.Info($"library ({kind}, {service.Id.DisplayName()}): couldn't ask again: {Log.Redact(e.Message)}");
            return false;
        }
    }

    private Task Load(LibraryKind kind, bool cards, bool newestFirst, bool again = false, bool keep = false) => Run(async () =>
    {
        keep |= again;
        var request = ++_request;
        _kind = kind;
        _cards = cards;
        _newestFirst = newestFirst;
        if (!keep)
        {
            _items = [];
            Songs = [];
            Cards = [];
            Summary = "";
            ShownServices = [];
        }
        var services = ServiceSets.Library;
        if (services.Count == 0) throw ProviderException.NotSignedIn();
        // Side by side; one service failing leaves the others' items showing.
        var asks = services.Select(p => LoadAll(p, kind, again: again)).ToList();
        var merged = new List<MediaItem>();
        Exception? failure = null, changed = null;
        var answered = false;
        ProviderId? failed = null;
        for (var i = 0; i < asks.Count; i++)
        {
            try
            {
                var items = await asks[i];
                // "Recently Added": the service lists saved albums newest first already for YouTube; the mock reverses.
                merged.AddRange(newestFirst && Services.IsDemo ? Enumerable.Reverse(items) : items);
                answered = true;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failure ??= From(services[i].Id, e);
                failed ??= services[i].Id;
                if (e is YouTubeChangedException) changed = e;
                Refresh.Missed(Key(kind, services[i]));
                Log.Error($"library ({kind}, {services[i].Id.DisplayName()}): {e.GetType().Name}: {e.Message}");
                // Asked again in vain: what it had stays.
                if (keep) merged.AddRange(_items.Where(m => m.Provider == services[i].Id));
            }
        }
        if (request != _request) return;
        _failed = !answered && _items.Count == 0;
        if (!answered && failure is not null) throw changed ?? failure;
        YouTubePageCheck.TellIf(changed);
        // Asked again, and nothing changed: the rows stay as they are, with the place in the list and the selection.
        var same = keep && _items.Count == merged.Count
            && _items.Zip(merged).All(p => p.First.Id == p.Second.Id && p.First.Title == p.Second.Title && p.First.Subtitle == p.Second.Subtitle);
        _items = merged;
        if (OnlyService is { } only && !_items.Any(i => i.Provider == only)) OnlyService = null;
        IsSameList = keep;
        if (!same) Apply();
        IsSameList = false;
        // Refreshed, but not from every service: say which one didn't answer.
        if (again && failure is not null && failed is { } silent)
            ShellPage.Current?.ShowPageError(Strings.F("Couldn't refresh {0}", $"{Noun(kind)} ({silent.DisplayName()})"), Friendly(failure, silent), Strings.T("Try Again"), RefreshAsync);
    }, Noun(kind));

    public void SetFilter(string text)
    {
        Filter = text.Trim();
        Apply();
    }

    public void SetSort(LibrarySort sort)
    {
        Sort = sort;
        Apply();
    }

    public void SetService(ProviderId? service)
    {
        OnlyService = service;
        Apply();
    }

    /// <summary>The connection the rows were chosen for (<see cref="RowWorth"/>). Null: they don't depend on it.</summary>
    private bool? _rowsOffline;

    /// <summary>The connection came or went: another copy of a song may be its row now. Looked up off the UI thread, since the
    /// list can be thousands of songs; when no row changes, they stay as they are, with what is selected.</summary>
    public async void ConnectionChanged()
    {
        if (_rowsOffline is not { } before || before != DownloadCenter.Shared.IsOnline || _items.Count == 0) return;
        var (items, shown) = (_items, Songs);
        var rows = await Task.Run(() => OpenMusic.Core.Library.SameSongs.OneRow(TracksOf(Listed(items)), RowWorth));
        if (!ReferenceEquals(shown, Songs) || before != DownloadCenter.Shared.IsOnline)
        {
            // The list was shown anew meanwhile, or the connection is as it was.
            ConnectionChanged();
            return;
        }
        _rowsOffline = !before;
        if (rows.Select(t => t.Id).SequenceEqual(shown.Select(r => r.Track.Id))) return;
        // The page keeps its place.
        IsSameList = true;
        ShowSongs(rows, tags: true);
        IsSameList = false;
    }

    /// <summary>What is found and from the chosen service, in the chosen order.</summary>
    private List<MediaItem> Listed(List<MediaItem> items)
    {
        var words = Filter;
        var list = items.Where(i => (OnlyService is null || i.Provider == OnlyService)
            && (words.Length == 0 || Contains(i.Title, words) || Contains(i.DisplayTitle, words) || Contains(i.Subtitle ?? "", words))).ToList();
        var compare = StringComparer.Create(System.Globalization.CultureInfo.CurrentUICulture, System.Globalization.CompareOptions.IgnoreCase);
        return Sort switch
        {
            LibrarySort.Title => list.OrderBy(i => i.DisplayTitle, compare).ToList(),
            LibrarySort.Artist => list.OrderBy(i => i.Subtitle ?? "", compare).ToList(),
            _ => list,
        };
    }

    private static List<Track> TracksOf(List<MediaItem> list) => list.OfType<MediaItem.TrackItem>().Select(t => t.Track).ToList();

    private void ShowSongs(List<Track> tracks, bool tags)
    {
        Songs = tracks.Select((t, i) => new TrackRow(t, i) { Service = tags ? t.Provider : null, HidesLiked = _kind == LibraryKind.LikedSongs }).ToList();
        Summary = Format.Songs(tracks.Count, tracks.Sum(t => t.Duration ?? 0));
    }

    /// <summary>The items as shown (<see cref="Listed"/>).</summary>
    private void Apply()
    {
        var list = Listed(_items);
        var services = OnlyService is { } one ? [one] : AllServices;
        var tags = services.Count > 1;
        ShownServices = services;
        if (_cards)
        {
            Cards = list.Select(i => new CardItem(i) { Marks = tags ? [i.Provider] : [] }).ToList();
            Summary = _kind == LibraryKind.Artists ? Strings.F("{0} artists", Cards.Count) : Strings.F("{0} albums", Cards.Count);
        }
        else
        {
            var tracks = TracksOf(list);
            // A song liked on several services is one row: the Main Service's, or one that its service plays itself; without a
            // connection the downloaded one.
            _rowsOffline = null;
            if (tags && OnlyService is null && _kind is LibraryKind.LikedSongs or LibraryKind.Songs)
            {
                _rowsOffline = !DownloadCenter.Shared.IsOnline;
                tracks = OpenMusic.Core.Library.SameSongs.OneRow(tracks, RowWorth);
            }
            ShowSongs(tracks, tags);
        }
        OnPropertyChanged(nameof(IsNarrowed));
    }

    /// <summary>Which copy of a song liked on several services is its row, and plays (<see cref="OpenMusic.Core.Library.MainService.RowWorth"/>).</summary>
    internal static int RowWorth(Track track) => App.Services.MainService.RowWorth(track, App.Services.Player.PlaysElsewhere?.Invoke(track) == true,
        DownloadCenter.Shared.IsDownloaded(track), !DownloadCenter.Shared.IsOnline);

    private static bool Contains(string text, string words) =>
        System.Globalization.CultureInfo.CurrentUICulture.CompareInfo.IndexOf(text, words, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;

    private static string Key(LibraryKind kind, IMusicProvider service) => $"library:all:{kind}:{service.Id.RawValue()}";

    /// <summary>A service's whole list (up to 5000), through the page cache (keyed by service, so its sign-out drops it).</summary>
    /// <param name="first">Its first page, when that was just loaded: the rest is, and replaces what's kept.</param>
    /// <param name="again">Loads it whatever is kept.</param>
    private static Task<List<MediaItem>> LoadAll(IMusicProvider service, LibraryKind kind, Page<MediaItem>? first = null, bool again = false)
    {
        var key = Key(kind, service);
        return again || first is not null ? Services.Cache.LoadAsync(key, Load) : Services.Cache.GetAsync(key, Load);

        async Task<List<MediaItem>> Load()
        {
            var session = service.Session;
            var all = new List<MediaItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? next = null;
            var used = new HashSet<string>(StringComparer.Ordinal);
            do
            {
                var page = first ?? await service.LibraryAsync(kind, next);
                first = null;
                foreach (var item in page.Items) if (seen.Add(item.Id)) all.Add(item);
                next = page.Continuation is { } c && used.Add(c) ? c : null;
            } while (next is not null && all.Count < 5000);
            // The hearts in every other list.
            if (kind == LibraryKind.LikedSongs && service.Session == session) LikedSongs.NoteAll(service.Id, all.OfType<MediaItem.TrackItem>().Select(t => t.Track).ToList());
            return all;
        }
    }

    /// <summary>Every liked song of every library service, from the lists kept when there are some. A service that fails
    /// is left out; when none answers, its error is thrown.</summary>
    internal static Task<List<Track>> LikedSongsAsync() => LikedSongsAsync(keeping: null);

    /// <param name="keeping">Where the list goes on: it stays the copy it is.</param>
    internal static async Task<List<Track>> LikedSongsAsync(Track? keeping)
    {
        var asks = ServiceSets.Library.Select(p => LoadAll(p, LibraryKind.LikedSongs)).ToList();
        var all = new List<Track>();
        Exception? failure = null;
        foreach (var ask in asks)
        {
            try { all.AddRange((await ask).OfType<MediaItem.TrackItem>().Select(t => t.Track)); }
            catch (Exception e) when (e is not OperationCanceledException) { failure ??= e; }
        }
        if (all.Count == 0 && failure is not null) throw failure;
        // A song liked on several services plays once (as the Liked Songs page shows it).
        var kept = keeping is null ? null : SongKey.Of(keeping);
        return asks.Count > 1 ? OpenMusic.Core.Library.SameSongs.OneRow(all, t => (t.Id == kept ? 32 : 0) + RowWorth(t)) : all;
    }

    /// <summary>A service's list without asking for much: all of it when it was loaded anyway, else its first pages until
    /// there are <paramref name="enough"/> items, a second apart. They are kept, so it is asked once a day.</summary>
    private static Task<List<MediaItem>> StartOfAsync(IMusicProvider service, LibraryKind kind, int enough, string day)
    {
        if (Services.Cache.TryGet<List<MediaItem>>(Key(kind, service), out var whole)) return Task.FromResult(whole);
        return Services.Cache.GetAsync($"library:start:{kind}:{day}:{service.Id.RawValue()}", async () =>
        {
            var start = new List<MediaItem>();
            var used = new HashSet<string>(StringComparer.Ordinal);
            string? next = null;
            do
            {
                if (next is not null) await Task.Delay(1000);
                var page = await service.LibraryAsync(kind, next);
                start.AddRange(page.Items);
                next = page.Continuation is { } c && used.Add(c) ? c : null;
            } while (next is not null && start.Count < enough);
            return start;
        });
    }

    /// <summary>The liked songs as far as they are known, for what Songless does by itself: the whole lists when they were
    /// loaded, else each service's first page (the newest), asked once on <paramref name="day"/>. A service that fails is left
    /// out.</summary>
    internal static async Task<List<Track>> KnownLikedSongsAsync(string day)
    {
        var all = new List<Track>();
        foreach (var service in ServiceSets.Library)
        {
            try { all.AddRange((await StartOfAsync(service, LibraryKind.LikedSongs, 1, day)).OfType<MediaItem.TrackItem>().Select(t => t.Track)); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Info($"your mix: no liked songs from {service.Id.RawValue()}: {Log.Redact(e.Message)}"); }
        }
        return all;
    }

    /// <summary>The artists followed on a service, as many as Release Radar looks at.</summary>
    internal static async Task<IEnumerable<OpenMusic.Core.Suggestions.ReleaseRadar.Artist>> FollowedAsync(IMusicProvider service, string day) =>
        (await StartOfAsync(service, LibraryKind.Artists, OpenMusic.Core.Suggestions.ReleaseRadar.ArtistLimit, day)).OfType<MediaItem.ArtistItem>()
            .Select(a => new OpenMusic.Core.Suggestions.ReleaseRadar.Artist(a.Artist.Name, a.Artist.Provider, a.Artist.ProviderID));

    /// <summary>One service's liked songs, from the list kept when there is one.</summary>
    internal static async Task<IReadOnlyList<Track>> LikedSongsAsync(IMusicProvider service) =>
        [.. (await LoadAll(service, LibraryKind.LikedSongs)).OfType<MediaItem.TrackItem>().Select(t => t.Track)];

    /// <summary>After Add to / Remove from Library: every library list asks again.</summary>
    public static void Forget() => App.Services.Cache.RemoveWhere(k => k.StartsWith("library:all:", StringComparison.Ordinal));
}
