using Avalonia.Media;
using OpenMusic.Core;
using SkiaSharp;

namespace Songless.Mobile.Design;

/// <summary>Nine colors from a cover, row by row, and the one that stands out (port of Artwork.swift's ArtworkPalette).</summary>
public sealed class ArtworkPalette : IEquatable<ArtworkPalette>
{
    public required Color[] Colors { get; init; }
    /// <summary>The cover's most colorful color, light enough for the progress bar. White for gray covers.</summary>
    public Color Accent { get; init; } = Avalonia.Media.Colors.White;

    public Color Top => Colors[1];
    public Color Bottom => Colors[7];

    public static ArtworkPalette Neutral { get; } = new()
    {
        Colors = [.. Enumerable.Range(0, 9).Select(i => { var v = (byte)Math.Round(255 * (i < 3 ? 0.28 : i < 6 ? 0.2 : 0.12)); return Color.FromRgb(v, v, v); })],
    };

    public bool Equals(ArtworkPalette? other) => other is not null && Accent == other.Accent && Colors.AsSpan().SequenceEqual(other.Colors);
    public override bool Equals(object? obj) => Equals(obj as ArtworkPalette);
    public override int GetHashCode() => HashCode.Combine(Accent, Colors[0], Colors[4], Colors[8]);

    /// <summary>True when the cover has a color worth showing.</summary>
    public bool IsColorful => Math.Max(Accent.R, Math.Max(Accent.G, Accent.B)) - Math.Min(Accent.R, Math.Min(Accent.G, Accent.B)) > 0.08 * 255;

    public static ArtworkPalette Sample(SKBitmap image)
    {
        var raw = new (double R, double G, double B)[9];
        for (var cell = 0; cell < 9; cell++)
        {
            var (x0, x1) = (cell % 3 * image.Width / 3, (cell % 3 + 1) * image.Width / 3);
            var (y0, y1) = (cell / 3 * image.Height / 3, (cell / 3 + 1) * image.Height / 3);
            double r = 0, g = 0, b = 0, n = 0;
            for (var y = y0; y < y1; y++)
                for (var x = x0; x < x1; x++)
                {
                    var p = image.GetPixel(x, y);
                    r += p.Red;
                    g += p.Green;
                    b += p.Blue;
                    n++;
                }
            n = Math.Max(1, n) * 255;
            raw[cell] = (r / n, g / n, b / n);
        }
        var shown = raw.Select(Adjusted).ToArray();
        return new ArtworkPalette { Colors = [.. shown.Select(Of)], Accent = Of(AccentOf(raw, shown[6..9])) };
    }

    private static Color Of((double R, double G, double B) c) => Color.FromRgb((byte)Math.Round(c.R * 255), (byte)Math.Round(c.G * 255), (byte)Math.Round(c.B * 255));

    private static (double R, double G, double B) AccentOf((double R, double G, double B)[] raw, (double R, double G, double B)[] bottom)
    {
        static (double H, double S, double V) Hsv((double R, double G, double B) c)
        {
            var (r, g, b) = c;
            double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)), d = mx - mn;
            if (d <= 0.0001) return (0, 0, mx);
            var h = mx == r ? (g - b) / d : mx == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h /= 6;
            return (h < 0 ? h + 1 : h, mx > 0 ? d / mx : 0, mx);
        }
        static (double, double, double) Rgb(double h, double s, double v)
        {
            var sector = (int)(h * 6) % 6;
            var f = h * 6 - (int)(h * 6);
            double p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
            return sector switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        }
        static double Luminance((double R, double G, double B) c)
        {
            static double Lin(double x) => x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }
        var pick = raw.Select(Hsv).MaxBy(c => c.S * c.V);
        var colorful = pick.S * pick.V > 0.12;
        (double R, double G, double B) start = Rgb(pick.H, colorful ? Math.Clamp(pick.S, 0.45, 0.7) : 0, 1);
        double On(Func<(double R, double G, double B), double> part) => bottom.Average(part) * 0.45 * 0.75 + 0.25;
        var track = Luminance((On(c => c.R), On(c => c.G), On(c => c.B)));
        var result = start;
        for (var step = 0; step <= 20; step++)
        {
            var t = step / 20.0;
            result = (start.R + (1 - start.R) * t, start.G + (1 - start.G) * t, start.B + (1 - start.B) * t);
            if ((Luminance(result) + 0.05) / (track + 0.05) >= 3) break;
        }
        return result;
    }

    /// <summary>Saturation x1.3, then luma between 0.1 and 0.42: white text keeps 4.5:1 or better.</summary>
    private static (double R, double G, double B) Adjusted((double R, double G, double B) c)
    {
        var luma0 = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
        double S(double x) => Math.Clamp(luma0 + (x - luma0) * 1.3, 0, 1);
        var (r, g, b) = (S(c.R), S(c.G), S(c.B));
        var luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        if (luma > 0.42) { var k = 0.42 / luma; (r, g, b) = (r * k, g * k, b * k); }
        if (luma < 0.1) { var lift = 0.1 - luma; (r, g, b) = (r + lift, g + lift, b + lift); }
        return (r, g, b);
    }

    // MARK: Remembered

    private static readonly Dictionary<Uri, ArtworkPalette> Sampled = [];

    /// <summary>Whether what just came (<see cref="ArtworkLoader.Came"/>) is the picture this cover's colors are taken from.</summary>
    public static bool IsOf(Artwork? artwork, Uri came) => ArtworkLoader.AddressOf(artwork, 64) == came;

    public static ArtworkPalette? Cached(Artwork? artwork) => ArtworkLoader.AddressOf(artwork, 64) is { } url ? Sampled.GetValueOrDefault(url) : null;

    /// <summary>The cover's palette, sampled once. UI thread.</summary>
    public static async Task<ArtworkPalette?> LoadAsync(Artwork? artwork)
    {
        if (ArtworkLoader.AddressOf(artwork, 64) is not { } url) return null;
        if (Sampled.TryGetValue(url, out var known)) return known;
        var sampled = await ArtworkLoader.Shared.SampleAsync(url, artwork);
        if (sampled is null) return null;
        if (Sampled.Count >= 200) Sampled.Clear();
        return Sampled[url] = sampled;
    }
}
