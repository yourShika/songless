using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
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
        return opens is null ? row : new Press { Child = row, OnTap = opens, Shrink = 1 };
    }

    // MARK: Sideways rows

    /// <summary>Cards side by side, made as they come into view.</summary>
    public static Control Carousel(int count, double width, double height, Func<int, Control> make, double spacing = 14) => new ScrollViewer
    {
        Content = new Lazy(count, make) { Horizontal = true, Extent = width, Tall = height, Spacing = spacing, Margin = new Thickness(Ui.Gutter, 0) },
        Height = height, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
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

    public static Control ReleaseCard(Album album, string? subtitle = null)
    {
        var line = subtitle ?? string.Join(" · ", new[] { album.Year?.ToString(), Kind(album.Kind) }.OfType<string>());
        var card = new SquareTop(new ArtworkView(album.Artwork) { CornerRadius = 10, HasBorder = true },
            Ui.Column(1, Ui.Text(album.Title, Style.Subheadline, weight: FontWeight.Medium),
                line.Length == 0 ? null : Ui.Text(line, Style.Subheadline, Look.Secondary)).Pad(0, 7, 0, 0));
        return new Press { Child = card, OnTap = () => Model.Open(MediaItem.Of(album)), OnHold = from => Menus.Show(from, MediaItem.Of(album)) }.Named(album.Title);
    }

    // MARK: Services

    /// <summary>The service's mark on a round of its color.</summary>
    public static Control ServiceMark(ProviderId id, double size = 16) => new Border
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Look.Solid(Look.Brand(id)), VerticalAlignment = VerticalAlignment.Center,
        Child = Ui.Icon(Look.MarkSymbol(id), size * 0.58, Brushes.White).Center(),
    };

    public static Control ServiceTag(ProviderId id) => new Border
    {
        Background = Look.Solid(Look.Tag(id).Fade(0.16)), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = Look.TagName(id), FontSize = 10, LineHeight = 13, FontWeight = FontWeight.SemiBold, Foreground = Look.Solid(Look.Tag(id)) },
    };

    public static Control ExplicitBadge() => new Border
    {
        Width = 15, Height = 15, CornerRadius = new CornerRadius(3), Background = Look.Fill, VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = "E", FontSize = 9.5, FontWeight = FontWeight.Bold, Foreground = Look.Secondary, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    // MARK: Songs

    public const double SongRowHeight = 60;

    /// <summary>A song: its number or cover, title and artist, a heart, the length, and its menu.</summary>
    public static Control SongRow(Track track, Action play, int? number = null, string? subtitle = null, ProviderId? service = null, bool duration = false,
        IBrush? accent = null, double gutter = Ui.Gutter, Action? remove = null, string removeText = "Remove from This Playlist", int? rank = null)
    {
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
        var below = service is null && string.IsNullOrEmpty(subtitle) ? null : Ui.Row(5, service is { } s ? ServiceTag(s) : null,
            string.IsNullOrEmpty(subtitle) ? null : Ui.Text(subtitle, Style.Subheadline, Look.Secondary));
        var row = Ui.Row(12,
            rank is { } r ? Ui.Text(r.ToString(), Style.Callout, Look.Secondary, FontWeight.SemiBold).Centered().Frame(width: 22) : null,
            leading,
            Ui.Column(2, Ui.Row(4, title, track.IsExplicit ? ExplicitBadge() : null), below).At(HorizontalAlignment.Stretch).Grow(),
            DownloadMark(track),
            heart,
            duration && track.Duration is > 0 and var length ? Ui.Text(Ui.Clock(length), Style.Subheadline, Look.Secondary) : null,
            new Press { Child = Ui.Icon("ellipsis", 20, Look.Secondary).Center(), Width = 32, Height = 44, Shrink = 0.86 }
                .Do(p => p.OnTap = () => Menus.Show(p, MediaItem.Of(track), remove, removeText)).Named(L.T("More")));
        row.Margin = new Thickness(gutter, 0, Math.Max(0, gutter - 6), 0);
        if (!track.IsPlayable) row.Opacity = 0.4;

        void Now()
        {
            var current = Model.Player.Current?.Id == track.Id;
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

    /// <summary>Play filled with the page's color, Shuffle beside it on glass.</summary>
    public static Control PlayButtons(PageTint tint, Func<bool> isCurrent, Action play, Action shuffle, bool enabled = true)
    {
        var icon = Ui.Icon("play.fill", 18, tint.OnAccent);
        var word = Ui.Text(L.T("Play"), Style.Headline, tint.OnAccent);
        var left = new Press
        {
            Shrink = 0.96, Dim = 0.85, IsEnabled = enabled,
            OnTap = () => { if (isCurrent()) Model.Player.TogglePlayPause(); else play(); },
            Child = Ui.Rounded(Ui.Row(7, icon, word).Center(), tint.Accent, 25).Frame(height: 50),
        };
        left.OnPlayer(() =>
        {
            var playing = isCurrent() && Model.Player.IsPlaying;
            icon.Icon = playing ? "pause.fill" : "play.fill";
            word.Text = L.T(playing ? "Pause" : "Play");
        }, nameof(PlayerController.Current), nameof(PlayerController.IsPlaying), nameof(PlayerController.State), nameof(PlayerController.CurrentContext));
        var right = new Press
        {
            Shrink = 0.96, Dim = 0.85, OnTap = shuffle, IsEnabled = enabled,
            Child = Ui.Rounded(Ui.Row(7, Ui.Icon("shuffle", 18, tint.Accent), Ui.Text(L.T("Shuffle"), Style.Headline, tint.Accent)).Center(), Look.Fill, 25).Frame(height: 50),
        };
        return Ui.Row(12, left.Grow(), right.Grow()).PadX(Ui.Gutter);
    }

    /// <summary>A filled capsule button.</summary>
    public static Control Button(string text, Action tapped, bool prominent = true, string? icon = null, IBrush? accent = null) => new Press
    {
        Shrink = 0.96, OnTap = tapped, HorizontalAlignment = HorizontalAlignment.Center,
        Child = Ui.Rounded(Ui.Row(7, icon is null ? null : Ui.Icon(icon, 17, prominent ? Look.OnAccent : accent ?? Look.Accent),
            Ui.Text(text, Style.Headline, prominent ? Look.OnAccent : accent ?? Look.Accent)).Center(), prominent ? accent ?? Look.Accent : Look.Fill, 24, new Thickness(22, 0)).Frame(height: 48),
    };

    public static Control TextButton(string text, Action tapped, IBrush? color = null) =>
        new Press { Child = Ui.Text(text, Style.Body, color ?? Look.Accent, FontWeight.SemiBold), OnTap = tapped, Shrink = 1, Dim = 0.5 };

    // MARK: Tiles

    public static Control ColorTile(string symbol, Color color, double size = 40) => new Border
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.26), VerticalAlignment = VerticalAlignment.Center,
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new(color.Mix(Colors.White, 0.15), 0), new(color.Mix(Colors.Black, 0.25), 1) },
        },
        BoxShadow = new BoxShadows(new BoxShadow { Blur = 10, OffsetY = 2, Color = color.Fade(0.35) }),
        Child = Ui.Icon(symbol, size * 0.52, Brushes.White).Center(),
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
    public static Control Loading<T>(Func<Task<T>> load, Func<T, Control> show, T? ready = null, Action<T>? loaded = null) where T : class
    {
        var host = new Panel();
        async void Start()
        {
            host.Children.Clear();
            host.Children.Add(new Spinner { Width = 30, Height = 30, Margin = new Thickness(0, 180, 0, 0) }.At(HorizontalAlignment.Center, VerticalAlignment.Top));
            try
            {
                var value = await load();
                loaded?.Invoke(value);
                Put(show(value), fade: true);
            }
            catch (Exception e)
            {
                if (e is not OperationCanceledException) Log.Error("page", e);
                var offline = e is ProviderException { Kind: ProviderErrorKind.Network } or HttpRequestException;
                if (Model.IsOffline) { Put(Offline(Start), fade: false); return; }
                Put(Unavailable(L.T(offline ? "You're Offline" : "Couldn't Load This"), offline ? "wifi.slash" : "exclamationmark.triangle.fill", AppModel.Describe(e), Look.Tint("orange"),
                    Button(L.T("Try Again"), Start)), fade: false);
            }
        }
        void Put(Control view, bool fade)
        {
            host.Children.Clear();
            host.Children.Add(view);
            if (!fade) return;
            var motion = new Motion(host, v => view.Opacity = v);
            motion.Set(0);
            Dispatcher.UIThread.Post(() => motion.Ease(1, 0.25));
        }
        if (ready is not null)
        {
            loaded?.Invoke(ready);
            host.Children.Add(show(ready));
        }
        else Start();
        return host;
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
