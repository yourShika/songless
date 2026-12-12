namespace OpenMusic.Core.Support;

/// <summary>
/// The accent color's shades, made from one color: the same hue in seven steps of lightness, so text on it and the accent
/// on its backdrop read in the dark and the light theme whatever color it is (<see cref="Light2"/> fills on dark,
/// <see cref="Dark1"/> on light). Worked out in OKLCH, where a step in lightness looks the same for every hue. The Swift
/// twin is <c>AccentShades</c> in Sources/SonglessLogic; both are tested on Fixtures/accent-cases.json.
/// </summary>
public sealed record AccentShades(AccentShades.Rgb Light3, AccentShades.Rgb Light2, AccentShades.Rgb Light1, AccentShades.Rgb Base,
    AccentShades.Rgb Dark1, AccentShades.Rgb Dark2, AccentShades.Rgb Dark3)
{
    /// <summary>sRGB, 0 to 255.</summary>
    public readonly record struct Rgb(byte R, byte G, byte B)
    {
        public string Hex => $"#{R:X2}{G:X2}{B:X2}";

        /// <summary>"#RRGGBB" (or "#AARRGGBB", the alpha left out); null for anything else.</summary>
        public static Rgb? Parse(string? hex)
        {
            if (hex is null || !hex.StartsWith('#')) return null;
            var s = hex.Length == 9 ? hex[3..] : hex.Length == 7 ? hex[1..] : "";
            return s.Length == 6 && uint.TryParse(s, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var v)
                ? new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v)
                : null;
        }
    }

    /// <summary>The app's own sea green, as the icon has it.</summary>
    public static AccentShades Songless { get; } = new(new(0xA9, 0xE2, 0xDE), new(0x7E, 0xCE, 0xC8), new(0x52, 0xA8, 0xA3), new(0x2F, 0x8C, 0x88),
        new(0x20, 0x78, 0x76), new(0x17, 0x5E, 0x5C), new(0x0F, 0x44, 0x43));

    /// <summary>The setting's values besides a color ("#RRGGBB"): from the color scheme or the playing song, and the sea green.</summary>
    public const string Automatic = "auto", Own = "songless";

    /// <summary>What the setting may hold; anything else counts as automatic.</summary>
    public static string Valid(string? choice) => choice == Own ? Own : Rgb.Parse(choice)?.Hex ?? Automatic;

    private const double Gray = 0.03;

    public static AccentShades From(Rgb color)
    {
        var (_, chroma, hue) = Lch(color);
        // A gray stays one; a color is made clear enough to stand out, but never shrill.
        var c = chroma < Gray ? chroma : Math.Clamp(chroma, 0.08, 0.15);
        return new AccentShades(At(0.89, c * 0.6, hue), At(0.82, c, hue), At(0.73, c, hue), At(0.62, c, hue),
            At(0.5, c, hue), At(0.42, c * 0.9, hue), At(0.33, c * 0.8, hue));
    }

    /// <summary>The most colorful of these (the first of equals), or null when all are gray.</summary>
    public static Rgb? Pick(IEnumerable<Rgb> colors)
    {
        Rgb? best = null;
        var most = Gray;
        foreach (var color in colors)
        {
            var (_, chroma, _) = Lch(color);
            if (chroma <= most) continue;
            most = chroma;
            best = color;
        }
        return best;
    }

    private static (double L, double C, double H) Lch(Rgb color)
    {
        static double Lin(byte v)
        {
            var x = v / 255.0;
            return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        var (r, g, b) = (Lin(color.R), Lin(color.G), Lin(color.B));
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        var a = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
        var bb = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s, Math.Sqrt(a * a + bb * bb), Math.Atan2(bb, a));
    }

    /// <summary>That lightness and hue, with as much of the chroma as sRGB can show there.</summary>
    private static Rgb At(double lightness, double chroma, double hue)
    {
        var c = chroma;
        for (var i = 0; i < 40; i++, c *= 0.95)
        {
            var (a, b) = (c * Math.Cos(hue), c * Math.Sin(hue));
            var l = Math.Pow(lightness + 0.3963377774 * a + 0.2158037573 * b, 3);
            var m = Math.Pow(lightness - 0.1055613458 * a - 0.0638541728 * b, 3);
            var s = Math.Pow(lightness - 0.0894841775 * a - 1.2914855480 * b, 3);
            var red = 4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s;
            var green = -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s;
            var blue = -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s;
            const double slack = 0.0005;
            if (i < 39 && (Math.Min(red, Math.Min(green, blue)) < -slack || Math.Max(red, Math.Max(green, blue)) > 1 + slack)) continue;
            return new Rgb(Encoded(red), Encoded(green), Encoded(blue));
        }
        return default;
    }

    private static byte Encoded(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return (byte)Math.Round((x <= 0.0031308 ? x * 12.92 : 1.055 * Math.Pow(x, 1 / 2.4) - 0.055) * 255, MidpointRounding.AwayFromZero);
    }
}
