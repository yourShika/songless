using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// "Shuffle +": the playing song isn't from the playlist, Shuffle &amp; Discover put it in (iOS <c>DiscoveryBadge</c>).
/// In the player bar in the accent color; on the song's colors (Now Playing, full screen, mini player) light on dark.
/// </summary>
public sealed partial class DiscoveryBadge : Grid
{
    private readonly FontIcon _glyph = new() { Glyph = "\uE8B1", FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { Text = T("Shuffle +"), VerticalAlignment = VerticalAlignment.Center };

    public DiscoveryBadge()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _glyph, _text } };
        Children.Add(row);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(this, T("Discovered for you"));
        AutomationProperties.SetName(this, $"{T("Shuffle +")}, {T("Discovered for you")}");
        AutomationProperties.SetAutomationId(this, "DiscoveryBadge");
        OnCover = false;
    }

    /// <summary>Over the song's colors instead of the app's own surface.</summary>
    public bool OnCover
    {
        get;
        set
        {
            field = value;
            Style = (Style)Application.Current.Resources[value ? "DiscoveryBadgeOnCoverStyle" : "DiscoveryBadgeStyle"];
            _text.Style = (Style)Application.Current.Resources[value ? "DiscoveryBadgeOnCoverTextStyle" : "DiscoveryBadgeTextStyle"];
            _glyph.Style = (Style)Application.Current.Resources[value ? "DiscoveryBadgeOnCoverGlyphStyle" : "DiscoveryBadgeGlyphStyle"];
        }
    }

    /// <summary>Where there is little room (the bar of a narrow window): the symbol and a plus, so the artist still fits.</summary>
    public bool Short
    {
        get;
        set
        {
            field = value;
            _text.Text = value ? "+" : T("Shuffle +");
        }
    }

    /// <summary>12 px beside the service chip, larger in full screen.</summary>
    public double TextSize
    {
        get => _text.FontSize;
        set
        {
            _text.FontSize = value;
            _glyph.FontSize = value - 1;
        }
    }
}
