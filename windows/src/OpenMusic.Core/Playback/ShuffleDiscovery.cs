using OpenMusic.Core.Support;

namespace OpenMusic.Core;

/// <summary>Off, Shuffle, and Shuffle &amp; Discover (<see cref="ShuffleDiscovery"/>).</summary>
public enum ShuffleMode { Off, On, Discover }

/// <summary>
/// Shuffle &amp; Discover: after every one or two songs of the shuffled queue comes one that isn't in it but fits it. The
/// songs come from the radios of the queue's own songs (never at random); the more of those radios name a song, the better
/// it fits. This is the part without a player: which songs to take and where they go (<see cref="PlayerController"/> asks
/// for the radios and puts them in). Port of Sources/SonglessLogic/ShuffleDiscovery.swift.
/// </summary>
public sealed class ShuffleDiscovery
{
    /// <summary>What a place in Up Next holds.</summary>
    public enum Place
    {
        /// <summary>A song of the album or playlist, or one Autoplay added after them.</summary>
        Own,
        /// <summary>Added with Play Next or Add to Queue: discoveries never go between those, and they don't count.</summary>
        Queued,
        Discovery,
    }

    /// <summary>Discoveries kept ready in Up Next.</summary>
    public const int Ahead = 3;
    /// <summary>Songs taken from one radio before another song's is asked, so the picks follow the whole queue.</summary>
    public const int PerRadio = 3;

    private sealed record Candidate(Track Track, int Votes, int Rank);

    private readonly Dictionary<string, Candidate> _candidates = new(StringComparer.Ordinal);
    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);
    private readonly HashSet<string> _asked = new(StringComparer.Ordinal);
    private int _takenSinceRadio;

    /// <summary>The same song however it was uploaded: its title without extras, and its first artist.</summary>
    public static string Key(Track track) => SongMatching.Normalize(track.Title) + "|" + Artist(track);

    private static string Artist(Track? track) => SongMatching.Normalize(track?.Artists.FirstOrDefault()?.Name ?? "");

    /// <summary>Where discoveries go in Up Next: before these offsets, each after one or two own songs.</summary>
    /// <param name="upNext">What Up Next holds.</param>
    /// <param name="since">Own songs since the last discovery, the current one included.</param>
    /// <param name="gap">Songs until the next discovery (one or two, by chance).</param>
    public static List<int> Spots(IReadOnlyList<Place> upNext, int since, Func<int> gap)
    {
        var spots = new List<int>();
        var ready = 0;
        var target = gap();
        for (var offset = 0; offset < upNext.Count && ready < Ahead; offset++)
        {
            if (upNext[offset] == Place.Discovery)
            {
                ready++;
                since = 0;
                target = gap();
            }
            else if (upNext[offset] == Place.Own)
            {
                // A discovery already waiting after this song stays the next one.
                if (since >= target && (since >= 2 || offset + 1 >= upNext.Count || upNext[offset + 1] != Place.Discovery))
                {
                    spots.Add(offset);
                    ready++;
                    since = 0;
                    target = gap();
                }
                since++;
            }
        }
        return spots;
    }

    /// <summary>True when the songs known so far have served enough places, or there are none.</summary>
    public bool WantsRadio => _candidates.Count == 0 || _takenSinceRadio >= PerRadio;

    /// <summary>Drops the songs <paramref name="unwanted"/> names from what radios brought so far (they aren't to be
    /// suggested any more).</summary>
    public void Forget(Func<Track, bool> unwanted)
    {
        foreach (var (key, candidate) in _candidates.ToList())
            if (unwanted(candidate.Track)) _candidates.Remove(key);
    }

    /// <summary>The first of <paramref name="seeds"/> whose radio wasn't asked yet, and remembers it as asked. Null when
    /// all were; they may be asked again after that. A copy that came into the queue since is the song it plays for.</summary>
    public Track? NextSeed(IEnumerable<Track> seeds)
    {
        foreach (var seed in seeds)
            if (_asked.Add(SongKey.Of(seed)))
                return seed;
        _asked.Clear();
        return null;
    }

    /// <summary>Takes in a song's radio. Returns how many of its songs can be taken (not too short or long for a song).</summary>
    public int Add(IReadOnlyList<Track> radio)
    {
        var usable = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var rank = 0; rank < radio.Count; rank++)
        {
            var track = radio[rank];
            if (!track.IsPlayable || track.Duration is < 45 or > 720) continue;
            var key = Key(track);
            if (_taken.Contains(key) || !seen.Add(key)) continue;
            usable++;
            _candidates[key] = _candidates.TryGetValue(key, out var known)
                ? known with { Votes = known.Votes + 1, Rank = Math.Min(known.Rank, rank) }
                : new Candidate(track, 1, rank);
        }
        if (usable > 0) _takenSinceRadio = 0;
        return usable;
    }

    /// <summary>The best song for a place between <paramref name="before"/> and <paramref name="after"/>, or null when none
    /// is left. Never one in <paramref name="queue"/> or <paramref name="heard"/>, and one by another artist than its
    /// neighbors if there is one.</summary>
    public Track? Take(Track? before, Track? after, IReadOnlyList<Track> queue, IReadOnlyList<Track> heard)
    {
        var known = queue.Concat(heard).ToList();
        var keys = known.Select(Key).ToHashSet(StringComparer.Ordinal);
        var ids = known.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (key, candidate) in _candidates.ToList())
            if (keys.Contains(key) || ids.Contains(candidate.Track.Id)) _candidates.Remove(key);
        if (_candidates.Count == 0) return null;
        var neighbors = new HashSet<string>(StringComparer.Ordinal);
        if (before is not null) neighbors.Add(Artist(before));
        if (after is not null) neighbors.Add(Artist(after));
        int Score(Candidate c) => c.Votes * 20 - c.Rank - (neighbors.Contains(Artist(c.Track)) ? 100 : 0);
        var best = _candidates.OrderByDescending(c => Score(c.Value)).ThenBy(c => c.Key, StringComparer.Ordinal).First();
        _candidates.Remove(best.Key);
        _taken.Add(best.Key);
        _takenSinceRadio++;
        return best.Value.Track;
    }
}
