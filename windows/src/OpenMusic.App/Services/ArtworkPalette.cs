using Windows.UI;

namespace OpenMusic.App.Services;

/// <summary>
/// A cover's colors where they sit on the cover: a 3x3 grid, row by row from the top left, saturated a little and kept
/// dark enough for white text (4.5:1). Drives Now Playing's backdrop, Home's glow, the lyrics card and the song-colored
/// progress bar. A port of <c>ArtworkPalette</c> in iOS/OpenMusic/Design/Artwork.swift (same sampling and the same
/// accent rule), so a song looks the same on the phone and the PC.
/// </summary>
public sealed record ArtworkPalette(Color[] Colors, Color Accent)
{
    public Color Top => Colors[1];
    public Color Bottom => Colors[7];
    /// <summary>The lyrics card's color: the middle of the cover, deepened.</summary>
    public Color CardTint => Mix(Colors[4], Color.FromArgb(255, 0, 0, 0), 0.35);

    public static ArtworkPalette Neutral { get; } = new(
        Enumerable.Range(0, 9).Select(i => Gray(i < 3 ? 0.28 : i < 6 ? 0.2 : 0.12)).ToArray(),
        Color.FromArgb(255, 255, 255, 255));

    /// <summary>The Songless backdrop when nothing plays: the icon's deep tile with its sea-green glow at the top.</summary>
    public static ArtworkPalette Songless { get; } = new(
        [Rgb(0x2C, 0x4E, 0x52), Rgb(0x3F, 0x6B, 0x6F), Rgb(0x24, 0x40, 0x46),
         Rgb(0x14, 0x26, 0x2C), Rgb(0x1C, 0x34, 0x39), Rgb(0x12, 0x22, 0x28),
         Rgb(0x0B, 0x13, 0x19), Rgb(0x0E, 0x18, 0x1E), Rgb(0x0B, 0x13, 0x19)],
        Rgb(0x7E, 0xCE, 0xC8));

    private static readonly Dictionary<Uri, ArtworkPalette> Sampled = [];

    /// <summary>A palette already sampled for this artwork (Now Playing opens on it at once).</summary>
    public static ArtworkPalette? Cached(Uri? url) => url is not null && Sampled.TryGetValue(url, out var p) ? p : null;

    /// <summary>Samples the cover at <paramref name="url"/> (cached per URL). UI thread; decoding runs off it.</summary>
    public static async Task<ArtworkPalette?> LoadAsync(Uri? url)
    {
        if (url is null) return null;
        if (Sampled.TryGetValue(url, out var hit)) return hit;
        if (await ArtworkLoader.Shared.PixelsAsync(url, 3) is not { Length: >= 36 } px) return null;
        var palette = Sample(px);
        if (Sampled.Count >= 200) Sampled.Clear();
        Sampled[url] = palette;
        return palette;
    }

    /// <summary>From 3x3 premultiplied BGRA pixels, top row first.</summary>
    public static ArtworkPalette Sample(byte[] bgra)
    {
        var raw = new (double R, double G, double B)[9];
        for (var i = 0; i < 9; i++)
        {
            var a = Math.Max(1, (int)bgra[i * 4 + 3]);
            // Un-premultiply: a transparent corner of a PNG cover reads as its color, not black.
            raw[i] = (Math.Min(1, bgra[i * 4 + 2] / (double)a), Math.Min(1, bgra[i * 4 + 1] / (double)a), Math.Min(1, bgra[i * 4] / (double)a));
            if (bgra[i * 4 + 3] == 0) raw[i] = (0.1, 0.1, 0.1);
        }
        var shown = raw.Select(c => Adjusted(c.R, c.G, c.B)).ToArray();
        var accent = AccentFor(raw, shown[6..9]);
        return new ArtworkPalette(shown.Select(c => FromDouble(c.R, c.G, c.B)).ToArray(), FromDouble(accent.R, accent.G, accent.B));
    }

    /// <summary>Saturation x1.3, then luma (of the gamma values) between 0.1 and 0.42: white text keeps 4.5:1 or better.</summary>
    public static (double R, double G, double B) Adjusted(double r, double g, double b)
    {
        var luma0 = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        (r, g, b) = (luma0 + (r - luma0) * 1.3, luma0 + (g - luma0) * 1.3, luma0 + (b - luma0) * 1.3);
        (r, g, b) = (Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1));
        var luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        const double cap = 0.42, floor = 0.1;
        if (luma > cap)
        {
            var k = cap / luma;
            (r, g, b) = (r * k, g * k, b * k);
        }
        if (luma < floor)
        {
            var lift = floor - luma;
            (r, g, b) = (r + lift, g + lift, b + lift);
        }
        return (r, g, b);
    }

    /// <summary>The most colorful cell's hue at full brightness (saturation 0.45 to 0.7), lifted toward white until it has
    /// 3:1 contrast against the unplayed part of the bar. Gray covers get white.</summary>
    public static (double R, double G, double B) AccentFor((double R, double G, double B)[] raw, (double R, double G, double B)[] bottomRow)
    {
        var picks = raw.Select(Hsv).ToList();
        var pick = picks.MaxBy(p => p.S * p.V);
        var colorful = pick.S * pick.V > 0.12;
        var @base = FromHsv(pick.H, colorful ? Math.Min(0.7, Math.Max(0.45, pick.S)) : 0, 1);
        var n = (double)Math.Max(1, bottomRow.Length);
        var back = bottomRow.Aggregate((R: 0.0, G: 0.0, B: 0.0), (acc, c) => (acc.R + c.R / n, acc.G + c.G / n, acc.B + c.B / n));
        var track = (R: back.R * 0.45 * 0.75 + 0.25, G: back.G * 0.45 * 0.75 + 0.25, B: back.B * 0.45 * 0.75 + 0.25);
        var trackL = Luminance(track);
        var output = @base;
        for (var step = 0; step <= 20; step++)
        {
            var t = step / 20.0;
            output = (@base.R + (1 - @base.R) * t, @base.G + (1 - @base.G) * t, @base.B + (1 - @base.B) * t);
            if ((Luminance(output) + 0.05) / (trackL + 0.05) >= 3) break;
        }
        return output;
    }

    private static (double H, double S, double V) Hsv((double R, double G, double B) c)
    {
        var (r, g, b) = c;
        double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)), d = mx - mn;
        if (d <= 0.0001) return (0, 0, mx);
        double h;
        if (mx == r) h = (g - b) / d;
        else if (mx == g) h = (b - r) / d + 2;
        else h = (r - g) / d + 4;
        h /= 6;
        if (h < 0) h += 1;
        return (h, mx > 0 ? d / mx : 0, mx);
    }

    private static (double R, double G, double B) FromHsv(double h, double s, double v)
    {
        var sector = (int)(h * 6) % 6;
        var f = h * 6 - (int)(h * 6);
        double p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
        return sector switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
    }

    private static double Luminance((double R, double G, double B) c)
    {
        static double Lin(double x) => x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    public static Color WithAlpha(Color c, double alpha) => Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), c.R, c.G, c.B);

    private static Color FromDouble(double r, double g, double b) =>
        Color.FromArgb(255, (byte)Math.Round(Math.Clamp(r, 0, 1) * 255), (byte)Math.Round(Math.Clamp(g, 0, 1) * 255), (byte)Math.Round(Math.Clamp(b, 0, 1) * 255));

    private static Color Gray(double v) => FromDouble(v, v, v);

    private static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);

    /// <summary>A smooth 3x3 mesh as BGRA pixels, <paramref name="size"/> on a side: each pixel blends the four nearest
    /// grid colors with smoothstep weights (MeshGradient's look; stretched by the GPU it stays soft).</summary>
    public byte[] RenderMesh(int size)
    {
        var px = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            var gy = y / (double)(size - 1) * 2;
            var row = Math.Min(1, (int)gy);
            var fy = Smooth(gy - row);
            for (var x = 0; x < size; x++)
            {
                var gx = x / (double)(size - 1) * 2;
                var col = Math.Min(1, (int)gx);
                var fx = Smooth(gx - col);
                Color c00 = Colors[row * 3 + col], c01 = Colors[row * 3 + col + 1], c10 = Colors[(row + 1) * 3 + col], c11 = Colors[(row + 1) * 3 + col + 1];
                double Lerp(byte a, byte b, byte c, byte d) => (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
                var i = (y * size + x) * 4;
                px[i] = (byte)Math.Round(Lerp(c00.B, c01.B, c10.B, c11.B));
                px[i + 1] = (byte)Math.Round(Lerp(c00.G, c01.G, c10.G, c11.G));
                px[i + 2] = (byte)Math.Round(Lerp(c00.R, c01.R, c10.R, c11.R));
                px[i + 3] = 255;
            }
        }
        return px;
    }

    private static double Smooth(double t) => t * t * (3 - 2 * t);
}
