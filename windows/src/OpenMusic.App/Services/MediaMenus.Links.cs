using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>The menus' links: the item's own page, and the matching ones on every service.</summary>
public static partial class MediaMenus
{
    /// <summary>Copy Link when the item has a page (a SoundCloud song saved without one hasn't), and Links for All Services
    /// for songs, albums and playlists.</summary>
    private static void AddLinkItems(MenuFlyout menu, MediaItem item)
    {
        var page = WebLinks.For(item);
        if (page is not null) menu.Items.Add(CopyLinkItem(item));
        // Liked Songs and the like have no page to share.
        if (item is MediaItem.ArtistItem || (item is MediaItem.PlaylistItem && page is null)) return;
        menu.Items.Add(Item(T("Links for All Services…"), "\uE774", "MenuShareLinks", () => _ = ShareLinksDialog.ShowAsync(item)));
    }
}
