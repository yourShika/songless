using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>A page in the colors of its cover: the cover large in the middle, which grows a little when the page is pulled
/// and falls behind when it scrolls (CoverHeader, CoverColors).</summary>
public abstract class CoverPage : Page
{
    private const double Side = 270;
    private readonly PaletteWash _wash = new();
    private Control? _cover;
    private Artwork? _colored;

    protected PageTint Tint { get; private set; } = new(null);
    protected override double TitleAfter => Side + 60;
    protected override Control MakeBackdrop() => _wash;

    /// <summary>Takes the page's colors from the cover, then writes the page in them.</summary>
    protected async void ColorFrom(Artwork? artwork, Action write)
    {
        if (ArtworkPalette.Cached(artwork) is { } known)
        {
            (_colored, Tint) = (artwork, new PageTint(known));
            _wash.Set(known, atOnce: true);
            write();
            return;
        }
        write();
        if (artwork is null || Equals(_colored, artwork)) return;
        _colored = artwork;
        if (await ArtworkPalette.LoadAsync(artwork) is not { } palette) return;
        Tint = new PageTint(palette);
        _wash.Set(palette);
        write();
    }

    protected Control Header(Control cover, string title, string? artist, Action? openArtist, string? meta, Control? marks = null)
    {
        var glow = Tint.Palette?.Colors[4] ?? Colors.Black;
        _cover = new Border
        {
            Width = Side, Height = Side, CornerRadius = new CornerRadius(14), HorizontalAlignment = HorizontalAlignment.Center, Child = cover, RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 44, OffsetY = 14, Color = glow.Fade(0.6) }, [new BoxShadow { Blur = 14, OffsetY = 4, Color = Colors.Black.Fade(0.2) }]),
        };
        Control? link = null;
        if (!string.IsNullOrEmpty(artist))
        {
            var name = Ui.Text(artist, Style.Title3, Tint.Accent, FontWeight.SemiBold, 2).Centered();
            link = openArtist is null ? name : new Press { Child = Ui.Row(4, name, Ui.Icon("chevron.right", 13, Tint.Accent)).Center(), OnTap = openArtist, Shrink = 1, Dim = 0.6 }.Center();
        }
        return Ui.Column(6, _cover.Pad(0, 0, 0, 18), Ui.Text(title, Style.Title2, weight: FontWeight.Bold, lines: 3).Centered(), link,
            string.IsNullOrEmpty(meta) && marks is null ? null : Ui.Row(6, marks, Ui.Text(meta, Style.Footnote, Look.Secondary, FontWeight.SemiBold)).Center()).Pad(Ui.Gutter, 12, Ui.Gutter, 18);
    }

    protected override void Place(double y)
    {
        base.Place(y);
        if (_cover is null) return;
        var push = Math.Max(0, y);
        var scale = 1 + Math.Max(0, -y) / 600 - Math.Min(push, 240) / 2400;
        _cover.RenderTransform = new TransformGroup { Children = { new ScaleTransform(scale, scale), new TranslateTransform(0, push * 0.3) } };
        _cover.Opacity = 1 - Math.Min(push, Side) / (Side * 1.6);
    }

    /// <summary>"12 songs, 48 min".</summary>
    protected static string SongsLine(IReadOnlyList<Track> tracks, int? count = null)
    {
        var n = count ?? tracks.Count;
        var minutes = (int)(tracks.Sum(t => t.Duration ?? 0) / 60);
        if (minutes == 0) return L.F("%lld songs", n);
        return L.F("%lld songs, %@", n, minutes >= 60 ? L.F("%lld hr %lld min", minutes / 60, minutes % 60) : L.F("%lld min", minutes));
    }

    protected static Control Summary(string text)
    {
        var words = Ui.Text(text, Style.Subheadline, Look.Secondary, lines: 3);
        return new Press { Child = words, Shrink = 1, OnTap = () => words.MaxLines = words.MaxLines == 3 ? 0 : 3 }.Pad(Ui.Gutter, 0, Ui.Gutter, 16);
    }

    protected Control More(Func<MediaItem> item) => Glassy.Item("ellipsis", from => Menus.Show(from, item()), L.T("More"));
}

public sealed class AlbumPage(Album album) : CoverPage
{
    private Album _album = album;

    protected override string Title => _album.Title;
    protected override IEnumerable<Control> Actions() { yield return More(() => MediaItem.Of(_album)); }

    protected override void Build()
    {
        var key = "album:" + album.Id;
        Body.Children.Add(Parts.Loading(() => Model.CachedAsync(key, async () =>
        {
            await Model.ReadyAsync();
            return await (Model.Provider(album.Provider) ?? throw ProviderException.NotFound()).AlbumAsync(album.ProviderID);
        }), Content, Model.Cached<AlbumDetail>(key)));
    }

    private Control Content(AlbumDetail detail)
    {
        _album = detail.Album;
        TitleChanged();
        var host = new Panel();
        ColorFrom(album.Artwork ?? detail.Album.Artwork, () => { host.Children.Clear(); host.Children.Add(Write(detail)); });
        return host;
    }

    private Control Write(AlbumDetail detail)
    {
        var (shown, tracks) = (detail.Album, detail.Tracks);
        var context = PlaybackContext.ForAlbum(shown);
        var artist = shown.Artists.FirstOrDefault(a => a.Id is not null);
        var column = new Stack();
        column.Children.Add(Header(new ArtworkView(album.Artwork ?? shown.Artwork) { CornerRadius = 14, HasBorder = true }, shown.Title, shown.ArtistLine,
            artist is null ? null : () => Model.Open(new ArtistPage(new Artist { ProviderID = artist.Id!, Provider = shown.Provider, Name = artist.Name })),
            string.Join(" · ", new[] { Parts.Kind(shown.Kind), shown.Year?.ToString(), SongsLine(tracks) }.OfType<string>())));
        column.Children.Add(Parts.PlayButtons(Tint, () => Model.Player.CurrentContext == context, () => Model.Play(tracks, context), () => Model.Play(tracks, context, shuffled: true), tracks.Count > 0).Pad(0, 0, 0, 20));
        column.Children.Add(new DownloadRow(() => tracks, KeptCollection.Of(shown), Tint));
        if (!string.IsNullOrEmpty(detail.Summary)) column.Children.Add(Summary(detail.Summary));
        for (var i = 0; i < tracks.Count; i++)
        {
            var at = i;
            var track = tracks[i];
            var other = track.ArtistLine != shown.ArtistLine ? track.ArtistLine : null;
            var row = Parts.SongRow(track, () => Model.Play(tracks, context, at), track.TrackNumber ?? i + 1, other, duration: true, accent: Tint.Accent);
            row.Height = other is null ? 54 : 60;
            column.Children.Add(row);
            if (i < tracks.Count - 1) column.Children.Add(Ui.Divider(Ui.Gutter + 38));
        }
        column.Children.Add(Ui.Column(3, Ui.Text(SongsLine(tracks), Style.Footnote, Look.Secondary),
            detail.Footnote is null ? null : Ui.Text(detail.Footnote, Style.Footnote, Look.Secondary, lines: 4)).Pad(Ui.Gutter, 18, Ui.Gutter, 18));
        if (detail.MoreByArtist.Count > 0)
            column.Children.Add(Ui.Column(14, Parts.SectionHeader(L.F("More by %@", shown.ArtistLine)), Parts.Carousel(detail.MoreByArtist.Count, 160, 160 + 48, i => Parts.ReleaseCard(detail.MoreByArtist[i]), 16)).Pad(0, 14, 0, 0));
        return column;
    }
}

public sealed partial class PlaylistPage(Playlist playlist) : CoverPage
{
    private Playlist _playlist = playlist;
    private readonly List<Track> _tracks = [];
    private string? _next;
    private bool _loading;
    private Lazy? _list;

    protected override string Title => _playlist.Title;
    protected override IEnumerable<Control> Actions() { yield return More(() => MediaItem.Of(_playlist)); }

    private string Key => "playlist:" + playlist.Id;

    protected override void Build() => Body.Children.Add(Parts.Loading(() => Model.CachedAsync(Key, async () =>
    {
        await Model.ReadyAsync();
        return await (Model.Provider(playlist.Provider) ?? throw ProviderException.NotFound()).PlaylistAsync(playlist.ProviderID);
    }), Content, Model.Cached<PlaylistDetail>(Key)));

    private Control Content(PlaylistDetail detail)
    {
        _playlist = detail.Playlist;
        TitleChanged();
        _tracks.Clear();
        _tracks.AddRange(detail.Tracks);
        _next = detail.Continuation;
        var host = new Panel();
        ColorFrom(playlist.Artwork ?? detail.Playlist.Artwork, () => { host.Children.Clear(); host.Children.Add(Write(detail)); });
        return host;
    }

    private Control Write(PlaylistDetail detail)
    {
        var shown = detail.Playlist;
        var context = PlaybackContext.ForPlaylist(shown);
        void Play(int? at, bool? shuffled = null) => Model.PlayPlaylist(detail with { Tracks = [.. _tracks], Continuation = _next }, at, shuffled);
        _list = new Lazy(_tracks.Count, i => Parts.SongRow(_tracks[i], () => Play(i), subtitle: _tracks[i].ArtistLine, duration: true, accent: Tint.Accent,
            remove: shown.IsEditable ? () => Remove(_tracks[i]) : null)) { Extent = Parts.SongRowHeight, NearEnd = LoadMore };
        var count = shown.TrackCount is { } n ? L.F("%lld songs", n) : null;
        return Ui.Column(0,
            Header(new ArtworkView(playlist.Artwork ?? shown.Artwork) { CornerRadius = 14, HasBorder = true, Placeholder = "music.note.list" }, shown.Title, shown.Owner, null,
                string.Join(" · ", new[] { shown.Provider.DisplayName(), count }.OfType<string>())),
            Parts.PlayButtons(Tint, () => Model.Player.CurrentContext == context, () => Play(null), () => Play(null, true), _tracks.Count > 0).Pad(0, 0, 0, 20),
            _downloads = new DownloadRow(() => _tracks, KeptCollection.Of(shown), Tint, () => _next is not null, LoadAllAsync, shown.TrackCount),
            string.IsNullOrEmpty(shown.Summary) ? null : Summary(shown.Summary), _list);
    }

    private async void LoadMore()
    {
        if (_loading || _next is not { } next || Model.Provider(playlist.Provider) is not { } provider) return;
        _loading = true;
        try
        {
            var page = await provider.PlaylistTracksAsync(next);
            _next = page.Continuation == next ? null : page.Continuation;
            _tracks.AddRange(page.Items);
            if (_list is not null) _list.Count = _tracks.Count;
            _downloads?.Again();
        }
        catch (Exception e) { _next = null; Model.Report(e); }
        finally { _loading = false; }
    }

    private async void Remove(Track track)
    {
        var at = _tracks.IndexOf(track);
        if (at < 0 || Model.Provider(playlist.Provider) is not { } provider) return;
        _tracks.RemoveAt(at);
        _list?.Refresh(_tracks.Count);
        try
        {
            await provider.RemoveAsync([track], playlist.ProviderID);
            Model.Forget(Key);
            Model.Show(L.F("Removed from %@", _playlist.Title), "minus.circle");
        }
        catch (Exception e)
        {
            _tracks.Insert(at, track);
            _list?.Refresh(_tracks.Count);
            Model.Report(e);
        }
    }
}

/// <summary>A playlist kept on this phone, with songs of every service.</summary>
public sealed partial class MixPage(Guid id) : CoverPage
{
    protected override string Title => Model.Mixes.Get(id)?.Title ?? "";

    protected override IEnumerable<Control> Actions()
    {
        yield return Glassy.Item("ellipsis", from =>
        {
            if (Model.Mixes.Get(id) is not { } mix) return;
            Menus.Show(from,
            [
                new(L.T("Add to Queue"), "text.line.last.and.arrowtriangle.forward", () => { Model.Player.AddToQueue(mix.Tracks, mix.Context); Model.Show(L.T("Added to Queue"), "text.append"); }),
                new(L.T("Rename…"), "pencil", () => Ask.ForText(L.T("Rename Playlist"), L.T("Playlist Name"), mix.Title, L.T("Save"), name => Model.Mixes.Rename(id, name))),
                new(mix.Pinned is null ? L.T("Pin") : L.T("Unpin"), "pin", () => Model.Mixes.SetPinned(id, mix.Pinned is null)),
                .. Menus.Downloads(mix),
                MenuLine.Gap,
                new(L.T("Delete Playlist"), "trash", () =>
                {
                    var gone = Model.Mixes.Delete(id);
                    Stack?.Pop();
                    Model.Show(L.F("Deleted “%@”", mix.Title), "trash", gone is { } g ? () => Model.Mixes.Reinsert(g.Mix, g.Index) : null);
                }, Destructive: true),
            ]);
        }, L.T("More"));
    }

    public MixPage Watched()
    {
        void Changed() { if (Model.Mixes.Get(id) is not null) Reload(); }
        return this.While(() => Model.Mixes.Changed += Changed, () => Model.Mixes.Changed -= Changed);
    }

    protected override void Build()
    {
        if (Model.Mixes.Get(id) is not { } mix)
        {
            Body.Children.Add(Parts.Unavailable(L.T("Playlist Deleted"), "music.note.list", color: Look.Tint("indigo")));
            return;
        }
        var host = new Panel();
        Body.Children.Add(host);
        ColorFrom(mix.Tracks.FirstOrDefault(t => t.Artwork is not null)?.Artwork, () => { host.Children.Clear(); host.Children.Add(Write(mix)); });
    }

    private Control Write(Mix mix)
    {
        var tracks = mix.Tracks;
        var marks = Ui.Row(6, [.. mix.Services.Select(s => Parts.ServiceMark(s))]);
        var header = Header(Cover(mix, 14), mix.Title, null, null, SongsLine(tracks), marks);
        if (tracks.Count == 0)
            return Ui.Column(0, header, Parts.Unavailable(L.T("No Songs Yet"), "text.badge.plus",
                L.T("Add songs from YouTube Music, Spotify or SoundCloud with “Add to Playlist” in any song's menu."), Look.Tint("indigo")).Pad(24, 20, 24, 20));
        return Ui.Column(0, header,
            Parts.PlayButtons(Tint, () => Model.Player.CurrentContext == mix.Context, () => Model.Play(mix), () => Model.Play(mix, shuffled: true)).Pad(0, 0, 0, 20),
            new Lazy(tracks.Count, i => Parts.SongRow(tracks[i], () => Model.Play(mix, i), subtitle: tracks[i].ArtistLine, service: tracks[i].Provider, duration: true, accent: Tint.Accent,
                remove: () => Model.Mixes.Remove(tracks[i], mix.Id))) { Extent = Parts.SongRowHeight });
    }

    /// <summary>Four of its songs' covers, or one.</summary>
    public static Control Cover(Mix mix, double radius)
    {
        var covers = mix.Tracks.Where(t => t.Artwork is not null).DistinctBy(t => t.Artwork!.Url(200)).Take(4).Select(t => t.Artwork).ToList();
        if (covers.Count < 4) return new ArtworkView(covers.FirstOrDefault()) { CornerRadius = radius, HasBorder = true, Placeholder = "music.note.list" };
        var grid = new Avalonia.Controls.Primitives.UniformGrid { Rows = 2, Columns = 2 };
        foreach (var cover in covers) grid.Children.Add(new ArtworkView(cover) { CornerRadius = 0 });
        return new Border { CornerRadius = new CornerRadius(radius), ClipToBounds = true, Child = grid };
    }
}

/// <summary>An artist: the portrait up to the top edge, fading into the page (ArtistPage.swift).</summary>
public sealed class ArtistPage(Artist artist) : Page
{
    private const double Tall = 470;
    private readonly PaletteWash _wash = new();
    private Control? _portrait;
    private Artist _artist = artist;
    private PageTint _tint = new(null);

    protected override string Title => _artist.Name;
    protected override double TitleAfter => Tall - 130;
    protected override double TopRoom => 0;
    protected override Control MakeBackdrop() => _wash;
    protected override IEnumerable<Control> Actions() { yield return Glassy.Item("ellipsis", from => Menus.Show(from, MediaItem.Of(_artist)), L.T("More")); }

    protected override void Build()
    {
        var key = "artist:" + artist.Id;
        Body.Children.Add(Parts.Loading(() => Model.CachedAsync(key, async () =>
        {
            await Model.ReadyAsync();
            return await (Model.Provider(artist.Provider) ?? throw ProviderException.NotFound()).ArtistAsync(artist.ProviderID);
        }), Content, Model.Cached<ArtistDetail>(key)));
    }

    private Control Content(ArtistDetail detail)
    {
        _artist = detail.Artist;
        TitleChanged();
        var host = new Panel();
        void Put() { host.Children.Clear(); host.Children.Add(Write(detail)); }
        var artwork = _artist.Artwork ?? artist.Artwork;
        if (ArtworkPalette.Cached(artwork) is { } known)
        {
            _tint = new PageTint(known);
            _wash.Set(known, atOnce: true);
            Put();
        }
        else
        {
            Put();
            Color();
        }
        return host;

        async void Color()
        {
            if (await ArtworkPalette.LoadAsync(artwork) is not { } palette) return;
            _tint = new PageTint(palette);
            _wash.Set(palette);
            Put();
        }
    }

    private Control Write(ArtistDetail detail)
    {
        var mask = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new(Colors.Black, 0), new(Colors.Black, 0.45), new(Colors.Black.Fade(0.55), 0.72), new(Colors.Transparent, 1) },
        };
        _portrait = new Panel { Height = Tall, ClipToBounds = true, OpacityMask = mask, Children = { new ArtworkView(_artist.Artwork ?? artist.Artwork) { CornerRadius = 0, Placeholder = "music.mic" } } };
        var name = new TextBlock
        {
            Text = _artist.Name, FontSize = 46, LineHeight = 56, FontWeight = FontWeight.Bold, Foreground = Look.Label, TextWrapping = TextWrapping.Wrap, MaxLines = 2, LetterSpacing = Ui.Tracking(46),
            Effect = new DropShadowEffect { BlurRadius = 22, OffsetX = 0, OffsetY = 0, Color = Look.IsDark ? Colors.Black : Colors.White, Opacity = 0.45 },
        };
        var words = Ui.Column(8, name, string.IsNullOrEmpty(_artist.Subtitle) ? null
            : Ui.Row(6, Parts.ServiceMark(_artist.Provider), Ui.Text(_artist.Subtitle, Style.Subheadline, Look.Secondary, FontWeight.SemiBold))).Pad(Ui.Gutter, 0, Ui.Gutter, 4).Bottom();
        var hero = Ui.Layers(_portrait, words).Frame(height: Tall);

        var context = PlaybackContext.ForArtist(_artist);
        var tracks = detail.TopTracks;
        var controls = Parts.PlayButtons(_tint, () => Model.Player.CurrentContext == context, () => Model.Play(tracks, context), () => Model.Play(tracks, context, shuffled: true), tracks.Count > 0);
        if (detail.RadioSeed is { } seed && Model.Can(ProviderCapabilities.Radio, _artist.Provider) && controls is Stack buttons)
            buttons.Children.Add(new Press
            {
                Shrink = 0.92, OnTap = () => Model.StartRadio(seed, _artist.Provider, _artist.Name),
                Child = Ui.Rounded(Ui.Icon("dot.radiowaves.left.and.right", 20, _tint.Accent).Center(), Look.Fill, 25).Frame(50, 50),
            }.Named(L.T("Start Radio")));

        var sections = new Stack { Spacing = 36, Margin = new Thickness(0, 30, 0, 0) };
        if (tracks.Count > 0)
        {
            var songs = new Stack();
            var all = false;
            void Fill()
            {
                songs.Children.Clear();
                for (var i = 0; i < (all ? tracks.Count : Math.Min(5, tracks.Count)); i++)
                {
                    var at = i;
                    songs.Children.Add(Parts.SongRow(tracks[i], () => Model.Play(tracks, context, at), subtitle: tracks[i].Album?.Title, duration: true, accent: _tint.Accent, rank: i + 1));
                }
            }
            Fill();
            Control? more = null;
            if (tracks.Count > 5) more = Parts.TextButton(L.T("See All"), () => { all = !all; Fill(); }, _tint.Accent).Center();
            sections.Children.Add(Ui.Column(8, Parts.SectionHeader(L.T("Top Songs"), trailing: more), songs));
        }
        Releases(L.T("Albums"), detail.Albums);
        Releases(L.T("Singles & EPs"), detail.Singles);
        if (detail.Playlists.Count > 0)
            sections.Children.Add(Ui.Column(14, Parts.SectionHeader(L.T("Playlists")), Parts.Carousel(detail.Playlists.Count, 160, 160 + Parts.CardText, i => Parts.MediaCard(MediaItem.Of(detail.Playlists[i])))));
        Releases(L.T("Appears On"), detail.AppearsOn);
        if (detail.Related.Count > 0)
            sections.Children.Add(Ui.Column(14, Parts.SectionHeader(L.T("Similar Artists")), Parts.Carousel(detail.Related.Count, 120, 150, i => Parts.ArtistCircle(detail.Related[i]))));
        if (!string.IsNullOrEmpty(detail.Bio))
        {
            var bio = Ui.Text(detail.Bio, Style.Body, lines: 5);
            sections.Children.Add(Ui.Column(10, Parts.SectionHeader(L.F("About %@", _artist.Name)),
                new Press { Shrink = 1, OnTap = () => bio.MaxLines = bio.MaxLines == 5 ? 0 : 5, Child = Ui.Rounded(bio, Look.Fill, 18, new Thickness(16)) }.PadX(Ui.Gutter)));
        }
        return Ui.Column(0, hero, controls.Pad(0, 14, 0, 0), sections);

        void Releases(string title, IReadOnlyList<Album> albums)
        {
            if (albums.Count > 0) sections.Children.Add(Ui.Column(14, Parts.SectionHeader(title), Parts.Carousel(albums.Count, 160, 160 + 48, i => Parts.ReleaseCard(albums[i]), 16)));
        }
    }

    protected override void Place(double y)
    {
        base.Place(y);
        // The portrait moves at 60 % of the page's speed.
        if (_portrait is not null && !Motion.Reduced) _portrait.RenderTransform = new TranslateTransform(0, Math.Max(0, y) * 0.4);
    }
}
