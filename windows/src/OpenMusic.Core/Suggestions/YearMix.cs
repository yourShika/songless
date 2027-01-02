using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Suggestions;

/// <summary>
/// "Your 2026 Mix" (Home › For You, in December): the songs played most this year, over every service. Each service has its
/// share, so one that is heard a lot doesn't fill it alone, and the services take turns in it. From the plays only, nobody
/// is asked; the same plays always give the same mix. Port of Sources/SonglessLogic/YearMix.swift, the same rules.
/// </summary>
public static class YearMix
{
    public const int Size = 50;
    /// <summary>With fewer songs there is no mix yet.</summary>
    public const int Minimum = 10;
    /// <summary>At most so many songs of an artist while there are others.</summary>
    public const int PerArtist = 4;

    /// <summary>The year Home offers the mix of: this one in December, else null.</summary>
    public static int? Year(DateTimeOffset now, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTime(now, zone ?? TimeZoneInfo.Local) is { Month: 12, Year: var year } ? year : null;

    private sealed class Copy(Track track)
    {
        public Track Track = track;
        public int Plays;
        public DateTimeOffset Last;
    }

    private sealed class Song(string key)
    {
        public readonly string Key = key;
        public readonly Dictionary<string, Copy> Copies = new(StringComparer.Ordinal);
        public int Plays;
        public DateTimeOffset Last;
        /// <summary>The copy heard most, then the one heard last.</summary>
        public Track Track = null!;
    }

    /// <summary>The songs of <paramref name="year"/>'s mix in their order; empty when there are fewer than
    /// <see cref="Minimum"/>.</summary>
    /// <param name="plays">Oldest first or not.</param>
    /// <param name="services">The services whose songs play here now and are shown, and the listener's own files.</param>
    public static List<Track> Songs(IEnumerable<PlayLog.Play> plays, int year, IReadOnlySet<ProviderId> services, SuggestionBlocks? blocks = null,
        TimeZoneInfo? zone = null)
    {
        blocks ??= SuggestionBlocks.None;
        var span = RecapSpan.Year(year);
        var (start, end) = (span.Start(zone), span.End(zone));
        var songs = new Dictionary<string, Song>(StringComparer.Ordinal);
        // What a song of the log is here, once for all its plays; null: nothing for the mix.
        var known = new Dictionary<string, (Song Song, Copy Copy)?>(StringComparer.Ordinal);
        (Song, Copy)? Look(Track listed)
        {
            // Not the copy that played for it, unless only that one can play here now.
            var track = listed.Chosen() is var chosen && services.Contains(chosen.Provider) ? chosen : listed;
            if (!DailyMix.Fits(track) || !services.Contains(track.Provider) || blocks.Blocks(track)) return null;
            // A title of signs alone ("÷") says nothing about which song it is.
            var key = SongMatching.Normalize(track.Title).Length == 0 ? track.Id : ShuffleDiscovery.Key(track);
            if (!songs.TryGetValue(key, out var song)) songs[key] = song = new Song(key);
            if (!song.Copies.TryGetValue(track.Id, out var copy)) song.Copies[track.Id] = copy = new Copy(track);
            return (song, copy);
        }
        foreach (var play in plays)
        {
            if (play.At < start || play.At >= end) continue;
            if (!known.TryGetValue(play.Track.Id, out var found)) known[play.Track.Id] = found = Look(play.Track);
            if (found is not var (song, copy)) continue;
            song.Plays++;
            copy.Plays++;
            if (play.At > song.Last) song.Last = play.At;
            if (play.At > copy.Last) copy.Last = play.At;
        }
        foreach (var song in songs.Values)
            song.Track = song.Copies.Values.OrderByDescending(c => c.Plays).ThenByDescending(c => c.Last).ThenBy(c => c.Track.Id, StringComparer.Ordinal).First().Track;

        var ranked = songs.Values.OrderByDescending(s => s.Plays).ThenByDescending(s => s.Last).ThenBy(s => s.Key, StringComparer.Ordinal).ToList();
        if (ranked.Count < Minimum) return [];
        var artists = new Dictionary<string, int>(StringComparer.Ordinal);
        var wanted = new List<Song>();
        var spare = new List<Song>();
        foreach (var song in ranked)
        {
            var count = artists[Artist(song.Track)] = artists.GetValueOrDefault(Artist(song.Track)) + 1;
            (count <= PerArtist ? wanted : spare).Add(song);
        }

        // Each service's own favorites first (a song heard once is none), then whatever was heard most.
        var share = Size / (wanted.Select(s => s.Track.Provider).Distinct().Count() + 1);
        var taken = wanted.GroupBy(s => s.Track.Provider).SelectMany(g => g.Where(s => s.Plays > 1).Take(share)).ToHashSet();
        foreach (var song in wanted.Concat(spare))
        {
            if (taken.Count >= Size) break;
            taken.Add(song);
        }

        // Every service spread over the whole mix, its favorites first.
        var waiting = ranked.Where(taken.Contains).Select((song, rank) => (song.Track, Rank: rank)).GroupBy(s => s.Track.Provider)
            .SelectMany(g => g.Select((s, i) => (s.Track, s.Rank, Place: (2 * i + 1) / (double)g.Count())))
            .OrderBy(s => s.Place).ThenBy(s => s.Rank).Select(s => s.Track).ToList();
        var mix = new List<Track>();
        while (waiting.Count > 0)
        {
            // The same artist never twice in a row while there is another song.
            var last = mix.Count > 0 ? Artist(mix[^1]) : null;
            var at = Math.Max(0, waiting.FindIndex(t => Artist(t) != last));
            mix.Add(waiting[at]);
            waiting.RemoveAt(at);
        }
        return mix;
    }

    private static string Artist(Track track) => SongMatching.Normalize(track.Artists.FirstOrDefault()?.Name ?? "");
}
