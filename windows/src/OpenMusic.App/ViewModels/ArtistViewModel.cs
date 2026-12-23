using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.ViewModels;

/// <summary>
/// An artist across services (ArtistPage.swift): the music from every service the listener can use, "All" (merged), or
/// one of them. Each service arrives on its own (<see cref="ArtistHub"/>); <see cref="Redrawn"/> fires when the lists
/// change.
/// </summary>
public sealed partial class ArtistViewModel : PageViewModel
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial Uri? Artwork { get; set; }
    [ObservableProperty] public partial string Bio { get; set; } = "";
    [ObservableProperty] public partial string BioTitle { get; set; } = "";
    [ObservableProperty] public partial bool HasRadio { get; set; }
    [ObservableProperty] public partial bool CanPlay { get; set; }

    public ArtistHub? Hub { get; private set; }
    /// <summary>The chosen source: null for All, or one service.</summary>
    public ProviderId? Source { get; private set; }
    /// <summary>The source shown: All when the chosen service isn't there (any more).</summary>
    public ProviderId? EffectiveSource => Source is { } id && Hub?.LoadedServices.Contains(id) == true ? id : null;

    /// <summary>The services the lists come from.</summary>
    public IReadOnlyList<ProviderId> ViewServices { get; private set; } = [];
    /// <summary>More than one service in the lists: rows and cards say where they play from.</summary>
    public bool ShowsTags { get; private set; }
    public IReadOnlyList<ArtistStats.Stat> Stats { get; private set; } = [];
    /// <summary>Every top song (up to 25 merged); the page shows 10, or all after Show More.</summary>
    public IReadOnlyList<ArtistMerge.Song> Songs { get; private set; } = [];
    public IReadOnlyList<ShelfModel> Shelves { get; private set; } = [];
    public PlaybackContext? Context { get; private set; }
    public bool ShowsAllSongs { get; set; }

    /// <summary>The lists changed (a service arrived, another source, a follow).</summary>
    public event Action? Redrawn;

    private (string Seed, ProviderId Service)? _radio;
    private Artist? _contextArtist;
    public Artist? Artist => _contextArtist;

    /// <summary>The songs Play plays: the merged list's, playable ones only.</summary>
    public List<Track> Playable => Songs.Select(s => s.Track).Where(t => t.IsPlayable).ToList();

    /// <summary>The rows shown: the first 10 or 25 songs, ranked, with their service's mark when the lists mix services.</summary>
    public IReadOnlyList<TrackRow> TopTracks => Songs.Take(ShowsAllSongs ? 25 : 10)
        .Select((s, i) => new TrackRow(s.Track, i) { Service = ShowsTags ? s.Track.Provider : null }).ToList();

    public Task LoadAsync(string id, bool force = false) => Run(async () =>
    {
        if (Hub?.OriginPageId != id)
        {
            if (Hub is { } old) old.Changed -= Rebuild;
            Hub = new ArtistHub(id);
            Hub.Changed += Rebuild;
            Source = null;
            ShowsAllSongs = false;
            Rebuild();
        }
        await Hub.LoadAsync(force);
        Rebuild();
        // Nothing from any service: say so in the InfoBar, with Try Again.
        if (Hub.Failure is { } failure) throw new InvalidOperationException(failure);
    }, Strings.T("this artist"));

    public void Choose(ProviderId? source)
    {
        Source = source;
        Rebuild();
    }

    /// <summary>Works out the lists for the chosen source: one service's page as it is, or every service's merged
    /// (ArtistPage.swift's <c>ArtistView</c>).</summary>
    private void Rebuild()
    {
        if (Hub is not { } hub) return;
        var source = EffectiveSource;
        var originArtist = hub.OriginDetail?.Artist;
        ViewServices = source is { } one ? [one] : hub.LoadedServices;
        var details = ViewServices.Select(hub.Detail).OfType<ArtistDetail>().ToList();
        var first = originArtist ?? details.FirstOrDefault()?.Artist;
        Name = first?.Name ?? "";
        _contextArtist = source is null ? first : details.FirstOrDefault()?.Artist ?? first;
        Context = _contextArtist is { } c ? PlaybackContext.ForArtist(c) : null;
        Stats = details.Select(ArtistStats.For).OfType<ArtistStats.Stat>().ToList();
        // The portrait: the chosen service's, else the page's own service's, else the first one found.
        var art = (source is { } s ? hub.Detail(s)?.Artist.Artwork : null) ?? originArtist?.Artwork
            ?? hub.LoadedServices.Select(x => hub.Detail(x)?.Artist.Artwork).FirstOrDefault(a => a is not null);
        Artwork = art?.Url(900);
        var bio = details.FirstOrDefault(d => !string.IsNullOrEmpty(d.Bio));
        Bio = bio?.Bio ?? "";
        BioTitle = Name.Length > 0 ? Strings.F("About {0}", Name) : Strings.T("About");
        _radio = details.FirstOrDefault(d => d.RadioSeed is not null) is { } r ? (r.RadioSeed!, r.Artist.Provider) : null;
        HasRadio = _radio is { } radio && App.Services.ProviderFor(radio.Service).Capabilities.HasFlag(ProviderCapabilities.Radio);

        var shelves = new List<ShelfModel>();
        ShowsTags = details.Count > 1;
        if (details.Count <= 1)
        {
            if (details.FirstOrDefault() is { } d)
            {
                Songs = ArtistMerge.TopSongs([(d.Artist.Provider, d.TopTracks)]);
                Releases(shelves, "albums", Strings.T("Albums"), d.Albums.Select(a => new ArtistMerge.Release(a, [])));
                Releases(shelves, "singles", Strings.T("Singles & EPs"), d.Singles.Select(a => new ArtistMerge.Release(a, [])));
                Items(shelves, "playlists", Strings.T("Playlists"), ShelfStyle.Carousel, d.Playlists.Select(MediaItem.Of));
                Releases(shelves, "appears", Strings.T("Appears On"), d.AppearsOn.Select(a => new ArtistMerge.Release(a, [])));
                Items(shelves, "related", Strings.T("Similar Artists"), ShelfStyle.Artists, d.Related.Select(MediaItem.Of));
            }
            else Songs = [];
        }
        else
        {
            var soundCloud = details.FirstOrDefault(d => d.Artist.Provider == ProviderId.SoundCloud);
            var others = details.Where(d => d.Artist.Provider != ProviderId.SoundCloud).ToList();
            // The Main Service's copy of a song or release is the one shown.
            details = new OpenMusic.Core.Library.MainService(App.Services.MainService.Main, Only: false).Shown(details, d => d.Artist.Provider);
            Songs = ArtistMerge.TopSongs(details.Select(d => (d.Artist.Provider, d.TopTracks))).Take(25).ToList();
            var albums = ArtistMerge.Releases(details.Select(d => d.Albums));
            var singles = ArtistMerge.Releases(details.Select(d => d.Singles), albums.Select(a => ArtistMerge.ReleaseKey(a.Album)).ToHashSet());
            Releases(shelves, "albums", Strings.T("Albums"), albums);
            Releases(shelves, "singles", Strings.T("Singles & EPs"), singles);
            Items(shelves, "playlists", Strings.T("Playlists"), ShelfStyle.Carousel, ArtistMerge.Playlists(others.Select(d => d.Playlists)).Select(MediaItem.Of));
            if (soundCloud is not null && others.Count > 0)
            {
                // SoundCloud's own: uploads no other service has (and Top Songs didn't take), and its playlists.
                var elsewhere = others.SelectMany(d => d.TopTracks.Select(ArtistMerge.SongKey)).ToHashSet();
                var shown = Songs.Take(10).Select(x => x.Key).ToHashSet();
                var uploads = soundCloud.TopTracks.Where(t => ArtistMerge.SongKey(t) is var k && !elsewhere.Contains(k) && !shown.Contains(k)).Take(8);
                Items(shelves, "soundcloud", Strings.T("More on SoundCloud"), ShelfStyle.TrackList, uploads.Select(MediaItem.Of));
                Items(shelves, "soundcloud-playlists", Strings.T("Playlists") + " · SoundCloud", ShelfStyle.Carousel, soundCloud.Playlists.Select(MediaItem.Of));
            }
            Releases(shelves, "appears", Strings.T("Appears On"), ArtistMerge.Releases(details.Select(d => d.AppearsOn)));
            Items(shelves, "related", Strings.T("Similar Artists"), ShelfStyle.Artists,
                ArtistMerge.Related(details.Select(d => d.Related).ToList(), Name).Take(24).Select(MediaItem.Of));
        }
        Shelves = shelves;
        CanPlay = Playable.Count > 0;
        Redrawn?.Invoke();
    }

    private void Releases(List<ShelfModel> shelves, string id, string title, IEnumerable<ArtistMerge.Release> releases)
    {
        var list = releases.ToList();
        if (list.Count == 0) return;
        var byId = list.ToDictionary(r => MediaItem.Of(r.Album).Id, r => r);
        var tags = ShowsTags;
        shelves.Add(new ShelfModel(new Shelf(id, title, ShelfStyle.Carousel, list.Select(r => MediaItem.Of(r.Album)).ToList()), item =>
            new CardItem(item) { Marks = tags && byId.TryGetValue(item.Id, out var r) ? [r.Album.Provider, .. r.Others.Select(o => o.Provider)] : [] }));
    }

    private static void Items(List<ShelfModel> shelves, string id, string title, ShelfStyle style, IEnumerable<MediaItem> items)
    {
        var list = items.ToList();
        if (list.Count > 0) shelves.Add(ShelfModel.Of(id, title, style, list));
    }

    /// <summary>"12.3M monthly listeners", "1.2K followers" in the app's language.</summary>
    public static string StatText(ArtistStats.Stat stat)
    {
        var n = new Counted(stat.Count, Compact(stat.Count));
        return stat.Kind switch
        {
            ArtistStats.StatKind.MonthlyListeners => Strings.F("{0} monthly listeners", n),
            ArtistStats.StatKind.Subscribers => Strings.F("{0} subscribers", n),
            _ => Strings.F("{0} followers", n),
        };
    }

    /// <summary>In the app's language, not the Windows region's (FRAGE-06): "27.4M" in English, "27,4M" in German, as
    /// the artist cards and the phones have it.</summary>
    internal static string Compact(int n)
    {
        var culture = CultureInfo.CurrentUICulture;
        return n switch
        {
            >= 1_000_000_000 => (n / 1e9).ToString("0.#", culture) + "B",
            >= 1_000_000 => (n / 1e6).ToString("0.#", culture) + "M",
            >= 1_000 => (n / 1e3).ToString("0.#", culture) + "K",
            _ => n.ToString(culture),
        };
    }

    [RelayCommand]
    public void Play() => Services.Player.Play(Playable, shuffled: false, context: Context);

    [RelayCommand]
    public void Shuffle() => Services.Player.Play(Playable, shuffled: true, context: Context);

    [RelayCommand]
    public async Task Radio()
    {
        if (_radio is { } radio) await MediaMenus.StartSeedRadioAsync(radio.Seed, Name, Artwork, "artist", radio.Service);
    }

    /// <summary>The services the listener can follow the artist on, among those shown.</summary>
    public IReadOnlyList<ProviderId> FollowServices => Hub is { } hub ? ViewServices.Where(hub.CanFollow).ToList() : [];
}
