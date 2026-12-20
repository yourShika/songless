using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Devices;

namespace Songless.Mobile.Pages;

/// <summary>A page in the colors of its cover: the cover large in the middle, which grows a little when the page is pulled
/// and falls behind when it scrolls (CoverHeader, CoverColors).</summary>
public abstract class CoverPage : Page
{
    /// <summary>The cover's side: 180 on a short phone, as the iPhone has it (DetailPages.swift), so songs are in sight.</summary>
    protected virtual double Side => Shell.Current is { Bounds.Height: > 0 and < 740 } ? 180 : 270;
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
            Width = Side, Height = Side, CornerRadius = new CornerRadius(14), HorizontalAlignment = HorizontalAlignment.Center, RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            Child = Shade.Under(cover, 14, (14, 4, Colors.Black.Fade(0.2)), (44, 14, glow.Fade(0.6))),
        };
        Control? link = null;
        if (!string.IsNullOrEmpty(artist))
        {
            var name = Ui.Text(artist, Style.Title3, Tint.Accent, FontWeight.SemiBold, 2).Centered();
            // 48 high to tap, as the rest (UX-10); the line itself stays where it was.
            link = openArtist is null ? name : new Press { Child = Ui.Row(4, name, Ui.Icon("chevron.right", 13, Tint.Accent)).Center(), OnTap = openArtist, Shrink = 1, Dim = 0.6 }.Reach(0, 12).Center();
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

    protected Control More(Func<MediaItem> item, Func<MenuLine?>? also = null) =>
        Glassy.Item("ellipsis", from =>
        {
            var refresh = new MenuLine(L.T("Refresh"), "arrow.clockwise", () => { IsRefreshing = true; Reload(); });
            if (also?.Invoke() is not { } line) { Menus.Show(from, item(), more: refresh); return; }
            // Under Download, as on an own playlist (Menus.Downloads).
            var lines = Menus.For(item()).ToList();
            var at = lines.FindIndex(l => l.Symbol?.StartsWith("arrow.down.circle", StringComparison.Ordinal) == true);
            lines.Insert(at < 0 ? lines.Count : at + 1, line);
            Menus.Show(from, [.. lines, MenuLine.Gap, refresh], Menus.Header(item()));
        }, L.T("More"));

    /// <summary>The listener wants the page as the service has it now, not as it was kept.</summary>
    protected bool IsRefreshing { get; private set; }

    /// <summary>The page's content: kept a moment ago, or asked for. Refreshing is over once it is there.</summary>
    protected Control Loading<T>(string key, Func<bool, Task<T>> load, Func<T, Control> show) where T : class =>
        Parts.Loading(() => load(IsRefreshing), show, IsRefreshing ? null : Model.Cached<T>(key), _ => IsRefreshing = false);
}

public sealed class AlbumPage(Album album) : CoverPage
{
    private Album _album = album;
    /// <summary>The same album on the other services, as found; and those opened.</summary>
    private readonly Dictionary<ProviderId, Album> _copies = [];
    private readonly Dictionary<ProviderId, AlbumDetail> _opened = [];
    private ProviderId? _switching;
    private AlbumDetail? _detail;
    private Action? _put;

    private DownloadRow? _downloads;

    protected override string Title => _album.Title;
    /// <summary>An album's page shows its songs at once (UX-08): a smaller cover, Download beside Play.</summary>
    protected override double Side => 180;
    // Keep Offline is in the menu, beside Refresh.
    protected override IEnumerable<Control> Actions() { yield return More(() => MediaItem.Of(_album), () => _downloads?.KeepLine()); }

    protected override void Build()
    {
        Body.Children.Add(Loading<AlbumDetail>("album:" + album.Id, fresh => Model.AlbumAsync(album, fresh), Content));
    }

    private Control Content(AlbumDetail detail)
    {
        _album = detail.Album;
        TitleChanged();
        _opened.Clear();
        _opened[album.Provider] = _detail = detail;
        var host = new Panel();
        _put = () => { host.Children.Clear(); host.Children.Add(Write(_detail)); };
        ColorFrom(album.Artwork ?? detail.Album.Artwork, _put);
        FindCopies(detail);
        return host;
    }

    /// <summary>Looks for the album on the other services the listener can use, all at once.</summary>
    private async void FindCopies(AlbumDetail detail)
    {
        if (detail.Tracks.Count == 0) return;
        await Task.WhenAll(Model.BrowseProviders(ProviderCapabilities.Search).Where(p => p.Id != album.Provider).ToList().Select(async service =>
        {
            if (await Model.AlbumOnAsync(detail.Album, detail.Tracks.Count, service) is not { } copy || _copies.ContainsKey(service.Id)) return;
            _copies[service.Id] = copy;
            _put?.Invoke();
        }));
    }

    /// <summary>The album's service and every other one that has it: a tap shows and plays it from there.</summary>
    private Control Services()
    {
        var row = Ui.Row(8);
        foreach (var service in _copies.Keys.Order().Prepend(album.Provider))
            row.Children.Add(Parts.ServiceChip(service.DisplayName(), service, _album.Provider == service, _switching == service, Tint, () => Switch(service)));
        row.HorizontalAlignment = HorizontalAlignment.Center;
        return Parts.Sideways(row).Pad(0, 0, 0, 16);
    }

    private async void Switch(ProviderId service)
    {
        if (!_opened.TryGetValue(service, out var detail))
        {
            _switching = service;
            _put?.Invoke();
            try { _opened[service] = detail = await Model.AlbumAsync(_copies[service]); }
            catch (Exception e) { Model.Report(e); }
            _switching = null;
        }
        if (detail is not null) (_detail, _album) = (detail, detail.Album);
        _put?.Invoke();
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
        if (_copies.Count > 0) column.Children.Add(Services());
        // One row: Play, Shuffle, and Download as a round button; then the songs. What a download needs to say comes below.
        _downloads = new DownloadRow(() => tracks, KeptCollection.Of(shown), Tint) { Compact = true };
        column.Children.Add(Parts.PlayButtons(Tint, () => Model.Player.CurrentContext == context, () => Model.Play(tracks, context), () => Model.Play(tracks, context, shuffled: true), tracks.Count > 0, _downloads).Pad(0, 0, 0, 8));
        column.Children.Add(_downloads.Notes);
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
        if (!string.IsNullOrEmpty(detail.Summary)) column.Children.Add(Summary(detail.Summary));
        if (detail.MoreByArtist.Count > 0)
            column.Children.Add(Ui.Column(14, Parts.SectionHeader(L.F("More by %@", shown.ArtistLine)), Parts.Carousel(detail.MoreByArtist.Count, 160, 160 + 48, i => Parts.ReleaseCard(detail.MoreByArtist[i]), 16)).Pad(0, 14, 0, 0));
        return column;
    }
}

public sealed partial class PlaylistPage(Playlist playlist) : CoverPage
{
    public string Id => playlist.Id;
    private Playlist _playlist = playlist;
    private readonly List<Track> _tracks = [];
    private string? _next;
    private bool _loading, _flow;
    private Lazy? _list;

    protected override string Title => _playlist.Title;
    protected override IEnumerable<Control> Actions() { yield return More(() => MediaItem.Of(_playlist)); }

    private string Key => "playlist:" + playlist.Id;

    protected override void Build() => Body.Children.Add(Loading<PlaylistDetail>(Key, fresh => Model.CachedAsync(Key, async () =>
    {
        await Model.ReadyAsync();
        return await (Model.Provider(playlist.Provider) ?? throw ProviderException.NotFound()).KeptPlaylistAsync(playlist.ProviderID, fresh);
    }, force: fresh), Content));

    private Control Content(PlaylistDetail detail)
    {
        _playlist = detail.Playlist;
        TitleChanged();
        _tracks.Clear();
        _tracks.AddRange(detail.Tracks);
        _next = detail.Continuation;
        Place(detail.Tracks, detail.Positions, first: true);
        var host = new Panel();
        void Put() { host.Children.Clear(); host.Children.Add(WithOrder(Write(detail))); }
        // The songs' rows are taller with Flow.
        void Flow() { if (_list is not null && _flow != Model.Flow.IsFlowOn(PlaybackContext.ForPlaylist(_playlist))) Put(); }
        host.While(() => { Model.FlowChanged += Flow; Flow(); }, () => Model.FlowChanged -= Flow);
        ColorFrom(playlist.Artwork ?? detail.Playlist.Artwork, Put);
        return host;
    }

    private Control Write(PlaylistDetail detail)
    {
        var shown = detail.Playlist;
        var context = PlaybackContext.ForPlaylist(shown);
        void Play(int? at, bool? shuffled = null) => Model.PlayPlaylist(detail with { Tracks = [.. _tracks], Continuation = _next }, at, shuffled);
        _flow = Model.Flow.IsFlowOn(context);
        _list = new Lazy(_tracks.Count, i =>
        {
            var track = _tracks[i];
            var row = Parts.SongRow(track, () => Play(i), subtitle: track.ArtistLine, duration: true, accent: Tint.Accent, remove: shown.IsEditable ? () => Remove(track) : null);
            return _flow ? PlayerViews.FlowSongLine.Under(row, track, i + 1 < _tracks.Count ? _tracks[i + 1] : null, Tint.Accent) : row;
        }) { Extent = Parts.SongRowHeight + (_flow ? PlayerViews.FlowSongLine.Tall : 0), NearEnd = LoadMore };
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
        if (_loading || _restFailed || _next is not { } next || Model.Provider(playlist.Provider) is not { } provider) return;
        _loading = true;
        try
        {
            var page = await provider.KeptTracksAsync(next);
            _next = page.Continuation == next ? null : page.Continuation;
            _tracks.AddRange(page.Items); Place(page.Items, page.Positions);
            // With Flow the last row gets a transition into the first new one.
            if (_flow) _list?.Refresh(_tracks.Count);
            else if (_list is not null) _list.Count = _tracks.Count;
            _downloads?.Again();
        }
        catch (Exception e) { RestFailed(e); }
        finally { _loading = false; }
    }
}
