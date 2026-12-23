using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>What was heard, each recording once, whichever services it was heard on (Swift: <c>HeardOnce</c>; both run
/// Fixtures/heard-once.json). Only for showing: History keeps every song, and every play counts.</summary>
public static class HeardOnce
{
    /// <param name="Shown">The place of the copy to show: the Main Service's, else the one heard last.</param>
    /// <param name="Places">Everything the row stands for, newest first.</param>
    public sealed record Row(int Shown, IReadOnlyList<int> Places);

    /// <summary>The rows of one day of History, <paramref name="songs"/> newest first. A stand-in is the song it plays
    /// for.</summary>
    public static IReadOnlyList<Row> Rows(IReadOnlyList<Track> songs, ProviderId? main) =>
        [.. SameSongs.Recordings([.. songs.Select(s => s.Chosen())]).Select(places => new Row(Copy(places, p => songs[p].Provider, main), places))];

    /// <summary>Something for the Recently Played shelf.</summary>
    /// <param name="Tile">The album or playlist it was played from, or the song itself.</param>
    /// <param name="IsRemembered">A service remembers it: its album is shown in the song's place.</param>
    public sealed record Heard(Track Song, MediaItem Tile, bool IsRemembered = false);

    /// <summary>The Recently Played shelf: albums, playlists and songs, none of them twice. A song that stands there isn't
    /// shown again from another service, and neither is a release.</summary>
    /// <param name="heard">In the order shown: heard here, then what the services remember.</param>
    public static List<MediaItem> Shelf(IReadOnlyList<Heard> heard, ProviderId? main, int limit)
    {
        var tiles = new List<MediaItem>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        // The tiles of songs by their place; the other ones (a list played here) stand for themselves.
        var songs = new Dictionary<int, MediaItem>();
        var again = new HashSet<int>();
        foreach (var places in SameSongs.Recordings([.. heard.Select(h => h.Song.Chosen())]))
        {
            var own = places.Where(p => heard[p].IsRemembered || heard[p].Tile is MediaItem.TrackItem).ToList();
            if (own.Count == 0) continue;
            var copy = heard[Copy(own, p => heard[p].Song.Provider, main)];
            // Heard here as a song, it stays one.
            songs[own[0]] = heard[own[0]].IsRemembered ? copy.Tile : MediaItem.Of(copy.Song);
            again.UnionWith(own.Skip(1));
        }
        for (var place = 0; place < heard.Count; place++)
            if (!again.Contains(place) && (songs.TryGetValue(place, out var song) ? song : heard[place].Tile) is var tile && ids.Add(tile.Id)) tiles.Add(tile);

        // Comparing releases takes a while: not those that are far from being shown.
        tiles = [.. tiles.Take(3 * limit)];
        var albums = tiles.Index().Where(t => t.Item is MediaItem.AlbumItem).Select(t => (At: t.Index, ((MediaItem.AlbumItem)t.Item).Album)).ToList();
        var gone = new HashSet<int>();
        foreach (var places in ShelfMerge.SameReleases([.. albums.Select(a => a.Album)]))
        {
            var kept = albums[Copy(places, p => albums[p].Album.Provider, main)];
            var others = places.Where(p => albums[p].Album.Provider != kept.Album.Provider).ToList();
            if (others.Count == 0) continue;
            gone.UnionWith(others.Select(p => albums[p].At));
            var first = albums[places[0]].At;
            if (gone.Remove(first)) gone.Add(kept.At);
            tiles[first] = MediaItem.Of(kept.Album);
        }
        return [.. tiles.Where((_, at) => !gone.Contains(at)).Take(limit)];
    }

    private static int Copy(IReadOnlyList<int> places, Func<int, ProviderId> service, ProviderId? main)
    {
        foreach (var place in places)
            if (service(place) == main) return place;
        return places[0];
    }
}
