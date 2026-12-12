using OpenMusic.App.Services;

namespace OpenMusic.App;

public sealed partial class ShellPage
{
    /// <summary>F5: the page on screen asks its service again.</summary>
    public void RefreshPage()
    {
        if (!IsNowPlayingOpen && ContentFrame.Content is IRefreshable page) _ = page.RefreshAsync();
    }

    /// <summary>Ctrl+F: the find box of the page on screen when it has one; otherwise (or pressed again there) the
    /// search box in the title bar.</summary>
    public void Find()
    {
        if (!IsNowPlayingOpen && ContentFrame.Content is IFindable page && page.Find()) return;
        FocusSearch();
    }

    /// <summary>The services' playlists were loaded again: the pane lists them as they are now.</summary>
    internal void RedrawPlaylists() => _ = LoadPlaylistsAsync();
}
