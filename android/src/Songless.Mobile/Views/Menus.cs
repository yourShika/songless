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

    public static void Show(Control from, MediaItem item, Action? remove = null, string removeText = "Remove from This Playlist", bool dark = false, MenuLine? second = null, params MenuLine?[] more)
    {
        var lines = For(item, remove, removeText);
        if (second is not null) lines = [lines[0], second, .. lines.Skip(1)];
        // Before what takes the song out.
        if (more.OfType<MenuLine>().ToList() is { Count: > 0 } extra) lines = remove is null ? [.. lines, MenuLine.Gap, .. extra] : [.. lines.SkipLast(2), MenuLine.Gap, .. extra, .. lines.TakeLast(2)];
        Show(from, lines, Header(item, dark), dark);
    }

    public static Control Header(MediaItem item, bool dark = false) =>
        Ui.Row(11, new ArtworkView(item.Artwork) { CornerRadius = 7, IsCircle = item is MediaItem.ArtistItem, Width = 44, Height = 44, Placeholder = Parts.Placeholder(item) },
            Ui.Column(1, Ui.Text(item.DisplayTitle, Style.Headline, dark ? Avalonia.Media.Brushes.White : null),
                string.IsNullOrEmpty(item.Subtitle) ? null : Ui.Text(item.Subtitle, Style.Subheadline, dark ? Look.White(0.6) : Look.Secondary)).Grow()).Pad(18, 8, 18, 4);

    public static void Show(Control from, IReadOnlyList<MenuLine> lines, Control? header = null, bool dark = false) =>
        Shell.Current.Present(new GlassMenu(from, lines, header, dark));

    /// <summary>A menu whose lines are still being found: it opens at once when that takes a while, and they come in.</summary>
    public static async Task ShowAsync(Control from, Task<IReadOnlyList<MenuLine>> lines, Control? header = null, bool dark = false)
    {
        if (await Task.WhenAny(lines, Task.Delay(GlassMenu.Patience)) == lines)
        {
            Show(from, await lines, header, dark);
            return;
        }
        var menu = new GlassMenu(from, [new MenuLine(L.T("Loading"), IsHeader: true)], header, dark);
        Shell.Current.Present(menu);
        menu.Follow(lines, [], header);
    }

    public static IReadOnlyList<MenuLine> For(MediaItem item, Action? remove = null, string removeText = "Remove from This Playlist")
    {
        var lines = new List<MenuLine>();
        if (item is MediaItem.TrackItem { Track: var its } && Model.OwnOf(its) is { } own) return ForOwn(its, own, remove, removeText);
        if (item is MediaItem.TrackItem { Track: var track })
        {
            lines.Add(new(L.T("Play Next"), "text.line.first.and.arrowtriangle.forward", () => Model.PlayNext(item)));
            lines.Add(new(L.T("Add to Queue"), "text.line.last.and.arrowtriangle.forward", () => Model.AddToQueue(item)));
            lines.AddRange(AddTo(item));
            if (Model.CanLike(track))
            {
                var liked = Model.IsLiked(track);
                lines.Add(new(L.T(liked ? "Unlike" : "Like"), liked ? "heart.slash" : "heart", () => Model.ToggleLike(track)));
            }
            lines.AddRange(DownloadLines(track));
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
            if (item is not MediaItem.ArtistItem) lines.AddRange([.. AddTo(item), .. ListLines(item)]);
            if (item.Provider == ProviderId.Local) return lines;
            lines.Add(Download(item));
            if (Model.Provider(item.Provider) is { IsSignedIn: true } provider && provider.Capabilities.HasFlag(ProviderCapabilities.Library))
            {
                lines.Add(MenuLine.Gap);
                var artist = item is MediaItem.ArtistItem;
                if (Model.IsSaved(item) == true) lines.Add(new(L.T(artist ? "Unfollow" : "Remove from Library"), "minus.circle", () => Model.SetSaved(item, false), Destructive: true));
                else lines.Add(new(L.T(artist ? "Follow" : "Add to Library"), "plus", () => Model.SetSaved(item, true)));
            }
        }
        AddHubLines(lines, item);
        if (WebLinks.For(item) is { } page)
        {
            lines.Add(MenuLine.Gap);
            lines.Add(new(L.T("Copy Link"), "link", () => { Platform.Current.Copy(page.AbsoluteUri); Model.Show(L.T("Link copied"), "link"); }));
            lines.Add(new(L.T("Share…"), "square.and.arrow.up", () => Platform.Current.Share(page.AbsoluteUri, item.DisplayTitle)));
        }
        lines.AddRange(LinkLines(item));
        if (item is MediaItem.TrackItem { Track: var pictured }) lines.Add(PictureLine(pictured));
        if (Blocking(item) is { } blocking) lines.Add(blocking);
        if (remove is not null)
        {
            lines.Add(MenuLine.Gap);
            lines.Add(new(L.T(removeText), "minus.circle", remove, Destructive: true));
        }
        return lines;
    }
}
