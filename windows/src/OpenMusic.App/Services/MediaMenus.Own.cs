using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Pages;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>The menu of the listener's own songs: what needs a service (radio, links, a page) goes by the match, and what only a
/// service's song has (Download, the heart, Other Versions) isn't in it.</summary>
public static partial class MediaMenus
{
    private const string MatchGlyph = "\uE8AB", MatchOffGlyph = "\uE894", RemoveOwnGlyph = "\uE738";

    /// <param name="track">The song itself, not what plays for it.</param>
    private static void FillOwn(MenuFlyout menu, Track track, Action play, Action? removed, Guid? inMix)
    {
        var own = S.Own;
        var match = own.MatchOf(track);
        var isKnown = own.Library.Song(track.Id) is { } song && !own.Library.IsHidden(song.Id);
        menu.Items.Add(Item(T("Play"), PlayGlyph, "MenuPlay", play));
        menu.Items.Add(PlayNextItem([track], track.DisplayTitle));
        menu.Items.Add(AddToQueueItem([track], track.DisplayTitle));
        AddRemoteQueueItems(menu, [track]);
        if (match is not null && own.IsHere(track) && S.Has(match.Provider))
            menu.Items.Add(Item(Strings.F("Play from {0}", match.Provider.DisplayName()), "\uE774", "MenuPlayMatch", () => S.Player.Play(match)));
        if (match is not null && S.Has(match.Provider) && P(match.Provider).Capabilities.HasFlag(ProviderCapabilities.Radio))
            menu.Items.Add(Item(T("Start Radio"), RadioGlyph, "MenuStartRadio", () => _ = StartTrackRadioAsync(match)));
        menu.Items.Add(new MenuFlyoutSeparator());
        var pages = menu.Items.Count;
        if (isKnown ? track.Album is not null : match is not null) menu.Items.Add(Item(T("Go to Album"), AlbumGlyph, "MenuGoToAlbum", () => _ = GoToAlbumAsync(track)));
        if (isKnown ? track.Artists.Count > 0 : match is not null) menu.Items.Add(Item(T("Go to Artist"), ArtistGlyph, "MenuGoToArtist", () => _ = GoToArtistAsync(track)));
        if (menu.Items.Count > pages) menu.Items.Add(new MenuFlyoutSeparator());
        AddPlaylistItems(menu, [track], null, here: ListKey(inMix, null));
        if (inMix is { } mixId) menu.Items.Add(RemoveFromPlaylistItem(() => RemoveFromMix([track], mixId, removed)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(TransitionMenu(track));
        AddAdjustItems(menu, track);
        AddLyricsItem(menu, track);
        if (StreamInfoItem(track) is { } info) menu.Items.Add(info);
        if (match is not null) AddLinkItems(menu, MediaItem.Of(match));
        menu.Items.Add(ShareAsPictureItem(track));
        menu.Items.Add(BlockItem(track));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(T("Change Match…"), MatchGlyph, "MenuChangeMatch", () => _ = OwnMatchDialog.ShowAsync(track)));
        if (match is not null) menu.Items.Add(Item(T("Remove Match"), MatchOffGlyph, "MenuRemoveMatch", () => own.Choose(track.Id, null)));
        if (isKnown && own.Library.Song(track.Id) is { Places.Count: > 0 }) menu.Items.Add(RemoveOwnItem([track]));
    }

    private static MenuFlyoutItem RemoveOwnItem(IReadOnlyList<Track> tracks) => Item(T("Remove from Songless"), RemoveOwnGlyph, "MenuRemoveOwn", () => S.Own.Remove(tracks));

    /// <summary>A button's menu with the playlists songs can go into, made as it opens.</summary>
    internal static void FillPlaylists(MenuFlyout menu, IReadOnlyList<Track> tracks)
    {
        menu.Items.Clear();
        var sub = AddToPlaylistMenu(tracks, null, null, null, out var last);
        if (last is not null) menu.Items.Add(last);
        var items = sub.Items.ToList();
        sub.Items.Clear();
        foreach (var item in items) menu.Items.Add(item);
    }

    /// <summary>The menu of an album or artist in Your Files.</summary>
    /// <param name="open">Opens its page; null: it is open.</param>
    internal static MenuFlyout ForOwn(string title, PlaybackContext context, IReadOnlyList<OwnSong> songs, Action? open)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var tracks = songs.Select(s => s.Track).ToList();
            var isAlbum = context.Kind == PlaybackContextKind.Album;
            menu.Items.Add(Item(T("Play"), PlayGlyph, "MenuPlay", () => S.Player.Play(tracks, shuffled: false, context: context)));
            menu.Items.Add(Item(T("Shuffle"), ShuffleGlyph, "MenuShuffle", () => S.Player.Play(tracks, shuffled: true, context: context)));
            menu.Items.Add(PlayNextItem(tracks, title, context));
            menu.Items.Add(AddToQueueItem(tracks, title, context));
            AddRemoteQueueItems(menu, tracks);
            menu.Items.Add(new MenuFlyoutSeparator());
            if (open is not null)
            {
                menu.Items.Add(Item(T(isAlbum ? "Go to Album" : "Go to Artist"), isAlbum ? AlbumGlyph : ArtistGlyph, isAlbum ? "MenuGoToAlbum" : "MenuGoToArtist", open));
                menu.Items.Add(new MenuFlyoutSeparator());
            }
            AddPlaylistItems(menu, tracks, null);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(RemoveOwnItem(tracks));
        };
        return menu;
    }

    /// <summary>An own song's album or artist: in Your Files when the file is known here, else its match's page.</summary>
    /// <returns>False: there is no such page.</returns>
    private static async Task<bool> OpenOwnAsync(Track track, bool album, string? artist = null)
    {
        track = track.Chosen();
        if (album && S.Own.AlbumOf(track) is { } known) Shell.Navigate("ownlist", OwnFiles.ContextOf(known).Id);
        else if (!album && S.Own.ArtistOf(track, artist) is { } who) Shell.Navigate("ownlist", OwnFiles.ContextOf(who).Id);
        else if (S.Own.MatchOf(track) is { } match) await (album ? GoToAlbumAsync(match) : GoToArtistAsync(match));
        else return false;
        return true;
    }
}
