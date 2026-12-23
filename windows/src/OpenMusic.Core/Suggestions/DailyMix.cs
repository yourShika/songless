using System.Globalization;
using System.Text;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Suggestions;

/// <summary>
/// "Your Mix": one list of songs a day, over every service. About two thirds are songs the listener knows (heard lately,
/// liked, in their playlists), the rest are new ones from the radios of some of them. This is the part without a service:
/// which songs are taken, whose radios are asked, and the order. By chance, but the same day and the same songs always give
/// the same mix. Port of Sources/SonglessLogic/DailyMix.swift, the same rules and the same chance.
/// </summary>
public static class DailyMix
{
    public const int Size = 40;
    /// <summary>New songs at most.</summary>
    public const int NewSongs = 13;
    /// <summary>With fewer songs the listener knows there is no mix yet.</summary>
    public const int Minimum = 5;
    /// <summary>So many radios are asked for new songs, one after the other.</summary>
    public const int SeedCount = 6;
    private const int PerArtist = 3;

    /// <summary>A song heard, and when.</summary>
    public readonly record struct Heard(Track Track, DateTimeOffset At);

    /// <summary>What is known on this device.</summary>
    /// <param name="Listed">The songs of the listener's own playlists.</param>
    public sealed record Source(IReadOnlyList<Heard> Heard, IReadOnlyList<Track> Liked, IReadOnlyList<Track> Listed)
    {
        /// <summary>The songs the listener has or heard, by <see cref="ShuffleDiscovery.Key"/>.</summary>
        public HashSet<string> Keys() =>
            Heard.Select(h => h.Track).Concat(Liked).Concat(Listed).Select(ShuffleDiscovery.Key).ToHashSet(StringComparer.Ordinal);
    }

    public sealed record Result(IReadOnlyList<Track> Tracks, IReadOnlyList<string> Fresh);

    /// <summary>The day a moment belongs to, as <c>2026-03-14</c>: a new one starts at four in the morning, so the mix
    /// doesn't change under somebody still listening at midnight.</summary>
    /// <param name="date">In the listener's time zone.</param>
    public static string Day(DateTimeOffset date) => date.AddHours(-4).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed class Song(Track track)
    {
        public Track Track = track;
        public DateTimeOffset? Last;
        public int Plays;
        public bool IsLiked;
        public bool IsListed;

        public int Weight(DateTimeOffset now)
        {
            var weight = 1 + Math.Min(Plays, 8) * 2;
            if (IsLiked) weight += 5;
            if (IsListed) weight += 2;
            var days = (now - Last)?.TotalDays;
            if (days < 180) weight += 2;
            if (IsLiked && days is null or > 60) weight += 3;
            return weight;
        }
    }

    /// <summary>The known songs of <paramref name="day"/>'s mix, as many as it could need, most wanted first: what is heard a
    /// lot these weeks, what is liked, and liked songs that weren't heard for a while. At most three of an artist while there
    /// are others.</summary>
    /// <param name="services">The services that can play here now.</param>
    /// <param name="avoid">Keys of yesterday's songs; they only come back when there is too little else.</param>
    /// <param name="main">The service whose copy of a song is taken when it is known on several (Main Service).</param>
    public static List<Track> Familiar(Source source, string day, DateTimeOffset now, IReadOnlySet<ProviderId> services,
        IReadOnlySet<string>? avoid = null, SuggestionBlocks? blocks = null, ProviderId? main = null)
    {
        blocks ??= SuggestionBlocks.None;
        var songs = new Dictionary<string, Song>(StringComparer.Ordinal);
        Song? Take(Track listed, out Track track)
        {
            // Not the copy that played for it, unless only that one can play here now.
            track = listed.Chosen() is var chosen && services.Contains(chosen.Provider) ? chosen : listed;
            if (!Fits(track) || !services.Contains(track.Provider) || blocks.Blocks(track)) return null;
            var key = ShuffleDiscovery.Key(track);
            if (!songs.TryGetValue(key, out var song)) songs[key] = song = new Song(track);
            else if (track.Provider == main && song.Track.Provider != main) song.Track = track;
            return song;
        }
        foreach (var (heard, at) in source.Heard)
        {
            if (Take(heard, out var track) is not { } song) continue;
            // As it was heard last, the main service's copy before the others.
            if (song.Last is not { } last || at > last)
            {
                if (track.Provider == main || song.Track.Provider != main) song.Track = track;
                song.Last = at;
            }
            if (now - at < TimeSpan.FromDays(30)) song.Plays++;
        }
        foreach (var track in source.Liked)
            if (Take(track, out _) is { } song) song.IsLiked = true;
        foreach (var track in source.Listed)
            if (Take(track, out _) is { } song) song.IsListed = true;

        var pool = songs.Select(s => (s.Key, s.Value.Track, Weight: s.Value.Weight(now))).OrderBy(s => s.Key, StringComparer.Ordinal).ToList();
        if (avoid is { Count: > 0 } && pool.Where(s => !avoid.Contains(s.Key)).ToList() is { Count: >= Size - NewSongs } others) pool = others;

        var chance = new DayChance(day);
        var total = pool.Sum(s => s.Weight);
        var picked = new List<Track>();
        var spare = new List<Track>();
        var artists = new Dictionary<string, int>(StringComparer.Ordinal);
        while (picked.Count < Size && pool.Count > 0)
        {
            var at = chance.Next(total);
            var index = 0;
            while (at >= pool[index].Weight) at -= pool[index++].Weight;
            var song = pool[index];
            pool.RemoveAt(index);
            total -= song.Weight;
            var artist = Artist(song.Track);
            var count = artists.GetValueOrDefault(artist);
            if (count < PerArtist)
            {
                artists[artist] = count + 1;
                picked.Add(song.Track);
            }
            else spare.Add(song.Track);
        }
        return picked.Concat(spare).Take(Size).ToList();
    }

    /// <summary>The known songs when only some services are shown (Only This Service), and the services the new ones may come
    /// from. Too few for a whole mix, the songs of the other services that play here fill it up, after the shown ones; the new
    /// ones stay the shown services', unless nothing at all is known of those.</summary>
    /// <param name="shown">The services whose music is suggested.</param>
    /// <param name="playing">Every service that can play here now.</param>
    public static (List<Track> Songs, IReadOnlySet<ProviderId> NewFrom) Familiar(Source source, string day, DateTimeOffset now, IReadOnlySet<ProviderId> shown,
        IReadOnlySet<ProviderId> playing, IReadOnlySet<string>? avoid = null, SuggestionBlocks? blocks = null, ProviderId? main = null)
    {
        var songs = Familiar(source, day, now, shown, avoid, blocks, main);
        if (songs.Count >= Size - NewSongs || playing.IsSubsetOf(shown)) return (songs, shown);
        var keys = songs.Select(ShuffleDiscovery.Key).ToHashSet(StringComparer.Ordinal);
        var others = Familiar(source, day, now, playing, avoid, blocks, main).Where(t => !keys.Contains(ShuffleDiscovery.Key(t))).ToList();
        return ([.. songs.Concat(SameSongs.NotAmong(songs, others)).Take(Size)], songs.Count > 0 ? shown : playing);
    }

    /// <summary>Whose radios bring the new songs: the most wanted known songs, one per artist, the services by turns.</summary>
    /// <param name="services">The services that can be asked now.</param>
    public static List<Track> Seeds(IReadOnlyList<Track> familiar, IReadOnlySet<ProviderId> services)
    {
        var artists = new HashSet<string>(StringComparer.Ordinal);
        var lists = familiar.Where(t => services.Contains(t.Provider) && artists.Add(Artist(t))).GroupBy(t => t.Provider).Select(g => new Queue<Track>(g)).ToList();
        var seeds = new List<Track>();
        while (seeds.Count < SeedCount && lists.Any(l => l.Count > 0))
            foreach (var list in lists)
                if (seeds.Count < SeedCount && list.TryDequeue(out var next)) seeds.Add(next);
        return seeds;
    }

    /// <summary>The mix: two known songs, then a new one, and so on; with little history as many new ones as known ones. The
    /// same artist never twice in a row while there is another song. Null when there is too little to make one.</summary>
    /// <param name="known">What the listener has or heard (<see cref="Source.Keys"/>) and yesterday's songs: none of it is
    /// new.</param>
    /// <param name="radios">What the radios of <see cref="Seeds"/> brought.</param>
    public static Result? Arrange(IReadOnlyList<Track> familiar, IEnumerable<IReadOnlyList<Track>> radios, IReadOnlySet<string> known, string day,
        IReadOnlySet<ProviderId> services, SuggestionBlocks? blocks = null)
    {
        if (familiar.Count < Minimum) return null;
        blocks ??= SuggestionBlocks.None;
        var discovery = new ShuffleDiscovery();
        foreach (var radio in radios)
            discovery.Add(radio.Where(t => services.Contains(t.Provider) && !blocks.Blocks(t) && !known.Contains(ShuffleDiscovery.Key(t))).ToList());
        var wanted = Math.Min(NewSongs, familiar.Count);
        var fresh = new List<Track>();
        while (fresh.Count < wanted && discovery.Take(fresh.Count > 0 ? fresh[^1] : null, null, familiar, []) is { } next) fresh.Add(next);

        var waiting = familiar.Take(Size - fresh.Count).ToList();
        var chance = new DayChance(day + " order");
        for (var i = waiting.Count - 1; i > 0; i--)
        {
            var j = chance.Next(i + 1);
            (waiting[i], waiting[j]) = (waiting[j], waiting[i]);
        }
        // So many known ones between two new ones.
        var gap = fresh.Count == 0 ? int.MaxValue : Math.Clamp(waiting.Count / fresh.Count, 1, 2);
        var tracks = new List<Track>();
        void Next(List<Track> list)
        {
            var last = tracks.Count > 0 ? Artist(tracks[^1]) : null;
            var at = Math.Max(0, list.FindIndex(t => Artist(t) != last));
            tracks.Add(list[at]);
            list.RemoveAt(at);
        }
        var fresher = fresh.ToList();
        var since = 0;
        while (waiting.Count > 0 || fresher.Count > 0)
        {
            if (fresher.Count > 0 && (since >= gap || waiting.Count == 0))
            {
                Next(fresher);
                since = 0;
            }
            else
            {
                Next(waiting);
                since++;
            }
        }
        return new Result(tracks, fresh.Select(t => t.Id).ToList());
    }

    /// <summary>Something to play in a mix of songs: not an hour's set, not a jingle, and more than a name from an
    /// import.</summary>
    internal static bool Fits(Track track) =>
        track.IsPlayable && !track.IsNameOnly && track.Duration is not (< 45 or > 720);

    private static string Artist(Track track) => SongMatching.Normalize(track.Artists.FirstOrDefault()?.Name ?? "");
}

/// <summary>Your Mix once more on its day: the listener changed the Main Service, and the day's mix has songs that isn't
/// showing. Once for each change, and only in place of the mix that was there then: one that came from another device since
/// stays, so two devices never replace each other's by turns. Port of Sources/SonglessLogic/DailyMix.swift.</summary>
public sealed class DailyMixAgain
{
    private (string Day, long At)? _wanted;
    private (string Day, long At, MainService Choice)? _made;

    /// <summary>The listener chose <paramref name="choice"/>.</summary>
    /// <param name="at">When the day's mix was written; null: there is none yet.</param>
    /// <param name="mix">Its songs.</param>
    public void Changed(MainService choice, string day, long? at, IEnumerable<Track> mix) =>
        // One made here for the same choice couldn't do without the others' songs.
        _wanted = at is { } written && _made != (day, written, choice) && mix.Any(t => !choice.Shows(t.Provider)) ? (day, written) : null;

    /// <summary>The mix written at <paramref name="at"/> is to be replaced.</summary>
    public bool IsWanted(string day, long? at) => at is { } written && _wanted == (day, written);

    /// <summary>The day's mix was made here, for <paramref name="choice"/>.</summary>
    public void Made(MainService choice, string day, long? at)
    {
        _wanted = null;
        _made = at is { } written ? (day, written, choice) : null;
    }
}

/// <summary>Chance that is the same for the same text on every device (SplitMix64).</summary>
internal struct DayChance
{
    private ulong _state;

    public DayChance(string text)
    {
        // FNV-1a
        _state = 0xcbf2_9ce4_8422_2325;
        foreach (var b in Encoding.UTF8.GetBytes(text)) _state = unchecked((_state ^ b) * 0x100_0000_01b3);
    }

    /// <summary>0 up to, not including, <paramref name="bound"/>.</summary>
    public int Next(int bound)
    {
        unchecked
        {
            _state += 0x9e37_79b9_7f4a_7c15;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xbf58_476d_1ce4_e5b9;
            z = (z ^ (z >> 27)) * 0x94d0_49bb_1331_11eb;
            z ^= z >> 31;
            return (int)(z % (ulong)Math.Max(1, bound));
        }
    }
}

/// <summary>Days as <c>2026-03-14</c>: they compare as text, and count.</summary>
public static class DayText
{
    /// <summary>Days since 1970, null when <paramref name="text"/> doesn't start with a whole date (a service that only says
    /// the year).</summary>
    public static int? Number(string? text) =>
        text is { Length: >= 10 } && DateOnly.TryParseExact(text.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day.DayNumber - new DateOnly(1970, 1, 1).DayNumber : null;
}
