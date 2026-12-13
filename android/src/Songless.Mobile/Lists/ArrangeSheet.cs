using Avalonia.Controls;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Lists;

/// <summary>The order of the pinned playlists and of the folders, by dragging.</summary>
public sealed class ArrangeSheet : FormSheet
{
    private const double RowHeight = 60;

    protected override string Title => L.T("Arrange");

    protected override void Fill(Stack into)
    {
        var shelf = Model.Shelf();
        if (shelf.Pinned.Count > 1)
            Forms.Section(into, L.T("Pins"), null, new DragList(shelf.Pinned.Count, RowHeight, i => ListedRow.Content(shelf.Pinned[i], 42).Pad(16, 0, 0, 0), (from, to) =>
            {
                Model.MovePin(shelf.Pinned[from].Ref, shelf.Pinned[to].Ref);
                Write();
            }));
        if (shelf.Folders.Count > 1)
            Forms.Section(into, L.T("Folders"), null, new DragList(shelf.Folders.Count, RowHeight, i => Ui.Row(12, Ui.Icon("folder", 22, Design.Look.Accent), Ui.Text(shelf.Folders[i].Folder.Name).Grow()).Pad(16, 0, 0, 0), (from, to) =>
            {
                Model.Folders.Move(shelf.Folders[from].Folder.Id, to);
                Write();
            }));
        if (shelf.Pinned.Count < 2 && shelf.Folders.Count < 2) into.Children.Add(Ui.Text(L.T("No Folders or Pins"), Style.Body, Design.Look.Secondary).Centered().Pad(0, 120, 0, 0));
    }
}

/// <summary>A playlist as Library lists it.</summary>
public static class ListedRow
{
    /// <summary>Cover, title and what it is: how many songs, or whose.</summary>
    public static Control Content(ListedPlaylist playlist, double side = 52, Control? trailing = null)
    {
        if (playlist.Mix is not { } mix)
            return Ui.Row(12, new ArtworkView(playlist.Item!.Artwork) { CornerRadius = 8, Width = side, Height = side, Placeholder = "music.note.list" },
                Ui.Column(3, Ui.Text(playlist.Title), Parts.ServiceTag(playlist.Item.Provider).Leading()).Grow(), trailing);
        var (symbol, name) = AppModel.Current.Smart.IsSmart(mix.Id) ? ("sparkles", "Smart Playlist") : AppModel.Current.Links.IsLinked(mix.Id) ? ("link", "Linked") : ("", "");
        return Ui.Row(12, Pages.MixPage.Cover(mix, 8).Frame(side, side), Ui.Column(2, Ui.Text(mix.Title),
            Ui.Row(5, Ui.Text(Pages.MixPage.SummaryOf(mix), Style.Subheadline, Design.Look.Secondary), symbol.Length == 0 ? null : Ui.Icon(symbol, 13, Design.Look.Secondary).Named(L.T(name)))).Grow(), trailing);
    }
}
