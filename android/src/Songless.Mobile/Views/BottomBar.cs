using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;

namespace Songless.Mobile.Views;

/// <summary>iOS 26's tab bar with Songless's mini player above it: Home, Library and History in one glass capsule, Search
/// as a round of its own. Scrolling down folds it: the tab shown becomes a round on the left and the mini player moves
/// between the two; scrolling up, or a tap, brings it back.</summary>
public sealed partial class BottomBar : Panel
{
    private const double Side = 21, Tall = 62, Small = 50, Mini = 52;

    private readonly AppModel _model;
    private readonly Motion _fold;
    private readonly Motion _pill;
    private readonly Motion _song;
    private readonly EdgeBlur _edge = new() { AtBottom = true, Cover = 0.9 };
    private Glass _tabs = null!, _search = null!, _player = null!;
    private readonly Dictionary<AppTab, (Symbol Icon, TextBlock Word)> _items = [];
    private Stack _row = null!;
    private Symbol _folded = null!, _find = null!;
    private Border _selected = null!;
    private Control _next = null!;
    private double _down;

    private static readonly (AppTab Tab, string Name, string Symbol)[] Shown =
        [(AppTab.Home, "Home", "house.fill"), (AppTab.Library, "Library", "square.stack.fill"), (AppTab.History, "History", "clock.arrow.circlepath")];

    public BottomBar(AppModel model)
    {
        _model = model;
        _fold = new Motion(this, _ => { InvalidateMeasure(); Fade(); });
        _pill = new Motion(this, _ => InvalidateMeasure());
        _song = new Motion(this, _ => InvalidateMeasure());
        Build();
        FollowHub();
        model.TabChanged += _ => Select(true);
        this.OnPlayer(() =>
        {
            var want = HasPlayer ? 1 : 0;
            if (_song.Goal != want) _song.Spring(want, 0.45, 0.82);
        }, nameof(PlayerController.Current));
        Look.Changed += () => Select(false);
    }

    /// <summary>Where the mini player is: Now Playing comes out of it.</summary>
    public Rect PlayerBox => _player.Bounds;

    private void Build()
    {
        Children.Clear();
        _items.Clear();
        _selected = new Border { CornerRadius = new CornerRadius(27), Background = Look.FillStrong, IsHitTestVisible = false };
        _row = Ui.Row(0);
        foreach (var (tab, name, symbol) in Shown)
        {
            var icon = Ui.Icon(symbol, 25).Center();
            var word = new TextBlock { Text = L.T(name), FontSize = 10.5, LineHeight = 13, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            _items[tab] = (icon, word);
            _row.Children.Add(new Press { Child = Ui.Column(2, icon, word).At(HorizontalAlignment.Stretch), OnTap = () => _model.Tab = tab, Shrink = 0.92, Dim = 1, Height = Tall }.Named(L.T(name)).Grow());
        }
        _folded = Ui.Icon("house.fill", 25, Look.Accent).Center();
        _tabs = new Glass { From = _edge, CornerRadius = Tall / 2, HasShadow = true, Child = new Panel { Children = { _selected, _row, _folded } } };
        _find = Ui.Icon("magnifyingglass", 25).Center();
        _search = new Glass { From = _edge, CornerRadius = Tall / 2, HasShadow = true, Child = new Press { Child = _find, OnTap = () => _model.Tab = AppTab.Search, Shrink = 0.92, Dim = 1 }.Named(L.T("Search")) };
        _player = new Glass { From = _edge, CornerRadius = Mini / 2, HasShadow = true, Child = MakeBoth() };
        Children.Add(_edge);
        Children.Add(_player);
        Children.Add(_tabs);
        Children.Add(_search);
        Children.Add(_banner);
        Select(false);
        Fade();
    }

    public void Reload() { Build(); ReloadHub(); }

    private void Select(bool moves)
    {
        var at = Array.FindIndex(Shown, s => s.Tab == _model.Tab);
        foreach (var (tab, (icon, word)) in _items)
            icon.Foreground = word.Foreground = tab == _model.Tab ? Look.Accent : Look.Label;
        _find.Foreground = _model.Tab == AppTab.Search ? Look.Accent : Look.Label;
        _selected.IsVisible = at >= 0;
        // Search has no place in the capsule: folded, it shows the tab the capsule goes back to.
        _folded.Icon = at >= 0 ? Shown[at].Symbol : "house.fill";
        _folded.Foreground = at >= 0 ? Look.Accent : Look.Label;
        if (at < 0) return;
        if (moves) _pill.Spring(at, 0.38, 0.78);
        else _pill.Set(at);
    }

    // MARK: Folding

    /// <summary>The page scrolled.</summary>
    public void Follow(double offset, double by)
    {
        if (offset < 24) { Show(); return; }
        _down = Math.Sign(by) == Math.Sign(_down) ? _down + by : by;
        if (_down > 36 && _fold.Goal < 1) _fold.Spring(1, 0.42, 0.84);
        else if (_down < -30) Show();
    }

    public void Show()
    {
        _down = 0;
        if (_fold.Goal > 0) _fold.Spring(0, 0.42, 0.84);
    }

    /// <summary>For screenshots.</summary>
    public void Fold(bool on) => _fold.Set(on ? 1 : 0);

    private void Fade()
    {
        var f = Math.Clamp(_fold.Value, 0, 1);
        _row.Opacity = _selected.Opacity = Math.Clamp(1 - f * 2.2, 0, 1);
        _row.IsHitTestVisible = f < 0.5;
        _folded.Opacity = Math.Clamp(f * 2 - 1, 0, 1);
        _next.Opacity = Math.Clamp(1 - f * 2, 0, 1);
        _next.IsHitTestVisible = f < 0.5;
        (_remoteNext.Opacity, _remoteNext.IsHitTestVisible) = (_next.Opacity, f < 0.5);
    }

    private static double Between(double a, double b, double t) => a + (b - a) * t;
    private static Rect Between(Rect a, Rect b, double t) =>
        new(Between(a.X, b.X, t), Between(a.Y, b.Y, t), Between(a.Width, b.Width, t), Between(a.Height, b.Height, t));

    /// <summary>Everything is placed while measuring, as each pane's inside depends on its size.</summary>
    protected override Size MeasureOverride(Size final)
    {
        // Android asks once before the window has a size.
        if (final.Width < 200 || double.IsInfinity(final.Width) || double.IsInfinity(final.Height)) return default;
        var f = _fold.Value;
        var bottom = final.Height - Math.Max(Shell.Current.Safe.Bottom, 12) - 4;
        // Wide screens keep the bar at a phone's width, in the middle.
        var width = Math.Min(final.Width - Side * 2, 480);
        var left = (final.Width - width) / 2;
        var tabs = Between(new Rect(left, bottom - Tall, width - Tall - 8, Tall), new Rect(left, bottom - Small, Small, Small), f);
        var search = Between(new Rect(left + width - Tall, bottom - Tall, Tall, Tall), new Rect(left + width - Small, bottom - Small, Small, Small), f);
        var player = Between(new Rect(left, bottom - Tall - 8 - Mini, width, Mini), new Rect(left + Small + 8, bottom - Small, width - 2 * (Small + 8), Small), f);
        var shown = _song.Value;
        player = player.Translate(new Vector(0, (1 - shown) * 80));
        _player.Opacity = Math.Clamp(shown, 0, 1);
        _player.IsHitTestVisible = shown > 0.5;
        var cell = (width - Tall - 8 - 8) / Shown.Length;
        _selected.HorizontalAlignment = HorizontalAlignment.Left;
        _selected.Margin = new Thickness(4, 4, 0, 4);
        _selected.Width = cell;
        _selected.RenderTransform = new TranslateTransform(_pill.Value * cell, 0);
        _row.Width = width - Tall - 8 - 8;
        var tall = final.Height - bottom + Between(Tall + (shown > 0.5 ? 70 : 24), Small + 26, f);
        // "Continue from …" above the player lies on the blur too, not on sharp text.
        if (_banner.IsVisible) tall += (Banner + 8) * Math.Clamp(_bannerIn.Value, 0, 1);
        _edge.Reach = Math.Max(0, final.Height - tall - Math.Min(player.Y, tabs.Y) + 24);
        _boxes = [(_edge, new Rect(0, final.Height - tall, final.Width, tall)), (_tabs, tabs), (_search, search), (_player, player), (_banner, BannerBox(player, tabs, left, width))];
        foreach (var (pane, box) in _boxes)
        {
            if (pane is Glass glass) glass.CornerRadius = box.Height / 2;
            pane.Measure(box.Size);
        }
        InvalidateArrange();
        return final;
    }

    private (Control Pane, Rect Box)[] _boxes = [];

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var (pane, box) in _boxes) pane.Arrange(box);
        return final;
    }

    // MARK: Mini player (MiniPlayer.swift)

    private Control MakePlayer()
    {
        var player = _model.Player;
        var art = new ArtworkView(null) { CornerRadius = 8, Width = 36, Height = 36 };
        var title = Ui.Text("", Style.Subheadline, weight: FontWeight.Medium);
        var artist = Ui.Text("", Style.Caption, Look.Secondary);
        var mark = new Panel { VerticalAlignment = VerticalAlignment.Center };
        var badge = Parts.DiscoveryBadge();
        var play = Ui.Icon("play.fill", 21);
        var loading = new Spinner { Width = 20, Height = 20, IsVisible = false, Foreground = Look.Label };
        var toggle = new Press { Child = Ui.Layers(play.Center(), loading.Center()), Width = 42, Height = Mini, Shrink = 0.82, OnTap = () => { Haptics.Impact(); player.TogglePlayPause(); } }.Named(L.T("Play"));
        _next = new Press { Child = Ui.Icon("forward.fill", 21).Center(), Width = 42, Height = Mini, Shrink = 0.82, OnTap = () => { Haptics.Impact(); player.Next(); } }.Named(L.T("Next"));
        var row = new MiniRow(Ui.Row(10, art.Pad(8, 0, 0, 0), Ui.Column(0, title, Ui.Row(4, mark, badge, artist)).Grow()), toggle, _next, () => Math.Clamp(_fold.Value, 0, 1));
        row.OnPlayer(() =>
        {
            if (player.Current is not { } track) return;
            art.Artwork = track.Artwork;
            title.Text = track.DisplayTitle;
            artist.Text = player.IsWaitingForConnection ? L.T("Waiting for connection") : track.ArtistLine;
            badge.IsVisible = player.CurrentEntry?.IsDiscovery == true;
            mark.Children.Clear();
            mark.Children.Add(Parts.ServiceMark(track.Provider, 12));
        }, nameof(PlayerController.Current), nameof(PlayerController.IsWaitingForConnection));
        row.OnPlayer(() =>
        {
            var waits = player.State is PlaybackState.Loading or PlaybackState.Buffering && player.IsPlaying;
            loading.IsVisible = waits;
            play.IsVisible = !waits;
            play.Icon = player.IsPlaying ? "pause.fill" : "play.fill";
            toggle.Named(L.T(player.IsPlaying ? "Pause" : "Play"));
        }, nameof(PlayerController.State), nameof(PlayerController.IsPlaying));
        _fold.Also = row.InvalidateMeasure;
        return new Press
        {
            Child = row, Shrink = 1, Dim = 1, OnTap = () => _model.ShowNowPlaying(),
            OnHold = from => { if (player.Current is { } t) Menus.Show(from, MediaItem.Of(t)); },
        };
    }

    /// <summary>The song, Play and Next; folded, Next gives its room to the title.</summary>
    private sealed class MiniRow : Panel
    {
        private readonly Control _song, _play, _next;
        private readonly Func<double> _fold;

        public MiniRow(Control song, Control play, Control next, Func<double> fold)
        {
            (_song, _play, _next, _fold) = (song, play, next, fold);
            Children.AddRange([song, play, next]);
        }

        protected override Size MeasureOverride(Size available)
        {
            var room = Room(available.Width);
            _song.Measure(new Size(Math.Max(0, room), available.Height));
            _play.Measure(available);
            _next.Measure(available);
            return new Size(double.IsInfinity(available.Width) ? 300 : available.Width, Small);
        }

        private double Room(double width) => width - 42 - 42 * (1 - _fold()) - 12;

        protected override Size ArrangeOverride(Size final)
        {
            var room = Math.Max(0, Room(final.Width));
            _song.Arrange(new Rect(0, 0, room, final.Height));
            _play.Arrange(new Rect(room + 4, 0, 42, final.Height));
            _next.Arrange(new Rect(room + 46, 0, 42, final.Height));
            return final;
        }
    }
}
