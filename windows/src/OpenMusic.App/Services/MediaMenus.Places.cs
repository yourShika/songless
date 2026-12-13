using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>Folders and pins in the menus (iOS: PlaceMenus.swift).</summary>
public static partial class MediaMenus
{
    public const string FolderGlyph = "", OpenFolderGlyph = "", NewFolderGlyph = "", UpGlyph = "", DownGlyph = "";

    /// <summary>Pin / Unpin for a service's playlist or album (a Songless playlist has its own), Move Up / Move Down among the
    /// pins, and Move to Folder ›.</summary>
    private static void AddPlaceItems(MenuFlyout menu, ListedPlaylist playlist)
    {
        var pinned = PlaylistPlaces.IsPinned(playlist.Ref);
        if (playlist.Mix is null)
            menu.Items.Add(pinned
                ? Item(T("Unpin"), UnpinGlyph, "MenuUnpin", () => PlaylistPlaces.SetPinned(playlist, false))
                : Item(T("Pin to Top"), PinGlyph, "MenuPin", () => PlaylistPlaces.SetPinned(playlist, true)));
        if (pinned)
        {
            var pins = PlaylistPlaces.Pins;
            var at = pins.ToList().FindIndex(p => p.Id == playlist.Ref);
            if (at > 0) menu.Items.Add(Item(T("Move Up"), UpGlyph, "MenuPinUp", () => PlaylistPlaces.MovePin(playlist.Ref, at - 1)));
            if (at >= 0 && at < pins.Count - 1) menu.Items.Add(Item(T("Move Down"), DownGlyph, "MenuPinDown", () => PlaylistPlaces.MovePin(playlist.Ref, at + 1)));
        }
        if (playlist.Ref.ServiceAlbum is null) menu.Items.Add(FolderMenu(playlist));
    }

    /// <summary>Move to Folder ›: New Folder…, the folders (a dot before its own), Take Out of Folder.</summary>
    private static MenuFlyoutSubItem FolderMenu(ListedPlaylist playlist)
    {
        var sub = new MenuFlyoutSubItem { Text = T("Move to Folder"), Icon = new FontIcon { Glyph = FolderGlyph } };
        AutomationProperties.SetAutomationId(sub, "MenuMoveToFolder");
        var own = S.Folders.FolderOf(playlist.Ref);
        sub.Items.Add(Item(T("New Folder…"), NewFolderGlyph, "MenuNewFolder", () => _ = NewFolderAsync(playlist)));
        var folders = S.Folders.All;
        if (folders.Count > 0) sub.Items.Add(new MenuFlyoutSeparator());
        foreach (var folder in folders)
            sub.Items.Add(Radio(folder.Name, folder.Id == own, "folder", "MenuFolder-" + folder.Id, () =>
            {
                if (folder.Id != own) MoveToFolder(playlist, folder.Id);
            }));
        if (own is not null)
        {
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(Item(T("Take Out of Folder"), RemoveGlyph, "MenuOutOfFolder", () => MoveToFolder(playlist, null)));
        }
        return sub;
    }

    /// <summary>Into a folder, or out of its own (null), with Undo.</summary>
    public static void MoveToFolder(ListedPlaylist playlist, string? folder)
    {
        if (PlaylistPlaces.Put([playlist], folder) is not { } undo)
        {
            Shell.ShowNotice(T("There is no room for more playlists in folders."), InfoBarSeverity.Warning);
            return;
        }
        S.Undo.Register(T("Move to Folder"), undo);
        var name = folder is null ? null : S.Folders.Get(folder)?.Name;
        Shell.ShowNotice(name is null ? Strings.F("Took “{0}” out of its folder", playlist.Title) : Strings.F("Moved “{0}” to {1}", playlist.Title, name),
            InfoBarSeverity.Success, T("Undo"), () => Shell.Undo());
    }

    /// <summary>A folder's menu (its row in the pane, its heading in Library).</summary>
    public static MenuFlyout ForFolder(string id)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var all = S.Folders.All.ToList();
            var at = all.FindIndex(f => f.Id == id);
            if (at < 0) return;
            var folder = all[at];
            menu.Items.Add(Item(T("New Playlist…"), NewPlaylistGlyph, "MenuNewPlaylistInFolder", () => _ = NewPlaylistInAsync(id)));
            menu.Items.Add(Item(T("Rename…"), RenameGlyph, "MenuRenameFolder", () => _ = RenameFolderAsync(folder)));
            if (at > 0) menu.Items.Add(Item(T("Move Up"), UpGlyph, "MenuFolderUp", () => S.Folders.Move(id, at - 1)));
            if (at < all.Count - 1) menu.Items.Add(Item(T("Move Down"), DownGlyph, "MenuFolderDown", () => S.Folders.Move(id, at + 1)));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item(T("Delete Folder"), DeleteGlyph, "MenuDeleteFolder", () => DeleteFolder(folder)));
        };
        return menu;
    }

    /// <summary>What can be made: New Playlist in the pane has it on the right button.</summary>
    public static MenuFlyout ForNewPlaylists()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item(T("New Playlist…"), NewPlaylistGlyph, "MenuNewPlaylist", () => _ = Shell.NewMixAsync()));
        menu.Items.Add(Item(T("New Smart Playlist…"), SmartGlyph, "MenuNewSmartPlaylist", () => Shell.Navigate("smart")));
        menu.Items.Add(Item(T("New Folder…"), NewFolderGlyph, "MenuNewFolder", () => _ = NewFolderAsync()));
        return menu;
    }

    private static async Task NewPlaylistInAsync(string folder)
    {
        if (await Shell.NewMixAsync() is { } mix) S.Folders.Put(PlaylistRef.Mix(mix.Id), folder);
    }

    /// <summary>New Folder…; <paramref name="playlist"/> goes into it right away.</summary>
    public static async Task NewFolderAsync(ListedPlaylist? playlist = null)
    {
        if (await AskNameAsync(T("New Folder"), "", T("Create")) is not { } name) return;
        if (S.Folders.Create(name) is not { } folder)
        {
            if (!S.Folders.CanCreate) Shell.ShowNotice(T("There is no room for more folders."), InfoBarSeverity.Warning);
            return;
        }
        PlaylistPlaces.SetOpen(folder.Id, true);
        if (playlist is not null) MoveToFolder(playlist, folder.Id);
    }

    private static async Task RenameFolderAsync(PlaylistFolder folder)
    {
        if (await AskNameAsync(T("Rename Folder"), folder.Name, T("Rename")) is { } name) S.Folders.Rename(folder.Id, name);
    }

    private static async Task<string?> AskNameAsync(string title, string name, string button)
    {
        var box = new TextBox { Text = name, PlaceholderText = T("Folder Name"), MinWidth = 320, MaxLength = PlaylistFolders.MaxNameLength };
        AutomationProperties.SetName(box, T("Folder Name"));
        var dialog = new ContentDialog
        {
            Title = title, Content = box, PrimaryButtonText = button, CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = name.Length > 0,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(box.Text);
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        return await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text) ? box.Text : null;
    }

    /// <summary>Only the folder goes; its playlists stay in Library. Undo brings it back with everything in it.</summary>
    internal static void DeleteFolder(PlaylistFolder folder)
    {
        if (S.Folders.Delete(folder.Id) is not { } deleted) return;
        S.Undo.Register(T("Delete Folder"), () => S.Folders.Restore(deleted));
        Shell.ShowNotice(Strings.F("Deleted the folder “{0}”. Its playlists are still in Library.", deleted.Name), InfoBarSeverity.Informational, T("Undo"), () => Shell.Undo());
    }
}
