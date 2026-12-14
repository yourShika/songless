using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Songless.Mobile.Design;

/// <summary>
/// What lies behind panes of glass, as a small blurred picture that all panes of one bar share. Blurring the screen itself
/// for every pane made a phone's graphics chip start over several times in each frame; here the part of the screen is
/// taken once, at an eighth of its size, and blurred there, which looks the same and costs next to nothing.
/// Everything but the constructor happens on the render thread.
/// </summary>
public sealed class Frost
{
    /// <summary>Panes are plain instead (Reduce Transparency).</summary>
    public static bool IsOff { get; set; }

    private static readonly List<WeakReference<Frost>> Known = [];

    /// <summary>Its pane left the screen. As long as it's there the picture is kept, however long nothing moves: drawn anew
    /// in part, what's behind the rest of the pane is no longer to be seen, only the pane itself.</summary>
    public bool IsGone { get => _gone; set => _gone = value; }
    private volatile bool _gone;

    private SKSurface? _raw;
    private GRContext? _context;
    private SKRectI _area;
    private int _step;
    private float _scale;
    private readonly Dictionary<int, SKImage> _soft = [];
    private long _used;

    /// <summary>Looks at what's been drawn so far under a rectangle.</summary>
    public void Take(ISkiaSharpApiLease lease, SKRect local)
    {
        if (lease.SkSurface is not { } surface) return;
        var canvas = lease.SkCanvas;
        var matrix = canvas.TotalMatrix;
        var on = matrix.MapRect(local);
        if (!(on.Width >= 1 && on.Height >= 1)) return;
        var scale = on.Width / local.Width;
        var step = scale >= 2 ? 8 : 4;
        var area = new SKRectI(
            Math.Max(0, (int)MathF.Floor(on.Left / step)) * step, Math.Max(0, (int)MathF.Floor(on.Top / step)) * step,
            (int)MathF.Ceiling(on.Right / step) * step, (int)MathF.Ceiling(on.Bottom / step) * step);
        if (area.Width <= 0 || area.Height <= 0) return;

        var fresh = _raw is null || _context != lease.GrContext || _step != step || area != _area;
        if (_raw is null || _context != lease.GrContext || _step != step || area.Width != _area.Width || area.Height != _area.Height)
        {
            Clear();
            var info = new SKImageInfo(area.Width / step, area.Height / step, SKColorType.Rgba8888, SKAlphaType.Premul);
            _raw = lease.GrContext is { } gpu ? SKSurface.Create(gpu, true, info) : SKSurface.Create(info);
            if (_raw is null) return;
            lock (Known) if (!Known.Exists(k => k.TryGetTarget(out var one) && one == this)) Known.Add(new WeakReference<Frost>(this));
        }
        (_area, _step, _scale, _context, _used) = (area, step, scale, lease.GrContext, Environment.TickCount64);

        // Only what's being drawn anew is taken: around it the glass itself is already on the screen.
        var changed = area;
        if (!fresh)
        {
            var clip = canvas.DeviceClipBounds;
            var inside = new SKRectI((clip.Left + step - 1) / step * step, (clip.Top + step - 1) / step * step, clip.Right / step * step, clip.Bottom / step * step);
            changed = new SKRectI(Math.Max(area.Left, inside.Left), Math.Max(area.Top, inside.Top), Math.Min(area.Right, inside.Right), Math.Min(area.Bottom, inside.Bottom));
            if (changed.Width <= 0 || changed.Height <= 0) return;
        }
        Forget();
        // Read straight from what Avalonia draws into, without a copy: sixteen samples for each point, one over the other.
        var into = _raw.Canvas;
        using var paint = new SKPaint();
        into.Save();
        into.ClipRect(new SKRect((changed.Left - area.Left) / step, (changed.Top - area.Top) / step, (changed.Right - area.Left) / step, (changed.Bottom - area.Top) / step), SKClipOperation.Intersect, false);
        into.Scale(1f / step);
        for (var n = 0; n < 16; n++)
        {
            float dx = (n % 4 - 1.5f) * step / 4, dy = (n / 4 - 1.5f) * step / 4;
            paint.Color = SKColors.White.WithAlpha((byte)(255 / (n + 1)));
            paint.BlendMode = n == 0 ? SKBlendMode.Src : SKBlendMode.SrcOver;
            into.DrawSurface(surface, -area.Left - dx, -area.Top - dy, paint);
        }
        into.Restore();
        Sweep();
    }

    /// <summary>The blurred picture, and where on the screen it belongs.</summary>
    public SKImage? Soft(float blur, out SKRect at)
    {
        at = new SKRect(_area.Left, _area.Top, _area.Right, _area.Bottom);
        if (_raw is null) return null;
        _used = Environment.TickCount64;
        var key = (int)(blur * 4);
        if (_soft.TryGetValue(key, out var known)) return known;
        // A wide blur builds on the narrow one.
        const float narrow = 4.4f;
        var sigma = blur * _scale / _step;
        var first = sigma > narrow * 1.3f ? Soft(narrow * _step / _scale, out _) : null;
        if (first is not null) sigma = MathF.Sqrt(sigma * sigma - narrow * narrow);
        using var sharp = first is null ? _raw.Snapshot() : null;
        using var wide = Pass(first ?? sharp!, sigma, 0);
        if (wide is null || Pass(wide, 0, sigma) is not { } soft) return null;
        return _soft[key] = soft;
    }

    private SKImage? Pass(SKImage from, float across, float down)
    {
        var info = new SKImageInfo(_area.Width / _step, _area.Height / _step, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = _context is { } gpu ? SKSurface.Create(gpu, true, info) : SKSurface.Create(info);
        if (surface is null) return null;
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        if (Gauss is { } gauss)
        {
            using var source = from.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear));
            using var uniforms = new SKRuntimeEffectUniforms(gauss) { ["s"] = new[] { across * 0.4f, down * 0.4f } };
            using var children = new SKRuntimeEffectChildren(gauss) { ["src"] = source };
            using var shader = gauss.ToShader(uniforms, children);
            paint.Shader = shader;
            surface.Canvas.DrawRect(new SKRect(0, 0, info.Width, info.Height), paint);
        }
        else
        {
            using var filter = SKImageFilter.CreateBlur(across, down, SKShaderTileMode.Clamp, null, new SKRect(0, 0, info.Width, info.Height));
            paint.ImageFilter = filter;
            surface.Canvas.DrawImage(from, 0, 0, paint);
        }
        return surface.Snapshot();
    }

    /// <summary>A blur in one direction, in a single step.</summary>
    private static readonly SKRuntimeEffect? Gauss = SKRuntimeEffect.CreateShader("""
        uniform shader src;
        uniform float2 s;
        half4 main(float2 p) {
            float4 sum = float4(0);
            float all = 0;
            for (int i = -6; i <= 6; i++) {
                float w = exp(-float(i * i) * 0.08);
                sum += src.eval(p + s * float(i)) * w;
                all += w;
            }
            return half4(sum / all);
        }
        """, out _);

    private void Forget()
    {
        foreach (var image in _soft.Values) image.Dispose();
        _soft.Clear();
    }

    private void Clear()
    {
        Forget();
        _raw?.Dispose();
        _raw = null;
    }

    /// <summary>Gives back the pictures of bars that have been gone for a while. Here, as only the render thread may.</summary>
    private static void Sweep()
    {
        var now = Environment.TickCount64;
        lock (Known)
            for (var i = Known.Count - 1; i >= 0; i--)
            {
                if (Known[i].TryGetTarget(out var one))
                {
                    if (!one._gone || now - one._used < 5000) continue;
                    one.Clear();
                }
                Known.RemoveAt(i);
            }
    }
}

/// <summary>A soft shadow around a rounded shape, from a small picture drawn once and stretched. (Avalonia's BoxShadow blurs
/// anew in every frame.) It leaves the shape itself free, so it can also lie inside what throws it.</summary>
public sealed class Shade : Control
{
    private readonly double _radius;
    private readonly (double Blur, double Y, Color Color)[] _layers;

    private Shade(double radius, (double, double, Color)[] layers)
    {
        (_radius, _layers) = (radius, layers);
        IsHitTestVisible = false;
    }

    /// <summary>A child with the shadow of the shape it fills.</summary>
    public static Control Under(Control child, double radius, params (double Blur, double Y, Color Color)[] layers) =>
        new Panel { Children = { new Shade(radius, layers), child } };

    public override void Render(DrawingContext context)
    {
        foreach (var (blur, y, color) in _layers) Draw(context, new Rect(Bounds.Size), _radius, blur, y, color);
    }

    public static void Draw(DrawingContext context, Rect box, double radius, double blur, double y, Color color)
    {
        if (box.Width > 0 && box.Height > 0 && color.A > 0) context.Custom(new Operation(box, (float)Math.Min(radius, Math.Min(box.Width, box.Height) / 2), (float)blur, (float)y, color));
    }

    private static readonly Dictionary<(int, int, int, int), SKImage> Made = [];

    /// <summary>The shadow of the smallest shape with these corners; its middle can be stretched.</summary>
    private static SKImage Picture(int width, int height, float radius, float sigma, int room)
    {
        var key = (width, height, (int)(radius * 4), (int)(sigma * 8));
        lock (Made)
        {
            if (Made.TryGetValue(key, out var known)) return known;
            if (Made.Count > 200) Made.Clear();
            using var surface = SKSurface.Create(new SKImageInfo(width + room * 2, height + room * 2, SKColorType.Rgba8888, SKAlphaType.Premul));
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma);
            using var paint = new SKPaint { IsAntialias = true, MaskFilter = blur, Color = SKColors.White };
            surface.Canvas.DrawRoundRect(new SKRect(room, room, room + width, room + height), radius, radius, paint);
            return Made[key] = surface.Snapshot();
        }
    }

    private sealed class Operation : ICustomDrawOperation
    {
        private readonly Rect _box;
        private readonly float _radius, _sigma, _y;
        private readonly int _room;
        private readonly Color _color;

        public Operation(Rect box, float radius, float blur, float y, Color color)
        {
            (_box, _radius, _y, _color) = (box, radius, y, color);
            _sigma = 0.288675f * blur + 0.5f;
            _room = (int)MathF.Ceiling(_sigma * 3);
            Bounds = box.Inflate(_room).Translate(new Vector(0, y)).Union(box);
        }

        public Rect Bounds { get; }
        public void Dispose() { }
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            var least = 2 * ((int)MathF.Ceiling(_radius) + _room) + 1;
            int wide = Math.Max(1, Math.Min(least, (int)Math.Round(_box.Width))), tall = Math.Max(1, Math.Min(least, (int)Math.Round(_box.Height)));
            var picture = Picture(wide, tall, _radius, _sigma, _room);
            var rect = new SKRect((float)_box.X, (float)_box.Y, (float)_box.Right, (float)_box.Bottom);
            using var shape = new SKRoundRect(rect, _radius);
            canvas.Save();
            canvas.ClipRoundRect(shape, SKClipOperation.Difference, true);
            using var tint = SKColorFilter.CreateBlendMode(new SKColor(_color.R, _color.G, _color.B), SKBlendMode.SrcIn);
            using var paint = new SKPaint { ColorFilter = tint, Color = SKColors.White.WithAlpha((byte)(_color.A * lease.CurrentOpacity)) };
            var to = new SKRect(rect.Left - _room, rect.Top - _room + _y, rect.Right + _room, rect.Bottom + _room + _y);
            int x = picture.Width / 2, y = picture.Height / 2;
            canvas.DrawImageNinePatch(picture, new SKRectI(x, y, x + 1, y + 1), to, SKFilterMode.Linear, paint);
            canvas.Restore();
        }
    }
}

/// <summary>Soft color fields painted once at a third of their size and then only stretched.</summary>
public static class Painted
{
    public const int Step = 3;

    public static SKImage? Make(Size size, Action<SKCanvas> draw)
    {
        int wide = (int)Math.Ceiling(size.Width / Step), tall = (int)Math.Ceiling(size.Height / Step);
        if (wide <= 0 || tall <= 0 || wide > 4000 || tall > 4000) return null;
        // Sixteen bits: so faint a run of colors would show steps with eight.
        using var surface = SKSurface.Create(new SKImageInfo(wide, tall, SKColorType.RgbaF16, SKAlphaType.Premul));
        if (surface is null) return null;
        surface.Canvas.Scale(1f / Step);
        draw(surface.Canvas);
        return surface.Snapshot();
    }

    public static void Draw(DrawingContext context, SKImage? image, double strength)
    {
        if (image is not null && strength > 0) context.Custom(new Operation(image, (float)strength));
    }

    private sealed class Operation(SKImage image, float strength) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = new(0, 0, image.Width * Step, image.Height * Step);
        public void Dispose() { }
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            using var paint = new SKPaint { IsDither = true, Color = SKColors.White.WithAlpha((byte)Math.Clamp(255 * strength * lease.CurrentOpacity, 0, 255)) };
            lease.SkCanvas.DrawImage(image, new SKRect(0, 0, image.Width * Step, image.Height * Step), new SKSamplingOptions(SKFilterMode.Linear), paint);
        }
    }
}
