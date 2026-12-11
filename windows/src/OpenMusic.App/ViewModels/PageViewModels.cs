using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;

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

    protected async Task Run(Func<Task> load, string what)
    {
        Retry = () => Run(load, what);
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
            ShellPage.Current?.ShowPageError(Strings.T("Sign in to YouTube Music"), Strings.F("Sign in to see {0}.", what), Strings.T("Sign In"),
                () => { ShellPage.Current.SignInToYouTube(); return Task.CompletedTask; });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Error = e.Message;
            Log.Error($"page load ({what}): {e.GetType().Name}: {e.Message}");
            ShellPage.Current?.ShowPageError(Strings.F("Couldn't load {0}", what), Friendly(e), Strings.T("Try Again"), Retry);
        }
        finally
        {
            IsLoading = false;
        }
    }

    public static string Friendly(Exception e) => e switch
    {
        ProviderException { Kind: ProviderErrorKind.Network } or HttpRequestException => Strings.T("Check your internet connection."),
        ProviderException { Kind: ProviderErrorKind.RateLimited } => Strings.F("YouTube Music asked {0} to slow down. Try again in a minute.", ProductInfo.Name),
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

    /// <summary>The services Home (or New) merges: every one that browses for the listener, signed in or working signed out.</summary>
    public static IReadOnlyList<IMusicProvider> ServicesFor(string kind) =>
        ServiceSets.Browse(kind == "home" ? ProviderCapabilities.Home : ProviderCapabilities.Explore);

    /// <summary>Changes when the merged services or any of their accounts do: the page loads again then.</summary>
    public static string Signature(string kind) => ServiceSets.Accounts(ServicesFor(kind == "browse" ? "new" : kind));

    /// <summary>Shelves from every service that browses, asked side by side and shown in the services' order, as the
    /// iPhone's Home and New &amp; Charts. Each service's are saved on disk under its own account and drawn from there
    /// first; one service failing leaves the others (and its saved shelves) showing.</summary>
    public Task LoadAsync(string kind) => Run(async () =>
    {
        // Search's browse view shows what New shows (the providers' explore shelves).
        if (kind == "browse") kind = "new";
        var request = ++_request;
        var services = ServicesFor(kind);
        var key = $"shelves:{kind}:{ServiceSets.Accounts(services)}";
        if (Services.Cache.TryGet<List<ShelfModel>>(key, out var memory))
        {
            Shelves = memory;
            return;
        }
        var sessions = services.Select(p => p.Session).ToList();
        var page = kind == "new" ? "new" : "home";
        // From disk at once (off the UI thread: it's a few hundred kB of JSON per service).
        var cache = Services.DiskCache;
        var saved = await Task.Run(() => services.Select((p, i) => cache.Load(page, p.Id, sessions[i])).ToList());
        if (request != _request) return;
        var stillCurrent = services.Select((p, i) => p.Session == sessions[i]).ToList();
        if (saved.Where((s, i) => s is not null && stillCurrent[i]).Any())
        {
            Shelves = Merge(saved.Select((s, i) => stillCurrent[i] ? s : null));
            IsRefreshing = true;
        }
        try
        {
            // Side by side: each service's answer (or failure) on its own.
            var asks = services.Select(p => kind == "new" ? p.ExploreAsync() : p.HomeAsync()).ToList();
            var fresh = new IReadOnlyList<Shelf>?[services.Count];
            Exception? failure = null;
            for (var i = 0; i < asks.Count; i++)
            {
                try { fresh[i] = await asks[i]; }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    failure ??= e;
                    Log.Error($"shelves ({kind}, {services[i].Id.DisplayName()}): {e.GetType().Name}: {e.Message}");
                }
            }
            if (request != _request) return;
            if (failure is not null && fresh.All(f => f is null)) throw failure;
            // Keep only what came back for accounts that are still current; a service that failed shows what was saved.
            var shown = new List<IReadOnlyList<Shelf>?>();
            var complete = failure is null;
            for (var i = 0; i < services.Count; i++)
            {
                var current = services[i].Session == sessions[i] && sessions[i].Identity.Kind != SessionIdentityKind.Changing;
                if (!current) complete = false;
                shown.Add(current ? fresh[i] ?? saved[i] : null);
            }
            var models = Merge(shown);
            if (complete) Services.Cache.Set(key, models);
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
        catch (Exception) when (saved.Any(s => s is not null))
        {
            // Offline with something saved: keep showing it, and say it may be old.
            ShellPage.Current?.ShowPageError(Strings.F("Couldn't refresh {0}", kind == "new" ? Strings.T("New Releases") : Strings.T("Home")), Strings.T("Showing what was saved. Check your internet connection."), Strings.T("Try Again"), Retry);
            throw new OperationCanceledException();
        }
        finally
        {
            if (request == _request) IsRefreshing = false;
        }
    }, kind == "home" ? Strings.T("Home") : Strings.T("New Releases"));

    /// <summary>The services' shelves one after another, without empty ones.</summary>
    private static List<ShelfModel> Merge(IEnumerable<IReadOnlyList<Shelf>?> lists) =>
        lists.SelectMany(l => l ?? []).Where(s => s.Items.Count > 0).Select(s => new ShelfModel(s)).ToList();

    private static bool SameShelves(IReadOnlyList<Shelf> a, IReadOnlyList<Shelf> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Title == p.Second.Title && p.First.Items.Count == p.Second.Items.Count
            && p.First.Items.Zip(p.Second.Items).All(i => i.First.Id == i.Second.Id));
}

public sealed partial class AlbumViewModel : PageViewModel
{
    [ObservableProperty] public partial Album? Album { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string ArtistName { get; set; } = "";
    [ObservableProperty] public partial string Meta { get; set; } = "";
    [ObservableProperty] public partial Uri? Artwork { get; set; }
    [ObservableProperty] public partial string Footnote { get; set; } = "";
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Tracks { get; set; } = [];
    [ObservableProperty] public partial ShelfModel? MoreByArtist { get; set; }

    public PlaybackContext? Context => Album is { } a ? PlaybackContext.ForAlbum(a) : null;

    /// <summary>The header's Play / Pause button.</summary>
    public ListPlayState PlayState { get; }

    public AlbumViewModel() => PlayState = new ListPlayState(() => Tracks.Select(t => t.Track.Id).ToHashSet(), Play);

    public Task LoadAsync(string id) => Run(async () =>
    {
        var (service, raw) = Services.Resolve(id);
        var detail = await Services.Cache.GetAsync($"album:{id}", () => service.AlbumAsync(raw));
        var a = detail.Album;
        Album = a;
        Title = a.Title;
        ArtistName = a.ArtistLine;
        Artwork = a.Artwork?.Url(600);
        var genre = a.Extra.GetValueOrDefault("genre");
        var minutes = (int)(detail.Tracks.Sum(t => t.Duration ?? 0) / 60);
        Meta = string.Join(" · ", new[] { Format.AlbumKind(a.Kind), genre, a.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            detail.Tracks.Count > 0 ? Format.SongCount(detail.Tracks.Count) + ", " + Strings.F("{0} min", minutes) : null }.Where(x => !string.IsNullOrEmpty(x)));
        Summary = detail.Summary ?? "";
        Footnote = detail.Footnote ?? "";
        Tracks = detail.Tracks.Select((t, i) => new TrackRow(t, i, showNumber: true) { ShowArtist = t.ArtistLine != a.ArtistLine }).ToList();
        MoreByArtist = detail.MoreByArtist.Count == 0 ? null
            : ShelfModel.Of($"more-{id}", $"More by {a.Artists.FirstOrDefault()?.Name ?? a.ArtistLine}", ShelfStyle.Carousel, detail.MoreByArtist.Select(MediaItem.Of));
        OnPropertyChanged(nameof(Context));
        PlayState.Update();
    }, Strings.T("this album"));

    [RelayCommand]
    public void Play() => Services.Player.Play(Tracks.Select(t => t.Track).ToList(), shuffled: false, context: Context);

    [RelayCommand]
    public void Shuffle() => Services.Player.Play(Tracks.Select(t => t.Track).ToList(), shuffled: true, context: Context);

    public void OpenArtist()
    {
        if (Album?.Artists.FirstOrDefault(a => a.Id is not null)?.Id is { } id) ShellPage.Current.Navigate("artist", AppServices.PageId(Album.Provider, id));
    }
}

public sealed partial class ArtistViewModel : PageViewModel
{
    [ObservableProperty] public partial Artist? Artist { get; set; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Subtitle { get; set; } = "";
    [ObservableProperty] public partial Uri? Artwork { get; set; }
    [ObservableProperty] public partial string Bio { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<TrackRow> TopTracks { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ShelfModel> Shelves { get; set; } = [];
    [ObservableProperty] public partial bool HasRadio { get; set; }
    private string? _radioSeed;

    public PlaybackContext? Context => Artist is { } a ? PlaybackContext.ForArtist(a) : null;

    public Task LoadAsync(string id) => Run(async () =>
    {
        var (service, raw) = Services.Resolve(id);
        var detail = await Services.Cache.GetAsync($"artist:{id}", () => service.ArtistAsync(raw));
        Artist = detail.Artist;
        Name = detail.Artist.Name;
        // The header already says "Artist" above the name: the line under it is for real details only.
        Subtitle = detail.Artist.Subtitle is { } sub && !sub.Equals("Artist", StringComparison.OrdinalIgnoreCase) ? sub : "";
        Artwork = detail.Artist.Artwork?.Url(900);
        Bio = detail.Bio ?? "";
        _radioSeed = detail.RadioSeed;
        HasRadio = _radioSeed is not null;
        TopTracks = detail.TopTracks.Take(10).Select((t, i) => new TrackRow(t, i)).ToList();
        var shelves = new List<ShelfModel>();
        if (detail.Albums.Count > 0) shelves.Add(ShelfModel.Of("albums", "Albums", ShelfStyle.Carousel, detail.Albums.Select(MediaItem.Of)));
        if (detail.Singles.Count > 0) shelves.Add(ShelfModel.Of("singles", "Singles & EPs", ShelfStyle.Carousel, detail.Singles.Select(MediaItem.Of)));
        if (detail.AppearsOn.Count > 0) shelves.Add(ShelfModel.Of("appears", "Appears On", ShelfStyle.Carousel, detail.AppearsOn.Select(MediaItem.Of)));
        if (detail.Playlists.Count > 0) shelves.Add(ShelfModel.Of("playlists", "Featured On", ShelfStyle.Carousel, detail.Playlists.Select(MediaItem.Of)));
        if (detail.Related.Count > 0) shelves.Add(ShelfModel.Of("related", "Similar Artists", ShelfStyle.Artists, detail.Related.Select(MediaItem.Of)));
        Shelves = shelves;
        OnPropertyChanged(nameof(Context));
    }, Strings.T("this artist"));

    [RelayCommand]
    public void Play() => Services.Player.Play(TopTracks.Select(t => t.Track).ToList(), shuffled: false, context: Context);

    [RelayCommand]
    public async Task Radio()
    {
        if (_radioSeed is { } seed && Artist is { } a) await MediaMenus.StartSeedRadioAsync(seed, a.Name, a.Artwork?.Url(300), "artist", a.Provider);
    }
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

    public PlaybackContext? Context => Playlist is { } p ? PlaybackContext.ForPlaylist(p) : null;

    /// <summary>The header's Play / Pause button.</summary>
    public ListPlayState PlayState { get; }

    public PlaylistViewModel()
    {
        PlayState = new ListPlayState(() => Tracks.Select(t => t.Track.Id).ToHashSet(), Play);
        Tracks.CollectionChanged += (_, _) => PlayState.Update();
    }

    public Task LoadAsync(string id) => Run(async () =>
    {
        var generation = ++_generation;
        _id = id;
        var (info, pager) = await Services.Cache.GetAsync($"playlist:{id}", async () =>
        {
            var (service, raw) = Services.Resolve(id);
            var detail = await service.PlaylistAsync(raw);
            return (detail.Playlist, new PlaylistPager(detail));
        });
        if (generation != _generation) return;
        _pager = pager;
        Apply(info);
        Tracks.Clear();
        for (var i = 0; i < pager.Tracks.Count; i++) Tracks.Add(new TrackRow(pager.Tracks[i], i));
        UpdateMeta();
        // Short playlists load whole (a few requests) so the header can give their length.
        while (generation == _generation && (pager.WantsEagerPage || pager.WantsEmptyPage))
            await LoadMoreCore(eager: pager.WantsEagerPage, empty: pager.WantsEmptyPage);
    }, Strings.T("this playlist"));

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
        var before = pager.Tracks.Count;
        var service = _id is { } pageId ? Services.Resolve(pageId).Provider : Provider;
        await pager.LoadNextAsync((token, ct) => service.PlaylistTracksAsync(token, ct), eager, empty);
        IsLoadingMore = false;
        if (generation != _generation) return;
        for (var i = before; i < pager.Tracks.Count; i++) Tracks.Add(new TrackRow(pager.Tracks[i], i));
        UpdateMeta();
        if (pager.Error is { } error)
            ShellPage.Current?.ShowPageError(Strings.T("Couldn't load more of this playlist"), error, Strings.T("Try Again"), async () =>
            {
                pager.ClearError();
                await LoadMoreAsync();
            });
    }

    /// <summary>After Remove from Playlist: the playlist as the service has it now.</summary>
    public async Task ReloadAsync()
    {
        if (_id is not { } id) return;
        Services.Cache.Remove($"playlist:{id}");
        await LoadAsync(id);
    }

    [RelayCommand]
    public void Play() => Services.Player.Play(Tracks.Select(t => t.Track).ToList(), shuffled: false, context: Context);

    [RelayCommand]
    public void Shuffle() => Services.Player.Play(Tracks.Select(t => t.Track).ToList(), shuffled: true, context: Context);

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

    /// <summary>The service the search asks (the search page's service switch); the main one by default.</summary>
    public ProviderId Service { get; set; } = App.Services.Provider.Id;

    private int _request;

    public Task LoadAsync(string query, SearchScope scope) => Run(async () =>
    {
        var request = ++_request;
        Query = query;
        // "shelf:<token>": a shelf's See All, or a mood's playlists.
        if (query.StartsWith("shelf:", StringComparison.Ordinal))
        {
            var (owner, token) = Services.Resolve(query["shelf:".Length..]);
            var shelf = await Services.Cache.GetAsync(query, () => owner.ShelfAsync(token));
            if (request != _request) return;
            Query = shelf.Title;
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
        var results = await Services.Cache.GetAsync($"search:{searcher.Id.RawValue()}:{scope}:{query}", () => searcher.SearchAsync(query, scope));
        if (request != _request) return;
        Log.Info($"timing: search ({scope}) answered in {started.ElapsedMilliseconds} ms");
        Top = results.Top is { } top && scope == SearchScope.All ? new CardItem(top) : null;
        Songs = results.Tracks.Take(scope == SearchScope.Songs ? 50 : 8).Select((t, i) => new TrackRow(t, i)).ToList();
        var shelves = new List<ShelfModel>();
        if (results.Artists.Count > 0) shelves.Add(ShelfModel.Of("artists", "Artists", ShelfStyle.Artists, results.Artists.Select(MediaItem.Of)));
        if (results.Albums.Count > 0) shelves.Add(ShelfModel.Of("albums", "Albums", ShelfStyle.Carousel, results.Albums.Select(MediaItem.Of)));
        if (results.Playlists.Count > 0) shelves.Add(ShelfModel.Of("playlists", "Playlists", ShelfStyle.Carousel, results.Playlists.Select(MediaItem.Of)));
        Shelves = shelves;
        IsEmpty = results.IsEmpty;
    }, Strings.T("the results"));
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
        Enum.GetValues<ProviderId>().Where(id => _items.Any(i => i.Provider == id)).ToList();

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

    /// <summary>Changes when the library services or any of their accounts do: the page loads again then.</summary>
    public static string Signature => ServiceSets.Accounts(ServiceSets.Library);

    public Task LoadSongsAsync(LibraryKind kind) => Load(kind, cards: false, newestFirst: false);

    public Task LoadCardsAsync(LibraryKind kind, bool newestFirst = false) => Load(kind, cards: true, newestFirst);

    private Task Load(LibraryKind kind, bool cards, bool newestFirst) => Run(async () =>
    {
        _kind = kind;
        _cards = cards;
        _items = [];
        Songs = [];
        Cards = [];
        Summary = "";
        ShownServices = [];
        var services = ServiceSets.Library;
        if (services.Count == 0) throw ProviderException.NotSignedIn();
        // Side by side; one service failing leaves the others' items showing.
        var asks = services.Select(p => LoadAll(p, kind)).ToList();
        var merged = new List<MediaItem>();
        Exception? failure = null;
        var answered = false;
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
                failure ??= e;
                Log.Error($"library ({kind}, {services[i].Id.DisplayName()}): {e.GetType().Name}: {e.Message}");
            }
        }
        if (!answered && failure is not null) throw failure;
        _items = merged;
        if (OnlyService is { } only && !_items.Any(i => i.Provider == only)) OnlyService = null;
        Apply();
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

    /// <summary>The items as shown: found, from the chosen service, in the chosen order.</summary>
    private void Apply()
    {
        var words = Filter;
        var list = _items.Where(i => (OnlyService is null || i.Provider == OnlyService)
            && (words.Length == 0 || Contains(i.Title, words) || Contains(i.Subtitle ?? "", words))).ToList();
        var compare = StringComparer.Create(System.Globalization.CultureInfo.CurrentUICulture, System.Globalization.CompareOptions.IgnoreCase);
        list = Sort switch
        {
            LibrarySort.Title => list.OrderBy(i => i.Title, compare).ToList(),
            LibrarySort.Artist => list.OrderBy(i => i.Subtitle ?? "", compare).ToList(),
            _ => list,
        };
        var services = OnlyService is { } one ? [one] : AllServices;
        var tags = services.Count > 1;
        ShownServices = services;
        if (_cards)
        {
            Cards = list.Select(i => new CardItem(i) { ShowsService = tags }).ToList();
            Summary = _kind == LibraryKind.Artists ? Strings.F("{0} artists", Cards.Count) : Strings.F("{0} albums", Cards.Count);
        }
        else
        {
            var tracks = list.OfType<MediaItem.TrackItem>().Select(t => t.Track).ToList();
            Songs = tracks.Select((t, i) => new TrackRow(t, i) { Service = tags ? t.Provider : null }).ToList();
            Summary = Format.Songs(tracks.Count, tracks.Sum(t => t.Duration ?? 0));
        }
        OnPropertyChanged(nameof(IsNarrowed));
    }

    private static bool Contains(string text, string words) =>
        System.Globalization.CultureInfo.CurrentUICulture.CompareInfo.IndexOf(text, words, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;

    /// <summary>A service's whole list (up to 5000), through the page cache (keyed by service, so its sign-out drops it).</summary>
    private static Task<List<MediaItem>> LoadAll(IMusicProvider service, LibraryKind kind) => Services.Cache.GetAsync($"library:all:{kind}:{service.Id.RawValue()}", async () =>
    {
        var all = new List<MediaItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? next = null;
        var used = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            var page = await service.LibraryAsync(kind, next);
            foreach (var item in page.Items) if (seen.Add(item.Id)) all.Add(item);
            next = page.Continuation is { } c && used.Add(c) ? c : null;
        } while (next is not null && all.Count < 5000);
        return all;
    });

    /// <summary>After Add to / Remove from Library: every library list asks again.</summary>
    public static void Forget() => App.Services.Cache.RemoveWhere(k => k.StartsWith("library:all:", StringComparison.Ordinal));
}
