using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Songless.Devices;

namespace OpenMusic.App.Services;

/// <summary>
/// Right-click menus for songs, albums, artists and playlists, the same everywhere they appear: Play, Play Next, Add to
/// Queue, Go to Album / Artist, Add to Playlist (with New Playlist), Like, Remove from Playlist, Start Radio, Copy Link.
/// Account actions show only while signed in, and writes go out bound to the account the menu was opened for: a sign-in
/// that changes meanwhile makes the write fail rather than land in another account.
/// </summary>
public static partial class MediaMenus
{
    private static AppServices S => App.Services;
    /// <summary>The main service (Home, the sidebar's playlists). Menus for an item use its own service (<see cref="P"/>).</summary>
    private static IMusicProvider Provider => S.Provider;

    private static IMusicProvider P(ProviderId id) => S.ProviderFor(id);
    private static ShellPage Shell => ShellPage.Current;
    private static string T(string english) => Strings.T(english);

    // One glyph per action, the same in every menu (and none shared by two actions).
    public const string PlayGlyph = "\uE768", ShuffleGlyph = "\uE8B1", PlayNextGlyph = "\uE8FD", AddToQueueGlyph = "\uECC8",
        RadioGlyph = "\uEC05", AlbumGlyph = "\uE93C", ArtistGlyph = "\uE77B", AddToPlaylistGlyph = "\uE90B", NewPlaylistGlyph = "\uE710",
        RemoveGlyph = "\uECC9", DeleteGlyph = "\uE74D", RenameGlyph = "\uE8AC", LinkGlyph = "\uE71B", LikeGlyph = "\uEB51", LikedGlyph = "\uEB52",
        MixGlyph = "\uE8D6", PlaylistGlyph = "\uEC4F", AllPlaylistsGlyph = "\uE721";

    /// <summary>The menu for a card or a search suggestion. <paramref name="inLibrary"/>: shown in Library, so Remove
    /// from Library (Unfollow) is offered. Null, for a playlist: that isn't known, nor whose it is, so neither is.</summary>
    public static MenuFlyout For(MediaItem item, bool? inLibrary = false) => item switch
    {
        MediaItem.TrackItem t => ForTrack(t.Track),
        MediaItem.AlbumItem a => ForAlbum(a.Album, inLibrary == true),
        MediaItem.ArtistItem a => ForArtist(a.Artist, inLibrary == true),
        MediaItem.PlaylistItem p => ForPlaylist(p.Playlist, inLibrary),
        _ => new MenuFlyout(),
    };

    /// <summary>Cards with a Play button on hover: songs, albums and playlists (an artist's card opens the artist).</summary>
    public static bool CanPlay(MediaItem item) => item is MediaItem.TrackItem or MediaItem.AlbumItem or MediaItem.PlaylistItem;

    /// <summary>Plays a card's song, album or playlist from the start, as its menu's Play does.</summary>
    public static void Play(MediaItem item)
    {
        switch (item)
        {
            case MediaItem.TrackItem t: S.Player.Play(t.Track); break;
            case MediaItem.AlbumItem a: _ = StartAsync(false, run => WithTracks(a.Album, run)); break;
            case MediaItem.PlaylistItem p: _ = PlayPlaylistAsync(p.Playlist, shuffled: false); break;
        }
    }

    /// <summary>A song's menu. <paramref name="list"/> plays the whole list from the song; <paramref name="inPlaylist"/>
    /// adds Remove from Playlist for an editable playlist. <paramref name="play"/>: what Play does instead of either.</summary>
    public static MenuFlyout ForTrack(Track track, Func<(IReadOnlyList<Track> Tracks, int Index, PlaybackContext? Context)>? list = null,
        Playlist? inPlaylist = null, Action? removed = null, Guid? inMix = null, Action? play = null)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (OwnShare.IsOwnOrFor(track))
            {
                FillOwn(menu, S.Own.Library.Track(track.Chosen().Id) ?? track.Chosen(), Play, removed, inMix);
                return;
            }
            var service = P(track.Provider);
            var signedIn = service.IsSignedIn;
            var caps = service.Capabilities;
            var account = WriteAccount(service);
            menu.Items.Add(Item(T("Play"), PlayGlyph, "MenuPlay", Play));
            menu.Items.Add(PlayNextItem([track], track.DisplayTitle));
            menu.Items.Add(AddToQueueItem([track], track.DisplayTitle));
            AddRemoteQueueItems(menu, [track]);
            if (caps.HasFlag(ProviderCapabilities.Radio))
                menu.Items.Add(Item(T("Start Radio"), RadioGlyph, "MenuStartRadio", () => _ = StartTrackRadioAsync(track)));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item(T("Go to Album"), AlbumGlyph, "MenuGoToAlbum", () => _ = GoToAlbumAsync(track)));
            menu.Items.Add(Item(T("Go to Artist"), ArtistGlyph, "MenuGoToArtist", () => _ = GoToArtistAsync(track)));
            menu.Items.Add(VersionsItem(track, inMix));
            menu.Items.Add(new MenuFlyoutSeparator());
            AddPlaylistItems(menu, [track], service, here: ListKey(inMix, inPlaylist));
            // A stand-in's heart is the song's it stands in for.
            if (LikeTarget(track) is var heart && CanLikeOn(heart.Provider)) menu.Items.Add(LikeItem(heart, WriteAccount(P(heart.Provider))));
            if (inMix is { } mixId)
                menu.Items.Add(RemoveFromPlaylistItem(() => RemoveFromMix([track], mixId, removed)));
            else if (signedIn && inPlaylist is { IsEditable: true } playlist && caps.HasFlag(ProviderCapabilities.PlaylistEditing))
                menu.Items.Add(RemoveFromPlaylistItem(() => _ = RemoveAsync([track], playlist, account, removed)));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(TransitionMenu(track)); // win-flow
            AddAdjustItems(menu, track);
            AddLyricsItem(menu, track);
            if (StreamInfoItem(track) is { } info) menu.Items.Add(info);
            AddLinkItems(menu, MediaItem.Of(track));
            menu.Items.Add(ShareAsPictureItem(track));
            menu.Items.Add(BlockItem(track));
        };
        return WithShellItems(menu, () => TrackShellItems([track]));

        void Play()
        {
            if (play is not null) play();
            else if (list?.Invoke() is { } l) S.Player.Play(l.Tracks, startAt: l.Index, context: l.Context);
            else S.Player.Play(track);
        }
    }

    /// <summary>The menu for several selected songs: what applies to all of them at once.</summary>
    public static MenuFlyout ForTracks(IReadOnlyList<Track> tracks, PlaybackContext? context, Playlist? inPlaylist = null, Action? removed = null, Guid? inMix = null)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var count = Strings.F("{0} songs", tracks.Count);
            menu.Items.Add(Item(T("Play"), PlayGlyph, "MenuPlay", () => S.Player.Play(tracks, startAt: 0, context: context)));
            menu.Items.Add(PlayNextItem(tracks, count));
            menu.Items.Add(AddToQueueItem(tracks, count));
            AddRemoteQueueItems(menu, tracks);
            menu.Items.Add(new MenuFlyoutSeparator());
            // A service's playlist holds only its own songs: offered when they're all from one service.
            var services = tracks.Select(t => t.Provider).Distinct().ToList();
            AddPlaylistItems(menu, tracks, services is [not ProviderId.Local] ? P(services[0]) : null, here: ListKey(inMix, inPlaylist));
            if (inMix is { } mixId)
                menu.Items.Add(RemoveFromPlaylistItem(() => RemoveFromMix(tracks, mixId, removed)));
            else if (inPlaylist is { IsEditable: true } playlist && P(playlist.Provider) is { IsSignedIn: true } owner
                && owner.Capabilities.HasFlag(ProviderCapabilities.PlaylistEditing))
                menu.Items.Add(RemoveFromPlaylistItem(() => _ = RemoveAsync(tracks, playlist, WriteAccount(owner), removed)));
            if (tracks.All(t => t.IsOwn && S.Own.Library.Song(t.Id) is { } own && !S.Own.Library.IsHidden(own.Id))) menu.Items.Add(RemoveOwnItem(tracks));
        };
        return WithShellItems(menu, () => TrackShellItems(tracks));
    }

    private static MenuFlyoutItem PlayNextItem(IReadOnlyList<Track> tracks, string what, PlaybackContext? context = null) =>
        Item(T("Play Next"), PlayNextGlyph, "MenuPlayNext", () => PlayNext(tracks, what, context));

    private static MenuFlyoutItem AddToQueueItem(IReadOnlyList<Track> tracks, string what, PlaybackContext? context = null) =>
        Item(T("Add to Queue"), AddToQueueGlyph, "MenuAddToQueue", () => AddToQueue(tracks, what, context));

    private static MenuFlyoutItem RemoveFromPlaylistItem(Action run) => Item(T("Remove from Playlist"), RemoveGlyph, "MenuRemoveFromPlaylist", run);

    /// <summary>Takes songs out of a Songless playlist, with Undo (Ctrl+Z, or the toast) putting them back where they were.</summary>
    public static void RemoveFromMix(IReadOnlyList<Track> tracks, Guid mixId, Action? removed = null)
    {
        if (S.Mixes.Get(mixId) is not { } mix) return;
        var before = mix.Tracks.ToList();
        var takeBack = S.Smart.LeaveOut(mixId, [.. tracks.Select(t => t.Id)]);
        foreach (var track in tracks) S.Mixes.Remove(track, mixId);
        removed?.Invoke();
        S.Undo.Register(T("Remove from Playlist"), () =>
        {
            takeBack();
            RestoreMix(mixId, before);
        });
        var what = tracks.Count == 1 ? tracks[0].DisplayTitle : Strings.F("{0} songs", tracks.Count);
        Shell.ShowNotice(Strings.F("Removed “{0}” from {1}", what, mix.Title), InfoBarSeverity.Success, T("Undo"), () => Shell.Undo());
    }

    /// <summary>Puts a Songless playlist's songs back in the order they had (the songs removed since go back in).</summary>
    private static void RestoreMix(Guid mixId, IReadOnlyList<Track> order)
    {
        if (S.Mixes.Get(mixId) is null) return;
        S.Mixes.Add(order, mixId);
        for (var target = 0; target < order.Count; target++)
        {
            if (S.Mixes.Get(mixId) is not { } now) return;
            var from = now.Tracks.ToList().FindIndex(t => t.Id == order[target].Id);
            if (from >= 0 && from != target) S.Mixes.Move(mixId, from, target);
        }
    }

    public static MenuFlyout ForAlbum(Album album, bool inLibrary = false)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(Item(T("Play"), PlayGlyph, "MenuPlay", () => _ = StartAsync(false, run => WithTracks(album, run))));
            menu.Items.Add(Item(T("Shuffle"), ShuffleGlyph, "MenuShuffle", () => _ = StartAsync(true, run => WithTracks(album, run))));
            menu.Items.Add(Item(T("Play Next"), PlayNextGlyph, "MenuPlayNext", () => _ = WithTracks(album, (t, c) => PlayNext(t, album.Title, c))));
            menu.Items.Add(Item(T("Add to Queue"), AddToQueueGlyph, "MenuAddToQueue", () => _ = WithTracks(album, (t, c) => AddToQueue(t, album.Title, c))));
            AddRemoteQueueItems(menu, run => WithTracks(album, (t, c) => _ = run(t)));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item(T("Go to Album"), AlbumGlyph, "MenuGoToAlbum", () => Shell.Navigate("album", AppServices.PageId(album.Provider, album.ProviderID))));
            if (album.Artists.FirstOrDefault(a => a.Id is not null) is { } artist)
                menu.Items.Add(Item(T("Go to Artist"), ArtistGlyph, "MenuGoToArtist", () => Shell.Navigate("artist", AppServices.PageId(album.Provider, artist.Id!))));
            menu.Items.Add(new MenuFlyoutSeparator());
            AddPlaylistItems(menu, [], P(album.Provider), album);
            AddLibraryItem(menu, MediaItem.Of(album), inLibrary);
            AddPlaceItems(menu, ListedPlaylist.Of(album));
            menu.Items.Add(new MenuFlyoutSeparator());
            AddLinkItems(menu, MediaItem.Of(album));
        };
        return WithShellItems(menu, () => AlbumShellItems(album));
    }

    public static MenuFlyout ForArtist(Artist artist, bool inLibrary = false)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(Item(T("Go to Artist"), ArtistGlyph, "MenuGoToArtist", () => Shell.Navigate("artist", AppServices.PageId(artist.Provider, artist.ProviderID))));
            if (P(artist.Provider).Capabilities.HasFlag(ProviderCapabilities.Radio))
                menu.Items.Add(Item(T("Start Radio"), RadioGlyph, "MenuStartRadio", () => _ = StartArtistRadioAsync(artist)));
            AddLibraryItem(menu, MediaItem.Of(artist), inLibrary);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(BlockItem(artist));
            AddLinkItems(menu, MediaItem.Of(artist));
        };
        return menu;
    }

    public static MenuFlyout ForPlaylist(Playlist playlist, bool? inLibrary = false)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(Item(T("Play"), PlayGlyph, "MenuPlay", () => _ = PlayPlaylistAsync(playlist, shuffled: false)));
            menu.Items.Add(Item(T("Shuffle"), ShuffleGlyph, "MenuShuffle", () => _ = PlayPlaylistAsync(playlist, shuffled: true)));
            menu.Items.Add(Item(T("Play Next"), PlayNextGlyph, "MenuPlayNext", () => _ = WithTracks(playlist, (t, c) => PlayNext(t, playlist.Title, c))));
            menu.Items.Add(Item(T("Add to Queue"), AddToQueueGlyph, "MenuAddToQueue", () => _ = WithTracks(playlist, (t, c) => AddToQueue(t, playlist.Title, c))));
            AddRemoteQueueItems(menu, run => WithTracks(playlist, (t, c) => _ = run(t)));
            if (P(playlist.Provider).Capabilities.HasFlag(ProviderCapabilities.Radio))
                menu.Items.Add(Item(T("Start Radio"), RadioGlyph, "MenuStartRadio", () => _ = StartSeedRadioAsync(playlist.ProviderID, playlist.Title, playlist.Artwork?.Url(300), provider: playlist.Provider)));
            if (inLibrary is { } listed) AddLibraryItem(menu, MediaItem.Of(playlist), listed);
            AddPlaceItems(menu, ListedPlaylist.Of(playlist));
            menu.Items.Add(new MenuFlyoutSeparator());
            AddLinkItems(menu, MediaItem.Of(playlist));
        };
        return WithShellItems(menu, () => PlaylistShellItems(playlist));
    }

    // MARK: Pieces

    private static MenuFlyoutItem Item(string text, string glyph, string id, Action run)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => run();
        return item;
    }

    private static PlaylistWriteAccount WriteAccount(IMusicProvider service) => new(service.AuthStatus.Account?.Id, service.Session);

    private static MenuFlyoutItem CopyLinkItem(MediaItem item) => Item(T("Copy Link"), LinkGlyph, "MenuCopyLink", () =>
    {
        if (WebLinks.For(item) is not { } url) return;
        var data = new DataPackage();
        data.SetText(url.AbsoluteUri);
        data.SetWebLink(url);
        Clipboard.SetContent(data);
        Shell.ShowNotice(T("Link copied"), InfoBarSeverity.Informational);
    });

    /// <summary>Whether the current service can like songs for the account signed in now.</summary>
    public static bool CanLikeOn(ProviderId id) => id != ProviderId.Local && P(id) is { IsSignedIn: true } p && p.Capabilities.HasFlag(ProviderCapabilities.Like);

    /// <summary>The song a heart is for: a stand-in playing in another service's place (<c>substituteFor</c>) is liked as
    /// the song it stands in for, on that song's service (iOS <c>Track.chosen</c>, Android <c>Original</c>).</summary>
    public static Track LikeTarget(Track track)
    {
        var key = SongKey.Of(track);
        if (key == track.Id || key.IndexOf(':') is not (> 0 and var colon) || ProviderIdExtensions.Parse(key[..colon]) is not { } id) return track;
        return track with { Provider = id, ProviderID = key[(colon + 1)..] };
    }

    /// <summary>Likes or unlikes <paramref name="track"/> for the account signed in when this was asked (the player bar's
    /// heart); returns whether the change was made.</summary>
    public static Task<bool> SetLikedAsync(Track track, bool liked)
    {
        track = LikeTarget(track);
        return SetLikedAsync(track, liked, WriteAccount(P(track.Provider)));
    }

    private static async Task<bool> SetLikedAsync(Track track, bool liked, PlaylistWriteAccount account)
    {
        try
        {
            // Bound to the account the action was offered for: a sign-in that changed since sends nothing.
            await P(track.Provider).SetLikedAsync(track, liked, account);
            // One row of Liked Songs for a song liked on several services: it goes from all of them.
            if (!liked) await UnlikeCopiesAsync(track);
            // Download Liked Songs: a new like is saved too.
            if (liked) DownloadCenter.Shared.Liked(track);
            LikedSongs.Note(track, liked);
            S.Cache.RemoveWhere(k => k.StartsWith("library:all:LikedSongs", StringComparison.Ordinal));
            Shell.ShowNotice(liked ? Strings.F("Added “{0}” to Liked Songs", track.DisplayTitle) : Strings.F("Removed “{0}” from Liked Songs", track.DisplayTitle), InfoBarSeverity.Success);
            return true;
        }
        catch (PlaylistEditException e) when (e.IsAccountChanged)
        {
            Shell.ShowNotice(Strings.F("Nothing changed: the {0} account changed since the menu opened.", track.Provider.DisplayName()), InfoBarSeverity.Warning);
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't change Liked Songs. {0}", e.Message), InfoBarSeverity.Error);
        }
        return false;
    }

    /// <summary>The same song on the other services a row of Liked Songs stood for (<see cref="SameSongs.OneRow"/>): taken
    /// out there too, where signed in. One that fails stays (logged), the row's own change counts.</summary>
    private static async Task UnlikeCopiesAsync(Track track)
    {
        foreach (var copy in OpenMusic.Core.Library.SameSongs.Copies(track))
        {
            if (!CanLikeOn(copy.Provider)) continue;
            try
            {
                await P(copy.Provider).SetLikedAsync(copy, false, WriteAccount(P(copy.Provider)));
                LikedSongs.Note(copy, false);
            }
            catch (Exception e)
            {
                Log.Error("unlike the same song on " + copy.Provider.RawValue(), e);
            }
        }
    }

    /// <summary>Like or remove from Liked Songs; the text follows the song's state once the service says it.</summary>
    private static MenuFlyoutItem LikeItem(Track track, PlaylistWriteAccount account)
    {
        var item = Item(T("Like"), LikeGlyph, "MenuLike", () => { });
        var liked = false;
        _ = Fill();
        async Task Fill()
        {
            try
            {
                liked = await P(track.Provider).IsLikedAsync(track);
                LikedSongs.Note(track, liked);
                item.Text = liked ? T("Remove from Liked Songs") : T("Like");
                item.Icon = new FontIcon { Glyph = liked ? LikedGlyph : LikeGlyph };
            }
            catch (Exception)
            {
                // Unknown: keep "Like".
            }
        }
        item.Click += async (_, _) => await SetLikedAsync(track, !liked, account);
        return item;
    }

    private static string? ListKey(Guid? mix, Playlist? playlist) =>
        mix is { } id ? "mix:" + id : playlist is null ? null : AppServices.PageId(playlist.Provider, playlist.ProviderID);

    /// <summary>The playlist songs were added to last, one click away, then Add to Playlist › with all of them.</summary>
    /// <param name="here">The list the songs are shown in: not offered, it has them already.</param>
    private static void AddPlaylistItems(MenuFlyout menu, IReadOnlyList<Track> tracks, IMusicProvider? source, Album? album = null, string? here = null)
    {
        var sub = AddToPlaylistMenu(tracks, source, album, here, out var last);
        if (last is not null) menu.Items.Add(last);
        menu.Items.Add(sub);
    }

    /// <summary>Add to Playlist ›: New Playlist… (a Songless playlist), the Songless playlists, then the listener's
    /// editable playlists on the songs' own service (<paramref name="source"/>, when signed in and it can edit them:
    /// a service's playlist holds only its own songs). More than fit: the last used ones, and All Playlists… with a
    /// search. An <paramref name="album"/> resolves its songs on a click.</summary>
    private static MenuFlyoutSubItem AddToPlaylistMenu(IReadOnlyList<Track> tracks, IMusicProvider? source, Album? album, string? here, out MenuFlyoutItem? last)
    {
        var sub = new MenuFlyoutSubItem { Text = T("Add to Playlist"), Icon = new FontIcon { Glyph = AddToPlaylistGlyph } };
        AutomationProperties.SetAutomationId(sub, "MenuAddToPlaylist");
        async Task<IReadOnlyList<Track>> Resolve() => tracks.Count > 0 ? tracks
            : album is not null && source is not null ? (await source.AlbumAsync(album.ProviderID)).Tracks : [];
        var what = album?.Title ?? (tracks.Count == 1 ? tracks[0].DisplayTitle : Strings.F("{0} songs", tracks.Count));
        sub.Items.Add(Item(T("New Playlist…"), NewPlaylistGlyph, "MenuNewPlaylist", () => _ = Reported(what, async () =>
        {
            var list = await Resolve();
            await Shell.NewMixAsync(list);
        })));
        var service = source is { IsSignedIn: true } && source.Capabilities.HasFlag(ProviderCapabilities.PlaylistEditing) ? source : null;
        var account = service is null ? null : WriteAccount(service);
        var all = Targets(service);
        // Still there, and it takes these songs.
        last = S.Settings.Values.RecentPlaylists.FirstOrDefault() is { } key && key != here && all.FirstOrDefault(t => t.Key == key) is { } used
            ? Item(Strings.F("Add to “{0}”", used.Title), AddToPlaylistGlyph, "MenuAddToLast", () => _ = AddToAsync(used, Resolve, what, used.Playlist is null ? null : account))
            : null;
        var targets = MenuTargets(all);
        if (targets.Count < all.Count)
            sub.Items.Add(Item(T("All Playlists…"), AllPlaylistsGlyph, "MenuAllPlaylists", () => _ = PickPlaylistAsync(service, Resolve, what, account)));
        var mixes = targets.Where(t => t.Mix is not null).ToList();
        if (mixes.Count > 0)
        {
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(new MenuFlyoutItem { Text = T("Songless Playlists"), IsEnabled = false });
        }
        foreach (var target in mixes)
            sub.Items.Add(Item(target.Title, MixGlyph, "MenuMix-" + target.Mix!.Id, () => _ = AddToAsync(target, Resolve, what, null)));
        var playlists = targets.Where(t => t.Playlist is not null).ToList();
        if (playlists.Count > 0)
        {
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(new MenuFlyoutItem { Text = Strings.F("On {0}", service!.Id.DisplayName()), IsEnabled = false });
        }
        foreach (var target in playlists)
            sub.Items.Add(Item(target.Title, PlaylistGlyph, "MenuPlaylist-" + target.Playlist!.ProviderID, () => _ = AddToAsync(target, Resolve, what, account)));
        return sub;
    }

    /// <summary>A Songless playlist's menu (its row in the pane, its card in Library).</summary>
    public static MenuFlyout ForMix(OpenMusic.Core.Library.Mix mix)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var current = S.Mixes.Get(mix.Id) ?? mix;
            menu.Items.Add(Item(T("Play"), PlayGlyph, "MenuPlay", () => S.Player.Play(current.Tracks.ToList(), shuffled: false, context: current.Context)));
            menu.Items.Add(Item(T("Shuffle"), ShuffleGlyph, "MenuShuffle", () => S.Player.Play(current.Tracks.ToList(), shuffled: true, context: current.Context)));
            menu.Items.Add(PlayNextItem(current.Tracks.ToList(), current.Title, current.Context));
            menu.Items.Add(AddToQueueItem(current.Tracks.ToList(), current.Title, current.Context));
            AddRemoteQueueItems(menu, current.Tracks.ToList());
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item(T("Rename…"), RenameGlyph, "MenuRenameMix", () => _ = RenameMixAsync(current)));
            AddMixDetailsItems(menu, current); // win-n-data: Edit Details…, Pin to Top / Unpin
            menu.Items.Add(Item(T("Delete Playlist…"), DeleteGlyph, "MenuDeleteMix", () => _ = DeleteMixAsync(current)));
        };
        return WithShellItems(menu, () => MixShellItems(mix));
    }

    public static async Task RenameMixAsync(OpenMusic.Core.Library.Mix mix)
    {
        var box = new TextBox { Text = mix.Title, MinWidth = 320 };
        var dialog = new ContentDialog
        {
            Title = Strings.Get("RenamePlaylist", "Rename Playlist"), Content = box,
            PrimaryButtonText = Strings.Get("Rename", "Rename"), CloseButtonText = Strings.Get("Cancel", "Cancel"), DefaultButton = ContentDialogButton.Primary,
        };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) S.Mixes.Rename(mix.Id, box.Text);
    }

    public static async Task DeleteMixAsync(OpenMusic.Core.Library.Mix mix)
    {
        var dialog = new ContentDialog
        {
            Title = Strings.Format("DeletePlaylistQuestion", "Delete “{0}”?", mix.Title),
            Content = Strings.Get("DeletePlaylistDetail", "The playlist goes from Songless. The songs stay on their services."),
            PrimaryButtonText = Strings.Get("Delete", "Delete"), CloseButtonText = Strings.Get("Cancel", "Cancel"), DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        var removed = S.Mixes.Delete(mix.Id);
        if (Shell.ContentFrameElement.Content is Pages.MixPage page && page.MixId == mix.Id) Shell.Navigate("library");
        // win-n-data: Undo puts it back where it was (and takes it off the list of deleted playlists sync sends).
        if (removed is { } back)
        {
            S.Undo.Register(T("Delete Playlist"), () => S.Mixes.Reinsert(back.Mix, back.Index));
            Shell.ShowNotice(Strings.F("Deleted “{0}”", back.Mix.Title), InfoBarSeverity.Informational, T("Undo"), () => Shell.Undo());
        }
    }

    private static async Task AddAsync(Func<Task<IReadOnlyList<Track>>> tracks, Playlist playlist, PlaylistWriteAccount account)
    {
        try
        {
            var list = await tracks();
            if (list.Count == 0) return;
            // In batches; after a write that may have landed anyway the playlist is read again, so nothing goes in twice
            // (audit 2026-12-20, BUG-11).
            await PlaylistAdds.Shared.AddAsync(P(playlist.Provider), list, playlist.ProviderID, account);
            S.Suggestions.Added(list);
            S.Cache.Remove($"playlist:{AppServices.PageId(playlist.Provider, playlist.ProviderID)}");
            Shell.ShowNotice(Strings.F("Added to {0}", playlist.Title), InfoBarSeverity.Success);
        }
        catch (PlaylistAddException e)
        {
            S.Cache.Remove($"playlist:{AppServices.PageId(playlist.Provider, playlist.ProviderID)}");
            Shell.ShowNotice(Strings.F("Added {0} of {1} songs to {2}. {3}", e.Added, e.Total, playlist.Title, e.Message), InfoBarSeverity.Warning);
        }
        catch (PlaylistEditException e)
        {
            Shell.ShowNotice(Strings.F("Nothing was added: {0}", e.Message), InfoBarSeverity.Warning);
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't add to {0}. {1}", playlist.Title, e.Message), InfoBarSeverity.Error);
        }
    }

    /// <summary>Whether rows of <paramref name="playlist"/> (one of the listener's own on a service) can be dragged into
    /// a new order.</summary>
    public static bool CanReorder(Playlist? playlist) =>
        playlist is { IsEditable: true } p && S.Providers.FirstOrDefault(x => x.Id == p.Provider) is { IsSignedIn: true } service
        && service.Capabilities.HasFlag(ProviderCapabilities.PlaylistReorder);

    /// <summary>Moves a song in one of the listener's playlists on its service; false (with a notice) when it didn't.</summary>
    public static async Task<bool> MoveInPlaylistAsync(Track track, Playlist playlist, int from, int to)
    {
        try
        {
            await P(playlist.Provider).MoveAsync(track, playlist.ProviderID, from, to);
            S.Cache.Remove($"playlist:{AppServices.PageId(playlist.Provider, playlist.ProviderID)}");
            return true;
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't move it. {0}", e.Message), InfoBarSeverity.Error);
            return false;
        }
    }

    /// <summary>Delete in one of the listener's playlists on a service: what its menu's Remove from Playlist does. False
    /// when it isn't the listener's to change.</summary>
    public static bool RemoveFromPlaylist(IReadOnlyList<Track> tracks, Playlist? playlist, Action? removed)
    {
        if (playlist is not { IsEditable: true } p || P(p.Provider) is not { IsSignedIn: true } owner
            || !owner.Capabilities.HasFlag(ProviderCapabilities.PlaylistEditing)) return false;
        _ = RemoveAsync(tracks, p, WriteAccount(owner), removed);
        return true;
    }

    /// <summary>Remove from Playlist on a service's playlist: asked first, since the service has no undo (the songs
    /// could only be added back at the end).</summary>
    private static async Task RemoveAsync(IReadOnlyList<Track> tracks, Playlist playlist, PlaylistWriteAccount account, Action? removed)
    {
        var what = tracks.Count == 1 ? tracks[0].DisplayTitle : Strings.F("{0} songs", tracks.Count);
        var dialog = new ContentDialog
        {
            Title = Strings.F("Remove “{0}” from {1}?", what, playlist.Title),
            // The service takes out every copy of a song (audit 2026-12-20, BUG-12).
            Content = Strings.F("This changes the playlist on {0} too.", playlist.Provider.DisplayName()) + " "
                + T(tracks.Count == 1 ? "If the song is in it more than once, every copy goes." : "If a song is in it more than once, every copy goes."),
            PrimaryButtonText = T("Remove"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        try
        {
            await P(playlist.Provider).RemoveAsync(tracks, playlist.ProviderID, account);
            S.Cache.Remove($"playlist:{AppServices.PageId(playlist.Provider, playlist.ProviderID)}");
            Shell.ShowNotice(Strings.F("Removed “{0}” from {1}", what, playlist.Title), InfoBarSeverity.Success);
            removed?.Invoke();
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't remove it. {0}", e.Message), InfoBarSeverity.Error);
        }
    }

    public static async Task GoToAlbumAsync(Track track)
    {
        if (OwnShare.IsOwnOrFor(track))
        {
            if (!await OpenOwnAsync(track, album: true)) Shell.ShowNotice(T("This song has no album page."), InfoBarSeverity.Informational);
            return;
        }
        var t = track.Album?.Id is null ? await Linked(track) : track;
        if (t.Album?.Id is { } id) Shell.Navigate("album", AppServices.PageId(t.Provider, id));
        else Shell.ShowNotice(T("This song has no album page."), InfoBarSeverity.Informational);
    }

    /// <param name="name">For one of the listener's own songs: which of its artists.</param>
    public static async Task GoToArtistAsync(Track track, string? name = null)
    {
        if (OwnShare.IsOwnOrFor(track))
        {
            if (!await OpenOwnAsync(track, album: false, name)) Shell.ShowNotice(T("This song has no artist page."), InfoBarSeverity.Informational);
            return;
        }
        var t = track.Artists.Any(a => a.Id is not null) ? track : await Linked(track);
        if (t.Artists.FirstOrDefault(a => a.Id is not null)?.Id is { } id) Shell.Navigate("artist", AppServices.PageId(t.Provider, id));
        else Shell.ShowNotice(T("This song has no artist page."), InfoBarSeverity.Informational);
    }

    private static async Task<Track> Linked(Track track)
    {
        try { return await P(track.Provider).LinkedTrackAsync(track); }
        catch (Exception) { return track; }
    }

    private static async Task WithTracks(Album album, Action<IReadOnlyList<Track>, PlaybackContext> run)
    {
        try
        {
            var detail = await S.Cache.GetAsync($"album:{AppServices.PageId(album.Provider, album.ProviderID)}", () => P(album.Provider).KeptAlbumAsync(album.ProviderID));
            run(detail.Tracks, PlaybackContext.ForAlbum(detail.Album));
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't load {0}. {1}", album.Title, e.Message), InfoBarSeverity.Error);
        }
    }

    private static async Task WithTracks(Playlist playlist, Action<IReadOnlyList<Track>, PlaybackContext> run)
    {
        try
        {
            var service = P(playlist.Provider);
            var (info, pager) = await PagerAsync(playlist.Provider, playlist.ProviderID);
            if (await WholeAsync(info, pager, (token, ct) => service.KeptTracksAsync(token, ct), PlaylistPager.PlayPageBudget) is { } tracks)
                run([.. tracks], PlaybackContext.ForPlaylist(info));
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't load {0}. {1}", playlist.Title, e.Message), InfoBarSeverity.Error);
        }
    }

    // MARK: Radio

    public static async Task StartTrackRadioAsync(Track track)
    {
        try
        {
            await HintedAsync(S.Player.PlayRadioAsync(track));
            S.Settings.AddStation(new AppSettings.RecentStation { Seed = track.ProviderID, Kind = "track", Name = track.Title, Detail = track.ArtistLine, Artwork = track.Artwork?.Url(300)?.AbsoluteUri, Provider = track.Provider.RawValue() });
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't start the radio. {0}", e.Message), InfoBarSeverity.Error);
        }
    }

    public static async Task StartArtistRadioAsync(Artist artist)
    {
        var start = S.Player.BeginStart();
        var hint = LoadingHint(start);
        try
        {
            var detail = await S.Cache.GetAsync($"artist:{AppServices.PageId(artist.Provider, artist.ProviderID)}", () => P(artist.Provider).ArtistAsync(artist.ProviderID));
            if (!S.Player.IsLatestStart(start)) return; // something else was started meanwhile
            if (detail.RadioSeed is not { } seed)
            {
                Shell.ShowNotice(Strings.F("{0} has no radio.", artist.Name), InfoBarSeverity.Informational);
                return;
            }
            hint.Cancel();
            await StartSeedRadioAsync(seed, $"{detail.Artist.Name}", (detail.Artist.Artwork ?? artist.Artwork)?.Url(300), "artist", artist.Provider);
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't start the radio. {0}", e.Message), InfoBarSeverity.Error);
        }
        finally
        {
            hint.Cancel();
        }
    }

    public static async Task StartSeedRadioAsync(string seed, string title, Uri? artwork, string kind = "playlist", ProviderId? provider = null)
    {
        try
        {
            await HintedAsync(S.Player.PlayRadioAsync(seed, provider ?? Provider.Id, title));
            S.Settings.AddStation(new AppSettings.RecentStation { Seed = seed, Kind = kind, Name = title, Artwork = artwork?.AbsoluteUri, Provider = (provider ?? Provider.Id).RawValue() });
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't start the radio. {0}", e.Message), InfoBarSeverity.Error);
        }
    }
}
