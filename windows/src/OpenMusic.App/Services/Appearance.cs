using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace OpenMusic.App.Services;

/// <summary>
/// Settings › Appearance: the dark theme's base (Songless blue-black, graphite or black) and a color scheme over the
/// whole window: a gradient behind the shell, with the panels on top let through a little, so everything takes its
/// colors. A preset, or your own colors, direction and strength.
/// </summary>
public static class Appearance
{
    public sealed record Scheme(string Id, string Name, string[] Colors);

    public static readonly Scheme[] Presets =
    [
        new("songless", "Songless", ["#FF207876", "#FF0B3A4A", "#FF7ECEC8"]),
        new("aurora", "Aurora", ["#FF00C9A7", "#FF845EC2"]),
        new("ocean", "Ocean", ["#FF2193B0", "#FF6DD5ED"]),
        new("lagoon", "Lagoon", ["#FF43C6AC", "#FF191654"]),
        new("midnight", "Midnight", ["#FF0F2027", "#FF2C5364"]),
        new("berry", "Berry", ["#FF8E2DE2", "#FF4A00E0"]),
        new("galaxy", "Galaxy", ["#FF1D2B64", "#FF8E54E9", "#FFF8CDDA"]),
        new("neon", "Neon", ["#FFFC466B", "#FF3F5EFB"]),
        new("retro", "Retro", ["#FFFC5C7D", "#FF6A82FB"]),
        new("cotton", "Cotton Candy", ["#FFA18CD1", "#FFFBC2EB"]),
        new("sakura", "Sakura", ["#FFF8B5C8", "#FFC9D6FF"]),
        new("sunset", "Sunset", ["#FFFF7E5F", "#FFFEB47B"]),
        new("citrus", "Citrus", ["#FFF7971E", "#FFFFD200"]),
        new("lava", "Lava", ["#FFF12711", "#FFF5AF19"]),
        new("ember", "Ember", ["#FF870000", "#FF190A05"]),
        new("dusk", "Dusk", ["#FF2C3E50", "#FFFD746C"]),
        new("forest", "Forest", ["#FF134E5E", "#FF71B280"]),
        new("steel", "Steel", ["#FF757F9A", "#FFD7DDE8"]),
    ];

    /// <summary>The dark theme's bases: shell, navigation pane, page panel.</summary>
    private static readonly Dictionary<string, (string Shell, string Pane, string Panel)> Bases = new()
    {
        ["songless"] = ("#FF070C10", "#FF0B1319", "#FF0E171D"),
        ["graphite"] = ("#FF111214", "#FF18191C", "#FF1E1F22"),
        ["black"] = ("#FF000000", "#FF000000", "#FF080808"),
    };

    // Each theme's brushes as Theme.xaml has them, to go back to.
    private static readonly Dictionary<(string Theme, string Key), Color> Originals = [];
    private static readonly string[] Keys = ["ShellBackgroundBrush", "NavPaneBackgroundBrush", "ContentPanelBrush", "NavigationViewContentBackground", "SidePaneBackgroundBrush"];

    public static string[]? CurrentColors(AppSettings.Data values) => values.Scheme switch
    {
        "" => null,
        "custom" => values.SchemeColors.Count > 0 ? [.. values.SchemeColors] : null,
        var id => Presets.FirstOrDefault(p => p.Id == id)?.Colors,
    };

    /// <summary>Puts the saved base and scheme on the window (at launch and on every change in Settings).</summary>
    public static void Apply()
    {
        if (App.MainWindow?.Shell is not { } shell) return;
        var values = App.Services.Settings.Values;
        var colors = CurrentColors(values);
        var strength = Math.Clamp(values.SchemeIntensity, 10, 100) / 100.0;
        foreach (var theme in new[] { "Dark", "Light" })
        {
            foreach (var key in Keys)
            {
                if (Find(theme, key) is not { } brush) continue;
                if (!Originals.TryGetValue((theme, key), out var original)) Originals[(theme, key)] = original = brush.Color;
                var color = original;
                if (theme == "Dark" && Bases.TryGetValue(values.DarkBase, out var b))
                {
                    color = key switch
                    {
                        "ShellBackgroundBrush" => Parse(b.Shell),
                        "NavPaneBackgroundBrush" => Parse(b.Pane),
                        "ContentPanelBrush" or "NavigationViewContentBackground" => Parse(b.Panel),
                        _ => original,
                    };
                }
                // A scheme shows through the panels: the stronger it is, the more.
                if (colors is not null && key != "ShellBackgroundBrush")
                {
                    var through = key == "SidePaneBackgroundBrush" ? 0.5 : 0.62;
                    color.A = (byte)Math.Round(color.A * (1 - through * strength));
                }
                brush.Color = color;
            }
        }
        AccentColor.Apply();
        var layer = shell.SchemeLayerElement;
        if (colors is null)
        {
            layer.Background = null;
            return;
        }
        layer.Background = Gradient(colors, values.SchemeAngle);
        layer.Opacity = 0.25 + 0.75 * strength;
    }

    public static LinearGradientBrush Gradient(IReadOnlyList<string> colors, double angle)
    {
        var radians = angle * Math.PI / 180;
        var (dx, dy) = (Math.Sin(radians), -Math.Cos(radians));
        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5 - dx / 2, 0.5 - dy / 2),
            EndPoint = new Windows.Foundation.Point(0.5 + dx / 2, 0.5 + dy / 2),
        };
        for (var i = 0; i < colors.Count; i++)
            brush.GradientStops.Add(new GradientStop { Color = Parse(colors[i]), Offset = colors.Count == 1 ? 0 : (double)i / (colors.Count - 1) });
        if (colors.Count == 1) brush.GradientStops.Add(new GradientStop { Color = Parse(colors[0]), Offset = 1 });
        return brush;
    }

    /// <summary>Two or three colors that go together: neighbors on the color wheel, bright enough to see.</summary>
    public static List<string> Random()
    {
        var random = System.Random.Shared;
        var hue = random.NextDouble() * 360;
        var count = random.Next(2, 4);
        var list = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var h = (hue + i * (35 + random.NextDouble() * 50)) % 360;
            list.Add(Hex(FromHsv(h, 0.55 + random.NextDouble() * 0.35, 0.45 + random.NextDouble() * 0.45)));
        }
        return list;
    }

    public static Color Parse(string hex)
    {
        var s = hex.TrimStart('#');
        if (s.Length == 6) s = "FF" + s;
        if (s.Length != 8 || !uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v)) return Colors.Gray;
        return Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color FromHsv(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromArgb(255, (byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    /// <summary>The navigation pane laid over the page (narrower windows) needs a ground of its own; the strip of icons
    /// and the pane beside the page sit on the shell.</summary>
    public static void SetNavigationOverPage(bool over)
    {
        foreach (var theme in new[] { "Dark", "Light" })
        {
            if (Find(theme, "NavigationViewDefaultPaneBackground") is not { } brush || Find(theme, "NavPaneBackgroundBrush") is not { } pane) continue;
            var color = pane.Color;
            if (over && Find(theme, "ShellBackgroundBrush") is { } shell)
            {
                // What the pane looks like beside the page, without the page shining through: the shell, the scheme's
                // first color over it, the pane over both.
                var ground = shell.Color;
                var values = App.Services.Settings.Values;
                if (CurrentColors(values) is { Length: > 0 } colors && App.MainWindow?.Shell.SchemeLayerElement is { } layer)
                    ground = ArtworkPalette.Mix(ground, Parse(colors[0]), layer.Opacity);
                color = ArtworkPalette.Mix(ground, color, color.A / 255.0);
            }
            color.A = over ? (byte)0xFF : (byte)0;
            brush.Color = color;
        }
    }

    private static SolidColorBrush? Find(string theme, string key) => Lookup(theme, key) as SolidColorBrush;

    /// <summary>A theme brush for the window's current theme (the app's own theme can differ from Windows').</summary>
    public static Brush ThemeBrush(string key) => ThemeBrush(key, App.MainWindow?.Shell.ActualTheme ?? ElementTheme.Light);

    public static Brush ThemeBrush(string key, ElementTheme theme) =>
        (HighContrast ? null : Lookup(theme == ElementTheme.Dark ? "Dark" : "Light", key) as Brush)
        ?? (Application.Current.Resources.TryGetValue(key, out var b) ? b as Brush : null) ?? new SolidColorBrush(Colors.Gray);

    /// <summary>High Contrast has the system's colors in every theme.</summary>
    private static readonly Windows.UI.ViewManagement.AccessibilitySettings Contrast = new();
    internal static bool HighContrast => Contrast.HighContrast;

    private static object? Lookup(string theme, string key)
    {
        static object? In(ResourceDictionary dictionary, string theme, string key)
        {
            if (dictionary.ThemeDictionaries.TryGetValue(theme, out var t) && t is ResourceDictionary rd && rd.TryGetValue(key, out var b))
                return b;
            // The last one wins, as in XAML: WinUI's own brushes come first, Songless's (Theme.xaml) replace them.
            foreach (var merged in dictionary.MergedDictionaries.Reverse())
                if (In(merged, theme, key) is { } found) return found;
            return null;
        }
        // WinUI's dark brushes are under "Default", only Songless's own are under "Dark".
        return In(Application.Current.Resources, theme, key) ?? In(Application.Current.Resources, "Default", key);
    }
}
