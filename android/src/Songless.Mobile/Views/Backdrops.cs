using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using SkiaSharp;

namespace Songless.Mobile.Views;

/// <summary>Colored light behind a page.</summary>
public abstract class Backdrop : Control
{
    protected Backdrop() => IsHitTestVisible = false;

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

    public static void Down(DrawingContext context, Rect box, params (Color Color, double At)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative) };
        foreach (var (color, at) in stops) brush.GradientStops.Add(new GradientStop(color, at));
        context.FillRectangle(brush, box);
    }

    public static void Glow(DrawingContext context, Rect box, Point center, double radius, Color color)
    {
        var brush = new RadialGradientBrush
        {
            Center = new RelativePoint(center, RelativeUnit.Absolute), GradientOrigin = new RelativePoint(center, RelativeUnit.Absolute),
            RadiusX = new RelativeScalar(radius, RelativeUnit.Absolute), RadiusY = new RelativeScalar(radius, RelativeUnit.Absolute),
            GradientStops = { new(color, 0), new(color.Fade(0), 1) },
        };
        context.FillRectangle(brush, box);
    }
}

/// <summary>Home's, Library's and Search's light: the brand's deep sea, and the colors of the song playing, which change
/// with it (SonglessBackdrop, ColorGlow).</summary>
public sealed class SongGlow : Backdrop
{
    private ArtworkPalette? _palette, _before;
    private double _blend = 1;
    private readonly Motion _motion;
    private Artwork? _shown;
    private readonly bool _brand;
    private readonly double _fade;
    private readonly Func<Artwork?> _artwork;

    public SongGlow(Func<Artwork?> artwork, bool brand, double fade)
    {
        (_artwork, _brand, _fade) = (artwork, brand, fade);
        _motion = new Motion(this, v => { _blend = v; InvalidateVisual(); });
        this.OnPlayer(Follow, nameof(PlayerController.Current));
        this.While(() => ArtworkLoader.Came += Came, () => ArtworkLoader.Came -= Came);
    }

    private void Came(Uri url)
    {
        if (!ArtworkPalette.IsOf(_shown, url)) return;
        _shown = null;
        Follow();
    }

    /// <summary>Looks at the cover again.</summary>
    public async void Follow()
    {
        var artwork = _artwork();
        if (artwork is null || (Equals(artwork, _shown) && _palette is not null)) return;
        _shown = artwork;
        var palette = await ArtworkPalette.LoadAsync(artwork);
        if (!Equals(_shown, artwork) || palette is null) return;
        (_before, _palette) = (_palette, palette);
        _motion.Set(0);
        _motion.Ease(1, 0.8);
    }

    private readonly Dictionary<(ArtworkPalette?, bool, int), SKImage?> _painted = [];

    public override void Render(DrawingContext context)
    {
        if (_brand) Painted.Draw(context, Field(null), 1);
        if (_before is { } old && _blend < 1) Painted.Draw(context, Field(old), 1 - _blend);
        if (_palette is { } now) Painted.Draw(context, Field(now), _blend);
    }

    /// <summary>The brand's light, or a cover's: painted once, then only faded.</summary>
    private SKImage? Field(ArtworkPalette? p)
    {
        var key = (p, Look.IsDark, (int)Bounds.Width);
        if (_painted.TryGetValue(key, out var known)) return known;
        if (_painted.Count > 6) _painted.Clear();
        var size = new Size(Bounds.Width, p is null ? 560 : 520);
        return _painted[key] = Painted.Make(size, canvas =>
        {
            var all = new SKRect(0, 0, (float)size.Width, (float)size.Height);
            void Run(SKColor[] colors, float[] at, SKBlendMode mode)
            {
                using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, all.Height), colors, at, SKShaderTileMode.Clamp);
                using var paint = new SKPaint { Shader = shader, BlendMode = mode };
                canvas.DrawRect(all, paint);
            }
            void Spot(double x, double y, double radius, Color color)
            {
                using var shader = SKShader.CreateRadialGradient(new SKPoint((float)x, (float)y), (float)radius, [Of(color), Of(color.Fade(0))], SKShaderTileMode.Clamp);
                using var paint = new SKPaint { Shader = shader };
                canvas.DrawRect(all, paint);
            }
            if (p is null)
            {
                Run([Of(Look.Glow.Fade(0.55)), Of(Look.Deep.Fade(Look.IsDark ? 0.35 : 0.06)), Of(Look.Deep.Fade(0))], [0, 0.5f, 1], SKBlendMode.SrcOver);
                return;
            }
            var dark = Look.IsDark;
            Spot(0, 0, 460, p.Colors[0].Mix(Colors.Black, dark ? 0.2 : 0));
            Spot(all.Width, 0, 400, p.Colors[2].Mix(Colors.Black, dark ? 0.3 : 0));
            Spot(all.Width / 2, 182, 300, p.Colors[4].Mix(Colors.Black, dark ? 0.35 : 0).Fade(0.7));
            var strong = 0.9 * _fade * (dark ? 1 : 0.5);
            Run([Of(Colors.Black.Fade(strong)), Of(Colors.Black.Fade(0.6 * strong)), SKColors.Transparent], [0, 0.45f, 1], SKBlendMode.DstIn);
        });
    }

    private static SKColor Of(Color c) => new(c.R, c.G, c.B, c.A);
}

/// <summary>An album's or playlist's page in the colors of its cover (PaletteBackground).</summary>
public sealed class PaletteWash : Backdrop
{
    private ArtworkPalette? _palette, _before;
    private double _blend = 1;
    private readonly Motion _motion;

    public PaletteWash() => _motion = new Motion(this, v => { _blend = v; InvalidateVisual(); });

    public void Set(ArtworkPalette? palette, bool atOnce = false)
    {
        if (palette == _palette) return;
        (_before, _palette) = (_palette, palette);
        _motion.Set(atOnce ? 1 : 0);
        if (!atOnce) _motion.Ease(1, 0.7);
    }

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        context.FillRectangle(Look.IsDark ? Brushes.Black : Brushes.White, box);
        Draw(context, box, _blend < 1 ? _before : _palette, 1);
        if (_blend < 1) Draw(context, box, _palette, _blend);
    }

    private static void Draw(DrawingContext context, Rect box, ArtworkPalette? p, double strength)
    {
        using var _ = context.PushOpacity(strength);
        var (black, white) = (Colors.Black, Colors.White);
        Color[] c = (p, Look.IsDark) switch
        {
            (null, true) => [Look.Glow.Mix(black, 0.25), Look.Deep, Look.Deep.Mix(black, 0.45), black],
            (null, false) => [Look.Accent.Color.Mix(white, 0.72), Look.Accent.Color.Mix(white, 0.86), Look.Accent.Color.Mix(white, 0.93), white],
            (_, true) => [p.Top.Mix(black, 0.12), p.Colors[4].Mix(black, 0.45), p.Bottom.Mix(black, 0.72), p.Bottom.Mix(black, 0.86)],
            _ => [p.Top.Mix(white, 0.62), p.Colors[4].Mix(white, 0.78), p.Bottom.Mix(white, 0.88), p.Bottom.Mix(white, 0.93)],
        };
        Down(context, box, (c[0], 0), (c[1], 0.38), (c[2], 0.78), (c[3], 1));
        if (p is not null) Glow(context, box, new Point(box.Width, box.Height * 0.42), 380, p.Colors[5].Fade(Look.IsDark ? 0.45 : 0.22));
    }
}

/// <summary>A page in one color (ColorWash).</summary>
public sealed class ColorWash(Color color) : Backdrop
{
    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        var (black, white) = (Colors.Black, Colors.White);
        if (Look.IsDark) Down(context, box, (color.Mix(black, 0.45), 0), (color.Mix(black, 0.7).Mix(Look.Deep, 0.3), 0.4), (Look.Deep.Mix(black, 0.5), 1));
        else Down(context, box, (color.Mix(white, 0.72), 0), (color.Mix(white, 0.86), 0.4), (color.Mix(white, 0.95), 1));
        Glow(context, box, new Point(box.Width, 0), 420, color.Fade(Look.IsDark ? 0.35 : 0.18));
    }
}
