using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using OpenMusic.Core;
using SkiaSharp;

namespace Songless.Mobile.PlayerViews;

/// <summary>The song's nine colors flowing into each other behind Now Playing, a new song's colors fading in (the 3×3
/// mesh of Backdrop.swift). Drawn as a tiny picture stretched smoothly over the screen, which costs next to nothing.</summary>
public sealed class MeshBackdrop : Control
{
    private SKImage? _now, _before;
    private double _blend = 1;
    private readonly Motion _motion;
    private Artwork? _shown;

    public MeshBackdrop()
    {
        IsHitTestVisible = false;
        _now = Paint(ArtworkPalette.Neutral);
        _motion = new Motion(this, v => { _blend = v; InvalidateVisual(); });
        this.While(() => ArtworkLoader.Came += Came, () => ArtworkLoader.Came -= Came);
    }

    /// <summary>The cover came late: its colors after it.</summary>
    private void Came(Uri url)
    {
        if (_shown is not { } artwork || !ArtworkPalette.IsOf(artwork, url)) return;
        _shown = null;
        Show(artwork);
    }

    public async void Show(Artwork? artwork)
    {
        if (Equals(artwork, _shown)) return;
        _shown = artwork;
        var known = ArtworkPalette.Cached(artwork);
        var palette = known ?? await ArtworkPalette.LoadAsync(artwork) ?? ArtworkPalette.Neutral;
        if (!Equals(_shown, artwork)) return;
        (_before, _now) = (_now, Paint(palette));
        _motion.Set(0);
        _motion.Ease(1, 0.9);
    }

    internal static SKImage Paint(ArtworkPalette palette)
    {
        const int wide = 45, tall = 90;
        using var picture = new SKBitmap(new SKImageInfo(wide, tall, SKColorType.Rgba8888, SKAlphaType.Opaque));
        // The mesh's points stand a little off the grid, so no edge is straight.
        ReadOnlySpan<(double X, double Y)> at = [(0, 0), (0.55, 0), (1, 0), (0, 0.42), (0.42, 0.52), (1, 0.38), (0, 1), (0.5, 1), (1, 1)];
        for (var y = 0; y < tall; y++)
            for (var x = 0; x < wide; x++)
            {
                double r = 0, g = 0, b = 0, sum = 0;
                for (var i = 0; i < 9; i++)
                {
                    var (dx, dy) = ((x + 0.5) / wide - at[i].X, ((y + 0.5) / tall - at[i].Y) * 1.15);
                    var weight = 1 / Math.Pow(dx * dx + dy * dy + 0.018, 1.7);
                    var c = palette.Colors[i];
                    (r, g, b, sum) = (r + c.R * weight, g + c.G * weight, b + c.B * weight, sum + weight);
                }
                picture.SetPixel(x, y, new SKColor((byte)(r / sum), (byte)(g / sum), (byte)(b / sum)));
            }
        // Smoothed once here: with a plain stretch the points would show, and a smooth one costs on every pixel of every frame.
        using var small = SKImage.FromBitmap(picture);
        using var surface = SKSurface.Create(new SKImageInfo(wide * 6, tall * 6, SKColorType.RgbaF16, SKAlphaType.Premul));
        surface.Canvas.DrawImage(small, new SKRect(0, 0, wide * 6, tall * 6), new SKSamplingOptions(SKCubicResampler.Mitchell));
        return surface.Snapshot();
    }

    public override void Render(DrawingContext context) => context.Custom(new Operation(new Rect(Bounds.Size), _before, _now, _blend));

    private sealed class Operation(Rect box, SKImage? before, SKImage? now, double blend) : ICustomDrawOperation
    {
        public Rect Bounds => box;
        public void Dispose() { }
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var to = new SKRect(0, 0, (float)box.Width, (float)box.Height);
            using var paint = new SKPaint { IsAntialias = false, IsDither = true };
            var smooth = new SKSamplingOptions(SKFilterMode.Linear);
            if (before is not null && blend < 1) lease.SkCanvas.DrawImage(before, to, smooth, paint);
            paint.Color = SKColors.White.WithAlpha((byte)(Math.Clamp(blend, 0, 1) * 255));
            if (now is not null) lease.SkCanvas.DrawImage(now, to, smooth, paint);
        }
    }
}
