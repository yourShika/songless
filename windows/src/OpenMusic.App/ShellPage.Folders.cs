using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

/// <summary>Folders and pins in the pane. A folder is a row that opens and closes; what is in it are rows of their own below
/// it, so that as many of them show as fit (the rest is under More Playlists, where the folder holds them itself).</summary>
public sealed partial class ShellPage
{
    /// <summary>The signed-in services' playlists as last loaded.</summary>
    private IReadOnlyList<MediaItem.PlaylistItem> _libraryPlaylists = [];

    /// <summary>The rows in the pane, in their order.</summary>
    private List<PlaylistRow> _paneRows = [];

    /// <summary>Every playlist of each folder, as the rows under More Playlists.</summary>
    private readonly Dictionary<string, List<PlaylistRow>> _folderRows = new(StringComparer.Ordinal);

    private void InitFolders()
    {
        App.Services.Folders.Changed += ListFolders;
        App.Services.Smart.Changed += ListFolders;
        PlaylistPlaces.OpenChanged += ListFolders;
        // Out of a folder: onto the heading or New Playlist.
        PlaylistDrag.Accept(PlaylistsHeader, () => (null, null));
        PlaylistDrag.Accept(NewMixItem, () => (null, null));
        NewMixItem.ContextFlyout = MediaMenus.ForNewPlaylists();
        Nav.Expanding += (_, e) => NoteOpened(e.ExpandingItemContainer, true);
        Nav.Collapsed += (_, e) => NoteOpened(e.CollapsedItemContainer, false);
        static void NoteOpened(NavigationViewItemBase? item, bool open)
        {
            if (item?.Tag is string tag && FolderIn(tag) is { } folder) PlaylistPlaces.SetOpen(folder, open, quiet: true);
        }
    }

    private bool _foldersWaiting;

    /// <summary>Lists the playlists anew, once for all changes made at the same time.</summary>
    private void ListFolders()
    {
        if (_foldersWaiting || !_window.Seen.IsCompleted) return;
        _foldersWaiting = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _foldersWaiting = false;
            ListPlaylists();
        });
    }

    private static string? FolderIn(string tag) => tag.StartsWith("folder:", StringComparison.Ordinal) ? tag["folder:".Length..] : null;

    /// <summary>The pinned playlists, the folders (an open one with its playlists), then the rest.</summary>
    private List<PlaylistRow> ArrangeRows()
    {
        var shelf = PlaylistPlaces.Arrange(_libraryPlaylists);
        var rows = new List<PlaylistRow>();
        _folderRows.Clear();
        foreach (var listed in shelf.Pinned) rows.Add(Row(listed, listed.Tag, null));
        foreach (var (folder, playlists) in shelf.Folders)
        {
            var open = PlaylistPlaces.IsOpen(folder.Id);
            rows.Add(FolderRow(folder, playlists.Count, open));
            var children = _folderRows[folder.Id] = [.. playlists.Select(p => Row(p, $"in:{folder.Id}|{p.Tag}", folder.Id))];
            if (open) rows.AddRange(children);
        }
        foreach (var listed in shelf.Rest) rows.Add(Row(listed, listed.Tag, null));
        return rows;

        PlaylistRow Row(ListedPlaylist listed, string key, string? folder)
        {
            var row = RowFor(listed, key);
            (row.Playlist, row.In) = (listed, folder);
            foreach (var nav in new[] { row.Item, row.Child }) nav.Tag = listed.Tag;
            row.Item.Margin = new Thickness(folder is null ? 0 : 20, 0, 0, 0);
            return row;
        }
    }

    private PlaylistRow FolderRow(PlaylistFolder folder, int count, bool open)
    {
        var key = "folder:" + folder.Id;
        if (!_playlistItems.TryGetValue(key, out var row))
        {
            _playlistItems[key] = row = new PlaylistRow { Key = key };
            AcceptPlaylists(row);
            foreach (var nav in new[] { row.Item, row.Child })
            {
                nav.Tag = key;
                nav.SelectsOnInvoked = false;
                nav.ContextFlyout = MediaMenus.ForFolder(folder.Id);
            }
            row.Item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
        row.Folder = folder;
        row.Child.Content = folder.Name;
        row.Child.Icon = new FontIcon { Glyph = MediaMenus.FolderGlyph };
        row.Child.IsExpanded = open;
        // The name, and at the end which way it goes.
        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(new TextBlock { Text = folder.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        var chevron = new FontIcon { Glyph = open ? "" : "", FontSize = 10, Margin = new Thickness(0, 0, 12, 0) };
        Grid.SetColumn(chevron, 1);
        content.Children.Add(chevron);
        row.Item.Content = content;
        row.Item.Icon = new FontIcon { Glyph = open ? MediaMenus.OpenFolderGlyph : MediaMenus.FolderGlyph };
        var what = Pages.PageParts.Playlists(count);
        AutomationProperties.SetName(row.Item, $"{folder.Name}, {Strings.T("Folder")}, {what}, {Strings.T(open ? "Expanded" : "Collapsed")}");
        AutomationProperties.SetName(row.Child, $"{folder.Name}, {Strings.T("Folder")}, {what}");
        foreach (var nav in new[] { row.Item, row.Child }) ToolTipService.SetToolTip(nav, $"{folder.Name}\n{what}");
        return row;
    }

    private void AcceptPlaylists(PlaylistRow row)
    {
        foreach (var nav in new[] { row.Item, row.Child })
        {
            PlaylistDrag.Source(nav, () => (row.Playlist, row.Folder));
            // On a playlist in a folder: into that folder.
            PlaylistDrag.Accept(nav, () => (row.Folder?.Id ?? row.In, row.Playlist));
        }
    }

    private static void ToggleFolder(NavigationViewItem item)
    {
        // Under More Playlists it opens by itself.
        if (item.Tag is string tag && FolderIn(tag) is { } folder && item.MenuItems.Count == 0) PlaylistPlaces.SetOpen(folder, !PlaylistPlaces.IsOpen(folder));
    }

    /// <summary>More Playlists: the rows from <paramref name="shown"/> on. A folder among them holds its playlists itself, open
    /// or not, and so does one that the pane shows only the first ones of.</summary>
    private void FillGroup(int shown)
    {
        foreach (var row in _paneRows) row.Child.MenuItems.Clear();
        var held = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in _paneRows.Skip(shown))
        {
            if (row.In is { } folder && held.Contains(folder)) continue;
            var entry = row.In is { } cut ? _paneRows.First(r => r.Folder?.Id == cut) : row;
            if (entry.Folder is { } own)
            {
                held.Add(own.Id);
                foreach (var child in _folderRows.GetValueOrDefault(own.Id, [])) entry.Child.MenuItems.Add(child.Child);
            }
            PlaylistsGroup.MenuItems.Add(entry.Child);
        }
    }

    private IEnumerable<object> GroupItems => PlaylistsGroup.MenuItems.SelectMany(i => i is NavigationViewItem folder ? folder.MenuItems.Prepend(folder) : [i]);

    private bool IsInGroup(NavigationViewItem item) => GroupItems.Contains(item);
}
