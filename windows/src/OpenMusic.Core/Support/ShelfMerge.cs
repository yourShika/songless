using OpenMusic.Core.Library;

namespace OpenMusic.Core.Support;

/// <summary>Home and New from several services (Swift: <c>ShelfMerge</c>; both run Fixtures/shelf-merge.json): their
/// shelves one after another, without the songs and releases a service before already shows. One service's own shelves stay
/// as it sent them (its charts may repeat its Listen Again), and playlists, artists and moods are left alone.</summary>
public static class ShelfMerge
{
    /// <param name="services">Each service's shelves, in the order the services are shown.</param>
    /// <returns>The shelves with the place of their service in <paramref name="services"/>; empty ones are left out.</returns>
    public static List<(int Service, Shelf Shelf)> Merge(IReadOnlyList<IReadOnlyList<Shelf>> services)
    {
        var tracks = new List<(int Service, Track Track, string Id)>();
        var albums = new List<(int Service, Album Album, string Id)>();
        for (var service = 0; service < services.Count; service++)
            foreach (var item in services[service].SelectMany(s => s.Items))
            {
                if (item is MediaItem.TrackItem { Track: var track }) tracks.Add((service, track, item.Id));
                else if (item is MediaItem.AlbumItem { Album: var album }) albums.Add((service, album, item.Id));
            }
        // What a service before has, by the ids of the copies that go.
        var gone = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in SameSongs.Recordings([.. tracks.Select(t => t.Track)]))
            gone.UnionWith(group.Where(p => tracks[p].Service > tracks[group[0]].Service).Select(p => tracks[p].Id));
        foreach (var group in SameReleases([.. albums.Select(a => a.Album)]))
            gone.UnionWith(group.Where(p => albums[p].Service > albums[group[0]].Service).Select(p => albums[p].Id));

        var merged = new List<(int, Shelf)>();
        for (var service = 0; service < services.Count; service++)
            foreach (var shelf in services[service])
            {
                var kept = shelf.Items.Any(i => gone.Contains(i.Id)) ? shelf with { Items = [.. shelf.Items.Where(i => !gone.Contains(i.Id))] } : shelf;
                if (kept.Items.Count > 0) merged.Add((service, kept));
            }
        return merged;
    }

    /// <summary>The list without releases another service's entry before already stands for.</summary>
    public static List<Album> OnceAcrossServices(IReadOnlyList<Album> albums)
    {
        var gone = new HashSet<int>();
        foreach (var group in SameReleases(albums)) gone.UnionWith(group.Where(p => albums[p].Provider != albums[group[0]].Provider));
        return [.. albums.Where((_, place) => !gone.Contains(place))];
    }

    /// <summary>Every release once, as the places where it is: the same whole title ("Album" and "Album (Deluxe)" are two), a
    /// shared artist, and both an album or both a single or EP. One without a title or artist is alone.</summary>
    public static IReadOnlyList<IReadOnlyList<int>> SameReleases(IReadOnlyList<Album> albums)
    {
        var groups = new List<List<int>>();
        var artists = new List<HashSet<string>>();
        var byKey = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < albums.Count; i++)
        {
            var album = albums[i];
            var title = string.Join(' ', SongMatching.Words(SongMatching.Fold(album.Title)));
            var names = album.Artists.Select(a => string.Join(' ', SongMatching.Words(SongMatching.Fold(a.Name)))).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
            var isKnown = title.Length > 0 && names.Count > 0;
            var key = title + (album.Kind is AlbumKind.Single or AlbumKind.Ep ? "|single" : "");
            if (isKnown && byKey.TryGetValue(key, out var known) && known.FindIndex(g => artists[g].Overlaps(names)) is var at and >= 0)
            {
                groups[known[at]].Add(i);
                continue;
            }
            if (isKnown)
            {
                if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = [];
                list.Add(groups.Count);
            }
            groups.Add([i]);
            artists.Add(names);
        }
        return groups;
    }
}
