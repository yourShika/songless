using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Suggestions;

/// <summary>
/// "Continue Listening" on Home: the last places music was left at, from what this device remembers anyway: the queue in the
/// player, the earlier queues and the history. This is the part without a player: which of them are shown, and the order.
/// Port of Sources/SonglessLogic/ContinueListening.swift, the same rules.
/// </summary>
public static class ContinueListening
{
    /// <summary>So many places are shown, the pinned playlists with them.</summary>
    public const int Limit = 8;
    /// <summary>A song this long (seconds) is a mix or a set: one alone is a place to come back to.</summary>
    public const double LongSong = 15 * 60;
    /// <summary>A long one counts once this much was heard, and while as much is left.</summary>
    private const double Margin = 60;
    /// <summary>With less left than this the last song of a list counts as over.</summary>
    private const double Ending = 15;
    /// <summary>Nothing older comes from the history.</summary>
    private static readonly TimeSpan Oldest = TimeSpan.FromDays(60);

    /// <summary><see cref="Over"/>: no place itself. Its list was played to the end, so what the history says of it until
    /// then is none either. <see cref="Pinned"/>: a pinned playlist, which stays a place when it wasn't played for long or is
    /// over.</summary>
    public enum Kind { Now, Queue, History, Over, Pinned }

    /// <summary>Something that could be gone on with.</summary>
    /// <param name="List">The album or playlist it is in, as text; null when it is in none that can be opened again.</param>
    /// <param name="Song">The song it goes on with: two places at the same recording are one.</param>
    public readonly record struct Place(Kind Kind, string? List, DateTimeOffset At, Track? Song = null);

    /// <summary>Whether <paramref name="position"/> in a song is a place to come back to although it is the only song: a mix
    /// or a set that has begun and isn't over.</summary>
    public static bool IsLongPlace(double position, double? length) =>
        length is >= LongSong and var whole && position >= Margin && whole - position >= Margin;

    /// <summary>What has become of a kept queue's album or playlist.</summary>
    public enum End
    {
        /// <summary>It isn't over.</summary>
        None,
        /// <summary>Its songs are over and Autoplay had gone on: the place is the song's, not the list's.</summary>
        Autoplay,
        /// <summary>It was left when its last song was over.</summary>
        Finished,
    }

    /// <param name="isAutoplay">The song it was left at came from Autoplay.</param>
    /// <param name="isLast">None of its own songs comes after that one.</param>
    public static End EndOf(bool isAutoplay, bool isLast, double position, double? length)
    {
        if (isAutoplay) return End.Autoplay;
        // The player goes back to the last song's start at the end.
        return isLast && (position < 1 || length - position < Ending) ? End.Finished : End.None;
    }

    /// <summary>Where <paramref name="song"/> is in an album or playlist that was opened again: the song the listener chose,
    /// also when a stand-in played for it, else one of the same title and artist (a service can list a song under another
    /// id). Null: it isn't in it any more.</summary>
    public static int? IndexOf(Track song, IReadOnlyList<Track> songs)
    {
        int? First(Func<Track, bool> fits)
        {
            for (var i = 0; i < songs.Count; i++) if (fits(songs[i])) return i;
            return null;
        }
        var id = SongKey.Of(song);
        if (First(t => SongKey.Of(t) == id) is { } index) return index;
        if (SongMatching.Normalize(song.Title).Length == 0) return null;
        var key = ShuffleDiscovery.Key(song);
        return First(t => ShuffleDiscovery.Key(t) == key);
    }

    /// <summary>Which of <paramref name="places"/> are shown, in order: the one in the player first, then the newest. Each
    /// album or playlist once: the player's and a kept queue know the exact place, the history only the song. A history entry
    /// without a list is no place. Each song once as well, whichever service or list it was left in. Pinned playlists that aren't among those follow in the order given, where there is room up to
    /// <see cref="Limit"/>.</summary>
    public static List<int> Pick(IReadOnlyList<Place> places, DateTimeOffset now, int limit = Limit)
    {
        var lists = new HashSet<string>(StringComparer.Ordinal);
        var over = places.Where(p => p.Kind == Kind.Over).ToList();
        var order = Enumerable.Range(0, places.Count)
            .Where(i => places[i] switch
            {
                { Kind: Kind.Over or Kind.Pinned } => false,
                { Kind: Kind.History } place => place.List is not null && now - place.At < Oldest && !over.Any(o => o.List == place.List && place.At <= o.At),
                _ => true,
            })
            // What knows the exact place wins its list.
            .OrderBy(i => places[i].Kind).ThenByDescending(i => places[i].At)
            .Where(i => places[i].List is not { } list || lists.Add(list))
            .ToList();
        var again = SongsAgain(places, order);
        order = order.Where(i => !again.Contains(i))
            .OrderBy(i => places[i].Kind == Kind.Now ? 0 : 1).ThenByDescending(i => places[i].At).ThenBy(i => i)
            .Take(limit).ToList();
        var shown = order.Select(i => places[i].List).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var pinned = Enumerable.Range(0, places.Count).Where(i => places[i].Kind == Kind.Pinned && (places[i].List is not { } list || !shown.Contains(list)));
        return [.. order, .. pinned.Take(Math.Max(0, Limit - order.Count))];
    }

    /// <summary>The places at a recording another one of <paramref name="order"/> is at already: the player's stays, then the
    /// one in an album or playlist, then the newest.</summary>
    private static HashSet<int> SongsAgain(IReadOnlyList<Place> places, IReadOnlyList<int> order)
    {
        var at = order.Where(i => places[i].Song is not null).ToList();
        int Rank(int i) => places[i].Kind == Kind.Now ? 0 : places[i].List is not null ? 1 : 2;
        // A stand-in is the song it plays for.
        return [.. SameSongs.Recordings([.. at.Select(i => places[i].Song!.Chosen())]).Where(g => g.Count > 1)
            .SelectMany(g => g.Select(p => at[p]).OrderBy(Rank).ThenByDescending(i => places[i].At).ThenBy(i => i).Skip(1))];
    }
}
