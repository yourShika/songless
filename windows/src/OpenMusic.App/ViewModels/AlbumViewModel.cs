using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Devices;

namespace OpenMusic.App.ViewModels;

/// <summary>
/// An album, and the same album on the listener's other services (DetailPages.swift's AlbumPage with AlbumLinks.swift):
/// the page opens with its own service's copy, looks for copies elsewhere (the same title, an artist of the same name
/// and as many songs; remembered in <see cref="ServiceLinks.Albums"/>), and a chip per service shows and plays that copy.
/// </summary>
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

    private string? _originId;
    private AlbumDetail? _origin;
    private int _generation;
    private readonly Dictionary<ProviderId, Album> _copies = [];
    private readonly Dictionary<ProviderId, AlbumDetail> _loaded = [];

    /// <summary>The service whose copy is shown.</summary>
    public ProviderId? Shown { get; private set; }
    /// <summary>The service whose copy is loading after its chip was chosen.</summary>
    public ProviderId? Switching { get; private set; }

    /// <summary>The album's own service, then each other one that has it.</summary>
    public IReadOnlyList<ProviderId> ChipServices => _origin is { } o
        ? [o.Album.Provider, .. App.Services.Providers.Select(p => p.Id).Where(_copies.ContainsKey)]
        : [];

    /// <summary>The copies found or a chip changed.</summary>
    public event Action? ChipsChanged;
    /// <summary>Another copy is shown (the songs, the cover, the more-by shelf).</summary>
    public event Action? ShownChanged;

    public AlbumViewModel() => PlayState = new ListPlayState(() => Tracks.Select(t => t.Track.Id).ToHashSet(), Play);

    public Task LoadAsync(string id) => Run(async () =>
    {
        var generation = ++_generation;
        var (service, raw) = Services.Resolve(id);
        var origin = await Services.Cache.GetAsync($"album:{id}", () => service.KeptAlbumAsync(raw));
        if (generation != _generation) return;
        if (_originId != id)
        {
            _copies.Clear();
            _loaded.Clear();
        }
        _originId = id;
        _origin = origin;
        Show(origin);
        ChipsChanged?.Invoke();
        // The copies arrive while the page shows.
        _ = FindCopiesAsync(origin, generation);
    }, Strings.T("this album"), Services.Resolve(id).Provider.Id);

    /// <summary>F5: the copy shown as its service has it now. When that fails, what's shown and kept stays.</summary>
    public Task RefreshAsync()
    {
        if (_origin is not { } origin || _originId is not { } id) return Retry?.Invoke() ?? Task.CompletedTask;
        var asked = Shown ?? origin.Album.Provider;
        var own = asked == origin.Album.Provider;
        if (!own) id = AppServices.PageId(asked, _copies[asked].ProviderID);
        var (service, raw) = Services.Resolve(id);
        return Run(async () =>
        {
            var detail = await Services.Cache.LoadAsync($"album:{id}", () => service.KeptAlbumAsync(raw, fresh: true));
            // Another album, or meanwhile another copy of it.
            if (_origin != origin) return;
            if (own) _origin = detail;
            else _loaded[asked] = detail;
            if (Shown == asked) Show(detail);
        }, Strings.T("this album"), asked);
    }

    private void Show(AlbumDetail detail)
    {
        var a = detail.Album;
        Shown = a.Provider;
        Album = a;
        Title = a.Title;
        ArtistName = a.ArtistLine;
        Artwork = a.Artwork?.Url(600);
        var genre = a.Extra.GetValueOrDefault("genre");
        var minutes = (int)(detail.Tracks.Sum(t => t.Duration ?? 0) / 60);
        Meta = string.Join(" · ", new[] { Format.AlbumKind(a.Kind), genre, a.Year?.ToString(CultureInfo.InvariantCulture),
            detail.Tracks.Count > 0 ? Format.SongCount(detail.Tracks.Count) + ", " + Strings.F("{0} min", minutes) : null }.Where(x => !string.IsNullOrEmpty(x)));
        Summary = detail.Summary ?? "";
        Footnote = detail.Footnote ?? "";
        Tracks = detail.Tracks.Select((t, i) => new TrackRow(t, i, showNumber: true) { ShowArtist = t.ArtistLine != a.ArtistLine }).ToList();
        MoreByArtist = detail.MoreByArtist.Count == 0 ? null
            : ShelfModel.Of($"more-{a.Id}", Strings.F("More by {0}", a.Artists.FirstOrDefault()?.Name ?? a.ArtistLine), ShelfStyle.Carousel, detail.MoreByArtist.Select(MediaItem.Of));
        OnPropertyChanged(nameof(Context));
        PlayState.Update();
        ShownChanged?.Invoke();
    }

    /// <summary>Shows the copy from <paramref name="service"/> (loading it the first time).</summary>
    public async Task SelectAsync(ProviderId service)
    {
        if (_origin is not { } origin || Shown == service || Switching is not null) return;
        if (service == origin.Album.Provider)
        {
            Show(origin);
            ChipsChanged?.Invoke();
            return;
        }
        if (_loaded.TryGetValue(service, out var ready))
        {
            Show(ready);
            ChipsChanged?.Invoke();
            return;
        }
        if (!_copies.TryGetValue(service, out var copy)) return;
        Switching = service;
        ChipsChanged?.Invoke();
        try
        {
            var provider = App.Services.ProviderFor(service);
            var detail = await Services.Cache.GetAsync($"album:{AppServices.PageId(service, copy.ProviderID)}", () => provider.KeptAlbumAsync(copy.ProviderID));
            _loaded[service] = detail;
            if (_origin == origin) Show(detail);
        }
        catch (Exception e)
        {
            Log.Error($"album copy ({service.DisplayName()}): {e.GetType().Name}: {e.Message}");
            ShellPage.Current.ShowNotice(Friendly(e, service), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error);
        }
        finally
        {
            Switching = null;
            ChipsChanged?.Invoke();
        }
    }

    /// <summary>Looks for the album on the other services the listener can use, all at once.</summary>
    private async Task FindCopiesAsync(AlbumDetail origin, int generation)
    {
        var count = origin.Tracks.Count;
        if (count == 0) return;
        var others = ServiceSets.Browse(ProviderCapabilities.Search).Where(p => p.Id != origin.Album.Provider).ToList();
        await Task.WhenAll(others.Select(async provider =>
        {
            var copy = await FindAsync(origin.Album, count, provider);
            if (copy is null || generation != _generation) return;
            _copies[provider.Id] = copy;
            ChipsChanged?.Invoke();
        }));
    }

    /// <summary>The album on <paramref name="provider"/> with <paramref name="trackCount"/> songs, or null. A candidate
    /// whose count the search didn't give is loaded (through the page cache, so choosing it is instant). A failed search
    /// isn't remembered.</summary>
    private static async Task<Album?> FindAsync(Album album, int trackCount, IMusicProvider provider)
    {
        switch (ServiceLinks.Albums.Lookup(album.Id, provider.Id))
        {
            case LinkLookup<Album>.Found(var found, _): return found;
            case LinkLookup<Album>.Missing: return null;
        }
        SearchResults results;
        try
        {
            results = await provider.SearchAsync(AlbumLinks.Query(album), SearchScope.Albums);
        }
        catch (Exception e)
        {
            Log.Error($"album link ({provider.Id.DisplayName()}): {e.GetType().Name}: {e.Message}");
            return null;
        }
        Album? match = null;
        foreach (var candidate in results.Albums.Where(c => AlbumLinks.TitleMatches(c.Title, album.Title) && AlbumLinks.ArtistMatches(c, album)).Take(4))
        {
            if (candidate.TrackCount is { } n)
            {
                if (n == trackCount) { match = candidate; break; }
                continue;
            }
            try
            {
                var detail = await App.Services.Cache.GetAsync($"album:{AppServices.PageId(provider.Id, candidate.ProviderID)}", () => provider.KeptAlbumAsync(candidate.ProviderID));
                if (detail.Tracks.Count == trackCount) { match = candidate; break; }
            }
            catch (Exception)
            {
                // Not this one.
            }
        }
        ServiceLinks.Albums.Save(match is { } m ? (m, 100) : null, album.Id, provider.Id, match is { } b ? (album, b.Id, album.Provider) : null);
        return match;
    }

    [RelayCommand]
    public void Play() => Services.Player.Play(Tracks.Select(t => t.Track).ToList(), shuffled: false, context: Context);

    [RelayCommand]
    public void Shuffle() => Services.Player.Play(Tracks.Select(t => t.Track).ToList(), shuffled: true, context: Context);

    public void OpenArtist()
    {
        if (Album?.Artists.FirstOrDefault(a => a.Id is not null)?.Id is { } id) ShellPage.Current.Navigate("artist", AppServices.PageId(Album.Provider, id));
    }
}
