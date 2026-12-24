using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;

namespace OpenMusic.App.Services;

/// <summary>A place to go on from, as Home shows it.</summary>
/// <param name="Title">The album, playlist or radio, else the song.</param>
/// <param name="Detail">The song it goes on with and where: "Blinding Lights · 3 of 24".</param>
/// <param name="Pinned">A pinned Songless playlist, from its start ("Pinned · 24 songs").</param>
public sealed record ContinuePlace(string Title, string Detail, Track Song, Action Run, Mix? Pinned = null);

/// <summary>Continue Listening: the queue in the player, the earlier queues, the albums and playlists of the history, and the
/// pinned Songless playlists. Nothing is stored for it and nothing asked of a service until one is chosen. The song starts
/// from its beginning, also a long set (the listener's wish); only the song that plays now goes on, by opening Now Playing.</summary>
public sealed partial class SuggestionCenter
{
    /// <summary>Two rows of tiles on Home, and up to <see cref="ContinueListening.Limit"/> with the pinned playlists.</summary>
    public const int PlacesOnHome = 6;

    /// <summary>The places, the player's first, then newest first, then the pinned playlists. Offline only what plays from the
    /// downloads.</summary>
    public IReadOnlyList<ContinuePlace> Places(int limit = PlacesOnHome, bool withPinned = false)
    {
        var player = S.Player;
        var offline = !DownloadCenter.Shared.IsOnline;
        bool Reachable(Track song) => !offline || IsOnThisPC(song);
        var places = new List<(ContinueListening.Place Place, ContinuePlace? Shown)>();
        const ContinuePlace? NoPlace = null;

        if (player.CurrentEntry is { } now && !player.IsQueuePrivate && Reachable(now.Track))
        {
            var context = now.Context is { Kind: not PlaybackContextKind.Autoplay } c ? c : null;
            // Autoplay goes on after the album or playlist: that one is over.
            if (now.IsAutoplay) places.Add((new(ContinueListening.Kind.Over, ListOf(player.Queue.LastOrDefault(e => !e.IsAutoplay)?.Context), DateTimeOffset.UtcNow), NoPlace));
            places.Add((new(ContinueListening.Kind.Now, ListOf(context), DateTimeOffset.UtcNow, now.Track),
                Show(context, now.Track, (player.CurrentIndex ?? 0) + 1, player.Queue.Count, () =>
                {
                    if (player.IsPlaying) ShellPage.Current.ShowNowPlaying(true);
                    else
                    {
                        player.ForgetWhereLeft(now.Track);
                        Transport.Jump(now.Uid);
                    }
                })));
        }
        foreach (var kept in player.EarlierQueues)
        {
            if (kept.Current is not { } at) continue;
            var source = kept.Source;
            var end = ContinueListening.EndOf(at.IsAutoplay, kept.OwnWaiting == 0, kept.Position, at.Track.Duration);
            if (end != ContinueListening.End.None)
            {
                places.Add((new(ContinueListening.Kind.Over, ListOf(source), kept.SavedAt), NoPlace));
                source = null;
            }
            if (end == ContinueListening.End.Finished || !Reachable(at.Track)) continue;
            places.Add((new(ContinueListening.Kind.Queue, ListOf(source), kept.SavedAt, at.Track),
                Show(source, at.Track, kept.CurrentIndex + 1, kept.Queue.Count, () =>
                {
                    if (!Transport.PlayThere(kept.Queue, kept.CurrentIndex)) player.RestoreEarlierQueue(kept.Id, fromStart: true);
                })));
        }
        foreach (var played in player.ListeningHistory)
            if (played.Context is { } list && CanOpen(list, offline, played.Track))
                places.Add((new(ContinueListening.Kind.History, ListOf(list), played.PlayedAt, played.Track),
                    Show(list, played.Track, 0, 0, () => _ = GoOnAsync(list, played.Track))));

        foreach (var mix in withPinned ? S.Mixes.Sorted.Where(m => m.Pinned is not null) : [])
        {
            var songs = mix.Tracks.Where(t => t.IsPlayable && Reachable(t)).ToList();
            if (songs.Count == 0) continue;
            places.Add((new(ContinueListening.Kind.Pinned, ListOf(mix.Context), DateTimeOffset.UtcNow),
                new ContinuePlace(mix.Title, $"{Strings.T("Pinned")} · {ViewModels.Format.SongCount(mix.Tracks.Count)}", songs[0],
                    () => player.Play(offline ? songs : mix.Tracks, context: mix.Context), mix)));
        }

        return [.. ContinueListening.Pick([.. places.Select(p => p.Place)], DateTimeOffset.UtcNow, limit).Select(i => places[i].Shown!)];
    }

    private static ContinuePlace Show(PlaybackContext? list, Track song, int place, int count, Action run)
    {
        var parts = new List<string>();
        var title = list is null ? song.DisplayTitle : list.Kind == PlaybackContextKind.LikedSongs ? Strings.T("Liked Songs") : PlayerViewModel.ContextTitle(list);
        parts.Add(list is null ? song.ArtistLine : song.DisplayTitle);
        if (count > 1) parts.Add(Strings.F("{0} of {1}", place, count));
        return new ContinuePlace(title, string.Join(" · ", parts.Where(p => p.Length > 0)), song, run);
    }

    /// <summary>What tells one album or playlist from another, whichever way it was started. Null: in none (a search, the
    /// library, an artist's songs).</summary>
    private static string? ListOf(PlaybackContext? context) => context switch
    {
        { Kind: PlaybackContextKind.LikedSongs } => "liked",
        { Kind: PlaybackContextKind.Album or PlaybackContextKind.Playlist or PlaybackContextKind.Radio, Id: { Length: > 0 } id } => $"{context.Kind}|{context.Provider}|{id}",
        { Kind: PlaybackContextKind.Other, Id: { } id } when IsYourMix(id) => id,
        _ => null,
    };

    /// <summary>Whether a list of the history can be opened again.</summary>
    private bool CanOpen(PlaybackContext list, bool offline, Track song) => list switch
    {
        { Kind: PlaybackContextKind.Playlist, Id: "downloads" } => DownloadCenter.Shared.IsDownloaded(song),
        { Id: { } id } when id.StartsWith(OwnFiles.ContextId, StringComparison.Ordinal) => S.Own.IsHere(song),
        { Kind: PlaybackContextKind.Playlist, Id: { } id } when MixOf(id) is { } mix =>
            mix.Tracks.Any(t => SongKey.Of(t) == SongKey.Of(song)) && (!offline || IsOnThisPC(song)),
        { Kind: PlaybackContextKind.LikedSongs } => !offline,
        { Kind: PlaybackContextKind.Album or PlaybackContextKind.Playlist, Provider: { } service, Id.Length: > 0 } => !offline && S.Has(service),
        _ => false,
    };

    /// <summary>It plays without the internet: downloaded, or one of the listener's files.</summary>
    private bool IsOnThisPC(Track song) => DownloadCenter.Shared.IsDownloaded(song) || S.Own.IsHere(song);

    private Mix? MixOf(string context) => PlaylistRefOf(context) is { } id ? S.Mixes.Get(id) : null;

    private static Guid? PlaylistRefOf(string context) => new PlaylistRef(context).MixId;

    /// <summary>Opens the album or playlist again and plays it from <paramref name="song"/>.</summary>
    private async Task GoOnAsync(PlaybackContext list, Track song)
    {
        var player = S.Player;
        player.ForgetWhereLeft(song);
        if (list.Id == "downloads")
        {
            PlayFrom([.. DownloadCenter.Shared.Store.All.Select(s => s.Track)], song, list);
            return;
        }
        if (list.Id is { } own && own.StartsWith(OwnFiles.ContextId, StringComparison.Ordinal))
        {
            PlayFrom(S.Own.SongsOf(own), song, list);
            return;
        }
        if (list.Id is { } mixId && MixOf(mixId) is { } mix)
        {
            var online = DownloadCenter.Shared.IsOnline;
            PlayFrom([.. mix.Tracks.Where(t => online || IsOnThisPC(t))], song, mix.Context);
            return;
        }
        if (list.Kind == PlaybackContextKind.LikedSongs)
        {
            await MediaMenus.GoOnAsync(Strings.T("Liked Songs"), async () => (await LibraryViewModel.LikedSongsAsync(song), list), song);
            return;
        }
        if (list is { Provider: { } service, Id: { } id }) await MediaMenus.GoOnAsync(list, service, id, song);

        void PlayFrom(IReadOnlyList<Track> songs, Track from, PlaybackContext context) =>
            player.Play(songs, startAt: MediaMenus.PlaceOf(from, songs), context: context);
    }

    public bool CanContinue => S.Player.CurrentEntry is not null || Places(1).Count > 0;

    /// <summary>What "Continue Listening" in a link, the palette and at a press starts: the song in the player, else the newest
    /// place. False when there is none.</summary>
    public bool ContinueNewest()
    {
        var player = S.Player;
        if (player.CurrentEntry is not null)
        {
            Transport.ResumeQueue();
            return true;
        }
        if (Places(1).FirstOrDefault() is not { } newest) return false;
        newest.Run();
        return true;
    }
}
