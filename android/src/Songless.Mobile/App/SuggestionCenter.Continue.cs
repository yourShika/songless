using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;

namespace Songless.Mobile.App;

/// <summary>A place to go on from, as Home shows it.</summary>
/// <param name="Title">The album, playlist or radio, else the song.</param>
/// <param name="Detail">The song it goes on with and where: "Song · 3 of 24".</param>
/// <param name="Pinned">A pinned Songless playlist, from its start ("Pinned · 24 songs").</param>
public sealed record ContinuePlace(string Title, string Detail, Track Song, Action Run, Mix? Pinned = null);

/// <summary>Continue Listening: the queue in the player, the earlier queues, the albums and playlists of the history, and the
/// pinned Songless playlists. Nothing is stored for it and nothing asked of a service until one is chosen. The song starts
/// from its beginning, also a long set (the listener's wish); only the song that plays now goes on, by opening Now Playing.</summary>
public sealed partial class SuggestionCenter
{
    /// <summary>Three columns of two on Home.</summary>
    public const int PlacesOnHome = 6;

    public event Action? PlacesChanged;

    /// <summary>Whether a song plays without a connection: a download, or a file of the listener's.</summary>
    public Func<Track, bool> IsHere { get; set; } = _ => false;

    /// <summary>The player's place first, then newest first, then the pinned playlists. Offline only what is on the phone.</summary>
    public IReadOnlyList<ContinuePlace> Places(int limit = PlacesOnHome, bool withPinned = true)
    {
        var player = M.Player;
        var offline = !Platform.Current.IsOnline;
        bool Reachable(Track song) => !offline || IsHere(song);
        var places = new List<(ContinueListening.Place Place, ContinuePlace? Shown)>();
        const ContinuePlace? noPlace = null;

        if (player.CurrentEntry is { } now && !player.IsQueuePrivate && Reachable(now.Track))
        {
            var context = now.Context is { Kind: not PlaybackContextKind.Autoplay } c ? c : null;
            // Autoplay goes on after the album or playlist: that one is over.
            if (now.IsAutoplay) places.Add((new(ContinueListening.Kind.Over, ListOf(player.Queue.LastOrDefault(e => !e.IsAutoplay)?.Context), DateTimeOffset.UtcNow), noPlace));
            places.Add((new(ContinueListening.Kind.Now, ListOf(context), DateTimeOffset.UtcNow, now.Track),
                Show(context, now.Track, (player.CurrentIndex ?? 0) + 1, player.Queue.Count, () =>
                {
                    if (player.IsPlaying) M.ShowNowPlaying();
                    else
                    {
                        player.ForgetWhereLeft(now.Track);
                        M.Jump(now.Uid);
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
                places.Add((new(ContinueListening.Kind.Over, ListOf(source), kept.SavedAt), noPlace));
                source = null;
            }
            if (end == ContinueListening.End.Finished || !Reachable(at.Track)) continue;
            places.Add((new(ContinueListening.Kind.Queue, ListOf(source), kept.SavedAt, at.Track),
                Show(source, at.Track, kept.CurrentIndex + 1, kept.Queue.Count, () => M.PlayEarlierQueue(kept.Id, fromStart: true))));
        }
        foreach (var played in player.ListeningHistory)
            if (played.Context is { } list && CanOpen(list, offline, played.Track))
                places.Add((new(ContinueListening.Kind.History, ListOf(list), played.PlayedAt, played.Track), Show(list, played.Track, 0, 0, () => GoOn(list, played.Track))));

        foreach (var mix in withPinned ? M.Mixes.Sorted.Where(m => m.Pinned is not null) : [])
        {
            var songs = mix.Tracks.Where(t => t.IsPlayable && Reachable(t)).ToList();
            if (songs.Count == 0) continue;
            places.Add((new(ContinueListening.Kind.Pinned, ListOf(mix.Context), DateTimeOffset.UtcNow),
                new ContinuePlace(mix.Title, $"{L.T("Pinned")} · {L.F("%lld songs", mix.Tracks.Count)}", songs[0], () => M.Play(offline ? songs : mix.Tracks, mix.Context), mix)));
        }
        return [.. ContinueListening.Pick([.. places.Select(p => p.Place)], DateTimeOffset.UtcNow, limit).Select(i => places[i].Shown!)];
    }

    private static ContinuePlace Show(PlaybackContext? list, Track song, int place, int count, Action run)
    {
        var isList = list is not null && (list.Title.Length > 0 || list.Kind == PlaybackContextKind.LikedSongs);
        var parts = new List<string> { isList ? song.DisplayTitle : song.ArtistLine };
        if (count > 1) parts.Add(L.F("%lld of %lld", place, count));
        return new ContinuePlace(isList ? TitleOf(list!) : song.DisplayTitle, string.Join(" · ", parts.Where(p => p.Length > 0)), song, run);
    }

    private static string TitleOf(PlaybackContext list) => list.Kind switch
    {
        PlaybackContextKind.LikedSongs => L.T("Liked Songs"),
        PlaybackContextKind.Radio => list.Title.EndsWith("Radio", StringComparison.Ordinal) ? list.Title : L.F("%@ Radio", OpenMusic.Core.Support.TitleNoise.Display(list.Title)),
        _ => list.Title,
    };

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
        { Kind: PlaybackContextKind.Playlist, Id: { } id } when MixOf(id) is { } mix => mix.Tracks.Any(t => SongKey.Of(t) == SongKey.Of(song)) && (!offline || IsHere(song)),
        { Kind: PlaybackContextKind.LikedSongs } => !offline && M.LibraryProviders.Any(),
        { Kind: PlaybackContextKind.Album or PlaybackContextKind.Playlist, Provider: { } service, Id.Length: > 0 } =>
            !offline && M.Provider(service) is { } provider && (provider.IsSignedIn || AppModel.WorksSignedOut(service)),
        _ => false,
    };

    private Mix? MixOf(string context) =>
        context.StartsWith("mix:", StringComparison.Ordinal) && Guid.TryParse(context.AsSpan(4), out var id) ? M.Mixes.Get(id) : null;

    private void GoOn(PlaybackContext list, Track song)
    {
        M.Player.ForgetWhereLeft(song);
        if (list.Id is not { } id || MixOf(id) is not { } mix)
        {
            _ = M.GoOnAsync(list, song);
            return;
        }
        var songs = Platform.Current.IsOnline ? mix.Tracks : [.. mix.Tracks.Where(t => IsHere(t))];
        M.Play(songs, mix.Context, ContinueListening.IndexOf(song, songs) ?? 0);
    }

    /// <summary>What "Continue Listening" on the app's icon starts: the song in the player, else the newest place.</summary>
    public void ContinueNewest()
    {
        if (M.Player.CurrentEntry is not null) M.ResumeQueue();
        else if (Places(1, withPinned: false).FirstOrDefault() is { } newest) newest.Run();
        else M.Show(L.T("Nothing to continue yet"), "play.slash");
    }
}
