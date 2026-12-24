using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Design;

/// <summary>
/// iOS's system colors and Songless's own (Design/Components.swift, Brand.swift, Accent.swift). The brushes live as long as
/// the app and change their color with the theme and the accent, so every view that uses one follows by itself.
/// </summary>
public static class Look
{
    public static bool IsDark { get; private set; } = true;
    public static event Action? Changed;

    public static SolidColorBrush Background { get; } = new();
    /// <summary>The grouped lists' background (Settings) and their cards.</summary>
    public static SolidColorBrush Grouped { get; } = new();
    public static SolidColorBrush Card { get; } = new();
    /// <summary>A sheet's background, one step above the page in dark.</summary>
    public static SolidColorBrush Sheet { get; } = new();
    public static SolidColorBrush Label { get; } = new();
    /// <summary>Artists, metadata, captions: 4.5:1 or better.</summary>
    public static SolidColorBrush Secondary { get; } = new();
    public static SolidColorBrush Tertiary { get; } = new();
    public static SolidColorBrush Separator { get; } = new();
    public static SolidColorBrush Fill { get; } = new();
    public static SolidColorBrush FillStrong { get; } = new();
    /// <summary>Pressed rows.</summary>
    public static SolidColorBrush Pressed { get; } = new();
    public static SolidColorBrush Accent { get; } = new();
    /// <summary>The accent on what is dark whatever the theme.</summary>
    public static SolidColorBrush AccentOnDark { get; } = new();
    public static SolidColorBrush OnAccent { get; } = new();
    public static SolidColorBrush Red { get; } = new();
    /// <summary>The knob and line on glass.</summary>
    public static Color GlassTint => IsDark ? Color.FromArgb(0x8C, 0x20, 0x20, 0x24) : Color.FromArgb(0xB0, 0xFA, 0xFA, 0xFC);

    public static readonly Color Deep = Color.Parse("#0B1319");
    /// <summary>The ribbon's glow in the accent's hue, for washes of color behind pages.</summary>
    public static Color Glow { get; private set; }

    private static string _choice = AccentShades.Automatic;
    private static ArtworkPalette? _song;

    static Look() => Refresh();

    public static void SetDark(bool dark)
    {
        if (dark == IsDark) return;
        IsDark = dark;
        Refresh();
    }

    /// <summary>"auto", "songless" or "#RRGGBB" (Settings › Accent Color).</summary>
    public static void SetAccent(string? choice)
    {
        _choice = AccentShades.Valid(choice);
        Refresh();
    }

    /// <summary>The playing song's colors, for the automatic accent.</summary>
    public static void Follow(ArtworkPalette? song)
    {
        if (_song == song) return;
        _song = song;
        if (_choice == AccentShades.Automatic) Refresh();
    }

    public static AccentShades Shades(string choice)
    {
        if (choice == AccentShades.Own) return AccentShades.Songless;
        if (AccentShades.Rgb.Parse(choice) is { } own) return AccentShades.From(own);
        if (_song is not { } song) return AccentShades.Songless;
        var c = song.Accent;
        return AccentShades.Pick([new(c.R, c.G, c.B)]) is { } rgb ? AccentShades.From(rgb) : AccentShades.Songless;
    }

    private static Color Of(AccentShades.Rgb c) => Color.FromRgb(c.R, c.G, c.B);

    public static void Refresh()
    {
        var d = IsDark;
        Background.Color = d ? Colors.Black : Colors.White;
        Grouped.Color = d ? Colors.Black : Color.Parse("#F2F2F7");
        Card.Color = d ? Color.Parse("#1C1C1E") : Colors.White;
        Sheet.Color = d ? Color.Parse("#1C1C1E") : Color.Parse("#F2F2F7");
        Label.Color = d ? Colors.White : Colors.Black;
        Secondary.Color = Color.Parse(d ? "#AEAEB2" : "#636366");
        Tertiary.Color = d ? Color.FromArgb(0x4D, 0xEB, 0xEB, 0xF5) : Color.FromArgb(0x4D, 0x3C, 0x3C, 0x43);
        Separator.Color = d ? Color.FromArgb(0x99, 0x54, 0x54, 0x58) : Color.FromArgb(0x4A, 0x3C, 0x3C, 0x43);
        Fill.Color = d ? Color.FromArgb(0x3D, 0x76, 0x76, 0x80) : Color.FromArgb(0x1F, 0x76, 0x76, 0x80);
        FillStrong.Color = d ? Color.FromArgb(0x5C, 0x78, 0x78, 0x80) : Color.FromArgb(0x33, 0x78, 0x78, 0x80);
        Pressed.Color = d ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0, 0, 0);
        Red.Color = Color.Parse(d ? "#FF453A" : "#FF3B30");
        var shades = Shades(_choice);
        Accent.Color = Of(d ? shades.Light2 : shades.Dark1);
        AccentOnDark.Color = Of(shades.Light2);
        OnAccent.Color = d ? Color.FromArgb(0xE0, 0, 0, 0) : Colors.White;
        Glow = Of(shades.Dark2);
        Changed?.Invoke();
    }

    // MARK: Mixing (SwiftUI's Color.mix)

    public static Color Mix(this Color a, Color b, double by)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * by);
        return Color.FromArgb(M(a.A, b.A), M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }

    public static Color Fade(this Color c, double opacity) => Color.FromArgb((byte)Math.Round(c.A * Math.Clamp(opacity, 0, 1)), c.R, c.G, c.B);

    public static IBrush White(double opacity) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Colors.White.Fade(opacity));

    public static IBrush Solid(Color color) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(color);

    // MARK: Services (Brand.swift)

    public static Color Brand(ProviderId id) => id switch
    {
        ProviderId.YouTubeMusic => Color.FromRgb(255, 0, 51),
        ProviderId.Spotify => Color.FromRgb(29, 185, 84),
        // Your Files: nobody's color.
        ProviderId.Local => Color.FromRgb(116, 122, 134),
        _ => Color.FromRgb(255, 85, 0),
    };

    public static Color Tag(ProviderId id) => id switch
    {
        ProviderId.YouTubeMusic => Color.FromRgb(237, 51, 51),
        ProviderId.Spotify => Color.FromRgb(28, 186, 84),
        ProviderId.Local => Color.FromRgb(128, 134, 146),
        _ => Color.FromRgb(245, 92, 13),
    };

    /// <summary>The service's name in its color, readable on the tag's own tint (4.5:1): lighter on dark, darker on light.</summary>
    public static Color TagInk(ProviderId id)
    {
        var c = Tag(id);
        var (to, by) = IsDark ? (255, 0.42) : (0, 0.5);
        byte Mix(byte v) => (byte)Math.Round(v + (to - v) * by);
        return Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }

    public static string TagName(ProviderId id) => id switch { ProviderId.YouTubeMusic => "YouTube", ProviderId.Spotify => "Spotify", ProviderId.Local => ProviderIdExtensions.YourFiles(), _ => "SoundCloud" };
    public static string MarkSymbol(ProviderId id) => id switch { ProviderId.YouTubeMusic => "play.fill", ProviderId.Spotify => "waveform", ProviderId.Local => "music.note", _ => "cloud.fill" };

    // iOS's tint colors (dark, light).
    public static Color Tint(string name) => Color.Parse((name, IsDark) switch
    {
        ("pink", true) => "#FF375F", ("pink", false) => "#FF2D55",
        ("orange", true) => "#FF9F0A", ("orange", false) => "#FF9500",
        ("purple", true) => "#BF5AF2", ("purple", false) => "#AF52DE",
        ("indigo", true) => "#5E5CE6", ("indigo", false) => "#5856D6",
        ("teal", true) => "#40C8E0", ("teal", false) => "#30B0C7",
        ("blue", true) => "#0A84FF", ("blue", false) => "#007AFF",
        ("green", true) => "#30D158", ("green", false) => "#34C759",
        ("red", true) => "#FF453A", ("red", false) => "#FF3B30",
        ("yellow", true) => "#FFD60A", ("yellow", false) => "#FFCC00",
        ("mint", true) => "#63E6E2", ("mint", false) => "#00C7BE",
        ("brown", _) => "#AC8E68",
        ("songless", _) => Accent.Color.ToString(),
        _ => "#8E8E93",
    });
}
