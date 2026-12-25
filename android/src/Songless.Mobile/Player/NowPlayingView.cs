using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

public enum PlayerMode { Artwork, Lyrics, Queue }

/// <summary>Now Playing (NowPlayingView.swift): the song's colors behind a big cover, the title and the heart, the
/// scrubber, the transport and the row for lyrics and queue. Comes up out of the mini player and goes back down on a pull.</summary>
public sealed partial class NowPlayingView : Panel
{
    private const double Side = 24;

    private readonly AppModel _model;
    private readonly PlayerController _player;
    private readonly Motion _rise;
    private readonly Motion _dim;
    private readonly Motion _swap;
    private readonly Border _sheet = new() { ClipToBounds = true };
    private readonly Speed _speed = new();
    private readonly MeshBackdrop _mesh = new();
    private readonly Border _veil = new() { Background = Brushes.Black, Opacity = 0, IsHitTestVisible = false };
    private PlayerMode _mode;
    private bool _pulling, _built;
    private double _from;
    private Action? _room;
    private Panel _middle = null!;
    private Control _lyricsButton = null!, _queueButton = null!;
    private Border _lyricsOn = null!, _queueOn = null!;

    public NowPlayingView(AppModel model)
    {
        (_model, _player) = (model, model.Player);
        IsVisible = false;
        _rise = new Motion(this, Place);
        _dim = new Motion(this, v => _veil.Opacity = v);
        _swap = new Motion(this, v => { if (_middle is not null) _middle.Opacity = v; });
        FollowHub();
        Children.Add(_sheet);
        void Fit() => _room?.Invoke();
        this.While(() => Shell.Current.SafeAreaChanged += Fit, () => Shell.Current.SafeAreaChanged -= Fit);
        this.OnPlayer(() =>
        {
            if (_player.Current is null && IsShown && !IsRemote) Show(false);
            _mesh.Show(ShownArtwork);
        }, nameof(PlayerController.Current));
    }

    public bool IsShown { get; private set; }
    /// <summary>Nothing of the pages behind is to be seen.</summary>
    public bool IsCovering { get; private set; }
    public event Action? CoveringChanged;
    public PlayerMode Mode => _mode;

    /// <summary>Out of the mini player, or back into it.</summary>
    public void Show(bool on)
    {
        if (on == IsShown || (on && _player.Current is null && !IsRemote)) return;
        IsShown = on;
        WatchRemote();
        if (on)
        {
            if (!_built) Build();
            IsVisible = true;
            _rise.Spring(1, 0.46, 0.94);
            _model.Lyrics.Changed += LyricsChanged;
            Platform.Current.SetBars(true);
            Platform.Current.AllowLandscape(!IsRemote);
            Watch();
        }
        else
        {
            TrimEditing.Set(null);
            _rise.Spring(0, 0.4, 1, done: () => { if (!IsShown) { IsVisible = false; _canvas?.Rest(); } });
            _model.Lyrics.Changed -= LyricsChanged;
            Platform.Current.SetBars(Look.IsDark);
            Watch();
            Platform.Current.AllowLandscape(false);
        }
    }

    /// <summary>For screenshots: there at once.</summary>
    public void ShowAtOnce(PlayerMode mode)
    {
        if (!IsShown) Show(true);
        _rise.Set(1);
        Switch(mode);
        _swap.Set(1);
        _dim.Set(mode == PlayerMode.Artwork ? 0 : 0.22);
    }

    private void LyricsChanged(string id)
    {
        // The lyrics themselves follow on their own; sideways, the queue takes their place when there are none.
        if (_sideways && id == _player.Current?.Id) _beside?.Invoke();
    }

    /// <summary>From lyrics or queue back to the cover first.</summary>
    public bool Back()
    {
        if (_sideways || _mode == PlayerMode.Artwork) return false;
        Switch(PlayerMode.Artwork);
        return true;
    }

    public void Reload()
    {
        if (_built) Build();
    }

    private void Place(double v)
    {
        var tall = Math.Max(1, Bounds.Height);
        _sheet.RenderTransform = new TranslateTransform(0, (1 - v) * tall);
        _canvas?.Lift((1 - v) * tall);
        var round = v >= 0.999 ? 0 : 38 * Math.Min(1, (1 - v) * 12);
        _sheet.CornerRadius = new CornerRadius(round, round, 0, 0);
        if (v >= 0.999 == IsCovering) return;
        IsCovering = !IsCovering;
        CoveringChanged?.Invoke();
    }

    protected override Size ArrangeOverride(Size final)
    {
        var size = base.ArrangeOverride(final);
        if (!_rise.IsRunning) Place(_rise.Value);
        return size;
    }

    // MARK: Pulling down

    private void Pull(Control handle)
    {
        handle.AddHandler(PointerPressedEvent, (_, e) =>
        {
            (_pulling, _from) = (false, e.GetPosition(this).Y);
            _speed.Start(_from);
            _down = true;
        }, RoutingStrategies.Tunnel);
        handle.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (!_down) return;
            var y = e.GetPosition(this).Y;
            _speed.Add(y);
            if (!_pulling && y - _from > 14) { _pulling = true; _from = y; e.Pointer.Capture(handle); }
            if (_pulling) { _rise.Set(1 - Math.Max(0, y - _from) / Math.Max(1, Bounds.Height)); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        handle.AddHandler(PointerReleasedEvent, (_, _) => Let(), RoutingStrategies.Tunnel, handledEventsToo: true);
        handle.PointerCaptureLost += (_, _) => Let();
    }

    private bool _down;

    private void Let()
    {
        _down = false;
        if (!_pulling) return;
        _pulling = false;
        if (_speed.Value > 650 || _rise.Value < 0.72) Show(false);
        else _rise.Spring(1, 0.36, 0.86);
    }

    // MARK: Building

    private static IBrush Quiet => Look.White(0.65);

    private void Build()
    {
        _built = true;
        var shade = new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new(Colors.Black.Fade(0), 0), new(Colors.Black.Fade(0.25), 0.45), new(Colors.Black.Fade(0.62), 1) },
            },
        };
        if (BuildRemote(shade)) return;
        if (_sideways)
        {
            var across = Sideways();
            _sheet.Child = Backdrop(shade, Lights(), across);
            _room = () => across.Margin = new Thickness(Math.Max(Shell.Current.Safe.Left, 20), Math.Max(Shell.Current.Safe.Top, 8), Math.Max(Shell.Current.Safe.Right, 20), Math.Max(Shell.Current.Safe.Bottom, 8));
            _room();
            _dim.Ease(0.22, 0.3);
            Watch();
            return;
        }
        _middle = new Panel();
        var top = TopBar();
        var column = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = { top, _middle, Bottom() } };
        Grid.SetRow(_middle, 1);
        Grid.SetRow(column.Children[2], 2);
        void Room() => column.Margin = new Thickness(0, Shell.Current.Safe.Top + 6, 0, Math.Max(Shell.Current.Safe.Bottom, 14) + 2);
        _sheet.Child = Backdrop(shade, Lights(), column);
        _room = Room;
        Room();
        Pull(top);
        Switch(_mode);
    }

    // MARK: Sideways (LandscapePlayer in NowPlayingView.swift)

    private bool _sideways;
    private Action? _beside;

    /// <summary>The phone turned sideways: the song on the left, its lyrics on the right (the queue when it has none).</summary>
    private Grid Sideways()
    {
        var width = Bounds.Width - Math.Max(Shell.Current.Safe.Left, 20) - Math.Max(Shell.Current.Safe.Right, 20);
        var wide = Math.Min(380, Math.Max(268, width * 0.4));
        var art = new ArtworkView(null) { CornerRadius = 10, HasBorder = true, HorizontalAlignment = HorizontalAlignment.Left };
        art.OnPlayer(() => art.Artwork = _player.Current?.Artwork, nameof(PlayerController.Current));
        art.Width = art.Height = Math.Max(72, Math.Min(wide, Bounds.Height - 236 - Shell.Current.Safe.Top / 2));
        var close = new Press
        {
            Shrink = 0.88, Width = 44, Height = 44, OnTap = () => Show(false), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Child = Ui.Rounded(Ui.Icon("chevron.down", 18, Brushes.White).Center(), Look.White(0.16), 18).Frame(36, 36).Center(),
        }.Named(L.T("Close"));
        var song = Ui.Column(8, Ui.Layers(art, close), TitleRow(Style.Headline, Style.Subheadline), new TracklistRow(_player), new SongBar(_player), Transport());
        song.VerticalAlignment = VerticalAlignment.Center;
        song.Width = wide;
        var beside = new Panel();
        bool? queue = null;
        void Beside()
        {
            var none = _player.Current is { } t && _model.Lyrics.Knows(t) && _model.Lyrics.Cached(t) is null;
            if (none == queue) return;
            queue = none;
            beside.Children.Clear();
            beside.Children.Add(none ? new QueueView(_model) : new LyricsView(_model));
        }
        // One of the listener's files: its lyrics may be asked for again.
        _beside = () => { if (_player.Current is { } t && OpenMusic.Core.Library.OwnShare.IsOwnOrFor(t)) Find(); else Beside(); };
        async void Find()
        {
            Beside();
            if (_player.Current is not { } track) return;
            try { await _model.Lyrics.LoadAsync(track); } catch (Exception) { return; } // the lyrics say so themselves
            if (_player.Current?.Id == track.Id) Beside();
        }
        beside.OnPlayer(Find, nameof(PlayerController.Current));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,32,*"), Children = { song, beside } };
        Grid.SetColumn(beside, 2);
        return grid;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var sideways = e.NewSize.Width > e.NewSize.Height && e.NewSize.Height < 560;
        if (sideways == _sideways) return;
        _sideways = sideways;
        if (_built) Dispatcher.UIThread.Post(Build);
    }

    private Control TopBar()
    {
        var kind = Ui.Text("", Style.Caption2, Look.White(0.6), FontWeight.Bold).Centered();
        kind.LetterSpacing = 1.4;
        var source = Ui.Text("", Style.Footnote, Brushes.White, FontWeight.Bold).Centered();
        var hasCanvas = _model.Canvases.IsAvailable;
        // In the middle between the buttons, two of them on the right.
        source.MaxWidth = hasCanvas ? Math.Clamp(Shell.Current.Bounds.Width - 216, 110, 230) : 230;
        Control words = Ui.Column(1, kind, source).Center();
        words.OnPlayer(() =>
        {
            var context = _player.CurrentContext;
            kind.Text = L.T(context is null or { Kind: PlaybackContextKind.Autoplay } ? "NOW PLAYING" : "PLAYING FROM");
            var said = context switch { null => "", { Kind: PlaybackContextKind.Autoplay } => L.T("Autoplay"), { Kind: PlaybackContextKind.Search, Title: var title } => L.F("Search: %@", title), { Title: var title } => title };
            source.Text = said;
            source.IsVisible = said.Length > 0;
        }, nameof(PlayerController.Current), nameof(PlayerController.CurrentContext));
        return new Panel
        {
            Height = 44, Margin = new Thickness(14, 0),
            Children =
            {
                Ui.IconButton("chevron.down", 24, () => Show(false), Brushes.White, 48, L.T("Close")).At(HorizontalAlignment.Left),
                words,
                Ui.Row(0, hasCanvas ? CanvasMark() : null, Button("ellipsis", 24, from => { if (_player.Current is { } t) SongMenu(from, t); }, L.T("More"))).At(HorizontalAlignment.Right),
            },
        };
    }

    private static Press Button(string icon, double size, Action<Control> tapped, string name)
    {
        Press? press = null;
        press = new Press { Shrink = 0.84, Width = 48, Height = 48, Child = Ui.Icon(icon, size, Brushes.White).Center(), OnTap = () => tapped(press!) };
        return press.Named(name);
    }

    private void SongMenu(Control from, Track track)
    {
        var lines = Menus.For(MediaItem.Of(track)).ToList();
        lines.Add(MenuLine.Gap);
        lines.Add(Menus.Transition(track, _player.NextEntry?.Track));
        lines.AddRange(Menus.Adjust(track));
        if (track.IsOwn || _model.Can(ProviderCapabilities.Lyrics, track.Provider)) lines.Add(new(L.T("Choose Lyrics…"), "text.magnifyingglass", () => _model.ShowSheet(Pages.SettingsSheet.ForLyricsVersions(track))));
        lines.Add(new(L.T("Auto Mode"), "car", _model.Auto.Open));
        lines.Add(new(Menus.SleepTitle(), "moon.zzz", More: () => Task.FromResult(Menus.SleepLines())));
        Menus.Show(from, lines, dark: true);
    }

    // MARK: Modes

    private void Switch(PlayerMode mode)
    {
        if (SwitchRemote(mode)) return;
        var changed = mode != _mode;
        _mode = mode;
        _middle.Children.Clear();
        _middle.Children.Add(mode switch { PlayerMode.Artwork => ArtworkMode(), PlayerMode.Lyrics => CompactMode(new LyricsView(_model)), _ => CompactMode(new QueueView(_model)) });
        _lyricsOn.IsVisible = mode == PlayerMode.Lyrics;
        _queueOn.IsVisible = mode == PlayerMode.Queue;
        _dim.Ease(mode == PlayerMode.Artwork ? 0 : 0.22, 0.3);
        Watch();
        ModeChanged?.Invoke();
        if (!changed) return;
        _swap.Set(0.1);
        _swap.Ease(1, 0.28);
    }

    private Control ArtworkMode()
    {
        var art = new BigArtwork(_player) { Moving = Canvas.Shift, SwipedAway = Canvas.SwipedAway };
        void Cover() => art.Cover = Canvas.Cover;
        art.While(() => { Canvas.CoverChanged += Cover; Cover(); }, () => Canvas.CoverChanged -= Cover);
        Pull(art);
        var row = TitleRow(Style.Title2, Style.Body);
        row.Margin = new Thickness(Side, 0, Side - 10, 0);
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { art, row } };
        Grid.SetRow(row, 1);
        return grid;
    }

    private string? ArtistLine => _player.IsWaitingForConnection ? L.T("Waiting for connection") : _player.Current?.ArtistLine;

    private Control TitleRow(Style large, Style small)
    {
        var title = Ui.Text("", large, Brushes.White, FontWeight.Bold);
        var artist = Ui.Text("", small, Quiet, FontWeight.Medium);
        var badge = Parts.DiscoveryBadge(Look.White(0.14), Look.White(0.85));
        var heart = HeartButton(24);
        var artistPress = new Press { Child = Ui.Row(6, badge, artist), Shrink = 1, Dim = 0.6, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, OnTap = () => { if (_player.Current is { } t) _model.GoToArtist(t); } }.Reach(0, 13);
        // A stand-in from YouTube Music: which recording plays, and a tap chooses another (NowPlayingView.Version.cs).
        var version = VersionMark();
        version.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(version, 1);
        // The artist gives way (trimmed) before the mark does; with a short artist the mark sits right after it.
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), HorizontalAlignment = HorizontalAlignment.Left, Children = { artistPress, version } };
        var row = Ui.Row(10, Ui.Column(2, title, line).Grow(), heart);
        row.OnPlayer(() =>
        {
            title.Text = _player.Current?.DisplayTitle;
            artist.Text = ArtistLine;
            badge.IsVisible = _player.CurrentEntry?.IsDiscovery == true;
        }, nameof(PlayerController.Current), nameof(PlayerController.IsWaitingForConnection));
        return row;
    }

    /// <summary>The song small at the top, the lyrics or the queue below.</summary>
    private Control CompactMode(Control below)
    {
        var art = new ArtworkView(null) { CornerRadius = 8, HasBorder = true, Width = 60, Height = 60 };
        var title = Ui.Text("", Style.Headline, Brushes.White);
        var artist = Ui.Text("", Style.Subheadline, Quiet);
        var badge = Parts.DiscoveryBadge(Look.White(0.14), Look.White(0.85));
        var row = Ui.Row(12, new Press { Child = art, OnTap = () => Switch(PlayerMode.Artwork) }, Ui.Column(2, title, Ui.Row(6, badge, artist)).Grow(), HeartButton(22));
        row.Margin = new Thickness(Side, 14, Side - 10, 10);
        row.OnPlayer(() =>
        {
            art.Artwork = _player.Current?.Artwork;
            title.Text = _player.Current?.DisplayTitle;
            artist.Text = ArtistLine;
            badge.IsVisible = _player.CurrentEntry?.IsDiscovery == true;
        }, nameof(PlayerController.Current), nameof(PlayerController.IsWaitingForConnection));
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { row, below } };
        Grid.SetRow(below, 1);
        return grid;
    }

    private Control HeartButton(double size)
    {
        var icon = Ui.Icon("heart", size, Brushes.White);
        var press = new Press { Shrink = 0.78, Width = 46, Height = 46, Child = icon.Center(), OnTap = () => { if (_player.Current is { } t) { Haptics.Impact(); _model.ToggleLike(t); } } };
        press.Named(L.T("Like")).IsChecked = false;
        void Now()
        {
            if (_player.Current is not { } t) return;
            press.IsVisible = _model.CanLike(t);
            var liked = _model.IsLiked(t);
            icon.Icon = liked ? "heart.fill" : "heart";
            icon.Foreground = liked ? Look.Solid(Color.Parse("#FF375F")) : Brushes.White;
            press.Named(L.T(liked ? "Unlike" : "Like")).IsChecked = liked;
        }
        void Liked(string _) => Now();
        press.OnPlayer(() => { Now(); if (_player.Current is { } t) _ = _model.CheckLikedAsync(t); }, nameof(PlayerController.Current));
        press.While(() => _model.LikeChanged += Liked, () => _model.LikeChanged -= Liked);
        return press;
    }

    // MARK: Scrubber, transport, bottom row

    private Control Bottom()
    {
        var scrubber = new SongBar(_player) { Margin = new Thickness(Side, 14, Side, 0) };
        var transport = Transport();
        transport.Margin = new Thickness(Side - 10, 12, Side - 10, 0);
        (_lyricsButton, _lyricsOn) = ModeButton("quote.bubble", L.T("Lyrics"), PlayerMode.Lyrics);
        (_queueButton, _queueOn) = ModeButton("list.bullet", L.T("Queue"), PlayerMode.Queue);
        var row = Ui.Row(0, Button("hifispeaker", 22, _ => Platform.Current.ShowOutputs(), L.T("Speakers and Devices")), DevicesButton(), Ui.Spacer(), _lyricsButton, Ui.Spacer(), _queueButton);
        row.Margin = new Thickness(Side - 4, 16, Side - 4, 0);
        return Ui.Column(0, new TracklistRow(_player) { Margin = new Thickness(Side, 12, Side, 0) }, scrubber, transport, row);
    }

    private Control Transport()
    {
        var play = Ui.Icon("play.fill", 32, Brushes.Black);
        var ring = new LoadingRing { Width = 78, Height = 78, IsVisible = false };
        var disc = new Press
        {
            Shrink = 0.9, Dim = 1, Width = 78, Height = 78, OnTap = () => { Haptics.Impact(); _player.TogglePlayPause(); },
            Child = Ui.Layers(new Border { Width = 70, Height = 70, CornerRadius = new CornerRadius(35), Background = Brushes.White, Child = Shade.Under(play.Center(), 35, (18, 6, Colors.Black.Fade(0.25))) }.Center(), ring),
        }.Named(L.T("Play"));
        disc.OnPlayer(() =>
        {
            play.Icon = _player.IsPlaying ? "pause.fill" : "play.fill";
            disc.Named(L.T(_player.IsPlaying ? "Pause" : "Play"));
            ring.IsVisible = _player.State is PlaybackState.Loading or PlaybackState.Buffering && _player.IsPlaying;
        }, nameof(PlayerController.State), nameof(PlayerController.IsPlaying));

        var shuffle = Toggle("shuffle", L.T("Shuffle"), _model.NextShuffle);
        var repeat = Toggle("repeat", L.T("Repeat"), _model.NextRepeat);
        var transport = Ui.Row(0, shuffle.View, Ui.Spacer(), Button("backward.fill", 34, _ => { Haptics.Impact(); _player.Previous(); }, L.T("Previous")).Frame(64, 64), Ui.Spacer(), disc, Ui.Spacer(),
            Button("forward.fill", 34, _ => { Haptics.Impact(); _player.Next(); }, L.T("Next")).Frame(64, 64), Ui.Spacer(), repeat.View);
        transport.OnPlayer(() =>
        {
            shuffle.Set(_player.Shuffle, _player.ShuffleMode == ShuffleMode.Discover ? "sparkles" : "shuffle");
            shuffle.View.Named(_model.ShuffleName);
            repeat.Set(_player.RepeatMode != RepeatMode.Off, _player.RepeatMode == RepeatMode.One ? "repeat.1" : "repeat");
        }, nameof(PlayerController.Shuffle), nameof(PlayerController.ShuffleMode), nameof(PlayerController.RepeatMode), nameof(PlayerController.DiscoverRests));
        return transport;
    }

    private (Control View, Action<bool, string> Set) Toggle(string symbol, string name, Action tapped)
    {
        var icon = Ui.Icon(symbol, 23, Brushes.White);
        var dot = new Border { Width = 4.5, Height = 4.5, CornerRadius = new CornerRadius(2.25), Background = Look.Accent, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5) };
        var press = new Press { Shrink = 0.84, Width = 48, Height = 48, Child = Ui.Layers(icon.Center(), dot), OnTap = () => { Haptics.Selection(); tapped(); } }.Named(name);
        return (press, (on, which) =>
        {
            icon.Icon = which;
            icon.Foreground = on ? Look.Accent : Look.White(0.75);
            dot.IsVisible = on;
            press.IsChecked = on;
        });
    }

    private (Control, Border) ModeButton(string symbol, string name, PlayerMode mode)
    {
        var on = new Border { Width = 42, Height = 36, CornerRadius = new CornerRadius(11), Background = Look.White(0.2), IsVisible = false };
        return (new Press
        {
            Shrink = 0.88, Width = 48, Height = 48, OnTap = () => { Haptics.Selection(); Switch(_mode == mode ? PlayerMode.Artwork : mode); },
            Child = Ui.Layers(on.Center(), Ui.Icon(symbol, 23, Brushes.White).Center()),
        }.Named(name), on);
    }
}

/// <summary>The cover, as large as it fits; smaller while paused; a swipe brings the next or the last song.</summary>
public sealed class BigArtwork : Panel
{
    private readonly PlayerController _player;
    private readonly ArtworkView _now = new(null) { CornerRadius = 14, HasBorder = true }, _beside = new(null) { CornerRadius = 14, HasBorder = true, IsVisible = false };
    private readonly Border _frame;
    private readonly Motion _slide, _size;
    private readonly Speed _speed = new();
    private bool _down, _sliding;
    private Point _start;
    private double _side;

    public BigArtwork(PlayerController player)
    {
        _player = player;
        Background = Brushes.Transparent;
        _frame = new Border { Child = Shade.Under(_now, 14, (50, 18, Colors.Black.Fade(0.42))), CornerRadius = new CornerRadius(14) };
        _slide = new Motion(this, _ => Place());
        _size = new Motion(this, _ => Place());
        _size.Set(1);
        Children.Add(_beside);
        Children.Add(_frame);
        this.OnPlayer(() => { _now.Artwork = player.Current?.Artwork; }, nameof(PlayerController.Current));
        this.OnPlayer(() =>
        {
            var want = player.IsPlaying ? 1 : 0.84;
            if (Math.Abs(_size.Goal - want) > 0.001) _size.Spring(want, 0.5, 0.72);
        }, nameof(PlayerController.IsPlaying), nameof(PlayerController.State));
        PointerPressed += (_, e) => { (_down, _sliding, _start) = (true, false, e.GetPosition(this)); _speed.Start(_start.X); };
        PointerMoved += Moved;
        PointerReleased += (_, _) => Let();
        PointerCaptureLost += (_, _) => Let();
    }

    /// <summary>How far a swipe moved the cover, and that one took it off the screen: what shows in its place goes along.</summary>
    public Action<double>? Moving { get; init; }
    public Action? SwipedAway { get; init; }

    /// <summary>0 while a Canvas is in its place. It still takes the swipes then.</summary>
    public double Cover { set => _frame.Opacity = _beside.Opacity = value; }

    private Track? Neighbour(int by)
    {
        if (_player.CurrentIndex is not { } i) return null;
        var at = i + by;
        return at >= 0 && at < _player.Queue.Count ? _player.Queue[at].Track : null;
    }

    private void Moved(object? sender, PointerEventArgs e)
    {
        if (!_down) return;
        var d = e.GetPosition(this) - _start;
        if (!_sliding)
        {
            if (Math.Abs(d.X) < 12 || Math.Abs(d.X) < Math.Abs(d.Y)) return;
            _sliding = true;
            e.Pointer.Capture(this);
        }
        _speed.Add(e.GetPosition(this).X);
        var beside = Neighbour(d.X < 0 ? 1 : -1);
        _beside.Artwork = beside?.Artwork;
        _beside.IsVisible = beside is not null;
        _slide.Set(beside is null ? d.X * 0.25 : d.X);
    }

    private void Let()
    {
        _down = false;
        if (!_sliding) return;
        _sliding = false;
        var x = _slide.Value;
        var go = _beside.IsVisible && (Math.Abs(x) > _side * 0.3 || Math.Abs(_speed.Value) > 600 && Math.Sign(_speed.Value) == Math.Sign(x));
        if (!go) { _slide.Spring(0, 0.35, 0.8, done: () => _beside.IsVisible = false); return; }
        var next = x < 0;
        Haptics.Impact();
        _slide.Spring(next ? -(_side + 40) : _side + 40, 0.3, 1, done: () =>
        {
            _now.Artwork = _beside.Artwork;
            SwipedAway?.Invoke();
            _slide.Set(0);
            _beside.IsVisible = false;
            // Back by swipe is always the song before, also late in a song.
            if (next) _player.Next();
            else _player.BackOneEntry();
        });
    }

    private void Place()
    {
        var x = _slide.Value;
        Moving?.Invoke(x / Math.Max(1, _side + 40) * Math.Max(1, Bounds.Width));
        _frame.RenderTransform = new TransformGroup { Children = { new ScaleTransform(_size.Value, _size.Value), new TranslateTransform(x, 0) } };
        _beside.RenderTransform = new TransformGroup { Children = { new ScaleTransform(_size.Value, _size.Value), new TranslateTransform(x + (x < 0 ? 1 : -1) * (_side + 40), 0) } };
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(available);
        return new Size(double.IsInfinity(available.Width) ? 300 : available.Width, double.IsInfinity(available.Height) ? 300 : available.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        _side = Math.Max(0, Math.Min(final.Width - 48, final.Height - 40));
        var box = new Rect((final.Width - _side) / 2, (final.Height - _side) / 2, _side, _side);
        _frame.Arrange(box);
        _beside.Arrange(box);
        Place();
        return final;
    }
}

/// <summary>The line of the song: thicker with a knob while it is dragged, the times below; where Flow brings in the next
/// song and the song's own start and end are marked on it.</summary>
public sealed class Scrubber : Control
{
    private readonly PlayerController _player;
    private readonly Motion _grow;
    /// <summary>How far down the line itself is.</summary>
    public const double LineAt = 14;

    private readonly ScrubFinger _finger = new();
    private double? _drag;
    private DispatcherTimer? _tick;
    private ArtworkPalette? _palette;
    private readonly FlowCapsule _flow;

    public Scrubber(PlayerController player)
    {
        _player = player;
        _flow = new FlowCapsule(this, InvalidateVisual, () => IsSeen);
        Height = 46;
        Cursor = new Cursor(StandardCursorType.Hand);
        _grow = new Motion(this, _ => InvalidateVisual());
        this.OnPlayer(Refresh, nameof(PlayerController.CurrentTime), nameof(PlayerController.Duration), nameof(PlayerController.State));
        this.OnPlayer(Clock, nameof(PlayerController.IsPlaying), nameof(PlayerController.State));
        this.OnPlayer(async () => { Refresh(); _palette = await ArtworkPalette.LoadAsync(player.Current?.Artwork); InvalidateVisual(); }, nameof(PlayerController.Current));
        PointerPressed += (_, e) => _finger.Press(e, this);
        PointerMoved += (_, e) =>
        {
            if (Length <= 0 || !_finger.Move(e, this, Bounds.Width, () => _player.ExactTime / Length)) return;
            if (_drag is null) { e.Pointer.Capture(this); _grow.Spring(1, 0.25, 0.8); }
            _drag = _finger.Fraction;
            e.Handled = true;
            InvalidateVisual();
        };
        PointerReleased += (_, _) => Let(true);
        PointerCaptureLost += (_, _) => Let(false);
    }

    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        new ScrubberPeer(this, () => Length, () => _player.ExactTime, seconds => _player.Seek(seconds));

    /// <summary>Somebody may be looking at it: Now Playing is open, and the app in front.</summary>
    public bool IsSeen => IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null && Platform.Current.IsInForeground;
    internal FlowCapsule Flow => _flow;

    /// <summary>Nobody sees it any more.</summary>
    public Action? Hidden { get; set; }

    /// <summary>The position shown moved on.</summary>
    public Action? Moved { get; set; }

    /// <summary>The place, the transition's capsule and what goes by them, as they are now.</summary>
    public void Refresh()
    {
        _flow.Update(Audio.FlowMarker.Mark, _player.Current?.Id, _player.ExactTime);
        Moved?.Invoke();
        InvalidateVisual();
    }

    /// <summary>The two times grow with Android's font size, as far as the place under the line allows.</summary>
    public static double TimeSize => Math.Round(12 * Math.Clamp(Ui.TextScale, 1, 1.25), 1);

    private static FormattedText Time(string words, double? size = null)
    {
        var text = new FormattedText(words, L.Culture, FlowDirection.LeftToRight, Face, size ?? TimeSize, Look.White(0.6));
        text.SetFontFeatures(Digits);
        return text;
    }

    private static readonly Typeface Face = new("fonts:Inter#Inter", weight: FontWeight.Medium);
    /// <summary>All of one width.</summary>
    private static readonly FontFeatureCollection Digits = [FontFeature.Parse("tnum")];

    public static double WidthOf(string words, double? size = null) => Time(words, size).Width;
    /// <summary>What lies free between the two times.</summary>
    public double Between => Bounds.Width - 2 * (WidthOf("-" + Ui.Clock(Length)) + 8);

    /// <summary>The line moves on four times a second, but only while a song plays and the line is in sight: none in a
    /// pause, none behind a closed Now Playing (no timers while paused).</summary>
    private void Clock()
    {
        var runs = _player.IsPlaying && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null;
        if (!runs) { _tick?.Stop(); return; }
        _tick ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => { if (_drag is null) Refresh(); });
        if (_tick.IsEnabled) return;
        _tick.Start();
        Refresh();
    }

    /// <summary>What it lies in: Now Playing hides by IsVisible when it closes.</summary>
    private readonly List<Visual> _around = [];

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        for (var at = this.GetVisualParent(); at is not null; at = at.GetVisualParent())
        {
            at.PropertyChanged += Seen;
            _around.Add(at);
        }
        Clock();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        foreach (var at in _around) at.PropertyChanged -= Seen;
        _around.Clear();
        _tick?.Stop();
        _flow.Settle();
        Hidden?.Invoke();
    }

    private void Seen(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (!IsSeen) { _flow.Settle(); Hidden?.Invoke(); }
        Clock();
    }

    private double Length => _player.Duration ?? _player.Current?.Duration ?? 0;
    /// <summary>The handles show instead of the marks.</summary>
    public bool HidesTrim { get; set; }

    private void Let(bool take)
    {
        _finger.Let();
        if (_drag is not { } at) return;
        _drag = null;
        _grow.Spring(0, 0.3, 0.85);
        if (take && Length > 0) _player.Seek(at * Length);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var length = Length;
        var seconds = _drag is { } d ? d * length : _player.ExactTime;
        var part = length > 0 ? Math.Clamp(seconds / length, 0, 1) : 0;
        var tall = 4 + 2 * _grow.Value;
        var y = LineAt;
        var line = new Rect(0, y - tall / 2, Bounds.Width, tall);
        IBrush ink = AppModel.Current.Settings.SongColoredProgress && FlowCapsule.Ink(_palette) is { } own ? Look.Solid(own) : Brushes.White;
        // Where the next song comes in, and how long both play together, is a part of its own in it.
        _flow.Draw(context, line, length, part, () =>
        {
            context.DrawRectangle(Rest, null, new RoundedRect(line, tall / 2));
            context.DrawRectangle(ink, null, new RoundedRect(line.WithWidth(Math.Max(tall, Bounds.Width * part)), tall / 2));
            TracklistMarks.Draw(context, _player, Bounds.Width, length, y);
        });
        if (!HidesTrim && length > SongTrim.MinLength && _player.CurrentTrim is { IsEmpty: false } trim)
            foreach (var end in new[] { trim.Start, trim.End })
                if (end is { } mark) context.DrawRectangle(Brushes.White, null, new RoundedRect(new Rect(Bounds.Width * mark / length - 1.25, y - 7, 2.5, 14), 1.25));
        var knob = 12 + 4 * _grow.Value;
        context.DrawEllipse(Brushes.White, null, new Point(Math.Max(knob / 2, Math.Min(Bounds.Width * part, Bounds.Width - knob / 2)), y), knob / 2, knob / 2);
        Written(ref _gone, seconds, false).Draw(context, new Point(0, 27));
        var left = Written(ref _left, length > 0 ? Math.Max(0, length - seconds) : null, true);
        left.Draw(context, new Point(Bounds.Width - left.Width, 27));
    }

    private static readonly IBrush Rest = Look.White(0.24);
    /// <summary>The two times as they were written last, and for which second.</summary>
    private (long At, TextLayout? Text) _gone, _left;

    /// <summary>A time is laid out once a second, not for every frame of what moves on the line (a FormattedText does it anew
    /// each time it is drawn).</summary>
    private static TextLayout Written(ref (long At, TextLayout? Text) last, double? seconds, bool left)
    {
        var at = seconds is { } s ? double.IsFinite(s) ? (long)Math.Floor(s) : 0 : -1;
        if (last.Text is { } known && last.At == at) return known;
        last.Text?.Dispose();
        var text = new TextLayout(seconds is { } now ? (left ? "-" : "") + Ui.Clock(now) : "--:--", Face, TimeSize, Look.White(0.6), fontFeatures: Digits);
        last = (at, text);
        return text;
    }
}

/// <summary>A thin ring running around the play button while a song loads.</summary>
public sealed class LoadingRing : Control
{
    private TimeSpan _now;

    public LoadingRing() => IsHitTestVisible = false;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible) TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Step);
    }

    private void Step(TimeSpan now)
    {
        if (!IsVisible || TopLevel.GetTopLevel(this) is not { } top) return;
        _now = now;
        InvalidateVisual();
        top.RequestAnimationFrame(Step);
    }

    public override void Render(DrawingContext context)
    {
        var r = Bounds.Width / 2 - 1.5;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var from = _now.TotalSeconds * 5.2;
        var arc = new StreamGeometry();
        using (var pen = arc.Open())
        {
            pen.BeginFigure(center + new Point(Math.Cos(from) * r, Math.Sin(from) * r), false);
            pen.ArcTo(center + new Point(Math.Cos(from + 1.9) * r, Math.Sin(from + 1.9) * r), new Size(r, r), 0, false, SweepDirection.Clockwise);
            pen.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(Look.White(0.85), 2.5, lineCap: PenLineCap.Round), arc);
    }
}
