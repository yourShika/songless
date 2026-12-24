using OpenMusic.Core.Support;

namespace OpenMusic.Core.Suggestions;

/// <summary>
/// What the listener doesn't want suggested any more ("Don't Suggest Again"): songs and artists. It only concerns what
/// Songless picks by itself (Autoplay, radio, Shuffle &amp; Discover, Your Mix, Finds, New Releases); the listener's own
/// playlists and a song they choose themselves play as ever. Port of Sources/SonglessLogic/SuggestionBlocks.swift, the
/// same rules.
/// </summary>
public sealed class SuggestionBlocks
{
    internal const string SongPrefix = "song:";
    internal const string ArtistPrefix = "artist:";

    public static SuggestionBlocks None { get; } = new([]);

    private readonly HashSet<string> _songs = new(StringComparer.Ordinal);
    /// <summary>The same songs by title and artist, so another service's copy isn't suggested either.</summary>
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _artists = new(StringComparer.Ordinal);

    /// <param name="records">The ids of the collection "block", each with its song where the record carries one.</param>
    public SuggestionBlocks(IEnumerable<(string Id, Track? Track)> records)
    {
        foreach (var (id, track) in records)
        {
            if (id.StartsWith(SongPrefix, StringComparison.Ordinal))
            {
                _songs.Add(id[SongPrefix.Length..]);
                if (track is not null && KeyOf(track) is { } key) _keys.Add(key);
            }
            else if (id.StartsWith(ArtistPrefix, StringComparison.Ordinal)) _artists.Add(id[ArtistPrefix.Length..]);
        }
    }

    public bool IsEmpty => _songs.Count == 0 && _artists.Count == 0;

    /// <summary>The record id of a blocked song.</summary>
    public static string IdOf(Track song) => SongPrefix + SongKey.Of(song);

    /// <summary>The record id of a blocked artist: the name is what the services share. Null for a name without anything in
    /// it.</summary>
    public static string? IdOfArtist(string name) => ArtistKey(name) is { } key ? ArtistPrefix + key : null;

    /// <summary>Whether this is never to be suggested: the song itself (on any service), or a song of a blocked artist, also
    /// one they only take part in.</summary>
    public bool Blocks(Track track)
    {
        if (IsEmpty) return false;
        if (_songs.Contains(track.Id) || _songs.Contains(SongKey.Of(track))) return true;
        if (_keys.Count > 0 && KeyOf(track) is { } key && _keys.Contains(key)) return true;
        return _artists.Count > 0 && track.Artists.Any(a => BlocksArtist(a.Name));
    }

    public bool BlocksArtist(string name) => ArtistKey(name) is { } key && _artists.Contains(key);

    private static string? KeyOf(Track track) => SongMatching.Normalize(track.Title).Length == 0 ? null : ShuffleDiscovery.Key(track);

    /// <summary>"!!!" and the like have no letters left after normalizing: they count as written. Short enough for a
    /// record's id.</summary>
    internal static string? ArtistKey(string name)
    {
        var normal = SongMatching.SavedName(name);
        var key = normal.Length == 0 ? name.Trim().ToLowerInvariant() : normal;
        return key.Length == 0 ? null : key.Length <= 60 ? key : key[..60];
    }
}
