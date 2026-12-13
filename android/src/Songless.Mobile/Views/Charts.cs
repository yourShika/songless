using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using OpenMusic.Core;
using SkiaSharp;
using Songless.Mobile.PlayerViews;

namespace Songless.Mobile.Views;

/// <summary>Something drawn that grows once into its place when it comes on screen.</summary>
public abstract class Growing : Control
{
    private readonly Motion _motion;
    private readonly double _seconds;
    /// <summary>Seconds since it began.</summary>
    protected double Time { get; private set; }

    protected Growing(double seconds)
    {
        _seconds = seconds;
        // The ease is undone: the parts have their own curves.
        _motion = new Motion(this, v => { Time = v * _seconds; InvalidateVisual(); });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _motion.Set(0);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _motion.Ease(1, _seconds));
    }

    /// <summary>0…1 for a part that starts after a delay: fast at first, settling at the end.</summary>
    protected double Grown(double delay, double seconds) => 1 - Math.Pow(1 - Math.Clamp((Time - delay) / seconds, 0, 1), 3);

    protected static FormattedText Words(string text, double size, FontWeight weight, IBrush brush) =>
        new(text, L.Culture, FlowDirection.LeftToRight, new Typeface("fonts:Inter#Inter", weight: weight), size, brush);
}

/// <summary>A number that counts up to its value when it appears, in a place as wide as the whole number.</summary>
public sealed class CountUp(int target, double size, FontWeight weight, IBrush brush, double seconds = 1.4, double delay = 0) : Growing(seconds + delay)
{
    private static string Spell(int number) => number.ToString("N0", L.Culture);

    /// <summary>Smaller when the place is too narrow.</summary>
    private double Fitting(double width)
    {
        var wide = Words(Spell(target), size, weight, brush).Width;
        return double.IsInfinity(width) || wide <= width ? size : Math.Max(size * 0.4, size * width / wide);
    }

    protected override Size MeasureOverride(Size available)
    {
        var text = Words(Spell(target), Fitting(available.Width), weight, brush);
        return new Size(Math.Min(available.Width, Math.Ceiling(text.Width)), Math.Ceiling(text.Height));
    }

    public override void Render(DrawingContext context) =>
        context.DrawText(Words(Spell((int)Math.Round(target * Grown(delay, seconds))), Fitting(Bounds.Width + 1), weight, brush), default);
}

/// <summary>Bars side by side, rising one after another: the hours of a day, the days of a week or a month, the months of a
/// year. The highest stands out.</summary>
public sealed class Bars(IReadOnlyList<int> values, Func<int, string> label, Func<Color> color, double gap, double radius, double step, double delay = 0)
    : Growing(delay + 0.8 + values.Count * step)
{
    public IBrush LabelInk { get; init; } = Look.Secondary;
    public double Faint { get; init; } = 0.45;

    public override void Render(DrawingContext context)
    {
        var most = Math.Max(1, values.Max());
        var best = values.Max() == 0 ? -1 : values.ToList().IndexOf(values.Max());
        var wide = (Bounds.Width - gap * (values.Count - 1)) / values.Count;
        var tall = Bounds.Height - 22;
        for (var i = 0; i < values.Count; i++)
        {
            var x = i * (wide + gap);
            var height = Math.Max(3, tall * values[i] / most * Grown(delay + i * step, 0.8));
            context.DrawRectangle(Look.Solid(color().Fade(i == best ? 1 : Faint)), null, new RoundedRect(new Rect(x, tall - height, wide, height), Math.Min(radius, wide / 2)));
            if (label(i) is not { Length: > 0 } word) continue;
            var text = Words(word, 12, FontWeight.SemiBold, LabelInk);
            context.DrawText(text, new Point(Math.Clamp(x + (wide - text.Width) / 2, 0, Math.Max(0, Bounds.Width - text.Width)), tall + 6));
        }
    }
}

/// <summary>One bar from the left, as long as its share.</summary>
public sealed class GrowBar(double share, Color color, double delay) : Growing(delay + 1.1)
{
    public override void Render(DrawingContext context)
    {
        var width = Math.Max(8, Bounds.Width * share * Grown(delay, 1.1));
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new(color.Mix(Colors.White, 0.12), 0), new(color, 1) },
        };
        context.DrawRectangle(brush, null, new RoundedRect(new Rect(0, 0, width, Bounds.Height), Bounds.Height / 2));
    }
}

/// <summary>Charts as the statistics and the Recap show them.</summary>
public static class Charts
{
    /// <summary>Minutes per service as bars in the service's own color.</summary>
    public static Control Services(IReadOnlyList<(ProviderId Service, int Minutes)> services, bool onDark = false, double delay = 0)
    {
        var (most, total) = (Math.Max(1, services.Max(s => s.Minutes)), Math.Max(1, services.Sum(s => s.Minutes)));
        return Ui.Column(12, [.. services.Select((s, i) => Ui.Column(5,
            Ui.Row(8, Ui.Text(s.Service.DisplayName(), Style.Subheadline, onDark ? Brushes.White : Look.Label, FontWeight.SemiBold).Grow(),
                Ui.Text($"{L.F("%lld min", s.Minutes)} · {Math.Round(100.0 * s.Minutes / total)} %", Style.Subheadline, onDark ? Look.White(0.75) : Look.Secondary)),
            new GrowBar((double)s.Minutes / most, Look.Brand(s.Service), delay + i * 0.15) { Height = 12 }))]);
    }

    /// <summary>Plays per hour of the day.</summary>
    public static Control Hours(IReadOnlyList<int> hours, Func<Color> color, IBrush words, double delay = 0) =>
        new Bars(hours, h => h % 6 == 0 ? h.ToString() : "", color, 3, 2, 0.03, delay) { Faint = 0.55, LabelInk = words };
}

/// <summary>Nine colors flowing into each other, changing from one palette to the next, and drifting slowly while somebody
/// moves it (the Recap's background).</summary>
public sealed class ColorMesh : Control
{
    private SKImage? _now, _before;
    private double _blend = 1, _time;
    private readonly Motion _motion;

    public ColorMesh(Color[] colors)
    {
        IsHitTestVisible = false;
        _now = MeshBackdrop.Paint(new ArtworkPalette { Colors = colors });
        _motion = new Motion(this, v => { _blend = v; InvalidateVisual(); });
    }

    public void Show(Color[] colors)
    {
        (_before, _now) = (_now, MeshBackdrop.Paint(new ArtworkPalette { Colors = colors }));
        _motion.Set(0);
        _motion.Ease(1, 1.2);
    }

    public void Drift(double seconds)
    {
        _time = seconds;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // A little larger than the screen, wandering behind it.
        var (dx, dy) = (Bounds.Width * 0.14, Bounds.Height * 0.1);
        var to = new Rect(Bounds.Size).Inflate(new Thickness(dx, dy)).Translate(new Vector(Math.Sin(_time * 0.42) * dx, Math.Sin(_time * 0.33 + 1) * dy));
        using (context.PushClip(new Rect(Bounds.Size))) context.Custom(new Operation(new Rect(Bounds.Size), to, _before, _now, _blend));
    }

    private sealed class Operation(Rect box, Rect to, SKImage? before, SKImage? now, double blend) : ICustomDrawOperation
    {
        public Rect Bounds => box;
        public void Dispose() { }
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var place = new SKRect((float)to.X, (float)to.Y, (float)to.Right, (float)to.Bottom);
            using var paint = new SKPaint { IsDither = true };
            var smooth = new SKSamplingOptions(SKCubicResampler.Mitchell);
            if (before is not null && blend < 1) lease.SkCanvas.DrawImage(before, place, smooth, paint);
            paint.Color = SKColors.White.WithAlpha((byte)(Math.Clamp(blend, 0, 1) * 255));
            if (now is not null) lease.SkCanvas.DrawImage(now, place, smooth, paint);
        }
    }
}
