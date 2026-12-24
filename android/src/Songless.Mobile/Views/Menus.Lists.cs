using Avalonia.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Mobile.Pages;

namespace Songless.Mobile.Views;

/// <summary>The menus around playlists: a Songless playlist's own, adding to one, and a playlist's place in Library
/// (MixViews.swift's MixMenu and AddToMixMenu, PlaceMenus.swift).</summary>
public static partial class Menus
{
    // MARK: A Songless playlist

    public static void Show(Control from, Mix mix, Action? deleted = null)
    {
        var header = Ui.Row(11, MixPage.Cover(mix, 7).Frame(44, 44), Ui.Column(1, Ui.Text(mix.Title, Style.Headline), Ui.Text(MixPage.SummaryOf(mix), Style.Subheadline, Look.Secondary)).Grow()).Pad(18, 8, 18, 4);
        Show(from, For(mix, deleted), header);
    }

    /// <param name="deleted">Runs before the playlist goes (its page closes).</param>
    public static IReadOnlyList<MenuLine> For(Mix mix, Action? deleted = null)
    {
        var any = mix.Tracks.Count > 0;
        var lines = new List<MenuLine>
        {
            new(L.T("Play"), "play", () => Model.Play(mix)),
            new(L.T("Shuffle"), "shuffle", () => Model.Play(mix, shuffled: true)),
            MenuLine.Gap,
        };
        if (Model.TakesSongs(mix.Id)) lines.Add(new(L.T("Add Songs…"), "plus", () => Model.ShowSheet(new AddSongsSheet(mix.Id))));
        if (any) lines.Add(new(L.T("Select Songs…"), "checkmark.circle", () => Model.ShowSheet(new SelectSongsSheet(mix))));
        lines.Add(new(L.T("Edit Details…"), "pencil", () => Model.ShowSheet(new MixDetailsSheet(mix))));
        lines.Add(mix.Pinned is null ? new(L.T("Pin to Top"), "pin", () => Model.Mixes.SetPinned(mix.Id, true)) : new(L.T("Unpin"), "pin.slash", () => Model.Mixes.SetPinned(mix.Id, false)));
        lines.AddRange(PlaceLines(ListedPlaylist.Of(mix)));
        lines.AddRange(Downloads(mix));
        lines.AddRange(ToolLines(mix));
        lines.AddRange(SendLines(mix));
        if (Model.Mixes.Versions(mix.Id) is { Count: > 0 } versions)
            lines.Add(new(L.T("Restore Earlier Version"), "clock.arrow.circlepath", More: () => Task.FromResult<IReadOnlyList<MenuLine>>([.. versions.Select(v =>
                new MenuLine(v.At.LocalDateTime.ToString("m", L.Culture) + ", " + v.At.LocalDateTime.ToString("t", L.Culture) + "\n" + MixPage.SummaryOf(v.Mix), null, () =>
                {
                    Model.Mixes.RestoreVersion(v);
                    Model.Show(L.F("Restored an earlier version of “%@”", v.Mix.Title), "clock.arrow.circlepath");
                }))])));
        lines.Add(MenuLine.Gap);
        lines.Add(new(L.T("Delete Playlist"), "trash", () => { deleted?.Invoke(); Model.Delete(mix); }, Destructive: true));
        return lines;
    }

    /// <summary>What a Songless playlist can do for itself: rules, a link, Sort for Flow, Clean Up.</summary>
    private static IEnumerable<MenuLine> ToolLines(Mix mix)
    {
        if (mix.Tracks.Count > 1) yield return new(L.T("Sort for Flow…"), "waveform.path", () => Model.ShowSheet(new FlowOrderSheet(mix.Title, mix.Tracks, Model.TakesSongs(mix.Id) ? mix.Id : null)));
        if (mix.Tracks.Count > 1 && Model.TakesSongs(mix.Id)) yield return new(L.T("Clean Up…"), "wand.and.sparkles", () => Model.ShowSheet(new TidySheet(mix)));
        if (Model.Links.Get(mix.Id) is { } link)
        {
            yield return new(L.T("Check for New Songs"), "arrow.clockwise", () => Model.CheckLink(mix));
            if (link.Gone is { Count: > 0 }) yield return new(L.T("Songs No Longer There…"), "questionmark.circle", () => Model.ShowSheet(new GoneSheet(mix.Id)));
            yield return new(L.T("Keep Linked…"), "link", () => Model.ShowSheet(new LinkOptionsSheet(mix.Id)));
        }
        if (Model.Smart.Get(mix.Id) is { } rules)
        {
            if (rules.IsUnderstood) yield return new(L.T("Edit Rules…"), "sparkles", () => Model.ShowSheet(new SmartEditor(mix.Id)));
            yield return new(L.T("Turn into a Normal Playlist"), "music.note.list", () => Model.MakeNormal(mix));
        }
    }

    /// <summary>To another service, into a file, to someone. Songless's own playlists have no page on the web: they share as
    /// a list of their songs with links.</summary>
    private static IEnumerable<MenuLine> SendLines(Mix mix)
    {
        if (mix.Tracks.Count == 0) yield break;
        yield return new(L.T("Copy to Another Service…"), "arrow.triangle.2.circlepath", () => Model.Convert(ConvertSource.Of(mix)));
        yield return new(L.T("Export Playlist File…"), "square.and.arrow.up.on.square", () => Model.Export(ConvertSource.Of(mix)));
        yield return new(L.T("Share…"), "square.and.arrow.up", () => Platform.Current.Share(MixSharing.ShareText(mix, Model.Own.MatchOf), mix.Title));
    }

    // MARK: A place in Library

    /// <summary>Move to Folder, and for a service's playlist or album Pin to Top (a Songless playlist has its own).</summary>
    private static IEnumerable<MenuLine> PlaceLines(ListedPlaylist playlist)
    {
        if (playlist.Mix is null)
            yield return Model.IsPinned(playlist) ? new(L.T("Unpin"), "pin.slash", () => Model.SetPinned(playlist, false)) : new(L.T("Pin to Top"), "pin", () => Model.SetPinned(playlist, true));
        if (playlist.Ref.ServiceAlbum is not null) yield break;
        yield return new(L.T("Move to Folder"), "folder", More: () =>
        {
            var own = Model.Folders.FolderOf(playlist.Ref);
            var lines = new List<MenuLine> { new(L.T("New Folder…"), "folder.badge.plus", () => NewFolder(playlist)) };
            lines.AddRange(Model.Folders.All.Select(f => new MenuLine(f.Name, null, () => Model.MoveToFolder(playlist, f.Id), Checked: f.Id == own)));
            if (own is not null) lines.AddRange([MenuLine.Gap, new(L.T("Take Out of Folder"), "folder.badge.minus", () => Model.MoveToFolder(playlist, null))]);
            return Task.FromResult<IReadOnlyList<MenuLine>>(lines);
        });
    }

    public static void NewFolder(ListedPlaylist? playlist) =>
        Ask.ForText(L.T("New Folder"), L.T("Folder Name"), "", L.T("Create"), name => Model.CreateFolder(name, playlist));

    /// <summary>What the menu of a service's playlist or album offers for Library and Songless playlists.</summary>
    private static IEnumerable<MenuLine> ListLines(MediaItem item)
    {
        if (item is MediaItem.AlbumItem or MediaItem.PlaylistItem) yield return new(L.T("Copy to Another Service…"), "arrow.triangle.2.circlepath", () => Model.Convert(ConvertSource.Of(item)));
        if (item is MediaItem.AlbumItem or MediaItem.PlaylistItem) yield return new(L.T("Export Playlist File…"), "square.and.arrow.up.on.square", () => Model.Export(ConvertSource.Of(item)));
        if (ListedPlaylist.Of(item) is not { } listed) yield break;
        foreach (var line in PlaceLines(listed)) yield return line;
        if (item is not MediaItem.PlaylistItem { Playlist: var playlist }) yield break;
        yield return new(L.T("Keep Linked…"), "link", () => Model.ShowSheet(new LinkSheet(playlist)));
        yield return new(L.T("Sort for Flow…"), "waveform.path", () => Model.SortForFlow(playlist));
    }

    /// <summary>Its pages on every service. A playlist without one (Liked Songs) has none to share.</summary>
    private static IEnumerable<MenuLine> LinkLines(MediaItem item)
    {
        if (item is MediaItem.TrackItem or MediaItem.AlbumItem || (item is MediaItem.PlaylistItem && WebLinks.For(item) is not null))
            yield return new(L.T("Links for All Services…"), "link.badge.plus", () => Model.ShowLinks(item));
    }

    // MARK: Add to Playlist

    /// <summary>The playlist songs were added to last, one tap away; then all of them, and for an album or playlist Select
    /// Songs…. A stand-in stands for the song that was chosen: that one goes into the playlist.</summary>
    private static IEnumerable<MenuLine> AddTo(MediaItem item)
    {
        if (LastPlaylist(item) is var (title, add)) yield return new(L.F("Add to “%@”", title), "text.badge.plus", add);
        yield return new(L.T("Add to Playlist"), "text.badge.plus", More: () => PlaylistLines(
            name => Model.CreateMix(name, item), mix => Model.Add(item, mix.Id), playlist => Model.Add(item, playlist), item is MediaItem.ArtistItem ? null : item.Provider,
            item is MediaItem.TrackItem ? "" : item.Title));
        if (item is MediaItem.AlbumItem or MediaItem.PlaylistItem) yield return new(L.T("Select Songs…"), "checkmark.circle", () => Model.ShowSheet(new SelectSongsSheet(item)));
    }

    /// <summary>New Playlist…, the listener's own playlists, and those on the one service all the songs are from: a
    /// service's playlist holds only that service's songs.</summary>
    public static async Task<IReadOnlyList<MenuLine>> PlaylistLines(Action<string> create, Action<Mix> add, Action<Playlist> addThere, ProviderId? service, string name = "")
    {
        var lines = new List<MenuLine> { new(L.T("New Playlist…"), "plus", () => Ask.ForText(L.T("New Playlist"), L.T("Playlist Name"), name, L.T("Create"), create)) };
        if (Model.MixesToAddTo is { Count: > 0 } mixes)
        {
            lines.Add(new(L.T("Songless Playlists"), IsHeader: true));
            lines.AddRange(mixes.Select(mix => new MenuLine(mix.Title, "music.note.list", () => add(mix))));
        }
        if (service is { } id)
        {
            // The menu doesn't wait long for a service; what came is there the next time.
            var asked = Model.EditablePlaylistsAsync();
            await Task.WhenAny(asked, Task.Delay(1500));
            var theirs = Model.KnownPlaylists(id).Where(p => p.IsEditable && !p.IsLikedSongs).ToList();
            if (theirs.Count > 0) lines.Add(new(L.F("Your %@ Playlists", id.DisplayName()), IsHeader: true));
            lines.AddRange(theirs.Select(p => new MenuLine(p.Title, Look.MarkSymbol(id), () => addThere(p))));
        }
        return lines;
    }

    /// <summary>The playlist last added to, if it is still there and takes this item. Not on its own page, nor for itself:
    /// it would only double its songs.</summary>
    private static (string Title, Action Add)? LastPlaylist(MediaItem item)
    {
        if (Model.LastPlaylist is not { } last) return null;
        if (last.StartsWith("mix:", StringComparison.Ordinal))
        {
            if (!Guid.TryParse(last.AsSpan(4), out var id) || Model.Mixes.Get(id) is not { } mix || !Model.TakesSongs(id)) return null;
            if (Shell.Current.Stack.Top is MixPage page && page.Id == id) return null;
            return (mix.Title, () => Model.Add(item, id));
        }
        if (item is MediaItem.ArtistItem || Model.KnownPlaylists(item.Provider).FirstOrDefault(p => "service:" + p.Id == last) is not { IsEditable: true } playlist) return null;
        if (item is MediaItem.PlaylistItem { Playlist: var self } && self.Id == playlist.Id) return null;
        if (Shell.Current.Stack.Top is PlaylistPage open && open.Id == playlist.Id) return null;
        return (playlist.Title, () => Model.Add(item, playlist));
    }
}
