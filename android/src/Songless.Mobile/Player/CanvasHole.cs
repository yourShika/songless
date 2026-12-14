using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Songless.Mobile.PlayerViews;

/// <summary>Where the video behind the app shows through: takes away what was drawn here so far, as far as it is open, and
/// lays the Canvas's shade over it (CanvasLayer in NowPlayingView.swift), so the words on it stay readable.</summary>
public sealed class CanvasHole : Control
{
    private double _open, _shift;

    public CanvasHole() => IsHitTestVisible = false;

    /// <summary>0: nothing of it; 1: the video alone.</summary>
    public double Open
    {
        get => _open;
        set { if (_open != value) { _open = value; InvalidateVisual(); } }
    }

    /// <summary>How far a swipe moved it sideways.</summary>
    public double Shift
    {
        get => _shift;
        set { if (_shift != value) { _shift = value; InvalidateVisual(); } }
    }

    /// <summary>Without it the video shows as it is.</summary>
    public bool IsShaded { get; init; } = true;

    public override void Render(DrawingContext context)
    {
        if (_open > 0 && Bounds.Width > 0) context.Custom(new Operation(new Rect(Bounds.Size), _shift, _open, IsShaded));
    }

    private sealed class Operation(Rect box, double shift, double open, bool shaded) : ICustomDrawOperation
    {
        private static readonly SKColor[] Shades = [SKColors.Black.WithAlpha(140), SKColors.Black.WithAlpha(0), SKColors.Black.WithAlpha(0), SKColors.Black.WithAlpha(217), SKColors.Black.WithAlpha(235)];
        private static readonly float[] Stops = [0, 0.22f, 0.45f, 0.78f, 1];

        public Rect Bounds => box;
        public void Dispose() { }
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            var at = new SKRect((float)Math.Max(0, shift), 0, (float)Math.Min(box.Width, box.Width + shift), (float)box.Height);
            if (at.Width <= 0) return;
            var alpha = (byte)Math.Round(Math.Clamp(open, 0, 1) * 255);
            using var paint = new SKPaint { IsAntialias = false };
            paint.Color = SKColors.Black.WithAlpha(alpha);
            paint.BlendMode = alpha == 255 ? SKBlendMode.Clear : SKBlendMode.DstOut;
            canvas.DrawRect(at, paint);
            if (!shaded) return;
            paint.BlendMode = SKBlendMode.SrcOver;
            paint.IsDither = true;
            using var shade = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, at.Bottom), Shades, Stops, SKShaderTileMode.Clamp);
            paint.Shader = shade;
            canvas.DrawRect(at, paint);
        }
    }
}
