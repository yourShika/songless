using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>A whole song as a strip, beside the deck that shows a piece of it: tapped, the transition goes to that place;
/// dragged, the place follows the finger and the deck with it. The frame is what the deck shows, the filled piece in it what
/// the transition takes.</summary>
internal sealed class SongOverview : Panel
{
    /// <summary>To touch, and to see.</summary>
    public const double Tall = 44, Strip = 32;
    /// <summary>What there is to touch above the strip and below it.</summary>
    public const double Beyond = (Tall - Strip) / 2;
    private const double Top = Beyond, Least = 14;

    private readonly TransitionWork _work;
    private readonly bool _first;
    private readonly Sound _sound;
    private readonly Frame _frame;
    private readonly TextBlock _time = Ui.Text("", Style.Caption, Brushes.Black, FontWeight.SemiBold);
    private readonly Border _bubble;

    public SongOverview(TransitionWork work, bool first)
    {
        (_work, _first) = (work, first);
        (Height, Background) = (Tall, Brushes.Transparent);
        _bubble = new Border { Child = _time.Center(), Background = Brushes.White, CornerRadius = new CornerRadius(11), Padding = new Thickness(8, 0), IsHitTestVisible = false, IsVisible = false };
        Children.Add(_sound = new Sound(this));
        Children.Add(_frame = new Frame(this));
        Children.Add(_bubble);
        this.Named(L.T(first ? "Ending song" : "Next song"));
        PointerPressed += (_, e) => Down(e);
        PointerMoved += (_, e) => Moved(e);
        PointerReleased += (_, e) => Let(e.GetPosition(this));
        PointerCaptureLost += (_, _) => Let(null);
    }

    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new SongOverviewPeer(this);

    // MARK: What the screen reader hears

    public string Said => Clock(Place);
    public double Place => _work.Place(_first);
    public double Beat => _work.OwnBeat(_first);
    public (double First, double Last)? Range => _work.Range(_first);

    /// <summary>To a place as if tapped there.</summary>
    public void Go(double seconds)
    {
        _work.Slide(_first, seconds);
        _work.Drop(_first);
    }

    /// <summary>A place to the hundredth: 1:23.45.</summary>
    public static string Clock(double seconds)
    {
        var hundredths = (TransitionPlaces.Ms(seconds) + 5) / 10;
        return $"{Ui.Clock(hundredths / 100)}.{(hundredths % 100).ToString("00", CultureInfo.InvariantCulture)}";
    }

    // MARK: Drawing

    private string? _said;

    public void Again()
    {
        IsHitTestVisible = _work.Plan is not null && Range is not null;
        _sound.InvalidateVisual();
        _frame.InvalidateVisual();
        Bubble();
        if (_said == Said) return;
        _said = Said;
        Spoken.Changed(this);
    }

    private double Length => _work.Length(_first);
    private double X(double t) => Length > 0 ? Math.Clamp(t / Length, 0, 1) * Bounds.Width : 0;
    private double Time(double x) => Bounds.Width > 0 ? x / Bounds.Width * Length : 0;

    /// <summary>What the deck shows of the song.</summary>
    private Rect Window
    {
        get
        {
            var around = _work.Plan is { } plan ? _work.InSong(_first, TransitionDeck.Around(plan)) : 0;
            var (left, right) = (X(Place - around), X(Place + _work.Takes(_first) + around));
            var wide = Math.Max(Least, right - left);
            return new Rect(Math.Clamp((left + right - wide) / 2, 0, Math.Max(0, Bounds.Width - wide)), Top, wide, Strip);
        }
    }

    /// <summary>The time beside the frame while a finger is on it, on the side that has room.</summary>
    private void Bubble()
    {
        _bubble.IsVisible = _dragging;
        if (!_dragging) return;
        _time.Text = Ui.Clock(Place);
        _bubble.Measure(new Size(double.PositiveInfinity, Strip));
        InvalidateArrange();
    }

    protected override Size ArrangeOverride(Size final)
    {
        _sound.Arrange(new Rect(final));
        _frame.Arrange(new Rect(final));
        var (window, wide) = (Window, _bubble.DesiredSize.Width);
        var x = window.Right + 6 + wide <= final.Width ? window.Right + 6 : window.X - 6 - wide;
        _bubble.Arrange(new Rect(Math.Clamp(x, 0, Math.Max(0, final.Width - wide)), Top + 5, wide, Strip - 10));
        return final;
    }

    /// <summary>The song itself: only drawn again when more of it is known.</summary>
    private sealed class Sound : Control
    {
        private readonly SongOverview _of;
        public Sound(SongOverview of) => (_of, IsHitTestVisible) = (of, false);

        public override void Render(DrawingContext context)
        {
            var (work, wide) = (_of._work, Bounds.Width);
            using var round = context.PushClip(new RoundedRect(new Rect(0, Top, wide, Strip), 8));
            context.FillRectangle(Look.White(0.06), new Rect(0, Top, wide, Strip));
            if (!(_of.Length > 0)) return;
            var wave = work.Wave(_of._first);
            var color = _of._first ? Color.FromRgb(80, 108, 255) : Color.FromRgb(227, 148, 61);
            const double step = 3;
            for (var x = 0.0; x < wide; x += step)
            {
                if (wave.Peak(p => p.Full, _of.Time(x), _of.Time(x + step)) is { } peak)
                {
                    var tall = Math.Max(1.5, peak * (Strip - 8));
                    context.FillRectangle(Look.Solid(color.Fade(0.75)), new Rect(x + 0.5, Top + (Strip - tall) / 2, step - 1, tall));
                }
                else context.FillRectangle(Look.White(0.2), new Rect(x, Top + Strip / 2 - 0.75, step, 1.5));
            }
            // What the listener cut off, or what is left out as silence.
            var (from, to) = _of._first ? (work.Edges.StartA, work.Edges.EndA) : (work.Edges.StartB, work.Edges.EndB ?? _of.Length);
            var shade = Look.Solid(Color.FromRgb(18, 18, 18).Fade(0.72));
            if (_of.X(from) >= 1) context.FillRectangle(shade, new Rect(0, Top, _of.X(from), Strip));
            if (to > 0 && _of.X(to) <= wide - 1) context.FillRectangle(shade, new Rect(_of.X(to), Top, wide - _of.X(to), Strip));
        }
    }

    private sealed class Frame : Control
    {
        private readonly SongOverview _of;
        public Frame(SongOverview of) => (_of, IsHitTestVisible) = (of, false);

        public override void Render(DrawingContext context)
        {
            if (_of._work.Plan is null || !(_of.Length > 0)) return;
            var window = _of.Window;
            var (left, right) = (_of.X(_of.Place), _of.X(_of.Place + _of._work.Takes(_of._first)));
            var wide = Math.Max(4, right - left);
            context.FillRectangle(Look.White(0.1), window, 6);
            context.FillRectangle(Look.White(0.85), new Rect(Math.Clamp(left, window.X, window.Right - wide), Top + 3, wide, Strip - 6), 2);
            context.DrawRectangle(null, new Pen(Look.White(_of._dragging ? 1 : 0.7), 1.5), new RoundedRect(window.Deflate(0.75), 6));
        }
    }

    // MARK: A finger

    private Point? _down;
    private double _grip;
    private bool _dragging;

    private void Down(PointerPressedEventArgs e)
    {
        if (_work.Plan is null) return;
        var p = e.GetPosition(this);
        _down = p;
        // On the frame it is moved from where it is; anywhere else the place comes to the finger.
        _grip = Window.Inflate(new Thickness(8, 0)).Contains(p.WithY(Tall / 2)) ? X(Place) - p.X : 0;
    }

    private void Moved(PointerEventArgs e)
    {
        if (_down is not { } down) return;
        var p = e.GetPosition(this);
        if (!_dragging)
        {
            // Up and down belongs to the page.
            var d = p - down;
            if (Math.Abs(d.X) < 6 || Math.Abs(d.X) <= Math.Abs(d.Y)) return;
            e.PreventGestureRecognition();
            e.Pointer.Capture(this);
            _dragging = true;
            Haptics.Selection();
        }
        e.Handled = true;
        _work.Slide(_first, Time(p.X + _grip));
        Again();
    }

    private void Let(Point? at)
    {
        var (down, dragged) = (_down, _dragging);
        (_down, _dragging) = (null, false);
        if (dragged) _work.Drop(_first);
        else if (down is { } from && at is { } p && Math.Abs(p.X - from.X) < 10 && Math.Abs(p.Y - from.Y) < 10)
        {
            Haptics.Selection();
            Go(Time(p.X));
        }
        if (down is not null) Again();
    }
}
