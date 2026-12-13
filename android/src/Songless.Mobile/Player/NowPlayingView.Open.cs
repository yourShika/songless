namespace Songless.Mobile.PlayerViews;

public sealed partial class NowPlayingView
{
    /// <summary>Comes up with the lyrics or the queue open.</summary>
    public void Open(PlayerMode mode)
    {
        Show(true);
        if (IsShown && !_sideways && _mode != mode) Switch(mode);
    }
}
