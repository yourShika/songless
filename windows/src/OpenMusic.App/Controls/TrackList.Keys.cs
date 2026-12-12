using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace OpenMusic.App.Controls;

/// <summary>The keys of a song list beyond Enter and Delete: Ctrl+Enter plays the selected songs next, Alt+Enter adds them
/// to the queue, Ctrl+Shift+P to a playlist. Nothing selected: the row with the focus.</summary>
public sealed partial class TrackList
{
    private bool HandleListKey(VirtualKey key)
    {
        static bool Down(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down);
        return HandleListKey(key, Down(VirtualKey.Control), Down(VirtualKey.Shift), Down(VirtualKey.Menu));
    }

    internal bool HandleListKey(VirtualKey key, bool ctrl, bool shift, bool alt)
    {
        var next = key == VirtualKey.Enter && ctrl && !shift && !alt;
        var queue = key == VirtualKey.Enter && alt && !ctrl && !shift;
        var playlist = key == VirtualKey.P && ctrl && shift && !alt;
        if (!next && !queue && !playlist) return false;
        var selected = Selected;
        var rows = selected.Count > 0 ? _shown.Where(selected.Contains).ToList()
            : FocusedRow is { } focused ? [focused] : [];
        if (rows.Count == 0) return false;
        var tracks = rows.Select(r => r.Track).ToList();
        var what = tracks.Count == 1 ? tracks[0].DisplayTitle : Strings.F("{0} songs", tracks.Count);
        if (next) MediaMenus.PlayNext(tracks, what);
        else if (queue) MediaMenus.AddToQueue(tracks, what);
        else _ = MediaMenus.AddToPlaylistAsync(tracks);
        return true;
    }

    private TrackRow? FocusedRow => FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused
        ? ListHelpers.Ancestor<ListViewItem>(focused)?.Content as TrackRow : null;
}
