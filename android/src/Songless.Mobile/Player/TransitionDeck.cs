using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>Both songs around their transition on one time line, the ending one above: their waveforms, their beats behind
/// them, and the stretch they play together as a box with the part's curves in it. Dragging a song moves it from beat to
/// beat, as far as the song goes; the box's right edge sets the length, from bar to bar; and while a part is customized its
/// points are dragged. As high as there is room for it.</summary>
internal sealed class TransitionDeck : Panel
{
    private double Tall => Bounds.Height;
    private double LaneTall => Tall * 0.36;
    private double TopA => Tall * 0.09;
    private double TopB => Tall - TopA - LaneTall;

    public static Color ColorOf(TransitionPart part) => part switch
    {
        TransitionPart.EQ => Color.FromRgb(242, 194, 48),
        TransitionPart.Filter => Color.FromRgb(237, 128, 224),
        TransitionPart.Effect => Color.FromRgb(158, 128, 255),
        _ => Color.FromRgb(64, 181, 232),
    };

    private readonly TransitionWork _work;
    private readonly Over _over;
    private readonly Border _head = new() { Width = 3, CornerRadius = new CornerRadius(1.5), Background = Look.AccentOnDark, IsHitTestVisible = false, IsVisible = false };
    private readonly Symbol _wand = Ui.Icon("wand.and.stars", 13, Look.White(0.55));
    private readonly TextBlock _length = Ui.Text("", Style.Caption2, Look.White(0.7), FontWeight.SemiBold);
    private readonly Fit _label;
    private readonly Motion _slideA, _slideB;

    public TransitionDeck(TransitionWork work)
    {
        _work = work;
        (ClipToBounds, Background) = (true, Brushes.Transparent);
        this.Named(L.T("Drag the upper song to move where the transition starts in it, the lower one to move where the next song comes in."));
        Lane a = new(this, true), b = new(this, false);
        _over = new Over(this);
        _slideA = new Motion(this, a.Slide);
        _slideB = new Motion(this, b.Slide);
        // Over the curves, at the box's upper edge.
        _label = new Fit { Child = Ui.Row(4, _wand, _length), Least = 0.4 }.At(Avalonia.Layout.HorizontalAlignment.Center, Avalonia.Layout.VerticalAlignment.Top).Pad(0, 5, 0, 0);
        _label.IsHitTestVisible = false;
        Children.Add(new Under(this));
        Children.Add(a);
        Children.Add(b);
        Children.Add(_over);
        Children.Add(_label);
        Children.Add(_head);
        // On to the bar it was let go beside: the plan has it there already.
        work.Snapped += (first, later) =>
        {
            var slide = first ? _slideA : _slideB;
            slide.Set(later / work.InSong(first, 1) * Scale);
            slide.Spring(0, 0.34, 0.9);
        };
        PointerPressed += (_, e) => Down(e);
        PointerMoved += (_, e) => Moved(e);
        PointerReleased += (_, e) => Let(e.GetPosition(this));
        PointerCaptureLost += (_, _) => Let(null);
    }

    /// <summary>The transition changed, or what is drawn of it.</summary>
    public void Again()
    {
        if (_drag is { Kind: Grip.A or Grip.B }) return;
        Say();
        foreach (var view in Children) if (view != _head && view != _label) view.InvalidateVisual();
    }

    /// <summary>That the beat there is being measured, else how long they play together. (While curves are drawn their points lie
    /// there.)</summary>
    private void Say()
    {
        _length.Text = _work.IsMeasuring ? L.T("Measuring the beat…") : _work.Editing is null ? _work.BoxLine : "";
        _label.IsVisible = _length.Text.Length > 0;
        _wand.IsVisible = !_work.IsMeasuring && _work.Choice.IsAutomaticLength;
    }

    /// <summary>The songs run along under it while a finger is on one of the whole songs.</summary>
    public void Run()
    {
        Say();
        foreach (var view in Children) if (view is Lane) view.InvalidateVisual();
    }

    /// <summary>Where the preview is, in seconds from the transition's start; null without one.</summary>
    public void Heard(double? at)
    {
        _head.IsVisible = at is not null && _work.Plan is not null;
        if (at is { } t && _work.Plan is { } plan) _head.RenderTransform = new TranslateTransform(X(plan.OutStart + t) - 1.5, 0);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var view in Children) if (view != _head) view.Arrange(new Rect(final));
        _head.Arrange(new Rect(0, 4, 3, Math.Max(0, final.Height - 8)));
        return final;
    }

    // MARK: Places

    private double Wide => Math.Max(1, Bounds.Width);

    /// <summary>The seconds shown: the box takes about 60 % of the width, at least 3 s of each song stand beside it.</summary>
    private static double Shown(FlowPlan plan) => Math.Max(plan.Length / 0.6, plan.Length + 6);

    /// <summary>What is shown of each song beside the box: the preview plays it, no more.</summary>
    public static double Around(FlowPlan plan) => (Shown(plan) - plan.Length) / 2;

    /// <summary>How far it is opened for drawing (0…1): the box then takes nearly all of the width, or the points of a short
    /// transition would lie too close together for a finger.</summary>
    public double Opened { get; set; }
    /// <summary>Its height changes with every frame.</summary>
    public bool IsGrowing { get; set; }
    /// <summary>What the curves are of; <see cref="TransitionWork.Part"/> only where the parts are turned to.</summary>
    public bool ShowsPart { get; set; }

    private double Scale => Wide * (0.76 * Opened / Math.Max(0.1, _work.Plan!.Length) + (1 - Opened) / Math.Max(1, Shown(_work.Plan)));
    /// <summary>The place of a time of the ending song.</summary>
    private double X(double t) => Wide / 2 + (t - _work.Plan!.OutStart - _work.Plan.Length / 2) * Scale;

    /// <summary>For the checks: where the box's edge is dragged.</summary>
    internal double EdgeAt => Box.Right;
    private Rect Box => new(X(_work.Plan!.OutStart), 0, Math.Max(6, _work.Plan.Length * Scale), Tall);

    /// <summary>Under the length, which goes while curves are drawn.</summary>
    private double CurveTop => 12 + 11 * Ui.TextScale * (1 - Opened);
    private double CurveBottom => Tall - 12;
    private double Reach => Math.Max(1, (CurveBottom - CurveTop) * 0.47);

    private Point At(double x, double y, int song, Rect box) => new(box.X + x * box.Width, song == 0 ? CurveTop + (1 - y) * Reach : CurveBottom - y * Reach);
    private double Height0(double y, int song) => song == 0 ? 1 - (y - CurveTop) / Reach : (CurveBottom - y) / Reach;

    /// <summary>Where a point that can be dragged lies.</summary>
    internal Point? PointAt(int song, int index) => _work.Drawn is { } pair && (song == 0 ? pair.A : pair.B).Points is var points && index >= 0 && index < points.Count
        ? At(points[index].X, points[index].Y, song, Box) : null;

    // MARK: A finger

    private enum Grip { A, B, Length, Point }
    /// <summary>The box's edge can be dragged.</summary>
    private bool HasLength => _work.Plan is { Style: not TransitionStyle.Cut } && _work.TakesLength;
    private sealed record Drag(Grip Kind, Point From, double Scale, double Length, int Song = 0, int Index = -1);
    private Drag? _drag;
    private Point? _down;
    private bool _moved;
    private int _steps;

    private void Down(PointerPressedEventArgs e)
    {
        if (_work.Plan is not { } plan) return;
        var p = e.GetPosition(this);
        (_down, _moved, _steps) = (p, false, 0);
        if (_work.Editing is null) return;
        _work.IsHeld = true;
        // Drawing curves: the finger moves the points.
        e.PreventGestureRecognition();
        e.Pointer.Capture(this);
        e.Handled = true;
        if (_work.Drawn is not { } pair) return;
        var box = Box;
        var near = new[] { pair.A, pair.B }.SelectMany((curve, song) => curve.Points.Select((q, i) => (Song: song, Index: i, Away: Distance(At(q.X, q.Y, song, box), p)))).MinBy(q => q.Away);
        _drag = near.Away < 34 ? new Drag(Grip.Point, p, Scale, plan.Length, near.Song, near.Index) : new Drag(Grip.Point, p, Scale, plan.Length);
        _over.InvalidateVisual();
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private void Moved(PointerEventArgs e)
    {
        if (_down is not { } down || _work.Plan is not { } plan) return;
        var p = e.GetPosition(this);
        var d = p - down;
        if (_drag is null)
        {
            if (Math.Abs(d.X) < 6 || Math.Abs(d.X) <= Math.Abs(d.Y)) return;
            e.PreventGestureRecognition();
            e.Pointer.Capture(this);
            _work.IsHeld = true;
            _drag = new Drag(HasLength && Math.Abs(down.X - Box.Right) < 26 ? Grip.Length : down.Y < Tall / 2 ? Grip.A : Grip.B, p, Scale, plan.Length);
            _over.InvalidateVisual();
        }
        e.Handled = true;
        var drag = _drag;
        var dx = p.X - drag.From.X;
        switch (drag.Kind)
        {
            case Grip.Point:
                if (!_moved && Distance(p, drag.From) < 5) return;
                _moved = true;
                if (drag.Index >= 0) _work.MovePoint(drag.Song, drag.Index, (p.X - Box.X) / Box.Width, Height0(p.Y, drag.Song));
                break;
            case Grip.Length:
                // Automatic until the box really changes its length; then the length is the one dragged to, whole bars as far
                // as they fit.
                var bars = (int)Math.Round((drag.Length + dx / drag.Scale) / Math.Max(0.05, plan.Beat) / 4) * 4;
                var most = _work.Longest;
                var best = most < 4 ? most : Math.Clamp(bars, 4, most / 4 * 4);
                if (best == plan.Beats || Math.Abs(dx) < 4) return;
                Haptics.Selection();
                _work.Take(best);
                break;
            default:
                var first = drag.Kind == Grip.A;
                var step = Math.Max(2, _work.Step(first) * drag.Scale);
                var steps = (int)Math.Round(dx / step);
                // To the right is earlier in the song. It stops where there is no place any more.
                if (_work.Range(first) is not { } range) return;
                var beat = _work.OwnBeat(first);
                steps = Math.Clamp(steps, -(int)Math.Floor((range.Last - _work.Place(first)) / beat + 0.01), (int)Math.Floor((_work.Place(first) - range.First) / beat + 0.01));
                if (steps == _steps) return;
                _steps = steps;
                Haptics.Selection();
                (drag.Kind == Grip.A ? _slideA : _slideB).Spring(steps * step, 0.24, 0.78);
                break;
        }
    }

    /// <summary>The finger is off again, and what it did is done.</summary>
    public event Action? LetGo;

    private void Let(Point? at)
    {
        _down = null;
        if (_drag is not { } drag) return;
        _drag = null;
        _work.IsHeld = false;
        if (drag.Kind is Grip.A or Grip.B)
        {
            // The plan then draws the song where it already slid to.
            _slideA.Set(0);
            _slideB.Set(0);
            _work.Move(drag.Kind == Grip.A, -_steps);
        }
        else if (drag.Kind == Grip.Point && !_moved && at is { } tapped)
        {
            // A point is taken away; elsewhere in the box one is added to the nearer song's curve.
            var song = tapped.Y < Tall / 2 ? 0 : 1;
            if (drag.Index >= 0) _work.RemovePoint(drag.Song, drag.Index);
            else if (Box.Contains(tapped)) _work.AddPoint(song, (tapped.X - Box.X) / Box.Width, Height0(tapped.Y, song));
        }
        Again();
        LetGo?.Invoke();
    }

    // MARK: Drawing

    /// <summary>The box, behind the songs.</summary>
    private sealed class Under : Control
    {
        private readonly TransitionDeck _deck;
        public Under(TransitionDeck deck) => (_deck, IsHitTestVisible) = (deck, false);

        public override void Render(DrawingContext context)
        {
            if (_deck._work.Plan is not null) context.DrawRectangle(Look.White(0.085), null, new RoundedRect(_deck.Box, 14));
        }
    }

    /// <summary>One song, drawn once into a picture wider than the deck: so it can slide, and the preview's line runs over
    /// it without the waves being drawn anew for every frame.</summary>
    private sealed class Lane : Control
    {
        /// <summary>How much wider on each side, in widths of the deck.</summary>
        private const double Beside = 1, Rim = 10;

        private readonly TransitionDeck _deck;
        private readonly bool _first;
        private RenderTargetBitmap? _picture;
        private (FlowPlan Plan, SongWaveform Wave, BeatGrid? Grid, double Wide, double Tall, double Scale)? _drawn;

        public Lane(TransitionDeck deck, bool first) => (_deck, _first, IsHitTestVisible, ClipToBounds) = (deck, first, false, false);

        public void Slide(double x) => RenderTransform = x == 0 ? null : new TranslateTransform(x, 0);

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _picture?.Dispose();
            (_picture, _drawn) = (null, null);
        }

        public override void Render(DrawingContext context)
        {
            if (_deck._work is not { Plan: { } plan } work || _deck.Tall < 20) return;
            var (wide, tall, top) = (_deck.Wide, _deck.LaneTall, _first ? _deck.TopA : _deck.TopB);
            var (wave, grid) = (work.Wave(_first), work.Grid(_first));
            // Under a finger, or while it grows, every frame is another one: only what is seen of it.
            if (work.IsSliding || _deck.IsGrowing)
            {
                using (context.PushTransform(Matrix.CreateTranslation(0, top))) Draw(context, plan, work, wave, grid, wide, 0);
                return;
            }
            var pad = wide * Beside;
            var size = new Size(wide + 2 * pad, tall + 2 * Rim);
            var now = (plan, wave, grid, wide, tall, _deck.Scale);
            if (_picture is null || _drawn != now)
            {
                var fine = Math.Min(Math.Min(2, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1), 4000 / size.Width);
                _picture?.Dispose();
                _picture = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width * fine), (int)Math.Ceiling(size.Height * fine)));
                using (var into = _picture.CreateDrawingContext())
                using (into.PushTransform(Matrix.CreateTranslation(pad, Rim) * Matrix.CreateScale(fine, fine)))
                    Draw(into, plan, work, wave, grid, wide, pad);
                _drawn = now;
            }
            context.DrawImage(_picture, new Rect(_picture.Size), new Rect(new Point(-pad, top - Rim), size));
        }

        /// <summary>Into the lane's own space: 0 is its upper edge.</summary>
        private void Draw(DrawingContext context, FlowPlan plan, TransitionWork work, SongWaveform wave, BeatGrid? grid, double wide, double pad)
        {
            var box = _deck.Box;
            var scale = _deck.Scale;
            double Place(double t) => _first ? _deck.X(t) : box.X + (t - plan.InStart) / plan.Rate * work.RateA * scale;
            double Time(double x) => _first ? plan.OutStart + (x - box.X) / scale : plan.InStart + (x - box.X) / scale * plan.Rate / work.RateA;
            // Not heard there any more, or not yet.
            bool Faint(double x) => _first ? x > box.Right : x < box.X;
            var (full, low) = _first ? (Color.FromRgb(43, 74, 242), Color.FromRgb(140, 84, 41)) : (Color.FromRgb(227, 148, 61), Color.FromRgb(140, 84, 33));
            // (only as far as the song goes)
            var (from, to) = (Math.Max(-pad, Place(0)), work.Length(_first) is > 0 and var length ? Math.Min(wide + pad, Place(length)) : wide + pad);
            var tall = _deck.LaneTall;
            if (grid is not null) Beats(context, grid, Place, from, to, tall);
            if (wave.Pieces.Count > 0) Wave(context, wave, Time, Faint, full, low, from, to, tall);
            else if (grid is { Energy.Length: > 0 }) Bars(context, grid, Place, Faint, full, wide, pad, tall);
        }

        private static void Beats(DrawingContext context, BeatGrid grid, Func<double, double> place, double from, double to, double tall)
        {
            var start = place(grid.TimeOfBeat(0));
            var step = place(grid.TimeOfBeat(1)) - start;
            if (!double.IsFinite(step) || step < 3) return;
            for (var k = (int)Math.Ceiling((from - start) / step); start + k * step <= to; k++)
            {
                var x = start + k * step;
                var bar = ((k - grid.BarPhase) % 4 + 4) % 4 == 0;
                context.FillRectangle(Look.White(bar ? 0.22 : 0.09), bar ? new Rect(x - 0.75, -tall * 0.07, 1.5, tall * 1.14) : new Rect(x - 0.5, 4, 1, tall - 8));
            }
        }

        /// <summary>The song as mirrored layers: everything in its color, the bass darker inside it, the highs as a thin
        /// bright core. Where it isn't known (yet), a quiet line.</summary>
        private static void Wave(DrawingContext context, SongWaveform wave, Func<double, double> time, Func<double, bool> faint, Color full, Color low, double from, double to, double tall)
        {
            const double step = 2;
            var half = tall / 2;
            var columns = new List<(double X, double Full, double Low, double High, bool Faint)>();
            double? quiet = null;
            for (var x = from; x <= to; x += step)
            {
                var (a, b) = (time(x), time(x + step));
                if (wave.Peak(p => p.Full, a, b) is { } peak)
                {
                    Quiet(x);
                    columns.Add((x, peak, wave.Peak(p => p.Low, a, b) ?? 0, wave.Peak(p => p.High, a, b) ?? 0, faint(x)));
                }
                else quiet ??= x;
            }
            Quiet(to);
            void Quiet(double until)
            {
                if (quiet is { } since) context.FillRectangle(Look.White(0.18), new Rect(since, half - 0.75, Math.Max(0, until - since), 1.5));
                quiet = null;
            }
            void Layer(Func<int, double> value, Color color, double dim)
            {
                for (var start = 0; start < columns.Count;)
                {
                    var end = start;
                    while (end + 1 < columns.Count && columns[end + 1].Faint == columns[start].Faint && columns[end + 1].X - columns[end].X < step * 1.5) end++;
                    var shape = new StreamGeometry();
                    using (var pen = shape.Open())
                    {
                        pen.BeginFigure(new Point(columns[start].X, half), true);
                        for (var i = start; i <= end; i++) pen.LineTo(new Point(columns[i].X, half - Math.Max(0.5, value(i) * half)));
                        for (var i = end; i >= start; i--) pen.LineTo(new Point(columns[i].X, half + Math.Max(0.5, value(i) * half)));
                        pen.EndFigure(true);
                    }
                    context.DrawGeometry(Look.Solid(columns[start].Faint ? color.Fade(dim) : color), null, shape);
                    start = end + 1;
                }
            }
            Layer(i => columns[i].Full, full, 0.28);
            Layer(i => columns[i].Low * 0.8, low, 0.3);
            Layer(i => Math.Min(columns[i].High * 1.4, columns[i].Full) * 0.35, Colors.White.Fade(0.85), 0.25);
        }

        /// <summary>Until the waves are there: the measured beats as bars.</summary>
        private static void Bars(DrawingContext context, BeatGrid grid, Func<double, double> place, Func<double, bool> faint, Color color, double wide, double pad, double tall)
        {
            var loudest = Math.Max(0.0001f, grid.Energy.Max());
            for (var k = 0; k < grid.Energy.Length; k++)
            {
                var x = place(grid.TimeOfBeat(k));
                if (x < -pad || x > wide + pad) continue;
                var high = Math.Max(2, grid.Energy[k] / loudest * tall);
                context.FillRectangle(Look.Solid(color.Fade(faint(x) ? 0.25 : 0.6)), new Rect(x - 1.5, (tall - high) / 2, 3, high));
            }
        }
    }

    /// <summary>The part's curves, the points being drawn and the edge to pull.</summary>
    private sealed class Over : Control
    {
        private readonly TransitionDeck _deck;
        public Over(TransitionDeck deck) => (_deck, IsHitTestVisible) = (deck, false);

        public override void Render(DrawingContext context)
        {
            var work = _deck._work;
            if (work.Plan is not { } plan) return;
            var box = _deck.Box;
            // Elsewhere than at the parts: how loud both are.
            var part = _deck.ShowsPart ? work.Part : TransitionPart.Volume;
            var color = ColorOf(part);
            if (box.Width > 8 && plan.Style != TransitionStyle.Cut)
            {
                Curve(0);
                if (part != TransitionPart.Effect || plan.Parts.Effect != MixEffect.None) Curve(1);
            }
            if (work.Drawn is { } pair)
                foreach (var (song, points) in new[] { (0, pair.A.Points), (1, pair.B.Points) })
                    for (var i = 0; i < points.Count; i++)
                    {
                        var r = _deck._drag is { Kind: Grip.Point } drag && drag.Song == song && drag.Index == i ? 10 : 7.5;
                        context.DrawEllipse(Brushes.White, new Pen(Look.Solid(color), 3), _deck.At(points[i].X, points[i].Y, song, box), r, r);
                    }
            if (_deck.HasLength && work.Editing is null)
                context.DrawRectangle(Look.White(_deck._drag?.Kind == Grip.Length ? 0.9 : 0.35), null, new RoundedRect(new Rect(box.Right - 2.5, _deck.Tall / 2 - 22, 5, 44), 2.5));

            // The first song's from the top down, the next one's from the bottom up; the echo is the first song's too.
            void Curve(int song)
            {
                const int steps = 90;
                var echo = part == TransitionPart.Effect && song == 1;
                var line = new StreamGeometry();
                using (var pen = line.Open())
                {
                    for (var i = 0; i <= steps; i++)
                    {
                        var x = (double)i / steps;
                        var l = plan.Layers(x * plan.Length);
                        double level = part switch
                        {
                            TransitionPart.EQ => FlowLayers.Level(song == 0 ? l.EqA : l.EqB),
                            TransitionPart.Filter => FlowLayers.Level(song == 0 ? l.FilterA : l.FilterB),
                            _ => echo ? l.EffectA.EchoDelay > 0 ? l.VolumeA : 0 : song == 0 ? l.VolumeA * Math.Sqrt(l.EffectA.Dry) : l.VolumeB,
                        };
                        var at = _deck.At(x, level, echo ? 0 : song, box);
                        if (i == 0) pen.BeginFigure(at, false);
                        else pen.LineTo(at);
                    }
                    pen.EndFigure(false);
                }
                context.DrawGeometry(null, new Pen(Look.Solid(color), 2.5, echo ? new DashStyle([2, 2.4], 0) : null, PenLineCap.Round, PenLineJoin.Round), line);
            }
        }
    }
}
