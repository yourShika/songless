using OpenMusic.Core;
using OpenMusic.Core.Support;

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

    /// <summary>The pages after the first, for a playlist asked for by its name: five pages in all, as on the iPhone. The
    /// lists in the pane and in Library stay as they are.</summary>
    public static async Task<IReadOnlyList<MediaItem.PlaylistItem>> LoadMoreAsync(IMusicProvider service)
    {
        var first = await App.Services.Cache.GetAsync(Key(service.Id), () => service.LibraryAsync(LibraryKind.Playlists, null));
        var more = await PageLoads.MoreAsync(first.Continuation, token => service.LibraryAsync(LibraryKind.Playlists, token), maxPages: 4);
        return more.OfType<MediaItem.PlaylistItem>().Where(p => !p.Playlist.IsLikedSongs).ToList();
    }

    /// <summary>The playlists of <paramref name="id"/> loaded so far (none before Library or the pane asked).</summary>
    public static IReadOnlyList<Playlist> Known(ProviderId id) =>
        App.Services.Cache.TryGet<Page<MediaItem>>(Key(id), out var page)
            ? page.Items.OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist).Where(p => !p.IsLikedSongs).ToList()
            : [];

    /// <summary>A service's playlists changed there: Library draws them again (the pane too).</summary>
    public static event Action? Changed;

    private static bool _freshening;

    /// <summary>Asks for the lists kept too long (<paramref name="all"/>: for every one, a failure is thrown), while the old
    /// ones stay. Says so when one is different.</summary>
    public static async Task FreshenAsync(bool all = false)
    {
        if (_freshening) return;
        _freshening = true;
        var changed = false;
        Exception? failure = null;
        try
        {
            foreach (var service in Services)
            {
                var key = Key(service.Id);
                if (!all && !Refresh.IsDue(key)) continue;
                try
                {
                    var session = service.Session;
                    var page = await service.LibraryAsync(LibraryKind.Playlists, null);
                    if (service.Session != session) continue;
                    var cache = App.Services.Cache;
                    changed |= !cache.TryGet<Page<MediaItem>>(key, out var old) || Signature(old) != Signature(page);
                    cache.Set(key, page);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.Info($"library playlists ({service.Id.DisplayName()}): couldn't ask again: {Log.Redact(e.Message)}");
                    failure ??= ViewModels.PageViewModel.From(service.Id, e);
                }
            }
        }
        finally
        {
            _freshening = false;
        }
        if (changed)
        {
            Changed?.Invoke();
            ShellPage.Current?.RedrawPlaylists();
        }
        if (all && failure is not null) throw failure;

        static string Signature(Page<MediaItem> page) => string.Join('\n', page.Items.OfType<MediaItem.PlaylistItem>()
            .Select(p => $"{p.Playlist.ProviderID}\t{p.Playlist.Title}\t{p.Playlist.Owner}\t{p.Playlist.IsEditable}\t{p.Playlist.Artwork?.Url(120)}"));
    }

    /// <summary>Forgets every service's list, so the next look asks again.</summary>
    public static void Forget() => App.Services.Cache.RemoveWhere(k => k.StartsWith("library:playlists", StringComparison.Ordinal));
}
