using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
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

/// <summary>Draws <see cref="FlowMarker"/>'s stretch on a progress slider: a capsule from this song's color to the next
/// one's, as long as the two play together, with a little air around it and around the slider's thumb. While both play it
/// is at the start of the new song's bar. It sits in the slider's cell (a grid around it when its panel isn't one) and lets
/// every pointer through; resting over it says when, how and how long. Settings › Flow › Show Transitions on the Progress
/// Bar.</summary>
public sealed class FlowMarkerOverlay
{
    // WinUI's horizontal slider: the thumb's center runs from half its width to the width less that.
    private const double ThumbWidth = 18;
    private const double Thickness = 8, Gap = 1.5;
    /// <summary>Twice its height: always a stretch of the song, never a second thumb.</summary>
    private const double Shortest = 2 * Thickness;
    private static readonly Windows.UI.ViewManagement.UISettings SystemColors = new();
    private static readonly TimeSpan TipDelay = TimeSpan.FromMilliseconds(450);

    private readonly Slider _slider;
    private readonly Func<string?> _trackId;
    private readonly Func<Color>? _ground;
    private readonly Canvas _canvas = new() { IsHitTestVisible = false, Opacity = 0, Visibility = Visibility.Collapsed };
    private readonly Piece _played = new(), _rest = new();
    private readonly ToolTip _tip = new() { Placement = PlacementMode.Top, VerticalOffset = 6 };
    private readonly DispatcherQueueTimer _tipTimer;
    private Storyboard? _fade;
    private bool _shows;
    private (double Start, double End) _at;
    private (string From, string To)? _coloring;

    /// <param name="ground">What lies behind the slider, for the air around the capsule (null: the window's).</param>
    public FlowMarkerOverlay(Slider slider, Func<string?> trackId, Func<Color>? ground = null)
    {
        _slider = slider;
        _trackId = trackId;
        _ground = ground;
#if DEBUG
        Latest = this;
#endif
        _played.AddTo(_canvas);
        _rest.AddTo(_canvas);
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
        slider.SizeChanged += (_, _) => Update();
        slider.ActualThemeChanged += (_, _) => Update();
        slider.ValueChanged += (_, _) => { if (_shows) Update(); };
        slider.RegisterPropertyChangedCallback(RangeBase.MaximumProperty, (_, _) => Update());
        Action changed = () =>
        {
            if (slider.DispatcherQueue.HasThreadAccess) Update();
            else slider.DispatcherQueue.TryEnqueue(Update);
        };
        Action<ArtworkPalette> recolored = _ => Update();
        // The new song is the current one only a moment after the mark moved to it.
        System.ComponentModel.PropertyChangedEventHandler moved = (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.HasTrack) || !_shows && FlowMarker.Mark is not null && e.PropertyName is nameof(PlayerViewModel.Position)) Update();
        };
        void Listen(bool on)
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
        }
        slider.Unloaded += (_, _) =>
        {
            if (slider.IsLoaded) return;
            Listen(false);
            HideTip();
        };
        slider.Loaded += (_, _) =>
        {
            Attach();
            Listen(true);
            Update();
        };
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

    /// <summary>Shows or hides the mark for the song now playing.</summary>
    public void Update()
    {
        var length = _slider.Maximum;
        var width = _slider.ActualWidth;
        var height = _slider.ActualHeight;
        if (!App.Services.Settings.Values.FlowMarker || FlowMarker.Mark is not { } mark || mark.Range(_trackId()) is not { } range
            || length <= 0 || width < ThumbWidth * 2 || height <= 0)
        {
            Show(false);
            return;
        }
        double X(double seconds) => ThumbWidth / 2 + Math.Clamp(seconds / length, 0, 1) * (width - ThumbWidth);
        var (start, end) = (X(range.Start), X(range.End));
        if (end - start < Shortest)
        {
            // Short ones (a cut) stay where they are, but can be seen; within the bar at its end.
            var middle = Math.Clamp((start + end) / 2, ThumbWidth / 2 + Shortest / 2, width - ThumbWidth / 2 - Shortest / 2);
            (start, end) = (middle - Shortest / 2, middle + Shortest / 2);
        }
        // While both play the thumb is on it: long enough to be seen beside the thumb.
        if (mark.Begun) end = Math.Min(Math.Max(end, start + ThumbWidth + 2 * Gap + Shortest), width - ThumbWidth / 2);
        _at = (start, end);
        var dark = _slider.ActualTheme == ElementTheme.Dark;
        // High Contrast has the system's colors, whatever the theme and the covers.
        var contrast = Appearance.HighContrast;
        var ground = contrast ? SystemColors.UIElementColor(Windows.UI.ViewManagement.UIElementType.Window)
            : _ground?.Invoke() ?? ((SolidColorBrush)Appearance.ThemeBrush("SolidBackgroundFillColorBaseBrush", _slider.ActualTheme)).Color;
        var (from, to) = contrast ? (SystemColors.UIElementColor(Windows.UI.ViewManagement.UIElementType.Highlight), SystemColors.UIElementColor(Windows.UI.ViewManagement.UIElementType.WindowText))
            : Colors(mark, dark, ground);
        // As strong before the thumb as after it: fainter, it would be the grey of the slider's own line.
        Color At(double x) => ArtworkPalette.Mix(from, to, (x - start) / (end - start));
        // The thumb stays whole, with the same air around it.
        var thumb = X(_slider.Value);
        const double around = ThumbWidth / 2 + Gap;
        var top = (height - Thickness) / 2;
        var ends = Math.Min(end, thumb - around);
        _played.Place(start, ends, top, Gap, end <= thumb - around ? Gap : 0, ground, At(start), At(ends));
        var begins = Math.Max(start, thumb + around);
        _rest.Place(begins, end, top, start >= thumb + around ? Gap : 0, Gap, ground, At(begins), At(end));
        Show(true);
    }

    /// <summary>This song's color and the next one's, as the bar shows them (Settings › Now Playing); white (on light,
    /// black) growing a little fainter where one isn't known.</summary>
    private (Color From, Color To) Colors(FlowMark mark, bool dark, Color ground)
    {
        var ink = dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0, 0, 0);
        if (App.Services.Settings.Values.SongColoredProgress && Palette(mark.TrackId) is { } from && Palette(mark.NextId) is { } to)
            return (NowPlayingBar.TintFor(from, dark, true), NowPlayingBar.TintFor(to, dark, true));
        return (ink, ArtworkPalette.Mix(ground, ink, 0.8));

        ArtworkPalette? Palette(string id)
        {
            if (FlowMarker.Song(id)?.Artwork?.Url(64) is not { } url) return null;
            if (ArtworkPalette.Cached(url) is { } known) return known;
            // Once for the two songs: a cover that can't be had stays unknown.
            if (_coloring is { } asked && asked == (mark.TrackId, mark.NextId)) return null;
            _coloring = (mark.TrackId, mark.NextId);
            _ = LoadAsync(mark);
            return null;
        }
    }

    private async Task LoadAsync(FlowMark mark)
    {
        foreach (var id in new[] { mark.TrackId, mark.NextId })
            if (FlowMarker.Song(id)?.Artwork?.Url(64) is { } url) await ArtworkPalette.LoadAsync(url);
        Update();
    }

    private void Show(bool on)
    {
        if (on == _shows) return;
        _shows = on;
        if (!on) HideTip();
        var from = _canvas.Opacity;
        _fade?.Stop();
        _fade = null;
        _canvas.Visibility = Visibility.Visible;
        _canvas.Opacity = on ? 1 : 0;
        if (!Motion.Enabled)
        {
            if (!on) _canvas.Visibility = Visibility.Collapsed;
            return;
        }
        var fade = new DoubleAnimation { From = from, To = on ? 1 : 0, Duration = TimeSpan.FromMilliseconds(200) };
        Storyboard.SetTarget(fade, _canvas);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = _fade = new Storyboard();
        story.Children.Add(fade);
        story.Completed += (_, _) =>
        {
            if (!_shows) _canvas.Visibility = Visibility.Collapsed;
        };
        story.Begin();
    }

    // MARK: The tooltip

    private void Hover(double x, bool pressed)
    {
        var over = _shows && !pressed && x >= _at.Start - 3 && x <= _at.End + 3;
        if (!over) HideTip();
        else if (!_tip.IsOpen && !_tipTimer.IsRunning) _tipTimer.Start();
    }

    private void ShowTip()
    {
        if (!_shows || !_slider.IsLoaded || FlowMarker.Mark is not { } mark) return;
        _tip.Content = FlowText.Line(mark);
        _tip.XamlRoot = _slider.XamlRoot;
        _tip.RequestedTheme = _slider.ActualTheme;
        _tip.PlacementTarget = _slider;
        _tip.PlacementRect = new Windows.Foundation.Rect(_at.Start, 0, _at.End - _at.Start, _slider.ActualHeight);
        _tip.IsOpen = true;
    }

    private void HideTip()
    {
        _tipTimer.Stop();
        if (_tip.IsOpen) _tip.IsOpen = false;
    }

#if DEBUG
    /// <summary>For the self-test: the bar's one shows its tooltip, as if the pointer rested on it.</summary>
    internal static void TestTip(bool on)
    {
        if (on) Latest?.ShowTip();
        else Latest?.HideTip();
    }

    internal static FlowMarkerOverlay? Latest { get; private set; }
#endif

    /// <summary>A part of the capsule: before the thumb, or after it.</summary>
    private sealed class Piece
    {
        // Under it the slider's line would show: the air around it is painted, not left out.
        private readonly Rectangle _air = new() { Height = Thickness };
        private readonly SolidColorBrush _ground = new();
        private readonly Rectangle _shape = new() { Height = Thickness, RadiusX = Thickness / 2, RadiusY = Thickness / 2 };
        private readonly GradientStop _left = new() { Offset = 0 }, _right = new() { Offset = 1 };

        public void AddTo(Canvas canvas)
        {
            _air.Fill = _ground;
            _shape.Fill = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0), GradientStops = { _left, _right } };
            canvas.Children.Add(_air);
            canvas.Children.Add(_shape);
        }

        public void Place(double from, double to, double top, double airBefore, double airAfter, Color ground, Color left, Color right)
        {
            var shown = to - from >= 2;
            _air.Visibility = _shape.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (!shown) return;
            // Up to the thumb there is nothing of the line left either.
            airBefore = airBefore > 0 ? airBefore : Gap + 1;
            airAfter = airAfter > 0 ? airAfter : Gap + 1;
            _air.Width = to - from + airBefore + airAfter;
            Canvas.SetLeft(_air, from - airBefore);
            Canvas.SetTop(_air, top);
            _shape.Width = to - from;
            Canvas.SetLeft(_shape, from);
            Canvas.SetTop(_shape, top);
            _ground.Color = ground;
            (_left.Color, _right.Color) = (left, right);
        }
    }
}
