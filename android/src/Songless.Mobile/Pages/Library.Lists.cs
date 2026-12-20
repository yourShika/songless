using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>"Songless Playlists" in Library: a New Playlist row, then the listener's playlists: pinned ones, the folders,
/// the rest (MixSection, PlaceMenus.swift).</summary>
public sealed partial class LibraryPage
{
    private readonly Stack _own = new();

    /// <summary>Written by itself when a folder opens or a pin moves: the rest of the page stays.</summary>
    private void Own()
    {
        (_own.Parent as Panel)?.Children.Remove(_own);
        Body.Children.Add(_own);
        WriteOwn();
    }

    private void FollowLists()
    {
        this.While(() => { Model.Folders.Changed += WriteOwn; Model.FoldersOpened += WriteOwn; Model.Smart.Changed += WriteOwn; Model.Links.Changed += WriteOwn; }, () =>
        {
            Model.Folders.Changed -= WriteOwn;
            Model.FoldersOpened -= WriteOwn;
            Model.Smart.Changed -= WriteOwn;
            Model.Links.Changed -= WriteOwn;
        });
    }

    private void WriteOwn()
    {
        _own.Children.Clear();
        _own.Children.Add(Parts.SectionHeader(L.T("Songless Playlists"), trailing: Ui.Row(0, [.. HeaderButtons()])).Pad(0, 26, 0, 6));
        _own.Children.Add(new RowPress
        {
            OnTap = () => Ask.ForText(L.T("New Playlist"), L.T("Playlist Name"), "", L.T("Create"), name => Model.NewMix(name, [])),
            Child = Ui.Row(14, Tile("plus"), Ui.Text(L.T("New Playlist"), Style.Title3)).PadX(Ui.Gutter).Frame(height: 64),
        }.Named(L.T("New Playlist")));
        var shelf = Model.Shelf();
        foreach (var playlist in shelf.Pinned) _own.Children.Add(Row(playlist, pinned: true));
        foreach (var (folder, playlists) in shelf.Folders)
        {
            var open = Model.IsFolderOpen(folder.Id);
            _own.Children.Add(new RowPress
            {
                OnTap = () => { Haptics.Selection(); Model.SetFolderOpen(folder.Id, !open); }, OnHold = from => FolderMenu(from, folder),
                Child = Ui.Row(12, Tile("folder.fill"), Ui.Column(2, Ui.Text(folder.Name), Ui.Text(L.F("%lld playlists", playlists.Count), Style.Subheadline, Look.Secondary)).Grow(),
                    Ui.Icon(open ? "chevron.down" : "chevron.right", 14, Look.Accent)).PadX(Ui.Gutter).Frame(height: 64),
            }.Named(folder.Name));
            if (open)
                foreach (var playlist in playlists) _own.Children.Add(Row(playlist, inset: 22));
        }
        foreach (var playlist in shelf.Rest) _own.Children.Add(Row(playlist));
        if (Model.Mixes.RecentlyDeleted.Count > 0)
            _own.Children.Add(new RowPress
            {
                OnTap = () => Model.Open(new RecentlyDeletedPage()),
                Child = Ui.Row(12, Tile("trash", Look.Secondary), Ui.Text(L.T("Recently Deleted"), Style.Body, Look.Secondary).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(Ui.Gutter).Frame(height: 64),
            }.Named(L.T("Recently Deleted")));
    }

    private static Control Tile(string symbol, IBrush? color = null) =>
        new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(8), Background = Look.Fill, Child = Ui.Icon(symbol, 22, color ?? Look.Accent).Center() };

    private static Control Row(ListedPlaylist playlist, bool pinned = false, double inset = 0) => new RowPress
    {
        OnTap = () => Model.Open(playlist),
        OnHold = from =>
        {
            if (playlist.Mix is { } mix) Menus.Show(from, mix);
            else Menus.Show(from, playlist.Item!);
        },
        Child = ListedRow.Content(playlist, 52, Ui.Row(10, pinned ? Ui.Icon("pin.fill", 13, Look.Secondary).Named(L.T("Pinned")) : null, Ui.Icon("chevron.right", 14, Look.Tertiary)))
            .Pad(Ui.Gutter + inset, 0, Ui.Gutter, 0).Frame(height: 64),
    }.Named(playlist.Title);

    /// <summary>New smart playlists and folders, and their order.</summary>
    private static IEnumerable<Control> HeaderButtons()
    {
        yield return Parts.TextButton(L.T("Import…"), Model.Import).Named(L.T("Import Playlist"));
        yield return Glassless("folder.badge.plus", L.T("New Playlists and Folders"), from =>
        {
            var lines = new List<MenuLine>
            {
                new(L.T("New Smart Playlist…"), "sparkles", () => Model.ShowSheet(new SmartEditor(null))),
                new(L.T("New Folder…"), "folder.badge.plus", () => Menus.NewFolder(null)),
            };
            if (CanArrange) lines.Add(new(L.T("Arrange Pins and Folders…"), "arrow.up.arrow.down", () => Model.ShowSheet(new ArrangeSheet())));
            Menus.Show(from, lines);
        });
    }

    private static bool CanArrange => Model.Folders.All.Count > 1 || Model.Pins.Count > 1;

    private static Control Glassless(string symbol, string name, Action<Control> tapped)
    {
        Press? press = null;
        press = new Press { Shrink = 0.86, Width = 44, Height = 34, Child = Ui.Icon(symbol, 21, Look.Accent).Center(), OnTap = () => tapped(press!) }.Reach(2, 7);
        return press.Named(name);
    }

    private static void FolderMenu(Control from, PlaylistFolder folder)
    {
        var lines = new List<MenuLine>
        {
            new(L.T("Rename Folder"), "pencil", () => Ask.ForText(L.T("Rename Folder"), L.T("Folder Name"), folder.Name, L.T("Save"), name => Model.Folders.Rename(folder.Id, name))),
        };
        if (Model.Folders.All.Count > 1) lines.Add(new(L.T("Arrange Pins and Folders…"), "arrow.up.arrow.down", () => Model.ShowSheet(new ArrangeSheet())));
        lines.Add(MenuLine.Gap);
        lines.Add(new(L.T("Delete Folder"), "trash", () => Model.DeleteFolder(folder.Id), Destructive: true));
        Menus.Show(from, lines);
    }
}
