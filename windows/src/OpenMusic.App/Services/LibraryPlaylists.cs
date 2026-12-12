using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// The listener's own playlists on each signed-in service, as Library lists them. The pane lists the same ones, and
/// Add to Playlist offers the editable ones already loaded (a menu doesn't wait for the network).
/// </summary>
public static class LibraryPlaylists
{
    public static string Key(ProviderId id) => $"library:playlists:{id.RawValue()}";

    /// <summary>The services whose playlists are listed: signed in, with a library.</summary>
    public static IReadOnlyList<IMusicProvider> Services =>
        App.Services.Providers.Where(p => p.IsSignedIn && p.Capabilities.HasFlag(ProviderCapabilities.Library)).ToList();

    public static async Task<IReadOnlyList<MediaItem.PlaylistItem>> LoadAsync(IMusicProvider service)
    {
        var page = await App.Services.Cache.GetAsync(Key(service.Id), () => service.LibraryAsync(LibraryKind.Playlists, null));
        return page.Items.OfType<MediaItem.PlaylistItem>().Where(p => !p.Playlist.IsLikedSongs).ToList();
    }

    /// <summary>The playlists of <paramref name="id"/> loaded so far (none before Library or the pane asked).</summary>
    public static IReadOnlyList<Playlist> Known(ProviderId id) =>
        App.Services.Cache.TryGet<Page<MediaItem>>(Key(id), out var page)
            ? page.Items.OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist).Where(p => !p.IsLikedSongs).ToList()
            : [];

    /// <summary>Forgets every service's list, so the next look asks again.</summary>
    public static void Forget() => App.Services.Cache.RemoveWhere(k => k.StartsWith("library:playlists", StringComparison.Ordinal));
}
