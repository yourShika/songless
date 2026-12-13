using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Songless.Mobile.Design;

/// <summary>
/// A pane of glass: what lies behind it, blurred and a little brighter, under a tint, with a light edge. It stands in for
/// iOS 26's Liquid Glass on the tab bar, the mini player, the toolbar buttons, menus and toasts.
/// </summary>
public sealed class Glass : Decorator
{
    private Color? _tint;
    private double _radius;
    private bool _always;

    /// <summary>Corner radius; half the height or more is a capsule.</summary>
    public double CornerRadius { get => _radius; set { _radius = value; InvalidateVisual(); } }
    public double Blur { get; set; } = 18;
    /// <summary>The color over the blur; null takes the theme's.</summary>
    public Color? Tint { get => _tint; set { _tint = value; InvalidateVisual(); } }
    /// <summary>Dark whatever the theme (Now Playing).</summary>
    public bool AlwaysDark { get => _always; set { _always = value; InvalidateVisual(); } }
    public bool HasShadow { get; set; }
    /// <summary>Colors the blur stronger, as iOS does behind glass.</summary>
    public double Saturation { get; set; } = 1.5;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Look.Changed += InvalidateVisual;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Look.Changed -= InvalidateVisual;
    }

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        if (box.Width <= 0 || box.Height <= 0) return;
        var dark = _always || Look.IsDark;
        var tint = _tint ?? (dark ? Color.FromArgb(0x80, 0x1E, 0x1E, 0x22) : Color.FromArgb(0xA6, 0xFB, 0xFB, 0xFD));
        var radius = Math.Min(_radius, Math.Min(box.Width, box.Height) / 2);
        if (HasShadow)
            context.DrawRectangle(Brushes.Transparent, null, new RoundedRect(box, radius),
                new BoxShadows(new BoxShadow { Blur = 24, OffsetY = 6, Color = Color.FromArgb(dark ? (byte)0x50 : (byte)0x26, 0, 0, 0) }));
        context.Custom(new Pane(box, (float)radius, (float)Blur, (float)Saturation, tint, dark));
        base.Render(context);
    }

    private sealed class Pane(Rect box, float radius, float blur, float saturation, Color tint, bool dark) : ICustomDrawOperation
    {
        public Rect Bounds => box;
        public void Dispose() { }
        public bool HitTest(Point p) => box.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            var rect = new SKRect(0, 0, (float)box.Width, (float)box.Height);
            using var shape = new SKRoundRect(rect, radius);
            canvas.Save();
            canvas.ClipRoundRect(shape, SKClipOperation.Intersect, true);
            using (var filter = Backdrop.Filter(blur, saturation))
            {
                canvas.SaveLayer(new SKCanvasSaveLayerRec { Backdrop = filter, Bounds = rect });
                using var fill = new SKPaint { Color = new SKColor(tint.R, tint.G, tint.B, tint.A) };
                canvas.DrawRect(rect, fill);
                canvas.Restore();
            }
            canvas.Restore();
            // The edge: bright where the light falls, at the top left, and again faintly at the bottom right.
            using var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f };
            var bright = SKColors.White.WithAlpha(dark ? (byte)0x58 : (byte)0xE0);
            var faint = dark ? SKColors.White.WithAlpha(0x12) : SKColors.Black.WithAlpha(0x0E);
            var low = SKColors.White.WithAlpha(dark ? (byte)0x2C : (byte)0x90);
            using var light = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(rect.Width * 0.35f + rect.Height, rect.Height), [bright, faint, faint, low], [0, 0.35f, 0.7f, 1], SKShaderTileMode.Clamp);
            edge.Shader = light;
            var line = new SKRect(0.4f, 0.4f, rect.Width - 0.4f, rect.Height - 0.4f);
            canvas.DrawRoundRect(line, Math.Max(0, radius - 0.4f), Math.Max(0, radius - 0.4f), edge);
        }
    }
}

internal static class Backdrop
{
    /// <summary>Blur, then more color.</summary>
    public static SKImageFilter Filter(float blur, float saturation)
    {
        var soft = SKImageFilter.CreateBlur(blur, blur, SKShaderTileMode.Clamp);
        if (Math.Abs(saturation - 1) < 0.01) return soft;
        float s = saturation, r = 0.2126f * (1 - s), g = 0.7152f * (1 - s), b = 0.0722f * (1 - s);
        using var color = SKColorFilter.CreateColorMatrix([r + s, g, b, 0, 0, r, g + s, b, 0, 0, r, g, b + s, 0, 0, 0, 0, 0, 1, 0]);
        using (soft) return SKImageFilter.CreateColorFilter(color, soft);
    }
}

/// <summary>iOS 26's scroll edge: what scrolls under the top bar or the tab bar fades into a blur of itself and the page's
/// color instead of meeting a line.</summary>
public sealed class EdgeBlur : Control
{
    private double _strength = 1;

    public bool AtBottom { get; init; }
    /// <summary>How much of the page's color lies over the blur at the edge itself.</summary>
    public double Cover { get; init; } = 0.82;
    public Color? Color { get; set; }
    /// <summary>0 hides it: nothing has scrolled under yet.</summary>
    public double Strength
    {
        get => _strength;
        set
        {
            if (Math.Abs(_strength - value) < 0.004) return;
            _strength = value;
            InvalidateVisual();
        }
    }

    public EdgeBlur() => IsHitTestVisible = false;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Look.Changed += InvalidateVisual;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Look.Changed -= InvalidateVisual;
    }

    public override void Render(DrawingContext context)
    {
        if (_strength <= 0.004 || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        context.Custom(new Edge(new Rect(Bounds.Size), AtBottom, (float)_strength, (float)Cover, Color ?? Look.Background.Color));
    }

    private sealed class Edge(Rect box, bool bottom, float strength, float cover, Color color) : ICustomDrawOperation
    {
        public Rect Bounds => box;
        public void Dispose() { }
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            var rect = new SKRect(0, 0, (float)box.Width, (float)box.Height);
            canvas.Save();
            canvas.ClipRect(rect);
            using var filter = Backdrop.Filter(10, 1);
            canvas.SaveLayer(new SKCanvasSaveLayerRec { Backdrop = filter, Bounds = rect });
            var page = new SKColor(color.R, color.G, color.B);
            var (from, to) = bottom ? (new SKPoint(0, rect.Height), new SKPoint(0, 0)) : (new SKPoint(0, 0), new SKPoint(0, rect.Height));
            using (var tint = new SKPaint())
            {
                using var fade = SKShader.CreateLinearGradient(from, to, [page.WithAlpha((byte)(255 * cover)), page.WithAlpha((byte)(255 * cover * 0.7)), page.WithAlpha(0)], [0, 0.55f, 1], SKShaderTileMode.Clamp);
                tint.Shader = fade;
                canvas.DrawRect(rect, tint);
            }
            using (var mask = new SKPaint { BlendMode = SKBlendMode.DstIn })
            {
                var full = SKColors.Black.WithAlpha((byte)(255 * strength));
                using var fade = SKShader.CreateLinearGradient(from, to, [full, full, SKColors.Transparent], [0, 0.6f, 1], SKShaderTileMode.Clamp);
                mask.Shader = fade;
                canvas.DrawRect(rect, mask);
            }
            canvas.Restore();
            canvas.Restore();
        }
    }
}
