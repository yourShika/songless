using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenMusic.App.Controls;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Windows.UI;

namespace OpenMusic.App.Services;

/// <summary>Flow's transition out of the playing song, as soon as the engine knows it (moved when the plan changes, turned
/// into where the new song comes in once both play, cleared when it is over, when that pair of songs no longer follows or
/// the transition can't happen any more). Shown by the progress bars (<see cref="FlowMarkerOverlay"/>), Now Playing's line
/// (<see cref="FlowLine"/>) and the queue.</summary>
public static class FlowMarker
{
    public static FlowMark? Mark { get; private set; }

    /// <summary>Raised on the thread that changed it (the engine's, the UI thread).</summary>
    public static event Action? Changed;

    public static void Set(FlowMark mark)
    {
        if (mark.LooksLike(Mark)) return;
        Mark = mark;
        Changed?.Invoke();
    }

    public static void Clear()
    {
        if (Mark is null) return;
        Mark = null;
        Changed?.Invoke();
    }

#if DEBUG
    /// <summary>How many follow it: none may stay behind when a window closes.</summary>
    internal static int Listeners => Changed?.GetInvocationList().Length ?? 0;
#endif

    /// <summary>What there is to say about it right now, at the place the player shows.</summary>
    public static (FlowMoment Moment, double Seconds, double Progress) Now =>
        Mark is { } mark ? mark.At(App.Services.Player.Current?.Id, App.Services.Player.CurrentTime, App.Services.Engine.HeardRate ?? App.Services.Player.Rate)
        : (FlowMoment.None, 0, 0);

    /// <summary>The song of a mark, from what plays and the queue.</summary>
    public static Track? Song(string id)
    {
        var player = App.Services.Player;
        return player.Current is { } current && current.Id == id ? current : player.Queue.FirstOrDefault(e => e.Track.Id == id)?.Track;
    }

    /// <summary>The transition editor for the two songs.</summary>
    public static void Edit()
    {
        if (Mark is { } mark && TransitionEditor.Current is null && Song(mark.TrackId) is { } from && Song(mark.NextId) is { } to)
            _ = TransitionEditor.ShowAsync(from, to, App.Services.Player.CurrentContext);
    }
}

/// <summary>Shows <see cref="FlowMarker"/>'s stretch on a progress slider: a capsule from this song's color to the next
/// one's, as long as the two play together, with a little air around it and around the slider's thumb. While both play it
/// is at the start of the new song's bar. It grows out of the slider's line and goes back into it, glides where it is
/// planned anew, and a light runs over it when the transition begins (<see cref="FlowMarkMotion"/>, drawn by
/// <see cref="FlowCapsule"/>). It sits in the slider's cell (a grid around it when its panel isn't one) and lets every
/// pointer through; resting over it says when, how and how long. Settings › Flow › Show Transitions on the Progress
/// Bar.</summary>
public sealed class FlowMarkerOverlay
{
    // WinUI's horizontal slider: the thumb's center runs from half its width to the width less that.
    private const double ThumbWidth = 18;
    private const double Thickness = FlowCapsule.Thickness, Gap = FlowCapsule.Gap;
    /// <summary>Twice its height: always a stretch of the song, never a second thumb.</summary>
    private const double Shortest = 2 * Thickness;
    private static readonly Windows.UI.ViewManagement.UISettings SystemColors = new();
    private static readonly TimeSpan TipDelay = TimeSpan.FromMilliseconds(450);

    private enum Phase { Hidden, Shown, Going }

    private readonly Slider _slider;
    private readonly Func<string?> _trackId;
    private readonly Func<bool> _seen;
    private readonly Func<Color>? _ground;
    private readonly bool _overPicture;
    private readonly Canvas _canvas = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly FlowCapsule _capsule;
    private readonly ToolTip _tip = new() { Placement = PlacementMode.Top, VerticalOffset = 6 };
    private readonly DispatcherQueueTimer _tipTimer;
    private readonly Action<bool> _listen;
    private Phase _phase;
    /// <summary>The bar it is on: the song, and whether the transition out of it is meant or the one into it.</summary>
    private (string Song, bool Begun)? _bar;
    /// <summary>It goes with the bar's jump to another song.</summary>
    private bool _quick;
    /// <summary>What there is when the bar shows is simply there.</summary>
    private bool _fresh = true;
    private bool _active = true;
    private FlowMarkMotion.Place _at;
    private (Color From, Color To) _colors;
    private (string From, string To)? _coloring;
    /// <summary>The covers of <see cref="_coloring"/> are still on their way.</summary>
    private bool _loading;

    /// <param name="seen">Whether anybody sees the slider: if not, nothing moves on it.</param>
    /// <param name="ground">What lies behind the slider, for the colors (null: the window's).</param>
    /// <param name="overPicture">A picture lies behind it, dark enough for white, whatever the theme; its thumb is white all
    /// over.</param>
    public FlowMarkerOverlay(Slider slider, Func<string?> trackId, Func<bool> seen, Func<Color>? ground = null, bool overPicture = false)
    {
        _slider = slider;
        _trackId = trackId;
        _seen = seen;
        _ground = ground;
        _overPicture = overPicture;
        // The thumb's plain edge reaches 2 px beyond its place; elsewhere that is a ring in the background's color.
        _capsule = new FlowCapsule(slider, _canvas, ThumbWidth / 2 + (overPicture ? 2 : 0) + Gap);
#if DEBUG
        Latest = this;
#endif
        // Now Playing's line and the queue say it in words.
        AutomationProperties.SetAccessibilityView(_canvas, AccessibilityView.Raw);
        // It needs an owner to open; this one is never under the pointer, so it opens only from here.
        ToolTipService.SetToolTip(_canvas, _tip);
        _tipTimer = slider.DispatcherQueue.CreateTimer();
        (_tipTimer.Interval, _tipTimer.IsRepeating) = (TipDelay, false);
        _tipTimer.Tick += (_, _) => ShowTip();
        slider.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => Hover(e.GetCurrentPoint(slider).Position.X, e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed)), true);
        slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => HideTip()), true);
        slider.PointerExited += (_, _) => HideTip();
        Attach();
        slider.SizeChanged += (_, _) => Update(atOnce: true);
        slider.ActualThemeChanged += (_, _) => Update(atOnce: true);
        slider.ValueChanged += (_, _) => { if (_phase != Phase.Hidden) _capsule.Thumb(X(slider.Value)); };
        slider.RegisterPropertyChangedCallback(RangeBase.MaximumProperty, (_, _) => Update());
        Action changed = () =>
        {
            if (slider.DispatcherQueue.HasThreadAccess) Update();
            else slider.DispatcherQueue.TryEnqueue(() => Update());
        };
        Action<ArtworkPalette> recolored = _ => Update();
        // The new song is the current one only a moment after the mark moved to it.
        System.ComponentModel.PropertyChangedEventHandler moved = (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.HasTrack) || _phase == Phase.Hidden && FlowMarker.Mark is not null && e.PropertyName is nameof(PlayerViewModel.Position)) Update();
        };
        _listen = on =>
        {
            FlowMarker.Changed -= changed;
            App.Services.Settings.Changed -= changed;
            App.Services.PlayerViewModel.PaletteChanged -= recolored;
            App.Services.PlayerViewModel.PropertyChanged -= moved;
            if (!on) return;
            FlowMarker.Changed += changed;
            App.Services.Settings.Changed += changed;
            App.Services.PlayerViewModel.PaletteChanged += recolored;
            App.Services.PlayerViewModel.PropertyChanged += moved;
        };
        slider.Unloaded += (_, _) =>
        {
            if (!slider.IsLoaded) Rest();
        };
        slider.Loaded += (_, _) =>
        {
            Attach();
            if (_active) Begin();
        };
    }

    /// <summary>Off while the slider is put away without leaving the window: nothing is followed or drawn then.</summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (value == _active) return;
            _active = value;
            if (!value) Rest();
            else if (_slider.IsLoaded) Begin();
        }
    }

    /// <summary>The slider's thumb shows, or not: then the capsule is whole.</summary>
    public void ShowThumb(bool shows) => _capsule.Knob(shows, _phase != Phase.Hidden && Moves ? FlowMarkMotion.CalmSeconds : null);

    private void Begin()
    {
        _fresh = true;
        _listen(true);
        Update();
    }

    private void Rest()
    {
        _listen(false);
        HideTip();
        Hide();
    }

    /// <summary>Puts the canvas beside the slider, in its cell; once the slider has a parent (at the latest when it loads).</summary>
    private void Attach()
    {
        var parent = _slider.Parent as Panel ?? VisualTreeHelper.GetParent(_slider) as Panel;
        if (_canvas.Parent is not null || parent is null) return;
        if (parent is Grid grid)
        {
            Grid.SetColumn(_canvas, Grid.GetColumn(_slider));
            Grid.SetRow(_canvas, Grid.GetRow(_slider));
            _canvas.Margin = _slider.Margin;
            grid.Children.Insert(grid.Children.IndexOf(_slider) + 1, _canvas);
        }
        else
        {
            var index = parent.Children.IndexOf(_slider);
            parent.Children.RemoveAt(index);
            var cell = new Grid { Margin = _slider.Margin };
            _slider.Margin = new Thickness(0);
            cell.Children.Add(_slider);
            cell.Children.Add(_canvas);
            parent.Children.Insert(index, cell);
        }
    }

    private double X(double seconds) => ThumbWidth / 2 + Math.Clamp(seconds / _slider.Maximum, 0, 1) * (_slider.ActualWidth - ThumbWidth);

    /// <summary>Shows, moves or hides the mark for the song now playing.</summary>
    /// <param name="atOnce">The bar itself changed: the mark with it.</param>
    public void Update(bool atOnce = false)
    {
        if (!_active) return;
        var width = _slider.ActualWidth;
        var height = _slider.ActualHeight;
        // Not laid out yet.
        if (width < ThumbWidth * 2 || height <= 0)
        {
            Hide();
            return;
        }
        var fresh = _fresh;
        _fresh = false;
        var song = _trackId();
        var wanted = App.Services.Settings.Values.FlowMarker && _slider.Maximum > 0 ? FlowMarker.Mark : null;
        // Nothing there and nothing to come: asked with every step of the time then, so it costs nothing.
        if (_phase == Phase.Hidden && wanted?.Range(song) is null) return;
        atOnce |= fresh || !Moves;
        if (wanted is not { } mark || mark.Range(song) is not { } range)
        {
            // Also just before the new song is the current one: the bar is about to jump.
            Go(quick: _bar?.Song != song || FlowMarker.Mark is { Begun: true } come && _bar is { Begun: false } && come.TrackId == song, atOnce);
            return;
        }
        var bar = (song!, mark.Begun);
        if (_phase != Phase.Hidden && _bar != bar)
        {
            // The one there was goes first; then this one comes. Only where the bar jumps it has to hurry: not when a
            // transition is over and the next one is known already.
            Go(quick: _bar?.Song != song || mark.Begun, atOnce);
            if (_phase != Phase.Hidden) return;
        }

        var (start, end) = (X(range.Start), X(range.End));
        if (end - start < Shortest)
        {
            // Short ones (a cut) stay where they are, but can be seen; within the bar at its end.
            var middle = Math.Clamp((start + end) / 2, ThumbWidth / 2 + Shortest / 2, width - ThumbWidth / 2 - Shortest / 2);
            (start, end) = (middle - Shortest / 2, middle + Shortest / 2);
        }
        // While both play the thumb is on it: long enough to be seen beside the thumb.
        if (mark.Begun) end = Math.Min(Math.Max(end, start + ThumbWidth + 2 * Gap + Shortest), width - ThumbWidth / 2);
        // On whole pixels it is sharp at rest, and a plan that trembles doesn't move it.
        var scale = _slider.XamlRoot?.RasterizationScale ?? 1;
        double Pixel(double x) => Math.Round(x * scale) / scale;
        var at = new FlowMarkMotion.Place(Pixel(start), Pixel(end));
        var colors = Colors(mark);
        _capsule.Attach(width, height);
        _capsule.Thumb(X(_slider.Value));

        var before = (Phase: _phase, At: _at, Colors: _colors);
        (_phase, _bar, _at, _colors) = (Phase.Shown, bar, at, colors);
        if (atOnce) Settle();
        else if (before.Phase == Phase.Shown)
        {
            if (before.Colors != colors)
            {
                _capsule.Colors(colors.From, colors.To, Motion.Allowed ? FlowMarkMotion.ColorSeconds : FlowMarkMotion.CalmSeconds);
                _capsule.Shine(Light());
            }
            if (before.At == at) return;
            if (Motion.Allowed) _capsule.Move(() => _capsule.Ends(at, FlowMarkMotion.MoveSeconds));
            else Swap();
        }
        else if (before.Phase == Phase.Going && before.At != at && !Motion.Allowed)
        {
            // Called back while it fades, to another place.
            _capsule.Colors(colors.From, colors.To, FlowMarkMotion.CalmSeconds);
            Swap();
        }
        else Come(folded: before.Phase == Phase.Hidden, mark.Begun);
    }

    /// <summary>Something may move now: somebody sees it, and no game needs the computer.</summary>
    private bool Moves => !GameMode.Active && _seen();

    /// <summary>Where it belongs, without a movement.</summary>
    private void Settle()
    {
        _capsule.Move(() =>
        {
            _capsule.EndGlint();
            _capsule.Colors(_colors.From, _colors.To, null);
            _capsule.Ends(_at, null);
            _capsule.Open(1, null);
            _capsule.Strength(1, null);
        });
    }

    private void Come(bool folded, bool begun)
    {
        var calm = !Motion.Allowed;
        if (folded)
        {
            _capsule.Colors(_colors.From, _colors.To, null);
            _capsule.Strength(0, null);
            _capsule.Open(calm ? 1 : 0, null);
            _capsule.Ends(calm ? _at : FlowMarkMotion.Folded(_at, fromStart: begun), null);
        }
        else _capsule.Colors(_colors.From, _colors.To, calm ? FlowMarkMotion.CalmSeconds : FlowMarkMotion.ColorSeconds);
        if (calm)
        {
            _capsule.Move(() => _capsule.Strength(1, FlowMarkMotion.CalmSeconds));
            return;
        }
        // High Contrast has its own two colors, and no light over them.
        var shines = begun && folded && !Contrast;
        _capsule.Move(() =>
        {
            _capsule.Ends(_at, FlowMarkMotion.ComeSeconds, FlowCurve.Out);
            _capsule.Open(1, FlowMarkMotion.ComeSeconds, FlowCurve.Out);
            _capsule.Strength(1, FlowMarkMotion.ComeSeconds, FlowCurve.Out);
        });
        if (shines) _capsule.Glint(Light(), FlowMarkMotion.ComeSeconds);
    }

    /// <summary>Reduce Motion: from its old place to the new one by a fade.</summary>
    private void Swap()
    {
        const double half = FlowMarkMotion.CalmSeconds / 2;
        _capsule.Move(() => _capsule.Strength(0, half), () =>
        {
            _capsule.Ends(_at, null);
            _capsule.Open(1, null);
            _capsule.Move(() => _capsule.Strength(1, half));
        });
    }

    private void Go(bool quick, bool atOnce)
    {
        if (_phase == Phase.Hidden || _phase == Phase.Going && !atOnce && (_quick || !quick)) return;
        (_phase, _quick) = (Phase.Going, quick);
        HideTip();
        if (atOnce)
        {
            Hide();
            return;
        }
        // A light that hasn't begun to run doesn't begin on a capsule that goes.
        _capsule.EndGlint(running: false);
        var calm = !Motion.Allowed;
        var seconds = quick ? FlowMarkMotion.SkipSeconds : calm ? FlowMarkMotion.CalmSeconds : FlowMarkMotion.GoSeconds;
        _capsule.Move(() =>
        {
            _capsule.Strength(0, seconds, calm ? FlowCurve.Linear : FlowCurve.In);
            if (calm) return;
            _capsule.Ends(FlowMarkMotion.Folded(_at), seconds, FlowCurve.In);
            _capsule.Open(0, seconds, FlowCurve.In);
        }, () =>
        {
            Hide();
            // The next one may have waited for it.
            Update();
        });
    }

    private void Hide()
    {
        if (_phase == Phase.Hidden) return;
        (_phase, _bar, _quick) = (Phase.Hidden, null, false);
        HideTip();
        _capsule.Detach();
    }

    // MARK: Its colors

    private static bool Contrast =>
#if DEBUG
        TestContrast ||
#endif
        Appearance.HighContrast;

    /// <summary>This song's color and the next one's, as the bar shows them (Settings › Now Playing); white (on light,
    /// black) growing a little fainter where one isn't known. High Contrast has the system's colors, whatever the theme and
    /// the covers; over a picture white, as everything there.</summary>
    private (Color From, Color To) Colors(FlowMark mark)
    {
        var dark = _overPicture || _slider.ActualTheme == ElementTheme.Dark;
        var ink = dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0, 0, 0);
        if (Contrast && _overPicture) return (ink, ink);
        if (Contrast) return (SystemColors.UIElementColor(Windows.UI.ViewManagement.UIElementType.Highlight), SystemColors.UIElementColor(Windows.UI.ViewManagement.UIElementType.WindowText));
        if (App.Services.Settings.Values.SongColoredProgress && Palette(mark.TrackId) is { } from && Palette(mark.NextId) is { } to)
            return (NowPlayingBar.TintFor(from, dark, true), NowPlayingBar.TintFor(to, dark, true));
        // Another next song: the capsule keeps the colors it has until that one's are known, and isn't white in between.
        if (_loading && _phase != Phase.Hidden && App.Services.Settings.Values.SongColoredProgress) return _colors;
        // As strong before the thumb as after it: fainter, it would be the grey of the slider's own line.
        var ground = _ground?.Invoke() ?? ((SolidColorBrush)Appearance.ThemeBrush("SolidBackgroundFillColorBaseBrush", _slider.ActualTheme)).Color;
        return (ink, ArtworkPalette.Mix(ground, ink, 0.8));

        ArtworkPalette? Palette(string id)
        {
            if (FlowMarker.Song(id)?.Artwork?.Url(64) is not { } url) return null;
            if (ArtworkPalette.Cached(url) is { } known) return known;
            // Once for the two songs: a cover that can't be had stays unknown.
            if (_coloring is { } asked && asked == (mark.TrackId, mark.NextId)) return null;
            _coloring = (mark.TrackId, mark.NextId);
            _loading = true;
            _ = LoadAsync(mark);
            return null;
        }
    }

    private async Task LoadAsync(FlowMark mark)
    {
        foreach (var id in new[] { mark.TrackId, mark.NextId })
            if (FlowMarker.Song(id)?.Artwork?.Url(64) is { } url) await ArtworkPalette.LoadAsync(url);
        // Another pair is asked for by now.
        if (_coloring != (mark.TrackId, mark.NextId)) return;
        _loading = false;
        Update();
    }

    /// <summary>The light that runs over it: white, but on a capsule that is nearly white a shade.</summary>
    private Color Light()
    {
        var middle = ArtworkPalette.Mix(_colors.From, _colors.To, 0.5);
        var bright = (0.299 * middle.R + 0.587 * middle.G + 0.114 * middle.B) / 255;
        return bright > 0.82 ? Color.FromArgb(0x48, 0, 0, 0) : Color.FromArgb(0x78, 255, 255, 255);
    }

    // MARK: The tooltip

    private void Hover(double x, bool pressed)
    {
        var over = _phase == Phase.Shown && !pressed && x >= _at.Start - 3 && x <= _at.End + 3;
        if (!over) HideTip();
        else if (!_tip.IsOpen && !_tipTimer.IsRunning) _tipTimer.Start();
    }

    private void ShowTip()
    {
        if (_phase != Phase.Shown || !_slider.IsLoaded || FlowMarker.Mark is not { } mark) return;
        _tip.Content = FlowText.Line(mark);
        _tip.XamlRoot = _slider.XamlRoot;
        _tip.RequestedTheme = _slider.ActualTheme;
        _tip.PlacementTarget = _slider;
        _tip.PlacementRect = new Windows.Foundation.Rect(_at.Start, 0, _at.Width, _slider.ActualHeight);
        _tip.IsOpen = true;
    }

    private void HideTip()
    {
        _tipTimer.Stop();
        if (_tip.IsOpen) _tip.IsOpen = false;
    }

#if DEBUG
    /// <summary>For the self-test: the latest bar's one shows its tooltip, as if the pointer rested on it.</summary>
    internal static void TestTip(bool on)
    {
        if (on) Latest?.ShowTip();
        else Latest?.HideTip();
    }

    /// <summary>For the self-test: as in High Contrast, which is Windows' for every program.</summary>
    internal static bool TestContrast { get; set; }

    internal static FlowMarkerOverlay? Latest { get; private set; }

    internal string DebugState => FormattableString.Invariant($"{_phase} {_bar}, {_at.Start:0.0}–{_at.End:0.0} of {_slider.ActualWidth:0}, {(_active ? "active" : "put away")}, tooltip {(_tip.IsOpen ? "open" : "shut")}, {_capsule.DebugState}, {FlowMarker.Listeners} listen");
#endif
}
