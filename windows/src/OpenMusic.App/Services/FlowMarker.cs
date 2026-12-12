using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace OpenMusic.App.Services;

/// <summary>Where Flow's transition out of the playing song starts and ends (seconds into that song), as soon as the
/// engine knows it (moved when the plan changes, cleared as soon as that pair of songs no longer follows or the
/// transition can't happen any more); the progress bars mark it (Settings › Flow › Show Transitions on the Progress Bar,
/// the iPhone's FlowMarker).</summary>
public static class FlowMarker
{
    public static string? TrackId { get; private set; }
    /// <summary>The song the transition goes into.</summary>
    public static string? NextId { get; private set; }
    public static double Start { get; private set; }
    public static double End { get; private set; }

    /// <summary>Raised on the thread that changed it (the engine's, the UI thread).</summary>
    public static event Action? Changed;

    public static void Set(string trackId, string nextId, double start, double end)
    {
        if (TrackId == trackId && NextId == nextId && Math.Abs(Start - start) < 0.01 && Math.Abs(End - end) < 0.01) return;
        (TrackId, NextId, Start, End) = (trackId, nextId, start, end);
        Changed?.Invoke();
    }

    public static void Clear()
    {
        if (TrackId is null) return;
        TrackId = null;
        NextId = null;
        Changed?.Invoke();
    }

    /// <summary>The marked stretch for <paramref name="trackId"/>, when it's the one marked.</summary>
    public static (double Start, double End)? Range(string? trackId) =>
        trackId is not null && trackId == TrackId && End > Start ? (Start, End) : null;
}

/// <summary>Draws <see cref="FlowMarker"/>'s stretch over a progress slider: a light band over the overlap and a tick
/// where the next song comes in. It sits in the slider's cell (a grid around it when its panel isn't one) and lets
/// every pointer through.</summary>
public sealed class FlowMarkerOverlay
{
    // WinUI's horizontal slider: the thumb's center runs from half its width to the width less that.
    private const double ThumbWidth = 18;
    private readonly Slider _slider;
    private readonly Func<string?> _trackId;
    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Rectangle _band = new() { Height = 4, RadiusX = 2, RadiusY = 2 };
    private readonly Rectangle _tick = new() { Width = 2.5, Height = 12, RadiusX = 1.25, RadiusY = 1.25 };

    public FlowMarkerOverlay(Slider slider, Func<string?> trackId)
    {
        _slider = slider;
        _trackId = trackId;
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        _band.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(115, 255, 255, 255));
        _tick.Fill = white;
        _canvas.Children.Add(_band);
        _canvas.Children.Add(_tick);
        AutomationProperties();
        Attach();
        slider.SizeChanged += (_, _) => Update();
        slider.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Primitives.RangeBase.MaximumProperty, (_, _) => Update());
        Action changed = () =>
        {
            if (slider.DispatcherQueue.HasThreadAccess) Update();
            else slider.DispatcherQueue.TryEnqueue(Update);
        };
        FlowMarker.Changed += changed;
        App.Services.Settings.Changed += changed;
        slider.Unloaded += (_, _) => { FlowMarker.Changed -= changed; App.Services.Settings.Changed -= changed; };
        slider.Loaded += (_, _) =>
        {
            Attach();
            FlowMarker.Changed -= changed; App.Services.Settings.Changed -= changed;
            FlowMarker.Changed += changed; App.Services.Settings.Changed += changed;
            Update();
        };
        Update();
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

    private void AutomationProperties() =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(_canvas, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);

    /// <summary>Shows or hides the mark for the song now playing; called on any change and also by the views on a new song.</summary>
    public void Update()
    {
        var length = _slider.Maximum;
        var width = _slider.ActualWidth;
        var height = _slider.ActualHeight;
        if (!App.Services.Settings.Values.FlowMarker || FlowMarker.Range(_trackId()) is not { } range
            || length <= 0 || width < ThumbWidth * 2 || height <= 0)
        {
            _canvas.Visibility = Visibility.Collapsed;
            return;
        }
        double X(double seconds) => ThumbWidth / 2 + Math.Clamp(seconds / length, 0, 1) * (width - ThumbWidth);
        var start = X(range.Start);
        var end = Math.Max(start + 3, X(range.End));
        _band.Width = end - start;
        Canvas.SetLeft(_band, start);
        Canvas.SetTop(_band, height / 2 - _band.Height / 2);
        Canvas.SetLeft(_tick, start - _tick.Width / 2);
        Canvas.SetTop(_tick, height / 2 - _tick.Height / 2);
        _canvas.Visibility = Visibility.Visible;
    }
}
