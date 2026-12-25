using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenMusic.Core;
using Windows.Foundation;
using Windows.System;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace OpenMusic.App.Controls;

/// <summary>Something in a picture that the keyboard and screen readers move like a slider. What its keys do is its owner's.</summary>
internal partial class PictureSlider : UserControl
{
    /// <summary>What it stands at and may go to, and that in words.</summary>
    public Func<(double At, double First, double Last, string Says)> State { get; set; } = () => (0, 0, 0, "");
    /// <summary>A key, with Shift, with Ctrl. False: not one of its keys.</summary>
    public Func<VirtualKey, bool, bool, bool> Pressed { get; set; } = (_, _, _) => false;
    /// <summary>A screen reader sets it.</summary>
    public Action<double> Set { get; set; } = _ => { };

    private string? _said;

    public PictureSlider()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        KeyDown += (_, e) =>
        {
            // Handled: the player's shortcuts are on the same keys, and the page would scroll.
            if (Pressed(e.Key, Held(VirtualKey.Shift), Held(VirtualKey.Control))) e.Handled = true;
        };
    }

    private static bool Held(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>It may stand elsewhere now: said to whoever listens.</summary>
    public void Moved()
    {
        var says = State().Says;
        var before = _said;
        _said = says;
        if (before is null || before == says || FocusState == FocusState.Unfocused || !AutomationPeer.ListenerExists(AutomationEvents.PropertyChanged)) return;
        FrameworkElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, before, says);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed partial class Peer(PictureSlider owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider, IValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override object GetPatternCore(PatternInterface pattern) =>
            pattern is PatternInterface.RangeValue or PatternInterface.Value ? this : base.GetPatternCore(pattern);
        double IRangeValueProvider.Value => owner.State().At;
        public double Minimum => owner.State().First;
        public double Maximum => owner.State().Last;
        public double SmallChange => 1;
        public double LargeChange => 4;
        public bool IsReadOnly => false;
        void IRangeValueProvider.SetValue(double value) => owner.Set(value);
        string IValueProvider.Value => owner.State().Says;
        void IValueProvider.SetValue(string value) => throw new InvalidOperationException();
    }
}

/// <summary>
/// A whole song as a strip in the transition editor: its waveform as far as it is known, what the listener left out of it
/// dimmed, the part the deck shows as a window in it and the transition as a filled piece. Tapped or dragged anywhere, the
/// transition goes there.
/// </summary>
internal sealed partial class SongOverview : PictureSlider
{
    private const double LeastWindow = 14;
    /// <summary>The strip, and what there is to touch (<see cref="SetHeight"/>).</summary>
    private double _strip, _touch;

    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Rectangle _ground = new() { RadiusX = 4, RadiusY = 4, Fill = new SolidColorBrush(Colors.White) { Opacity = 0.05 } };
    private readonly Path _quiet = new() { Stroke = new SolidColorBrush(Colors.White) { Opacity = 0.28 }, StrokeThickness = 1 };
    private readonly Path _full = new();
    private readonly Path _low = new();
    private readonly Rectangle _before = Dim(), _after = Dim();
    private readonly Rectangle _window = new() { RadiusX = 4, RadiusY = 4, StrokeThickness = 1.5, Stroke = new SolidColorBrush(Colors.White) { Opacity = 0.85 }, Fill = new SolidColorBrush(Colors.White) { Opacity = 0.1 } };
    private readonly Rectangle _piece = new() { RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(Colors.White) { Opacity = 0.6 } };
    private readonly TextBlock _time = new() { FontSize = 12, Foreground = new SolidColorBrush(Colors.White) };
    private readonly Border _bubble;

    private (SongWaveform Wave, double Width, double Length)? _drawn;
    private double _width, _length = 1;
    private (double From, double To) _view;
    private double _place;

    /// <summary>Dragged there (s of the song), all the time.</summary>
    public Action<double>? Dragged { get; set; }
    /// <summary>Let go there. False: it was nothing (the page scrolls).</summary>
    public Action<bool>? Released { get; set; }

    private double? _pressedAt;
    private double _grab, _hold;
    private bool _moved;

    public SongOverview((Windows.UI.Color Full, Windows.UI.Color Low) colors)
    {
        _full.Fill = new SolidColorBrush(colors.Full);
        _low.Fill = new SolidColorBrush(colors.Low);
        _bubble = new Border
        {
            Child = _time, Padding = new Thickness(6, 1, 6, 2), CornerRadius = new CornerRadius(4), Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(230, 45, 45, 48)),
        };
        foreach (var part in new UIElement[] { _ground, _quiet, _full, _low, _before, _after, _piece, _window, _bubble }) _canvas.Children.Add(part);
        SetHeight(32, 44);
        Content = _canvas;
        PointerPressed += Overview_PointerPressed;
        PointerMoved += Overview_PointerMoved;
        PointerReleased += Overview_PointerReleased;
        PointerCaptureLost += (_, _) => LetGo(taken: true);
        GotFocus += (_, _) => Bubble(FocusState == FocusState.Keyboard);
        LostFocus += (_, _) => Bubble(false);
    }

    /// <summary>The strip that high, in the middle of what there is to touch. The waveform follows with the next <see cref="Show"/>.</summary>
    public void SetHeight(double strip, double touch)
    {
        if ((strip, touch) == (_strip, _touch)) return;
        (_strip, _touch, _drawn) = (strip, touch, null);
        var top = (touch - strip) / 2;
        Height = _canvas.Height = touch;
        foreach (var part in new FrameworkElement[] { _ground, _before, _after, _piece })
        {
            part.Height = strip;
            Canvas.SetTop(part, top);
        }
        _window.Height = strip + 4;
        Canvas.SetTop(_window, top - 2);
    }

    private static Rectangle Dim() => new() { Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(180, 20, 20, 22)) };

    /// <summary>A pointer holds it.</summary>
    public bool IsHeld => _pressedAt is not null;

    private double X(double seconds) => Math.Clamp(seconds / _length, 0, 1) * _width;
    private double Seconds(double x) => Math.Clamp(x / Math.Max(1, _width), 0, 1) * _length;

    /// <param name="own">The part of the song that plays (s): the rest is dimmed.</param>
    /// <param name="view">What the deck shows of it.</param>
    /// <param name="piece">Where the transition is in it.</param>
    public void Show(SongWaveform wave, double length, double width, (double From, double To) own, (double From, double To) view, (double From, double To) piece, double place, string time)
    {
        (_length, _width, _view, _place) = (Math.Max(1, length), width, view, place);
        Width = _canvas.Width = _ground.Width = width;
        if (_drawn is not { } drawn || !ReferenceEquals(drawn.Wave, wave) || drawn.Width != width || drawn.Length != length)
        {
            _drawn = (wave, width, length);
            Draw(wave);
        }
        Put(_before, 0, X(own.From));
        Put(_after, X(own.To), _width);
        Put(_piece, X(piece.From), Math.Max(X(piece.From) + 2, X(piece.To)));
        var (from, to) = Window;
        Put(_window, from, to);
        _time.Text = time;
        if (_bubble.Visibility == Visibility.Visible) PutBubble();
        Moved();
    }

    /// <summary>The window's edges in the strip, never too narrow to take.</summary>
    private (double From, double To) Window
    {
        get
        {
            double from = X(_view.From), to = X(_view.To);
            if (to - from >= LeastWindow) return (from, to);
            from = Math.Clamp((from + to) / 2 - LeastWindow / 2, 0, Math.Max(0, _width - LeastWindow));
            return (from, from + LeastWindow);
        }
    }

    private static void Put(Rectangle part, double from, double to)
    {
        Canvas.SetLeft(part, from);
        part.Width = Math.Max(0, to - from);
    }

    private void Bubble(bool shown)
    {
        _bubble.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (shown) PutBubble();
    }

    /// <summary>Beside the place, on the side with more room, so that the finger's place stays seen.</summary>
    private void PutBubble()
    {
        _bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var (from, to) = Window;
        var size = _bubble.DesiredSize;
        Canvas.SetLeft(_bubble, from + to < _width ? to + 6 : Math.Max(0, from - 6 - size.Width));
        Canvas.SetTop(_bubble, (_touch - size.Height) / 2);
    }

    /// <summary>The waveform where it is known, a quiet line where it isn't.</summary>
    private void Draw(SongWaveform wave)
    {
        const double step = 2;
        double center = _touch / 2, half = _strip / 2 - 1;
        var full = new PathGeometry { FillRule = FillRule.Nonzero };
        var low = new PathGeometry { FillRule = FillRule.Nonzero };
        var quiet = new PathGeometry();
        List<(double X, double Full, double Low)> run = [];
        double? unknown = null;
        for (var x = 0.0; x <= _width; x += step)
        {
            double a = x / _width * _length, b = Math.Min(_length, (x + step) / _width * _length);
            var peak = x < _width && b > a ? wave.Peak(w => w.Full, a, b) : null;
            if (peak is { } loud)
            {
                if (unknown is { } since) Line(since, x);
                unknown = null;
                run.Add((x, loud, wave.Peak(w => w.Low, a, b) ?? 0));
                continue;
            }
            Fill();
            unknown ??= x;
        }
        Fill();
        if (unknown is { } rest) Line(rest, _width);
        (_full.Data, _low.Data, _quiet.Data) = (full, low, quiet);

        void Line(double from, double to)
        {
            var figure = new PathFigure { StartPoint = new Point(from, center) };
            figure.Segments.Add(new LineSegment { Point = new Point(to, center) });
            quiet.Figures.Add(figure);
        }

        void Fill()
        {
            if (run.Count > 1)
            {
                full.Figures.Add(Mirrored(c => c.Full));
                low.Figures.Add(Mirrored(c => c.Low * 0.8));
            }
            run.Clear();
        }

        PathFigure Mirrored(Func<(double X, double Full, double Low), double> value)
        {
            var line = new PolyLineSegment();
            foreach (var c in run) line.Points.Add(new Point(c.X, center - Math.Max(0.5, value(c) * half)));
            foreach (var c in Enumerable.Reverse(run)) line.Points.Add(new Point(c.X, center + Math.Max(0.5, value(c) * half)));
            var figure = new PathFigure { StartPoint = new Point(run[0].X, center), IsClosed = true, IsFilled = true };
            figure.Segments.Add(line);
            return figure;
        }
    }

    private void Overview_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_canvas);
        if (!IsEnabled || point.Properties.IsRightButtonPressed || !CapturePointer(e.Pointer)) return;
        Focus(FocusState.Pointer);
        var x = point.Position.X;
        var (from, to) = Window;
        // Taken at the window, it moves with the pointer; elsewhere the place comes to the pointer.
        var inside = x >= from - 4 && x <= to + 4;
        (_pressedAt, _moved, _hold, _grab) = (x, false, Seconds(x), inside ? _place - Seconds(x) : 0);
        e.Handled = true;
        // A finger may be about to scroll the page.
        if (inside || e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        _moved = true;
        Bubble(true);
        Dragged?.Invoke(_hold);
    }

    private void Overview_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedAt is not { } start) return;
        var x = e.GetCurrentPoint(_canvas).Position.X;
        if (!_moved && Math.Abs(x - start) < 4) return;
        _moved = true;
        Bubble(true);
        Dragged?.Invoke(Math.Clamp(x / Math.Max(1, _width) * _length + _grab, 0, _length));
        e.Handled = true;
    }

    private void Overview_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedAt is null) return;
        // A tap.
        if (!_moved) Dragged?.Invoke(_hold);
        LetGo(taken: false);
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    /// <param name="taken">The page took the finger to scroll (or the window lost it): a tap that wasn't finished is none.</param>
    private void LetGo(bool taken)
    {
        if (_pressedAt is null) return;
        _pressedAt = null;
        Bubble(FocusState == FocusState.Keyboard);
        if (!taken || _moved) Released?.Invoke(true);
        else Released?.Invoke(false);
    }

#if DEBUG
    /// <summary>Self-test: as a drag to that time, let go there or not yet.</summary>
    internal void TestDrag(double seconds, bool letGo)
    {
        Bubble(true);
        Dragged?.Invoke(seconds);
        if (!letGo) return;
        Bubble(false);
        Released?.Invoke(true);
    }
#endif
}
