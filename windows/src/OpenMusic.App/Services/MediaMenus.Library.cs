using OpenMusic.Core;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>
/// Follow / Unfollow an artist, Add to / Remove from Library for albums and playlists (Components.swift's
/// <c>ItemMenu</c>): offered while the item's service is signed in and has a library. The opposite is offered once the
/// state is known: shown in Library, said by the page (an album's "saved", an artist's followed), or changed here
/// since; otherwise only Add (Follow) is.
/// </summary>
public static partial class MediaMenus
{
    /// <summary>What the listener added to or removed from a library in this session, by <see cref="MediaItem.Id"/>.</summary>
    private static readonly Dictionary<string, bool> SavedOverrides = [];

    /// <summary>An item was added to or removed from a library (pages showing it update their buttons).</summary>
    public static event Action<MediaItem, bool>? SavedChanged;

    /// <summary>Whether the item is in its service's library, as far as the app knows: changed here, else <paramref name="known"/>.</summary>
    public static bool? IsSaved(MediaItem item, bool? known = null) => SavedOverrides.TryGetValue(item.Id, out var saved) ? saved : known;

    /// <summary>The item can go in (or out of) its service's library: signed in there, a library, and a thing the
    /// listener saves (not a song, a mood, Liked Songs or their own playlist).</summary>
    public static bool CanSave(MediaItem item)
    {
        if (P(item.Provider) is not { IsSignedIn: true } service || service.Id != item.Provider || !service.Capabilities.HasFlag(ProviderCapabilities.Library)) return false;
        return item switch
        {
            MediaItem.AlbumItem => true,
            MediaItem.ArtistItem => true,
            MediaItem.PlaylistItem { Playlist: var p } => !p.IsEditable && !p.IsLikedSongs && !p.Extra.ContainsKey("category"),
            _ => false,
        };
    }

    /// <summary>The "saved" flag an album or playlist carries from its service (YouTube Music's toggle), if any.</summary>
    public static bool? SavedFlag(IReadOnlyDictionary<string, string> extra) =>
        extra.GetValueOrDefault("saved") switch { "1" => true, "0" => false, _ => null };

    /// <summary>The menu's library item for <paramref name="item"/> after a separator, or nothing.</summary>
    private static void AddLibraryItem(MenuFlyout menu, MediaItem item, bool inLibrary)
    {
        if (!CanSave(item)) return;
        var known = inLibrary ? true : item switch
        {
            MediaItem.AlbumItem a => SavedFlag(a.Album.Extra),
            MediaItem.PlaylistItem p => SavedFlag(p.Playlist.Extra),
            _ => null,
        };
        var saved = IsSaved(item, known) == true;
        var artist = item is MediaItem.ArtistItem;
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(saved
            ? Item(artist ? T("Unfollow") : T("Remove from Library"), artist ? UnfollowGlyph : RemoveFromLibraryGlyph, artist ? "MenuUnfollow" : "MenuRemoveFromLibrary", () => _ = SetSavedAsync(item, false))
            : Item(artist ? T("Follow") : T("Add to Library"), artist ? FollowGlyph : AddToLibraryGlyph, artist ? "MenuFollow" : "MenuAddToLibrary", () => _ = SetSavedAsync(item, true)));
    }

    // Their own glyphs (none shared with another action): a person with a plus, a person blocked, the library, a minus.
    public const string FollowGlyph = "\uE8FA", UnfollowGlyph = "\uE8F8", AddToLibraryGlyph = "\uE8F1", RemoveFromLibraryGlyph = "\uE738",
        FollowingGlyph = "\uE8FB";

    /// <summary>Adds the item to its service's library or takes it out, and says so. Returns whether it worked.</summary>
    public static async Task<bool> SetSavedAsync(MediaItem item, bool saved)
    {
        var service = P(item.Provider);
        try
        {
            await service.SetSavedAsync(item, saved);
        }
        catch (Exception e)
        {
            Log.Error($"library ({service.Id.DisplayName()}): {(saved ? "save" : "remove")} failed: {e.GetType().Name}: {e.Message}");
            Shell.ShowNotice(Strings.F("Couldn't change your library. {0}", ViewModels.PageViewModel.Friendly(e, service.Id)), InfoBarSeverity.Error);
            return false;
        }
        SavedOverrides[item.Id] = saved;
        Songless.Devices.KeptPages.Shared?.Forget(item);
        // Every library list asks again (this service's and the merged ones).
        S.Cache.RemoveWhere(k => k.StartsWith("library:", StringComparison.Ordinal));
        SavedChanged?.Invoke(item, saved);
        var text = item is MediaItem.ArtistItem
            ? Strings.F(saved ? "Following {0}" : "Unfollowed {0}", item.Title)
            : saved ? T("Added to Library") : T("Removed from Library");
        Shell.ShowNotice(text, InfoBarSeverity.Success);
        return true;
    }
}
