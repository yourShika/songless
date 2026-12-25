using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;

namespace Songless.Mobile.Views;

/// <summary>A page's colors from its cover (PageTint).</summary>
public sealed record PageTint(ArtworkPalette? Palette)
{
    private bool IsColorful => Palette is { } p && Math.Max(p.Accent.R, Math.Max(p.Accent.G, p.Accent.B)) - Math.Min(p.Accent.R, Math.Min(p.Accent.G, p.Accent.B)) > 20;

    public IBrush Accent => !IsColorful ? Look.Accent : Look.Solid(Look.IsDark ? Palette!.Accent : Palette!.Accent.Mix(Colors.Black, 0.55));
    public IBrush OnAccent => !IsColorful ? Look.OnAccent : Look.Solid(Look.IsDark ? Color.FromArgb(0xE0, 0, 0, 0) : Colors.White);
}

/// <summary>The pieces pages are made of, with the iPhone app's measures (Components.swift, PageColor.swift).</summary>
public static partial class Parts
{
    private static AppModel Model => AppModel.Current;

    // MARK: Headers

    public static Control SectionHeader(string title, string? subtitle = null, Action? opens = null, Control? trailing = null)
    {
        var words = Ui.Column(2,
            string.IsNullOrEmpty(subtitle) ? null : Ui.Text(subtitle.ToUpper(L.Culture), Style.Caption, Look.Secondary, FontWeight.SemiBold),
            Ui.Row(5, Ui.Text(title, Style.Title2, weight: FontWeight.Bold, lines: 2),
                opens is null ? null : Ui.Icon("chevron.right", 17, Look.Secondary).Pad(0, 3, 0, 0)));
        var row = Ui.Row(8, words.Grow(), trailing).PadX(Ui.Gutter);
        return opens is null ? row : new Press { Child = row, OnTap = opens, Shrink = 1 }.Reach(0, 10);
    }

    // MARK: Sideways rows

    /// <summary>Cards side by side, made as they come into view.</summary>
    public static Control Carousel(int count, double width, double height, Func<int, Control> make, double spacing = 14) => new ScrollViewer
    {
        Content = new Lazy(count, make) { Horizontal = true, Extent = width, Tall = height, Spacing = spacing, Margin = new Thickness(Ui.Gutter, 0) },
        Height = height, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    /// <summary>A row that scrolls sideways where it doesn't fit.</summary>
    public static Control Sideways(Control row) => new ScrollViewer
    {
        Content = row.Pad(Ui.Gutter, 2, Ui.Gutter, 2), HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    /// <summary>What a card has under its cover.</summary>
    public const double CardText = 6 + 20 + 1 + 20;

    // MARK: Cards

    public static string Placeholder(MediaItem item) => item switch
    {
        MediaItem.PlaylistItem => "music.note.list", MediaItem.ArtistItem => "music.mic", _ => "music.note",
    };

    public static Control MediaCard(MediaItem item, string? line = null)
    {
        var subtitle = line ?? item.Subtitle;
        var card = new SquareTop(new ArtworkView(item.Artwork) { CornerRadius = 8, HasBorder = true, Placeholder = Placeholder(item) },
            Ui.Column(1, Ui.Text(item.DisplayTitle, Style.Subheadline),
                string.IsNullOrEmpty(subtitle) ? null : Ui.Text(subtitle, Style.Subheadline, Look.Secondary)).Pad(0, 6, 0, 0));
        return new Press { Child = card, OnTap = () => Model.Open(item), OnHold = from => Menus.Show(from, item) }.Named(item.DisplayTitle);
    }

    public static Control ArtistCircle(Artist artist, double side = 120)
    {
        var column = Ui.Column(8, new ArtworkView(artist.Artwork) { IsCircle = true, Placeholder = "music.mic", Width = side, Height = side },
            Ui.Text(artist.Name, Style.Subheadline).Centered().Center());
        return new Press { Child = column.Top(), OnTap = () => Model.Open(MediaItem.Of(artist)), OnHold = from => Menus.Show(from, MediaItem.Of(artist)) }.Named(artist.Name);
    }

    public static string? Kind(AlbumKind kind) => kind switch
    {
        AlbumKind.Album => L.T("Album"), AlbumKind.Single => L.T("Single"), AlbumKind.Ep => L.T("EP"), AlbumKind.Compilation => L.T("Compilation"), _ => null,
    };

    /// <param name="others">The same release on other services: their marks on the cover, and lines in the menu.</param>
    public static Control ReleaseCard(Album album, string? subtitle = null, IReadOnlyList<Album>? others = null)
    {
        var line = subtitle ?? string.Join(" · ", new[] { album.Year?.ToString(), Kind(album.Kind) }.OfType<string>());
        var cover = new ArtworkView(album.Artwork ?? others?.Select(o => o.Artwork).FirstOrDefault(a => a is not null)) { CornerRadius = 10, HasBorder = true };
        var marks = others is null ? null : Ui.Row(3, [ServiceMark(album.Provider, 18), .. others.Select(o => ServiceMark(o.Provider, 18))]).At(HorizontalAlignment.Left, VerticalAlignment.Bottom).Pad(6, 0, 0, 6);
        var card = new SquareTop(others is null ? cover : Ui.Layers(cover, marks!),
            Ui.Column(1, Ui.Text(album.Title, Style.Subheadline, weight: FontWeight.Medium),
                line.Length == 0 ? null : Ui.Text(line, Style.Subheadline, Look.Secondary)).Pad(0, 7, 0, 0));
        return new Press { Child = card, OnTap = () => Model.Open(MediaItem.Of(album)), OnHold = from => Menus.Show(from,
        [
            .. Menus.For(MediaItem.Of(album)),
            .. others is { Count: > 0 } ? others.Select(o => new MenuLine(L.F("Open on %@", o.Provider.DisplayName()), "arrow.up.forward.square", () => Model.Open(MediaItem.Of(o)))).Prepend(MenuLine.Gap) : [],
        ], Menus.Header(MediaItem.Of(album))) }.Named(album.Title);
    }

    // MARK: Services

    /// <summary>The service's mark on a round of its color.</summary>
    public static Control ServiceMark(ProviderId id, double size = 16) => new Border
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Look.Solid(Look.Brand(id)), VerticalAlignment = VerticalAlignment.Center,
        Child = Ui.Icon(Look.MarkSymbol(id), size * 0.58, Brushes.White).Center(),
    };

    /// <summary>"Shuffle +": the song isn't from the playlist, Shuffle &amp; Discover put it in.</summary>
    public static Control DiscoveryBadge(IBrush? fill = null, IBrush? ink = null) => new Border
    {
        Background = fill ?? Look.Fill, CornerRadius = new CornerRadius(9), Padding = new Thickness(6, 2), VerticalAlignment = VerticalAlignment.Center,
        Child = Ui.Row(3, Ui.Icon("shuffle", 11, ink ?? Look.Secondary), Ui.Text(L.T("Shuffle +"), Style.Caption2, ink ?? Look.Secondary, FontWeight.SemiBold)),
    }.Named(L.T("Discovered for you"));

    /// <summary>One of the services in a row to choose from.</summary>
    public static Control ServiceChip(string title, ProviderId? service, bool selected, bool loading, PageTint tint, Action tapped)
    {
        var ink = selected ? tint.OnAccent : Look.Label;
        return new Press
        {
            Shrink = 0.95, IsEnabled = !loading, DisabledOpacity = 1, OnTap = () => { Haptics.Selection(); tapped(); },
            Child = Ui.Rounded(Ui.Row(7, loading ? new Spinner { Width = 18, Height = 18, Margin = new Thickness(1), Foreground = Look.Secondary } : service is { } s ? ServiceMark(s, 20) : Ui.Icon("square.stack.fill", 15, ink).Pad(3, 0, 0, 0),
                Ui.Text(title, Style.Subheadline, ink, FontWeight.SemiBold)), selected ? tint.Accent : Look.Fill, 16, new Thickness(7, 6, 12, 6)),
        }.Reach(0, 7).Named(title);
    }

    public static Control ServiceTag(ProviderId id) => new Border
    {
        Background = Look.Solid(Look.Tag(id).Fade(0.16)), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = Look.TagName(id), FontSize = 10, LineHeight = 13, FontWeight = FontWeight.SemiBold, Foreground = Look.Solid(Look.TagInk(id)) },
    };

    public static Control ExplicitBadge() => new Border
    {
        Width = 15, Height = 15, CornerRadius = new CornerRadius(3), Background = Look.Fill, VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = "E", FontSize = 9.5, FontWeight = FontWeight.Bold, Foreground = Look.Secondary, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    // MARK: Songs

    public const double SongRowHeight = 60;

    /// <summary>A song: its number or cover, title and artist, a heart, the length, and its menu.</summary>
    /// <param name="from">What the list plays from: the row marks its song only while it plays from there. Null: a list without
    /// a source of its own (a search, a shelf, History), which marks it wherever it plays from.</param>
    public static Control SongRow(Track track, PlaybackContext? from, Action play, int? number = null, string? subtitle = null, ProviderId? service = null, bool duration = false,
        IBrush? accent = null, double gutter = Ui.Gutter, Action? remove = null, string removeText = "Remove from This Playlist", int? rank = null)
    {
        // A song of the listener's: as it is known now, with the mark of the service it plays from while its file isn't here.
        if (track.IsOwn)
        {
            track = Model.Own.Now(track);
            if (!Model.Own.IsHere(track)) service = Model.Own.MatchOf(track)?.Provider ?? service;
        }
        var tint = accent ?? Look.Accent;
        var title = Ui.Text(track.DisplayTitle);
        Control leading;
        var bars = new PlayingBars { Foreground = number is null ? Brushes.White : tint, Width = 18, Height = 16 };
        bars.Center();
        Border? shade = null;
        TextBlock? count = null;
        if (number is { } n)
        {
            count = Ui.Text(n.ToString(), Style.Body, Look.Secondary).Center();
            leading = Ui.Layers(count, bars).Frame(width: 26);
        }
        else
        {
            shade = new Border { Background = Look.Solid(Color.FromArgb(0x66, 0, 0, 0)), CornerRadius = new CornerRadius(6), Child = bars };
            leading = Ui.Layers(new ArtworkView(track.Artwork) { CornerRadius = 6 }, shade).Frame(46, 46);
        }
        var heart = Ui.Icon("heart.fill", 13, tint);
        // The same song on other services, when a list shows it once (SameSongs.OneRow).
        var also = service is { } shownOn ? OpenMusic.Core.Library.SameSongs.AlsoOn(track).Where(s => s != shownOn).Select(s => (Control)ServiceTag(s)) : [];
        var below = service is null && string.IsNullOrEmpty(subtitle) ? null : Ui.Row(5, [service is { } s ? ServiceTag(s) : null, .. also,
            string.IsNullOrEmpty(subtitle) ? null : Ui.Text(subtitle, Style.Subheadline, Look.Secondary)]);
        var lost = track.IsOwn ? Ui.Text(L.T("File not found."), Style.Subheadline, Look.Secondary) : null;
        var row = Ui.Row(12,
            rank is { } r ? Ui.Text(r.ToString(), Style.Callout, Look.Secondary, FontWeight.SemiBold).Centered().Frame(width: 22) : null,
            leading,
            Ui.Column(2, Ui.Row(4, title, track.IsExplicit ? ExplicitBadge() : null), below, lost).At(HorizontalAlignment.Stretch).Grow(),
            DownloadMark(track),
            heart,
            duration && track.Duration is > 0 and var length ? Ui.Text(Ui.Clock(length), Style.Subheadline, Look.Secondary) : null,
            // 44 wide: a finger finds it (Android asks for 48 dp, the row's height).
            new Press { Child = Ui.Icon("ellipsis", 20, Look.Secondary).Center(), Width = 44, Height = 48, Shrink = 0.86 }
                .Do(p => p.OnTap = () => Menus.Show(p, MediaItem.Of(track), remove, removeText)).Named(L.T("More")));
        row.Margin = new Thickness(gutter, 0, Math.Max(0, gutter - 6), 0);
        if (!track.IsPlayable) row.Opacity = 0.4;
        if (lost is not null)
        {
            void Find()
            {
                var isLost = Model.Own.IsLost(track);
                if (isLost) lost.Text = Model.Own.IsJustGone(track) ? L.T("File not found.") : Model.Own.WhyNot(track);
                (lost.IsVisible, row.Opacity) = (isLost, isLost ? 0.4 : 1);
                if (below is not null) below.IsVisible = !isLost;
            }
            Find();
            row.While(() => Model.Own.Changed += Find, () => Model.Own.Changed -= Find);
        }

        void Now()
        {
            var current = Model.Player.CurrentEntry?.IsRow(track, from) == true;
            title.Foreground = current ? tint : Look.Label;
            bars.IsVisible = current;
            if (shade is not null) shade.IsVisible = current;
            bars.IsPlaying = current && Model.Player.IsPlaying;
            if (count is not null) count.IsVisible = !current;
        }
        void Liked(string id) { if (id == track.Id) heart.IsVisible = Model.IsLiked(track); }
        heart.IsVisible = Model.IsLiked(track);
        row.OnPlayer(Now, nameof(PlayerController.Current), nameof(PlayerController.IsPlaying), nameof(PlayerController.State));
        row.While(() => Model.LikeChanged += Liked, () => Model.LikeChanged -= Liked);
        return new RowPress { Child = row, OnTap = play, OnHold = from => Menus.Show(from, MediaItem.Of(track), remove, removeText), Height = SongRowHeight }.Named(track.DisplayTitle);
    }

    // MARK: Buttons

    /// <summary>An icon and its word in the middle; only the icon where the word doesn't fit.</summary>
    private sealed class IconAndWord : Panel
    {
        private readonly Control _row, _word;

        public IconAndWord(Control icon, Control word)
        {
            (_row, _word) = (Ui.Row(7, icon, word), word);
            Children.Add(_row);
        }

        /// <summary>The width that shows the word too.</summary>
        public double Wanted { get; private set; }

        protected override Size MeasureOverride(Size available)
        {
            _word.IsVisible = true;
            _row.Measure(Size.Infinity);
            Wanted = _row.DesiredSize.Width + 12;
            _row.Measure(Size.Infinity);
            if (_row.DesiredSize.Width <= available.Width - 12) return _row.DesiredSize;
            _word.IsVisible = false;
            _row.Measure(Size.Infinity);
            return _row.DesiredSize;
        }

        protected override Size ArrangeOverride(Size size)
        {
            _row.Arrange(new Rect((size.Width - _row.DesiredSize.Width) / 2, (size.Height - _row.DesiredSize.Height) / 2, _row.DesiredSize.Width, _row.DesiredSize.Height));
            return size;
        }
    }

    /// <summary>Play, Shuffle and a round button in one line. Half each, unless Play's word then doesn't fit: Play gets what
    /// it needs first, as long as Shuffle keeps room for its symbol.</summary>
    private sealed class ThreeButtons : Panel
    {
        private const double Gap = 10;
        private readonly Control _play, _shuffle, _round;

        public ThreeButtons(Control play, Control shuffle, Control round)
        {
            (_play, _shuffle, _round) = (play, shuffle, round);
            Children.Add(play);
            Children.Add(shuffle);
            Children.Add(round);
        }

        private double PlayWidth(double room)
        {
            var half = room / 2;
            _play.Measure(Size.Infinity);
            // What the button adds around its word, and what the word needs.
            var wanted = _play.GetVisualDescendants().OfType<IconAndWord>().FirstOrDefault() is { } inner ? inner.Wanted + _play.DesiredSize.Width - inner.DesiredSize.Width : 0;
            return Math.Clamp(wanted, half, Math.Max(half, room - 60));
        }

        protected override Size MeasureOverride(Size available)
        {
            _round.Measure(available);
            var room = Math.Max(0, available.Width - _round.DesiredSize.Width - 2 * Gap);
            var play = PlayWidth(room);
            _play.Measure(new Size(play, available.Height));
            _shuffle.Measure(new Size(room - play, available.Height));
            return new Size(available.Width, Math.Max(_play.DesiredSize.Height, _round.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size size)
        {
            var room = Math.Max(0, size.Width - _round.DesiredSize.Width - 2 * Gap);
            var play = PlayWidth(room);
            _play.Arrange(new Rect(0, 0, play, size.Height));
            _shuffle.Arrange(new Rect(play + Gap, 0, room - play, size.Height));
            _round.Arrange(new Rect(size.Width - _round.DesiredSize.Width, (size.Height - _round.DesiredSize.Height) / 2, _round.DesiredSize.Width, _round.DesiredSize.Height));
            return size;
        }
    }

    /// <summary>Play filled with the page's color, Shuffle beside it on glass.</summary>
    /// <param name="from">What the page plays from: Play is Pause while that plays, as its rows are marked.</param>
    /// <param name="beside">A round button after them (an album's Download).</param>
    public static Control PlayButtons(PageTint tint, PlaybackContext from, Action play, Action shuffle, bool enabled = true, Control? beside = null)
    {
        bool IsCurrent() => from.IsSameSource(Model.Player.CurrentContext);
        var icon = Ui.Icon("play.fill", 18, tint.OnAccent);
        var word = Ui.Text(L.T("Play"), Style.Headline, tint.OnAccent);
        var left = new Press
        {
            Shrink = 0.96, Dim = 0.85, IsEnabled = enabled,
            // While another device plays, the list starts there.
            OnTap = () => { if (IsCurrent() && !Model.Hub.PlaysThere) Model.Player.TogglePlayPause(); else play(); },
            Child = Ui.Rounded(new IconAndWord(icon, word), tint.Accent, 25).Frame(height: 50),
        };
        left.OnPlayer(() =>
        {
            var playing = IsCurrent() && Model.Player.IsPlaying;
            icon.Icon = playing ? "pause.fill" : "play.fill";
            word.Text = L.T(playing ? "Pause" : "Play");
        }, nameof(PlayerController.Current), nameof(PlayerController.IsPlaying), nameof(PlayerController.State), nameof(PlayerController.CurrentContext));
        var right = new Press
        {
            Shrink = 0.96, Dim = 0.85, OnTap = shuffle, IsEnabled = enabled,
            Child = Ui.Rounded(new IconAndWord(Ui.Icon("shuffle", 18, tint.Accent), Ui.Text(L.T("Shuffle"), Style.Headline, tint.Accent)), Look.Fill, 25).Frame(height: 50),
        };
        if (beside is null) return Ui.Row(12, left.Grow(), right.Grow()).PadX(Ui.Gutter);
        return new ThreeButtons(left, right, beside).PadX(Ui.Gutter);
    }

    /// <summary>A filled capsule button.</summary>
    public static Control Button(string text, Action tapped, bool prominent = true, string? icon = null, IBrush? accent = null) => new Press
    {
        Shrink = 0.96, OnTap = tapped, HorizontalAlignment = HorizontalAlignment.Center,
        Child = Ui.Rounded(Ui.Row(7, icon is null ? null : Ui.Icon(icon, 17, prominent ? Look.OnAccent : accent ?? Look.Accent),
            Ui.Text(text, Style.Headline, prominent ? Look.OnAccent : accent ?? Look.Accent)).Center(), prominent ? accent ?? Look.Accent : Look.Fill, 24, new Thickness(22, 0)).Frame(height: 48),
    };

    public static Control TextButton(string text, Action tapped, IBrush? color = null) =>
        new Press { Child = Ui.Text(text, Style.Body, color ?? Look.Accent, FontWeight.SemiBold), OnTap = tapped, Shrink = 1, Dim = 0.5 }.Reach(4, 13);

    // MARK: Tiles

    public static Control ColorTile(string symbol, Color color, double size = 40) => new Border
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.26), VerticalAlignment = VerticalAlignment.Center,
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new(color.Mix(Colors.White, 0.15), 0), new(color.Mix(Colors.Black, 0.25), 1) },
        },
        Child = Shade.Under(Ui.Icon(symbol, size * 0.52, Brushes.White).Center(), size * 0.26, (10, 2, color.Fade(0.35))),
    };

    /// <summary>An empty, offline or error page (TileUnavailableView).</summary>
    public static Control Unavailable(string title, string symbol, string? message = null, Color? color = null, params Control[] actions)
    {
        var column = Ui.Column(14, ColorTile(symbol, color ?? Look.Accent.Color, 76).Center().Pad(0, 0, 0, 6),
            Ui.Text(title, Style.Title2, weight: FontWeight.Bold, lines: 3).Centered(),
            message is null ? null : Ui.Text(message, Style.Body, Look.Secondary, lines: 6).Centered());
        foreach (var action in actions) column.Children.Add(action.Pad(0, 6, 0, 0));
        return column.Pad(36, 110, 36, 28);
    }

    /// <summary>Content that has to be loaded: a spinner, then the page; a fault says so and tries again on a tap.</summary>
    public static Loader<T> Loading<T>(Func<Task<T>> load, Func<T, Control> show, T? ready = null, Action<T>? loaded = null) where T : class =>
        new(load, show, ready, loaded);
}

/// <summary>What <see cref="Parts.Loading"/> makes: it knows whether its last try failed, can try again, and can load
/// anew while what it shows stays (Home pulled down, back online).</summary>
public sealed class Loader<T> : Panel where T : class
{
    private readonly Func<Task<T>> _load;
    private readonly Func<T, Control> _show;
    private readonly Action<T>? _loaded;
    private int _try;

    public Loader(Func<Task<T>> load, Func<T, Control> show, T? ready, Action<T>? loaded)
    {
        (_load, _show, _loaded) = (load, show, loaded);
        if (ready is not null)
        {
            loaded?.Invoke(ready);
            Children.Add(show(ready));
        }
        else Again();
    }

    /// <summary>The last try ended in the fault's page.</summary>
    public bool Failed { get; private set; }
    public bool IsLoading { get; private set; }

    /// <summary>From the start: the spinner, then the content or the fault.</summary>
    public async void Again()
    {
        var mine = ++_try;
        Put(new Spinner { Width = 30, Height = 30, Margin = new Thickness(0, 180, 0, 0) }.At(HorizontalAlignment.Center, VerticalAlignment.Top), fade: false);
        (IsLoading, Failed) = (true, false);
        try
        {
            var value = await _load();
            if (mine != _try) return;
            _loaded?.Invoke(value);
            Put(_show(value), fade: true);
        }
        catch (Exception e)
        {
            if (mine != _try) return;
            Fault(e);
        }
        finally
        {
            if (mine == _try) IsLoading = false;
        }
    }

    /// <summary>Loads anew while the content stays, and swaps it when the new one is there. A fault while content is
    /// shown is only told (or, <paramref name="quiet"/>, only logged); without content it shows the fault's page.</summary>
    public async Task RefreshAsync(Func<Task<T>>? fresh = null, bool quiet = false)
    {
        if (Failed || Children.Count == 0) { Again(); return; }
        var mine = ++_try;
        IsLoading = true;
        try
        {
            var value = await (fresh ?? _load)();
            if (mine != _try) return;
            _loaded?.Invoke(value);
            Put(_show(value), fade: false);
        }
        catch (Exception e)
        {
            if (mine != _try || e is OperationCanceledException) return;
            if (quiet) Log.Error("page", e);
            else AppModel.Current.Report(e);
        }
        finally
        {
            if (mine == _try) IsLoading = false;
        }
    }

    private void Fault(Exception e)
    {
        Failed = true;
        if (e is not OperationCanceledException) Log.Error("page", e);
        var offline = e is ProviderException { Kind: ProviderErrorKind.Network } or HttpRequestException;
        if (AppModel.Current.IsOffline) { Put(Parts.Offline(Again), fade: false); return; }
        Put(Parts.Unavailable(L.T(offline ? "You're Offline" : "Couldn't Load This"), offline ? "wifi.slash" : "exclamationmark.triangle.fill", AppModel.Describe(e), Look.Tint("orange"),
            Parts.Button(L.T("Try Again"), Again)), fade: false);
    }

    private void Put(Control view, bool fade)
    {
        Children.Clear();
        Children.Add(view);
        if (!fade) return;
        var motion = new Motion(this, v => view.Opacity = v);
        motion.Set(0);
        Dispatcher.UIThread.Post(() => motion.Ease(1, 0.25));
    }
}

/// <summary>A cover as wide as its cell, words below it.</summary>
public sealed class SquareTop : Panel
{
    private readonly Control _cover, _words;

    public SquareTop(Control cover, Control words)
    {
        (_cover, _words) = (cover, words);
        Children.Add(cover);
        Children.Add(words);
    }

    protected override Size MeasureOverride(Size available)
    {
        var w = double.IsInfinity(available.Width) ? 160 : available.Width;
        _cover.Measure(new Size(w, w));
        _words.Measure(new Size(w, double.PositiveInfinity));
        return new Size(w, w + _words.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        _cover.Arrange(new Rect(0, 0, final.Width, final.Width));
        _words.Arrange(new Rect(0, final.Width, final.Width, _words.DesiredSize.Height));
        return final;
    }
}

/// <summary>A row that lights up while held, as iOS list rows do.</summary>
public sealed class RowPress : Press
{
    public RowPress() { Shrink = 1; Dim = 0.55; }
}

/// <summary>Bars that dance while a song plays.</summary>
public sealed class PlayingBars : Control
{
    private bool _playing, _running;
    private TimeSpan _now;

    public IBrush Foreground { get; set; } = Brushes.White;

    public bool IsPlaying
    {
        get => _playing;
        set
        {
            if (_playing == value) return;
            _playing = value;
            InvalidateVisual();
            Run();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _running = false;
        Run();
    }

    private void Run()
    {
        if (_running || !_playing || Motion.Reduced || TopLevel.GetTopLevel(this) is not { } top) return;
        _running = true;
        top.RequestAnimationFrame(Step);
    }

    private void Step(TimeSpan now)
    {
        if (!_playing || TopLevel.GetTopLevel(this) is not { } top) { _running = false; return; }
        // 20 steps a second are plenty for bars this small.
        if ((now - _now).TotalMilliseconds > 48)
        {
            _now = now;
            InvalidateVisual();
        }
        top.RequestAnimationFrame(Step);
    }

    public override void Render(DrawingContext context)
    {
        const int bars = 4;
        var gap = Bounds.Width / (bars * 2 - 1);
        var t = _now.TotalSeconds;
        for (var i = 0; i < bars; i++)
        {
            var height = _playing && !Motion.Reduced ? 0.35 + 0.6 * Math.Abs(Math.Sin(t * (3.1 + i * 0.9) + i * 1.7)) : 0.3 + 0.12 * (i % 2);
            var h = Bounds.Height * height;
            context.DrawRectangle(Foreground, null, new RoundedRect(new Rect(i * gap * 2, (Bounds.Height - h) / 2, gap, h), gap / 2));
        }
    }
}

/// <summary>iOS's ring of fading strokes.</summary>
public sealed class Spinner : Control
{
    private TimeSpan _now;

    public IBrush Foreground { get; set; } = Look.Secondary;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Step);
    }

    private void Step(TimeSpan now)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        if ((now - _now).TotalMilliseconds > 80)
        {
            _now = now;
            InvalidateVisual();
        }
        top.RequestAnimationFrame(Step);
    }

    public override void Render(DrawingContext context)
    {
        const int strokes = 8;
        var side = Math.Min(Bounds.Width, Bounds.Height);
        var turn = (int)(_now.TotalSeconds * 9) % strokes;
        var color = (Foreground as ISolidColorBrush)?.Color ?? Colors.Gray;
        for (var i = 0; i < strokes; i++)
        {
            var age = (turn - i + strokes) % strokes;
            using (context.PushTransform(Matrix.CreateRotation(i * Math.PI * 2 / strokes) * Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2)))
                context.DrawRectangle(Look.Solid(color.Fade(1 - age * 0.11)), null, new RoundedRect(new Rect(-side * 0.045, -side * 0.5, side * 0.09, side * 0.26), side * 0.045));
        }
    }
}
