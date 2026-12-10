using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Controls;

/// <summary>
/// The Canvas behind Now Playing: a muted, looping clip of the song's music video, zoomed past any black bars, faded in
/// once its first frame is ready. Plays only while Now Playing is open and the song plays.
/// </summary>
internal sealed class CanvasLayer(Grid host, Border scrim, Border mark, TextBlock markText)
{
    private bool _visible;

    public Grid Host => host;
    public Border Scrim => scrim;
    public Border Mark => mark;
    public TextBlock MarkText => markText;

    /// <summary>Now Playing opened or closed.</summary>
    public void SetVisible(bool visible)
    {
        _visible = visible;
        if (!visible)
        {
            host.Opacity = 0;
            scrim.Opacity = 0;
        }
    }

    public bool IsVisible => _visible;
}
