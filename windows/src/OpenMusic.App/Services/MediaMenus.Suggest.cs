using OpenMusic.Core;
using OpenMusic.Core.Suggestions;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>Don't Suggest Again for a song or an artist, with Undo; Suggest Again takes it back (Settings › Suggestions has
/// the whole list).</summary>
public static partial class MediaMenus
{
    private const string BlockGlyph = "\uE8E0", UnblockGlyph = "\uE73E";

    private static MenuFlyoutItem BlockItem(Track track) => S.Suggestions.IsBlocked(track)
        ? Item(T("Suggest Again"), UnblockGlyph, "MenuSuggestAgain", () =>
        {
            S.Suggestions.Unblock(track);
            Shell.ShowNotice(Strings.F("“{0}” can be suggested again", track.DisplayTitle), InfoBarSeverity.Success);
        })
        : Item(T("Don't Suggest Again"), BlockGlyph, "MenuDontSuggest", () => Block(S.Suggestions.Block(track), track.DisplayTitle));

    private static MenuFlyoutItem BlockItem(Artist artist) => S.Suggestions.IsBlocked(artist.Name)
        ? Item(T("Suggest Again"), UnblockGlyph, "MenuSuggestAgain", () =>
        {
            S.Suggestions.UnblockArtist(artist.Name);
            Shell.ShowNotice(Strings.F("“{0}” can be suggested again", artist.Name), InfoBarSeverity.Success);
        })
        : Item(T("Don't Suggest Again"), BlockGlyph, "MenuDontSuggest", () => Block(S.Suggestions.BlockArtist(artist.Name), artist.Name));

    private static void Block(SuggestionCenter.Blocked? blocked, string what)
    {
        if (blocked is null)
        {
            Shell.ShowNotice(T("The list of what isn't suggested is full. Take something off it in Settings › Suggestions."), InfoBarSeverity.Warning);
            return;
        }
        S.Undo.Register(T("Don't Suggest Again"), () => S.Suggestions.Unblock(blocked));
        Shell.ShowNotice(Strings.F("“{0}” won't be suggested again", what), InfoBarSeverity.Informational, T("Undo"), () => Shell.Undo());
    }

    /// <summary>The artist page's … menu.</summary>
    public static MenuFlyout ForArtistPage(Artist artist)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(BlockItem(artist));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(CopyLinkItem(MediaItem.Of(artist)));
        };
        return menu;
    }

    // MARK: Continue Listening

    /// <summary>Where to go on in a list opened again. A song that isn't in it any more is said, since the list then plays from
    /// its start.</summary>
    internal static int PlaceOf(Track song, IReadOnlyList<Track> songs)
    {
        if (ContinueListening.IndexOf(song, songs) is { } index) return index;
        if (songs.Count > 0) Shell.ShowNotice(Strings.F("Couldn't find “{0}” there any more, so it plays from the start", song.DisplayTitle), InfoBarSeverity.Informational);
        return 0;
    }

    /// <summary>Plays what <paramref name="load"/> brings from <paramref name="song"/> on.</summary>
    internal static Task GoOnAsync(string title, Func<Task<(List<Track> Songs, PlaybackContext Context)>> load, Track song) => Going(title, async isLatest =>
    {
        var (songs, context) = await load();
        if (isLatest()) S.Player.Play(songs, startAt: PlaceOf(song, songs), context: context);
    });

    /// <summary>An album or a service's playlist from <paramref name="song"/> on.</summary>
    internal static Task GoOnAsync(PlaybackContext list, ProviderId service, string id, Track song) => list.Kind == PlaybackContextKind.Album
        ? GoOnAsync(list.Title, async () =>
        {
            var detail = await S.Cache.GetAsync($"album:{AppServices.PageId(service, id)}", () => P(service).AlbumAsync(id));
            return ([.. detail.Tracks], PlaybackContext.ForAlbum(detail.Album));
        }, song)
        : Going(list.Title, async isLatest =>
        {
            var (info, pager) = await PagerAsync(service, id);
            // Further down than the first page: the rest is loaded first.
            if (pager.Tracks.All(t => SongKey.Of(t) != SongKey.Of(song)) && pager.Continuation is not null
                && await WholeAsync(info, pager, (token, ct) => P(service).PlaylistTracksAsync(token, ct), PlaylistPager.PlayPageBudget) is null) return;
            if (!isLatest()) return;
            var shown = pager.Tracks.ToList();
            await PlayPagesAsync(info, pager, shown, PlaceOf(song, shown));
        });

    /// <summary>"Loading the songs…" after half a second; nothing plays when something else was started meanwhile.</summary>
    private static Task Going(string title, Func<Func<bool>, Task> run) => Reported(title, async () =>
    {
        var start = S.Player.BeginStart();
        bool IsLatest() => S.Player.IsLatestStart(start);
        var hint = DispatcherTimerLite.After(TimeSpan.FromSeconds(0.5), () =>
        {
            if (IsLatest()) Shell.ShowNotice(T("Loading the songs…"), InfoBarSeverity.Informational);
        });
        try { await run(IsLatest); }
        catch (Exception) when (!IsLatest()) { } // its error is no news any more
        finally { hint.Cancel(); }
    });
}
