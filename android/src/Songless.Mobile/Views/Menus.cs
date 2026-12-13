using Avalonia;
using Avalonia.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Views;

/// <summary>What can be done with a song, an album, an artist or a playlist (Components.swift's TrackMenu and ItemMenu).</summary>
public static partial class Menus
{
    private static AppModel Model => AppModel.Current;

    public static void Show(Control from, MediaItem item, Action? remove = null, string removeText = "Remove from This Playlist", bool dark = false)
    {
        var header = Ui.Row(11, new ArtworkView(item.Artwork) { CornerRadius = 7, IsCircle = item is MediaItem.ArtistItem, Width = 44, Height = 44, Placeholder = Parts.Placeholder(item) },
            Ui.Column(1, Ui.Text(item.DisplayTitle, Style.Headline, dark ? Avalonia.Media.Brushes.White : null),
                string.IsNullOrEmpty(item.Subtitle) ? null : Ui.Text(item.Subtitle, Style.Subheadline, dark ? Look.White(0.6) : Look.Secondary)).Grow()).Pad(18, 8, 18, 4);
        Show(from, For(item, remove, removeText), header, dark);
    }

    public static void Show(Control from, IReadOnlyList<MenuLine> lines, Control? header = null, bool dark = false) =>
        Shell.Current.Present(new GlassMenu(from, lines, header, dark));

    public static IReadOnlyList<MenuLine> For(MediaItem item, Action? remove = null, string removeText = "Remove from This Playlist")
    {
        var lines = new List<MenuLine>();
        if (item is MediaItem.TrackItem { Track: var track })
        {
            lines.Add(new(L.T("Play Next"), "text.line.first.and.arrowtriangle.forward", () => Model.PlayNext(item)));
            lines.Add(new(L.T("Add to Queue"), "text.line.last.and.arrowtriangle.forward", () => Model.AddToQueue(item)));
            lines.Add(AddTo(item));
            if (Model.CanLike(track))
            {
                var liked = Model.IsLiked(track);
                lines.Add(new(L.T(liked ? "Unlike" : "Like"), liked ? "heart.slash" : "heart", () => Model.ToggleLike(track)));
            }
            lines.Add(MenuLine.Gap);
            if (Model.Can(ProviderCapabilities.Radio, track.Provider)) lines.Add(new(L.T("Start Radio"), "dot.radiowaves.left.and.right", () => Model.StartRadio(track)));
            lines.Add(new(L.T("Go to Album"), "square.stack", () => Model.GoToAlbum(track)));
            lines.Add(new(L.T("Go to Artist"), "music.mic", () => Model.GoToArtist(track)));
            lines.AddRange(SongLines(track));
        }
        else
        {
            lines.Add(new(L.T("Play"), "play", () => Model.Play(item)));
            if (item is not MediaItem.ArtistItem) lines.Add(new(L.T("Shuffle"), "shuffle", () => Model.Play(item, shuffled: true)));
            lines.Add(MenuLine.Gap);
            lines.Add(new(L.T("Play Next"), "text.line.first.and.arrowtriangle.forward", () => Model.PlayNext(item)));
            lines.Add(new(L.T("Add to Queue"), "text.line.last.and.arrowtriangle.forward", () => Model.AddToQueue(item)));
            if (item is not MediaItem.ArtistItem) lines.Add(AddTo(item));
            if (Model.Provider(item.Provider) is { IsSignedIn: true } provider && provider.Capabilities.HasFlag(ProviderCapabilities.Library))
            {
                lines.Add(MenuLine.Gap);
                var artist = item is MediaItem.ArtistItem;
                if (Model.IsSaved(item) == true) lines.Add(new(L.T(artist ? "Unfollow" : "Remove from Library"), "minus.circle", () => Model.SetSaved(item, false), Destructive: true));
                else lines.Add(new(L.T(artist ? "Follow" : "Add to Library"), "plus", () => Model.SetSaved(item, true)));
            }
        }
        if (WebLinks.For(item) is { } page)
        {
            lines.Add(MenuLine.Gap);
            lines.Add(new(L.T("Copy Link"), "link", () => { Platform.Current.Copy(page.AbsoluteUri); Model.Show(L.T("Link copied"), "link"); }));
            lines.Add(new(L.T("Share…"), "square.and.arrow.up", () => Platform.Current.Share(page.AbsoluteUri, item.DisplayTitle)));
        }
        if (item is MediaItem.TrackItem { Track: var pictured }) lines.Add(PictureLine(pictured));
        if (Blocking(item) is { } blocking) lines.Add(blocking);
        if (remove is not null)
        {
            lines.Add(MenuLine.Gap);
            lines.Add(new(L.T(removeText), "minus.circle", remove, Destructive: true));
        }
        return lines;
    }

    /// <summary>The listener's own playlists, then those on the services.</summary>
    private static MenuLine AddTo(MediaItem item) => new(L.T("Add to Playlist"), "text.badge.plus", More: async () =>
    {
        var lines = new List<MenuLine>
        {
            new(L.T("New Playlist…"), "plus", () => Ask.ForText(L.T("New Playlist"), L.T("Playlist Name"), item is MediaItem.TrackItem ? "" : item.Title, L.T("Create"), async name =>
            {
                try { Model.CreateMix(name, (await Model.TracksAsync(item)).Tracks); } catch (Exception e) { Model.Report(e); }
            })),
        };
        if (Model.Mixes.All.Count > 0) lines.Add(MenuLine.Gap);
        lines.AddRange(Model.Mixes.Sorted.Take(12).Select(mix => new MenuLine(mix.Title, "music.note.list", () => Model.AddToMix(item, mix))));
        var theirs = await Model.EditablePlaylistsAsync();
        if (theirs.Count > 0) lines.Add(MenuLine.Gap);
        lines.AddRange(theirs.Take(25).Select(p => new MenuLine(p.Title, Look.MarkSymbol(p.Provider), () => Model.AddToPlaylist(item, p))));
        return lines;
    });
}
