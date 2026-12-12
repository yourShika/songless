using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenMusic.Core.Support;
using Windows.UI;

namespace OpenMusic.App.Services;

/// <summary>
/// Settings › Appearance › Accent Color: buttons, sliders, switches and the playing song. Automatic takes the color
/// scheme's hue, or without a scheme the playing song's; else Songless's sea green or a color of your own. WinUI's accent
/// brushes are recolored in place, so everything on screen follows at once. High Contrast keeps its own colors.
/// </summary>
public static class AccentColor
{
    /// <summary>The colors Settings offers besides your own.</summary>
    public static readonly (string Name, string Hex)[] Presets =
    [
        ("Red", "#E5484D"), ("Orange", "#F0803C"), ("Yellow", "#E5B800"), ("Green", "#3FB65F"),
        ("Blue", "#3D8BFD"), ("Purple", "#9B6BF2"), ("Pink", "#EC5FA4"), ("Gray", "#9A9EA6"),
    ];

    private static readonly string[] Keys =
        ["SystemAccentColorLight3", "SystemAccentColorLight2", "SystemAccentColorLight1", "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"];

    // WinUI's brushes with the accent in them; its other keys (a slider's, a switch's) lead to these. Only they are read:
    // reading the whole theme that isn't showing would give its text and backgrounds the other theme's colors for good.
    private static readonly string[] BrushKeys =
    [
        "SonglessAccentBrush", "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
        "AccentFillColorSelectedTextBackgroundBrush", "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush",
        "AccentTextFillColorTertiaryBrush", "AccentAAFillColorDefaultBrush", "AccentAAFillColorSecondaryBrush", "AccentAAFillColorTertiaryBrush",
        "SystemFillColorAttentionBrush", "ContentDialogBorderThemeBrush", "ListBoxItemBackgroundSelectedPointerOver",
        "ListBoxItemBackgroundSelectedPressed", "ListBoxItemSelectedBackgroundThemeBrush", "PivotHeaderItemFocusPipeFill",
        "SystemControlHighlightListAccentMediumLowBrush", "SystemControlHighlightListAccentVeryHighBrush",
    ];

    private static List<(SolidColorBrush Brush, int Shade)>? _brushes;
    private static AccentShades _now = AccentShades.Songless;
    private static bool _listening;
    private static int _change;

    /// <summary>Another accent: for what is colored in code.</summary>
    public static event Action? Changed;

    public static AccentShades Current { get; private set; } = AccentShades.Songless;

    /// <summary>The accent as it fills a button: light on the dark theme, deep on the light one.</summary>
    public static Color Fill(ElementTheme theme) => ToColor(theme == ElementTheme.Light ? Current.Dark1 : Current.Light2);

    public static Color ToColor(AccentShades.Rgb c) => Color.FromArgb(255, c.R, c.G, c.B);

    /// <summary>The shades a choice of the setting gives now.</summary>
    public static AccentShades Shades(string choice)
    {
        choice = AccentShades.Valid(choice);
        if (choice == AccentShades.Own) return AccentShades.Songless;
        if (AccentShades.Rgb.Parse(choice) is { } own) return AccentShades.From(own);
        var values = App.Services.Settings.Values;
        if (values.Scheme == "songless") return AccentShades.Songless;
        AccentShades.Rgb? picked;
        if (Appearance.CurrentColors(values) is { } scheme)
        {
            var colors = scheme.Select(Appearance.Parse).Select(c => new AccentShades.Rgb(c.R, c.G, c.B)).ToList();
            // A gray scheme gets a gray accent: any color would be the odd one out.
            picked = AccentShades.Pick(colors) ?? (colors.Count > 0 ? colors[0] : null);
        }
        else
        {
            var song = App.Services.PlayerViewModel.Palette.Accent;
            picked = AccentShades.Pick([new AccentShades.Rgb(song.R, song.G, song.B)]);
        }
        return picked is { } p ? AccentShades.From(p) : AccentShades.Songless;
    }

    /// <summary>Puts the chosen accent on everything (at launch, on a change in Settings, and with the song).</summary>
    public static void Apply()
    {
        if (!_listening)
        {
            _listening = true;
            App.Services.PlayerViewModel.PaletteChanged += _ => Apply();
        }
        var next = Shades(App.Services.Settings.Values.Accent);
        if (next == Current) return;
        _brushes ??= FindBrushes();
        Current = next;
        var resources = Application.Current.Resources;
        var shades = Steps(next);
        for (var i = 0; i < Keys.Length; i++) resources[Keys[i]] = ToColor(shades[i]);
        var change = ++_change;
        if (OpenMusic.App.Controls.Motion.Enabled && App.MainWindow is { Visible: true }) _ = FadeAsync(_now, next, change);
        else Paint(next);
        Changed?.Invoke();
    }

    private static async Task FadeAsync(AccentShades from, AccentShades to, int change)
    {
        const int steps = 14;
        for (var i = 1; i <= steps; i++)
        {
            if (change != _change) return;
            var t = 1 - Math.Pow(1 - i / (double)steps, 2);
            var (a, b) = (Steps(from), Steps(to));
            Paint(Enumerable.Range(0, a.Length).Select(n => Mix(a[n], b[n], t)).ToArray());
            if (i < steps) await Task.Delay(28);
        }
    }

    private static AccentShades.Rgb Mix(AccentShades.Rgb a, AccentShades.Rgb b, double t) =>
        new((byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static void Paint(AccentShades shades) => Paint(Steps(shades));

    private static void Paint(AccentShades.Rgb[] shades)
    {
        _now = new AccentShades(shades[0], shades[1], shades[2], shades[3], shades[4], shades[5], shades[6]);
        foreach (var (brush, shade) in _brushes!)
        {
            var c = shades[shade];
            brush.Color = Color.FromArgb(brush.Color.A, c.R, c.G, c.B);
        }
    }

    private static AccentShades.Rgb[] Steps(AccentShades s) => [s.Light3, s.Light2, s.Light1, s.Base, s.Dark1, s.Dark2, s.Dark3];

    /// <summary>The brushes of the dark and light themes that show one of the sea greens App.xaml puts in place of the
    /// system's accent, and which: read once, before the first change.</summary>
    private static List<(SolidColorBrush, int)> FindBrushes()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var greens = Steps(AccentShades.Songless);
        var found = new Dictionary<SolidColorBrush, int>(ReferenceEqualityComparer.Instance);
        void Look(ResourceDictionary dictionary)
        {
            foreach (var theme in new[] { "Default", "Dark", "Light" })
                if (dictionary.ThemeDictionaries.TryGetValue(theme, out var t) && t is ResourceDictionary colors)
                    foreach (var key in BrushKeys)
                        if (colors.TryGetValue(key, out var value) && value is SolidColorBrush { Color: var c } brush && Array.IndexOf(greens, new AccentShades.Rgb(c.R, c.G, c.B)) is >= 0 and var shade)
                            found.TryAdd(brush, shade);
            foreach (var merged in dictionary.MergedDictionaries) Look(merged);
        }
        Look(Application.Current.Resources);
        Log.Info(FormattableString.Invariant($"accent: {found.Count} brushes in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"));
        return [.. found.Select(f => (f.Key, f.Value))];
    }
}
