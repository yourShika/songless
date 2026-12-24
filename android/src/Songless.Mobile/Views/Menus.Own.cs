using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Mobile.Pages;

namespace Songless.Mobile.Views;

public static partial class Menus
{
    /// <summary>What can be done with one of the listener's own songs. Whatever needs a service goes to its match, and isn't there
    /// without one. A heart and a download make no sense for a file.</summary>
    /// <param name="track">The song, or the match that plays for it.</param>
    private static List<MenuLine> ForOwn(Track track, Track own, Action? remove, string removeText)
    {
        var item = MediaItem.Of(own);
        var match = Model.Own.MatchOf(own);
        var song = Model.Own.Library.Song(own.Id);
        var lines = new List<MenuLine>
        {
            new(L.T("Play Next"), "text.line.first.and.arrowtriangle.forward", () => Model.PlayNext(item)),
            new(L.T("Add to Queue"), "text.line.last.and.arrowtriangle.forward", () => Model.AddToQueue(item)),
        };
        lines.AddRange(AddTo(item));
        lines.Add(MenuLine.Gap);
        if (match is not null && Model.Own.IsHere(own)) lines.Add(new(L.F("Play from %@", match.Provider.DisplayName()), "play", () => Model.PlayMatch(own)));
        if (match is not null && Model.Can(ProviderCapabilities.Radio, match.Provider)) lines.Add(new(L.T("Start Radio"), "dot.radiowaves.left.and.right", () => Model.StartRadio(match)));
        if (song is not null && OwnGroups.AlbumOf(song) is not null) lines.Add(new(L.T("Go to Album"), "square.stack", () => Model.GoToAlbum(own)));
        if (song is not null && OwnGroups.ArtistOf(song) is not null) lines.Add(new(L.T("Go to Artist"), "music.mic", () => Model.GoToArtist(own)));
        if (!Shell.Current.NowPlaying.IsShown && !Model.Player.TrimOf(track).IsEmpty) lines.Add(RemoveTrim(track));
        if (Model.Player.Current?.Id == track.Id) lines.Add(new(L.T("Stream Info"), "info.circle", () => Model.ShowSheet(SettingsSheet.ForStreamInfo())));
        if (!lines[^1].Equals(MenuLine.Gap)) lines.Add(MenuLine.Gap);
        lines.Add(new(L.T("Change Match…"), "arrow.triangle.swap", () => Model.ChangeMatch(own)));
        if (match is not null) lines.Add(new(L.T("Remove Match"), "xmark.circle", () => Model.Own.Links.Choose(own.Id, null)));
        AddHubLines(lines, item);
        if (match is not null)
        {
            var theirs = MediaItem.Of(match);
            if (WebLinks.For(theirs) is { } page)
            {
                lines.Add(MenuLine.Gap);
                lines.Add(new(L.T("Copy Link"), "link", () => { Platform.Current.Copy(page.AbsoluteUri); Model.Show(L.T("Link copied"), "link"); }));
                lines.Add(new(L.T("Share…"), "square.and.arrow.up", () => Platform.Current.Share(page.AbsoluteUri, own.DisplayTitle)));
            }
            lines.AddRange(LinkLines(theirs));
        }
        lines.Add(PictureLine(own));
        if (Blocking(item) is { } blocking) lines.Add(blocking);
        if (song is { Places.Count: > 0 } && !Model.Own.Library.IsHidden(own.Id))
        {
            lines.Add(MenuLine.Gap);
            lines.Add(new(L.T("Remove from Songless"), "minus.circle", () => Model.Own.Hide([own]), Destructive: true));
        }
        if (remove is not null)
        {
            lines.Add(MenuLine.Gap);
            lines.Add(new(L.T(removeText), "minus.circle", remove, Destructive: true));
        }
        return lines;
    }
}
