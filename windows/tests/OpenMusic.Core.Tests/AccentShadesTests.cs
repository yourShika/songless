using System.Text.Json;
using OpenMusic.Core.Support;
using Rgb = OpenMusic.Core.Support.AccentShades.Rgb;

namespace OpenMusic.Core.Tests;

/// <summary><see cref="AccentShades"/>: the cases live in Tests/SonglessLogicTests/Fixtures/accent-cases.json, which the Swift
/// tests read too, so an accent looks the same on the phone and the PC.</summary>
public sealed class AccentShadesTests
{
    private static JsonElement Cases(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "accent-cases.json"))).RootElement.GetProperty(name);

    private static Rgb Color(string? hex) => Rgb.Parse(hex) ?? throw new InvalidOperationException("not a color: " + hex);

    private static Rgb[] Steps(AccentShades s) => [s.Light3, s.Light2, s.Light1, s.Base, s.Dark1, s.Dark2, s.Dark3];

    [Fact]
    public void ShadesMatchTheSharedCases()
    {
        var count = 0;
        foreach (var c in Cases("shades").EnumerateArray())
        {
            Assert.Equal(c.GetProperty("shades").EnumerateArray().Select(s => s.GetString()), Steps(AccentShades.From(Color(c.GetProperty("color").GetString()))).Select(s => s.Hex));
            count++;
        }
        Assert.True(count >= 10);
    }

    [Fact]
    public void PicksTheMostColorful()
    {
        foreach (var c in Cases("picks").EnumerateArray())
            Assert.Equal(c.GetProperty("pick").GetString(), AccentShades.Pick(c.GetProperty("colors").EnumerateArray().Select(s => Color(s.GetString())))?.Hex);
    }

    [Fact]
    public void AnythingUnknownIsAutomatic()
    {
        foreach (var c in Cases("valid").EnumerateArray())
            Assert.Equal(c.GetProperty("valid").GetString(), AccentShades.Valid(c.GetProperty("choice").GetString()));
        Assert.Equal("auto", AccentShades.Valid(null));
    }

    /// <summary>Text on the accent reads for every hue: black on the dark theme's fill, white on the light theme's, and the
    /// accent itself against either theme's page.</summary>
    [Fact]
    public void EveryHueReads()
    {
        static double Luminance(Rgb c)
        {
            static double Lin(byte v) => v / 255.0 is var x && x <= 0.04045 ? x / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }
        static double Contrast(Rgb a, Rgb b) => (Math.Max(Luminance(a), Luminance(b)) + 0.05) / (Math.Min(Luminance(a), Luminance(b)) + 0.05);
        Rgb black = new(0, 0, 0), white = new(255, 255, 255), page = new(0x1E, 0x1F, 0x22);
        foreach (var r in new byte[] { 0, 64, 128, 192, 255 })
            foreach (var g in new byte[] { 0, 64, 128, 192, 255 })
                foreach (var b in new byte[] { 0, 64, 128, 192, 255 })
                {
                    var s = AccentShades.From(new Rgb(r, g, b));
                    Assert.True(Contrast(s.Light2, black) >= 9, $"black on {s.Light2.Hex}");
                    Assert.True(Contrast(s.Light2, page) >= 7, $"{s.Light2.Hex} on the dark page");
                    Assert.True(Contrast(s.Dark1, white) >= 4.5, $"white on {s.Dark1.Hex}");
                    Assert.True(Contrast(s.Dark2, white) >= 6, $"{s.Dark2.Hex} on the light page");
                }
    }
}
