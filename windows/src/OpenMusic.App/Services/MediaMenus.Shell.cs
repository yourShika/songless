using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Controls;
using Songless.Devices;

namespace OpenMusic.App.Services;

/// <summary>The menus' Windows extras: Download / Remove Download, Export Playlist File, Convert Playlist.</summary>
public static partial class MediaMenus
{
    public const string DownloadGlyph = "", RemoveDownloadGlyph = "", ExportGlyph = "", ConvertGlyph = "";

    /// <summary>Adds the extras after the menu's own items each time it opens (a separator first).</summary>
    private static MenuFlyout WithShellItems(MenuFlyout menu, Func<IEnumerable<MenuFlyoutItemBase>> items)
    {
        menu.Opening += (_, _) =>
        {
            var extra = items().ToList();
            if (extra.Count == 0) return;
            if (menu.Items.Count > 0 && menu.Items[^1] is not MenuFlyoutSeparator) menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var item in extra) menu.Items.Add(item);
        };
        return menu;
    }

    private static IEnumerable<MenuFlyoutItemBase> TrackShellItems(IReadOnlyList<Track> tracks)
    {
        var center = DownloadCenter.Shared;
        // The listener's own files are here already.
        var playable = CollectionDownloads.Downloadable(tracks).Where(t => t.IsPlayable).ToList();
        if (playable.Count == 0) yield break;
        var what = playable.Count == 1 ? playable[0].DisplayTitle : Strings.F("{0} songs", playable.Count);
        var saved = playable.Where(center.IsDownloaded).ToList();
        if (saved.Count < playable.Count)
            yield return Item(T("Download"), DownloadGlyph, "MenuDownload", () => center.Download(playable, what));
        if (saved.Where(center.Smart.IsSmart).ToList() is { Count: > 0 } smart)
            yield return Item(T("Keep Download"), DownloadGlyph, "MenuKeepDownload", () =>
            {
                center.Smart.Keep(smart);
                Shell.ShowNotice(Strings.F("“{0}” stays downloaded", smart.Count == 1 ? smart[0].DisplayTitle : Strings.F("{0} songs", smart.Count)), InfoBarSeverity.Informational);
            });
        if (saved.Count > 0)
            yield return Item(T("Remove Download"), RemoveDownloadGlyph, "MenuRemoveDownload", () =>
            {
                foreach (var t in saved) center.Remove(t);
                Shell.ShowNotice(Strings.F("Removed the download of “{0}”", saved.Count == 1 ? saved[0].DisplayTitle : Strings.F("{0} songs", saved.Count)), InfoBarSeverity.Informational);
            });
    }

    private static IEnumerable<MenuFlyoutItemBase> AlbumShellItems(Album album)
    {
        yield return Item(T("Download"), DownloadGlyph, "MenuDownload", () => _ = DownloadAsync(album.Title, () => AllTracksAsync(album)));
        foreach (var item in CollectionItems(KeptCollection.Of(album), () => AllTracksAsync(album))) yield return item;
        yield return Item(T("Export Playlist File…"), ExportGlyph, "MenuExport", () => _ = PlaylistTransfer.ExportAsync(album.Title, () => AllTracksAsync(album)));
    }

    private static IEnumerable<MenuFlyoutItemBase> PlaylistShellItems(Playlist playlist)
    {
        yield return Item(T("Download"), DownloadGlyph, "MenuDownload", () => _ = DownloadAsync(playlist.Title, () => AllTracksAsync(playlist)));
        foreach (var item in CollectionItems(KeptCollection.Of(playlist), () => AllTracksAsync(playlist))) yield return item;
        yield return Item(T("Export Playlist File…"), ExportGlyph, "MenuExport", () => _ = PlaylistTransfer.ExportAsync(playlist.Title, () => AllTracksAsync(playlist)));
        yield return Item(T("Convert Playlist…"), ConvertGlyph, "MenuConvert", () => _ = PlaylistTransfer.ConvertAsync(playlist.Title, playlist.Id, playlist.Provider, () => AllTracksAsync(playlist)));
        yield return KeepLinkedItem(playlist);
        yield return Item(T("Sort for Flow…"), FlowOrderGlyph, "MenuFlowOrder", () => _ = SortForFlowAsync(playlist));
    }

    private static IEnumerable<MenuFlyoutItemBase> MixShellItems(Mix mix)
    {
        var current = S.Mixes.Get(mix.Id) ?? mix;
        if (current.Tracks.Count == 0) yield break;
        Task<IReadOnlyList<Track>?> Tracks() => Task.FromResult<IReadOnlyList<Track>?>(current.Tracks.ToList());
        if (CollectionDownloads.Downloadable(current.Tracks).Any())
        {
            yield return Item(T("Download"), DownloadGlyph, "MenuDownload", () => _ = DownloadAsync(current.Title, Tracks));
            foreach (var item in CollectionItems(KeptCollection.Of(current), Tracks, current.Tracks)) yield return item;
        }
        yield return ShareMixItem(current);
        yield return Item(T("Export Playlist File…"), ExportGlyph, "MenuExport", () => _ = PlaylistTransfer.ExportAsync(current.Title, Tracks, current));
        yield return Item(T("Convert Playlist…"), ConvertGlyph, "MenuConvert", () => _ = PlaylistTransfer.ConvertAsync(current.Title, $"mix:{current.Id}", null, Tracks));
    }

    private static async Task DownloadAsync(string title, Func<Task<IReadOnlyList<Track>?>> load)
    {
        if (await load() is { Count: > 0 } tracks) DownloadCenter.Shared.Download(tracks, tracks.Count == 1 ? tracks[0].DisplayTitle : title);
    }

    /// <summary>All of an album's songs, or null (with a notice) when it couldn't be loaded.</summary>
    public static async Task<IReadOnlyList<Track>?> AllTracksAsync(Album album)
    {
        try
        {
            var detail = await S.Cache.GetAsync($"album:{AppServices.PageId(album.Provider, album.ProviderID)}", () => P(album.Provider).KeptAlbumAsync(album.ProviderID));
            return detail.Tracks;
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't load {0}. {1}", album.Title, e.Message), InfoBarSeverity.Error);
            return null;
        }
    }

    /// <summary>All of a playlist's songs (every page, up to 10,000 songs), loaded anew. Null when it couldn't be loaded, or
    /// only in part and the listener left it at that (<see cref="WholeAsync"/>).</summary>
    public static async Task<IReadOnlyList<Track>?> AllTracksAsync(Playlist playlist)
    {
        try
        {
            var service = P(playlist.Provider);
            var detail = await service.PlaylistAsync(playlist.ProviderID);
            var pager = new PlaylistPager(detail);
            return await WholeAsync(detail.Playlist, pager, (token, ct) => service.PlaylistTracksAsync(token, ct));
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't load {0}. {1}", playlist.Title, e.Message), InfoBarSeverity.Error);
            return null;
        }
    }
}
