using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>An artist across services: the portrait up to the top edge, fading into the page, and the music from every
/// service the listener can use ("All", merged) or from one of them (ArtistPage.swift).</summary>
public sealed class ArtistPage : Page
{
    private const double Tall = 470;
    private readonly PaletteWash _wash = new();
    private readonly Artist _artist;
    private readonly ArtistHub _hub;
    private Control? _portrait;
    private PageTint _tint = new(null);
    private Panel? _host;
    private string? _colored;
    /// <summary>The service chosen in the switcher; null for All.</summary>
    private ProviderId? _source;
    private bool _allSongs, _due;

    public ArtistPage(Artist artist)
    {
        _artist = artist;
        _hub = new ArtistHub(Model, artist);
        // Two services arriving together redraw the page once.
        _hub.Changed += () =>
        {
            if (_due) return;
            _due = true;
            Dispatcher.UIThread.Post(() => { _due = false; Put(); }, DispatcherPriority.Background);
        };
    }

    private Artist Shown => _hub.OriginDetail?.Artist is { Name.Length: > 0 } own ? own : _artist;

    protected override string Title => Shown.Name;
    protected override double TitleAfter => Tall - 130;
    protected override double TopRoom => 0;
    protected override Control MakeBackdrop() => _wash;
    protected override IEnumerable<Control> Actions() { yield return Glassy.Item("ellipsis", from => Menus.Show(from, MediaItem.Of(Shown)), L.T("More")); }

    protected override void Build() => Body.Children.Add(Parts.Loading(() => Model.ArtistAsync(_artist), Content, Model.Cached<ArtistDetail>("artist:" + _artist.Id)));

    private Control Content(ArtistDetail detail)
    {
        _host = new Panel();
        _hub.Start(detail);
        TitleChanged();
        Put();
        return _host;
    }

    private void Put()
    {
        if (_host is null || _hub.OriginDetail is null) return;
        if (_source is { } gone && !_hub.Loaded.Contains(gone)) _source = null;
        var artwork = (_source is { } one ? _hub.Detail(one)?.Artist.Artwork : null) ?? _hub.OriginDetail.Artist.Artwork ?? _artist.Artwork
            ?? _hub.Loaded.Select(s => _hub.Detail(s)?.Artist.Artwork).FirstOrDefault(a => a is not null);
        if (ArtworkLoader.AddressOf(artwork, 64)?.ToString() is var picture && picture != _colored)
        {
            _colored = picture;
            if (ArtworkPalette.Cached(artwork) is { } known) { _tint = new PageTint(known); _wash.Set(known, atOnce: true); }
            else Color(artwork, picture);
        }
        _host.Children.Clear();
        _host.Children.Add(Write(new View(_hub, _source), artwork));
    }

    private async void Color(Artwork? artwork, string? picture)
    {
        if (await ArtworkPalette.LoadAsync(artwork) is not { } palette || picture != _colored) return;
        _tint = new PageTint(palette);
        _wash.Set(palette);
        Put();
    }

    // MARK: What the page shows

    /// <summary>The lists for the chosen source: one service's page as it is, or every service's merged.</summary>
    private sealed class View
    {
        public string Name { get; }
        public IReadOnlyList<ProviderId> Services { get; }
        public PlaybackContext Context { get; }
        public IReadOnlyList<ArtistStats.Stat> Stats { get; }
        public IReadOnlyList<ArtistMerge.Song> Songs { get; } = [];
        public IReadOnlyList<ArtistMerge.Release> Albums { get; } = [];
        public IReadOnlyList<ArtistMerge.Release> Singles { get; } = [];
        public IReadOnlyList<ArtistMerge.Release> AppearsOn { get; } = [];
        public IReadOnlyList<Playlist> Playlists { get; } = [];
        public IReadOnlyList<Artist> Related { get; } = [];
        public (string Text, ProviderId Service)? Bio { get; }
        public (string Seed, ProviderId Service)? Radio { get; }
        public IReadOnlyList<Track> SoundCloudTracks { get; } = [];
        public IReadOnlyList<Playlist> SoundCloudPlaylists { get; } = [];
        /// <summary>More than one service in the lists: rows and cards say where they play from.</summary>
        public bool ShowsTags { get; }

        public View(ArtistHub hub, ProviderId? source)
        {
            var origin = hub.OriginDetail?.Artist ?? hub.Origin;
            Name = origin.Name.Length == 0 ? hub.Origin.Name : origin.Name;
            Services = source is { } one ? [one] : hub.Loaded;
            var details = Services.Select(hub.Detail).OfType<ArtistDetail>().ToList();
            Context = PlaybackContext.ForArtist(source is null ? origin : details.FirstOrDefault()?.Artist ?? origin);
            Stats = [.. details.Select(ArtistStats.For).OfType<ArtistStats.Stat>()];
            if (details.FirstOrDefault(d => !string.IsNullOrEmpty(d.Bio)) is { } told) Bio = (told.Bio!, told.Artist.Provider);
            if (details.FirstOrDefault(d => d.RadioSeed is not null) is { } tuned) Radio = (tuned.RadioSeed!, tuned.Artist.Provider);
            if (details.Count <= 1)
            {
                if (details.FirstOrDefault() is not { } d) return;
                Songs = ArtistMerge.TopSongs([(d.Artist.Provider, d.TopTracks)]);
                Albums = Alone(d.Albums);
                Singles = Alone(d.Singles);
                AppearsOn = Alone(d.AppearsOn);
                (Playlists, Related) = (d.Playlists, d.Related);
                return;
            }
            ShowsTags = true;
            var soundCloud = details.FirstOrDefault(d => d.Artist.Provider == ProviderId.SoundCloud);
            var others = details.Where(d => d.Artist.Provider != ProviderId.SoundCloud).ToList();
            // The Main Service's copy of a song or release is the one shown.
            details = new OpenMusic.Core.Library.MainService(AppModel.Current.MainService.Main, Only: false).Shown(details, d => d.Artist.Provider);
            Songs = [.. ArtistMerge.TopSongs(details.Select(d => (d.Artist.Provider, d.TopTracks))).Take(25)];
            Albums = ArtistMerge.Releases(details.Select(d => d.Albums));
            Singles = ArtistMerge.Releases(details.Select(d => d.Singles), Albums.Select(a => ArtistMerge.ReleaseKey(a.Album)).ToHashSet());
            AppearsOn = ArtistMerge.Releases(details.Select(d => d.AppearsOn));
            Related = [.. ArtistMerge.Related([.. details.Select(d => d.Related)], Name).Take(24)];
            Playlists = ArtistMerge.Playlists(others.Select(d => d.Playlists));
            if (soundCloud is null || others.Count == 0) return;
            // SoundCloud's own: uploads no other service has (and Top Songs didn't take), and its playlists.
            var elsewhere = others.SelectMany(d => d.TopTracks.Select(ArtistMerge.SongKey)).ToHashSet();
            var shown = Songs.Take(10).Select(s => s.Key).ToHashSet();
            SoundCloudTracks = [.. soundCloud.TopTracks.Where(t => ArtistMerge.SongKey(t) is var k && !elsewhere.Contains(k) && !shown.Contains(k)).Take(8)];
            SoundCloudPlaylists = soundCloud.Playlists;

            static List<ArtistMerge.Release> Alone(IReadOnlyList<Album> albums) => [.. albums.Select(a => new ArtistMerge.Release(a, []))];
        }
    }

    /// <summary>"12M monthly listeners", "1.2K followers" in the app's language.</summary>
    private static string Words(ArtistStats.Stat stat)
    {
        var what = stat.Kind switch { ArtistStats.StatKind.MonthlyListeners => "monthly listeners", ArtistStats.StatKind.Subscribers => "subscribers", _ => "followers" };
        // A small number is said in full: its word has a form of its own for one and for a few.
        if (stat.Count < 1000) return L.F("%lld " + what, stat.Count);
        var (thousand, million, billion) = L.Culture.TwoLetterISOLanguageName switch { "de" => (" Tsd.", " Mio.", " Mrd."), "pl" => (" tys.", " mln", " mld"), _ => ("K", "M", "B") };
        var (n, unit) = stat.Count switch { >= 1_000_000_000 => (stat.Count / 1e9, billion), >= 1_000_000 => (stat.Count / 1e6, million), _ => (stat.Count / 1e3, thousand) };
        return L.F("%@ " + what, n.ToString(n >= 100 ? "0" : "0.#", L.Culture) + unit);
    }

    // MARK: Views

    private Control Write(View view, Artwork? artwork)
    {
        var mask = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new(Colors.Black, 0), new(Colors.Black, 0.45), new(Colors.Black.Fade(0.55), 0.72), new(Colors.Transparent, 1) },
        };
        _portrait = new Panel { Height = Tall, ClipToBounds = true, OpacityMask = mask, Children = { new ArtworkView(artwork) { CornerRadius = 0, Placeholder = "music.mic" } } };
        var name = new TextBlock
        {
            Text = view.Name, FontSize = 46, LineHeight = 56, FontWeight = FontWeight.Bold, Foreground = Look.Label, TextWrapping = TextWrapping.Wrap, MaxLines = 2, LetterSpacing = Ui.Tracking(46),
        };
        var stats = new WrapPanel { ItemSpacing = 14, LineSpacing = 4 };
        foreach (var stat in view.Stats) stats.Children.Add(Ui.Row(6, Parts.ServiceMark(stat.Service), Ui.Text(Words(stat), Style.Subheadline, Look.Secondary, FontWeight.SemiBold)));
        var hero = Ui.Layers(_portrait, Ui.Column(8, name, view.Stats.Count == 0 ? null : stats).Pad(Ui.Gutter, 0, Ui.Gutter, 4).Bottom()).Frame(height: Tall);

        var tracks = view.Songs.Select(s => s.Track).ToList();
        var playable = tracks.Where(t => t.IsPlayable).ToList();
        var context = view.Context;
        var controls = Parts.PlayButtons(_tint, () => Model.Player.CurrentContext == context, () => Model.Play(playable, context), () => Model.Play(playable, context, shuffled: true), playable.Count > 0);
        if (controls is Stack buttons)
        {
            if (view.Radio is var (seed, service) && Model.Can(ProviderCapabilities.Radio, service))
                buttons.Children.Add(Round("dot.radiowaves.left.and.right", L.T("Start Radio"), _ => Model.StartRadio(seed, service, view.Name)));
            if (FollowButton(view) is { } follow) buttons.Children.Add(follow);
        }

        var column = Ui.Column(0, hero, controls.Pad(0, 14, 0, 0));
        if (_hub.Switcher.Count > 1) column.Children.Add(Switcher().Pad(0, 20, 0, 0));
        column.Children.Add(Sections(view, tracks).Pad(0, 30, 0, 0));
        return column;
    }

    private Press Round(string icon, string name, Action<Control> tapped)
    {
        var press = new Press { Shrink = 0.92, Child = Ui.Rounded(Ui.Icon(icon, 20, _tint.Accent).Center(), Look.Fill, 25).Frame(50, 50) }.Named(name);
        press.OnTap = () => tapped(press);
        return press;
    }

    /// <summary>One service: a toggle. "All": a menu with each service the listener can follow on.</summary>
    private Control? FollowButton(View view)
    {
        var services = view.Services.Where(_hub.CanFollow).ToList();
        if (services.Count == 0) return null;
        var all = services.All(s => _hub.IsFollowed(s) == true);
        return Round(all ? "person.crop.circle.badge.checkmark" : "person.crop.circle.badge.plus", L.T(all ? "Following" : "Follow"), from =>
        {
            if (services.Count == 1) { Haptics.Impact(); _hub.ToggleFollow(services[0]); return; }
            Menus.Show(from, [.. services.Select(s => _hub.IsFollowed(s) == true
                ? new MenuLine(L.F("Unfollow on %@", s.DisplayName()), "person.crop.circle.badge.minus", () => _hub.ToggleFollow(s))
                : new MenuLine(L.F("Follow on %@", s.DisplayName()), "person.crop.circle.badge.plus", () => _hub.ToggleFollow(s)))]);
        });
    }

    private Control Switcher()
    {
        var row = Ui.Row(8, Parts.ServiceChip(L.T("All"), null, _source is null, false, _tint, () => Pick(null)));
        foreach (var service in _hub.Switcher) row.Children.Add(Parts.ServiceChip(service.DisplayName(), service, _source == service, _hub.Detail(service) is null, _tint, () => Pick(service)));
        return Parts.Sideways(row);

        void Pick(ProviderId? service)
        {
            _source = service;
            Put();
        }
    }

    private Control Sections(View view, IReadOnlyList<Track> tracks)
    {
        var sections = new Stack { Spacing = 36 };
        var context = view.Context;
        if (view.Songs.Count > 0)
        {
            var songs = new Stack();
            for (var i = 0; i < Math.Min(_allSongs ? 25 : 10, tracks.Count); i++)
            {
                var at = i;
                songs.Children.Add(Parts.SongRow(tracks[i], () => Model.Play(tracks, context, at), subtitle: tracks[i].Album?.Title, service: view.ShowsTags ? tracks[i].Provider : null, duration: true, accent: _tint.Accent, rank: i + 1));
            }
            var more = tracks.Count > 10 ? Parts.TextButton(L.T(_allSongs ? "Show Less" : "Show More"), () => { _allSongs = !_allSongs; Put(); }, _tint.Accent).Center() : null;
            sections.Children.Add(Ui.Column(8, Parts.SectionHeader(L.T("Top Songs"), trailing: more), songs));
        }
        Releases(L.T("Albums"), view.Albums);
        Releases(L.T("Singles & EPs"), view.Singles);
        if (view.Playlists.Count > 0) sections.Children.Add(Ui.Column(14, Parts.SectionHeader(L.T("Playlists")), Cards(view.Playlists)));
        if (view.SoundCloudTracks.Count > 0 || view.SoundCloudPlaylists.Count > 0)
        {
            var own = Ui.Column(0, Parts.SectionHeader(L.T("More on SoundCloud"), trailing: Parts.ServiceMark(ProviderId.SoundCloud, 24)).Pad(0, 0, 0, 8));
            for (var i = 0; i < view.SoundCloudTracks.Count; i++)
            {
                var at = i;
                own.Children.Add(Parts.SongRow(view.SoundCloudTracks[i], () => Model.Play(view.SoundCloudTracks, context, at), subtitle: view.SoundCloudTracks[i].ArtistLine, accent: _tint.Accent));
            }
            if (view.SoundCloudPlaylists.Count > 0) own.Children.Add(Cards(view.SoundCloudPlaylists).Pad(0, 14, 0, 0));
            sections.Children.Add(own);
        }
        Releases(L.T("Appears On"), view.AppearsOn);
        if (view.Related.Count > 0)
            sections.Children.Add(Ui.Column(14, Parts.SectionHeader(L.T("Similar Artists")), Parts.Carousel(view.Related.Count, 120, 150, i => Parts.ArtistCircle(view.Related[i]))));
        if (view.Bio is var (text, from))
        {
            var bio = Ui.Text(text, Style.Body, lines: 5);
            sections.Children.Add(Ui.Column(10, Parts.SectionHeader(L.F("About %@", view.Name)),
                new Press
                {
                    Shrink = 1, OnTap = () => bio.MaxLines = bio.MaxLines == 5 ? 0 : 5,
                    Child = Ui.Rounded(Ui.Column(10, bio, view.ShowsTags ? Parts.ServiceTag(from).At(HorizontalAlignment.Left) : null), Look.Fill, 18, new Thickness(16)),
                }.PadX(Ui.Gutter)));
        }
        return sections;

        static Control Cards(IReadOnlyList<Playlist> playlists) => Parts.Carousel(playlists.Count, 160, 160 + Parts.CardText, i => Parts.MediaCard(MediaItem.Of(playlists[i])));

        void Releases(string title, IReadOnlyList<ArtistMerge.Release> albums)
        {
            if (albums.Count > 0)
                sections.Children.Add(Ui.Column(14, Parts.SectionHeader(title), Parts.Carousel(albums.Count, 160, 160 + 48, i => Parts.ReleaseCard(albums[i].Album, others: view.ShowsTags ? albums[i].Others : null), 16)));
        }
    }

    protected override void Place(double y)
    {
        base.Place(y);
        // The portrait moves at 60 % of the page's speed.
        if (_portrait is not null && !Motion.Reduced) _portrait.RenderTransform = new TranslateTransform(0, Math.Max(0, y) * 0.4);
    }
}
