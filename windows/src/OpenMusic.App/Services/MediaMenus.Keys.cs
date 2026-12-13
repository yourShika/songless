using OpenMusic.Core;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>Add to Playlist from the keyboard (Ctrl+Shift+P in a list, the command palette), and the playing song's
/// Stream Info.</summary>
public static partial class MediaMenus
{
    /// <summary>Stream Info, in the menu of the song that plays.</summary>
    private static MenuFlyoutItem? StreamInfoItem(Track track)
    {
        if (StreamInfo.Elsewhere is not null || S.Player.Current is not { } now || MediaPlaybackEngine.FlowId(now) != MediaPlaybackEngine.FlowId(track)) return null;
        var item = Item(T("Stream Info"), "\uE946", "MenuStreamInfo", () => _ = Controls.StreamInfoDialog.ShowAsync());
        item.KeyboardAcceleratorTextOverride = Shortcuts.KeysFor("streaminfo");
        return item;
    }

    /// <summary>The dialog with every playlist the songs can go into, as Add to Playlist › All Playlists…; without one to
    /// pick, a new Songless playlist.</summary>
    public static async Task AddToPlaylistAsync(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        // A service's playlist holds only its own songs, and only the listener's account can change it.
        var services = tracks.Select(t => t.Provider).Distinct().ToList();
        var service = services.Count == 1 && P(services[0]) is { IsSignedIn: true } it && it.Capabilities.HasFlag(ProviderCapabilities.PlaylistEditing) ? it : null;
        if (Targets(service).Count == 0)
        {
            await Shell.NewMixAsync(tracks);
            return;
        }
        var what = tracks.Count == 1 ? tracks[0].DisplayTitle : Strings.F("{0} songs", tracks.Count);
        await PickPlaylistAsync(service, () => Task.FromResult(tracks), what, service is null ? null : WriteAccount(service), offerNew: true);
    }
}
