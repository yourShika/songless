using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/SameSongs.swift; both run Fixtures/same-songs.json.

/// <summary>The same song more than once in a list, as Clean Up shows it and smart playlists count it.</summary>
public static class SameSongs
{
    /// <summary>Lengths this close (seconds) are the same recording (services round and trim differently).</summary>
    public const double SameLength = 3;

    /// <summary>What a list holds more than once; places in the list, each group in its order.</summary>
    /// <param name="Duplicates">The same recording: on several services, or released twice.</param>
    /// <param name="Versions">The same song in different recordings (live, remix, another length): one place for each
    /// recording.</param>
    public sealed record Found(IReadOnlyList<IReadOnlyList<int>> Duplicates, IReadOnlyList<IReadOnlyList<int>> Versions)
    {
        public bool IsEmpty => Duplicates.Count == 0 && Versions.Count == 0;
    }

    /// <summary>How much a song is worth keeping (<see cref="Best"/>): one that plays before all, then one that is on this
    /// device, then a liked one.</summary>
    /// <param name="isFailed">It can't be played, whatever its service says of it: its download failed because of the
    /// song.</param>
    public static int Worth(Track track, bool isDownloaded, bool isFailed, bool isLiked) =>
        (Plays(track, isDownloaded, isFailed) ? 4 : 0) + (isDownloaded ? 2 : 0) + (isLiked ? 1 : 0);

    /// <summary>What is on this device plays, whatever became of it since.</summary>
    public static bool Plays(Track track, bool isDownloaded, bool isFailed) => isDownloaded || track.IsPlayable && !isFailed;

    public static Found Find(IReadOnlyList<Track> tracks)
    {
        var recordings = Recordings(tracks);
        // The recordings again, by the song's name alone.
        var names = recordings.Select(r => NameOf(tracks[r[0]], tracks[r[0]].Id)).ToList();
        var groups = new List<List<int>>();
        var byBase = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i];
            if (!name.IsKnown) continue;
            if (!byBase.TryGetValue(name.Base, out var known)) byBase[name.Base] = known = [];
            var group = known.FindIndex(g => names[groups[g][0]].Artists.Overlaps(name.Artists));
            if (group >= 0)
            {
                groups[known[group]].Add(i);
                continue;
            }
            known.Add(groups.Count);
            groups.Add([i]);
        }
        return new Found([.. recordings.Where(r => r.Count > 1)],
            [.. groups.Where(g => g.Count > 1).Select(g => (IReadOnlyList<int>)[.. g.Select(i => recordings[i][0])])]);
    }

    /// <summary>Every song of the list once, as the places where it is. Two remixes, parts or versions by name are two
    /// songs; one whose name or artist says nothing is alone.</summary>
    public static IReadOnlyList<IReadOnlyList<int>> Recordings(IReadOnlyList<Track> tracks)
    {
        var groups = new List<List<int>>();
        var firsts = new List<(HashSet<string> Artists, double? Duration)>();
        var byKey = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            var id = track.Id;
            if (byId.TryGetValue(id, out var again))
            {
                groups[again].Add(i);
                continue;
            }
            var name = NameOf(track, id);
            var length = track.Duration is > 0 and var d ? d : (double?)null;
            var same = -1;
            if (name.IsKnown && byKey.TryGetValue(name.Key, out var candidates))
            {
                var at = candidates.FindIndex(g => firsts[g].Artists.Overlaps(name.Artists)
                    && (firsts[g].Duration is not { } a || length is not { } b || Math.Abs(a - b) <= SameLength));
                if (at >= 0) same = candidates[at];
            }
            if (same >= 0)
            {
                groups[same].Add(i);
                byId[id] = same;
                continue;
            }
            if (name.IsKnown)
            {
                if (!byKey.TryGetValue(name.Key, out var list)) byKey[name.Key] = list = [];
                list.Add(groups.Count);
            }
            byId[id] = groups.Count;
            groups.Add([i]);
            firsts.Add((name.Artists, length));
        }
        return groups;
    }

    /// <summary>The list with each song once across services (the library's songs): of a song on several services the copy
    /// worth most (<paramref name="worth"/>; the first of them when equal) stands where the song is first, the other services
    /// named in <c>Extra["alsoOn"]</c>. Copies on the kept one's own service stay rows of their own. Swift:
    /// <c>SameSongs.oneRow</c>.</summary>
    public static List<Track> OneRow(IReadOnlyList<Track> tracks, Func<Track, int> worth)
    {
        var put = new Dictionary<int, Track>();
        var gone = new HashSet<int>();
        foreach (var group in Recordings(tracks))
        {
            if (group.Count < 2) continue;
            var best = Best(group, p => worth(tracks[p]));
            var kept = tracks[best];
            var others = group.Where(p => p != best && tracks[p].Provider != kept.Provider).ToList();
            if (others.Count == 0) continue;
            var also = (kept.Extra.TryGetValue("alsoOn", out var had) ? had : "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (var place in others)
                if (!also.Contains(tracks[place].Provider.RawValue())) also.Add(tracks[place].Provider.RawValue());
            var extra = new Dictionary<string, string>(kept.Extra) { ["alsoOn"] = string.Join(',', also) };
            CopyBook[kept.Id] = [.. others.Select(p => tracks[p])];
            var first = Math.Min(best, others.Min());
            gone.UnionWith(others);
            gone.Add(best);
            gone.Remove(first);
            put[first] = kept with { Extra = extra };
        }
        return [.. Enumerable.Range(0, tracks.Count).Where(p => put.ContainsKey(p) || !gone.Contains(p)).Select(p => put.TryGetValue(p, out var t) ? t : tracks[p])];
    }

    /// <summary>The songs of <paramref name="more"/> that aren't a recording <paramref name="have"/> holds already, each once
    /// (Autoplay's next songs). A stand-in is the song it plays for. Swift: <c>SameSongs.notAmong</c>.</summary>
    public static List<Track> NotAmong(IReadOnlyList<Track> have, IReadOnlyList<Track> more) =>
        [.. Recordings([.. have.Concat(more).Select(t => t.Chosen())]).Where(g => g[0] >= have.Count).Select(g => more[g[0] - have.Count])];

    /// <summary>The later songs of a list that began as <see cref="OneRow"/> (its next pages): without those whose copy on
    /// another service is in <paramref name="have"/>, or before them, and plays. Copies on the same service stay, as they stay
    /// rows. Swift: <c>SameSongs.withoutCopies</c>.</summary>
    /// <param name="isHere">Given without a connection: whether a song is on this device. One that is goes only for a copy that
    /// is too.</param>
    public static List<Track> WithoutCopies(IReadOnlyList<Track> more, IReadOnlyList<Track> have, Func<Track, bool>? isHere = null)
    {
        List<Track> all = [.. have, .. more];
        if (more.Count == 0 || all.All(t => t.Provider == more[0].Provider)) return [.. more];
        var gone = new HashSet<int>();
        foreach (var group in Recordings(all))
            for (var i = 1; i < group.Count; i++)
            {
                var place = group[i];
                if (place < have.Count) continue;
                var here = isHere?.Invoke(all[place]) == true;
                if (group.Take(i).Any(p => !gone.Contains(p) && all[p].IsPlayable && all[p].Provider != all[place].Provider && (!here || isHere!(all[p])))) gone.Add(place);
            }
        return [.. more.Where((_, i) => !gone.Contains(have.Count + i))];
    }

    /// <summary>The ids of the songs <see cref="OneRow"/> leaves out, for what isn't shown as rows (downloads): nothing is
    /// noted for <see cref="Copies"/>. Swift: <c>SameSongs.leftOut</c>.</summary>
    public static HashSet<string> LeftOut(IReadOnlyList<Track> tracks, Func<Track, int> worth)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (tracks.Count == 0 || tracks.All(t => t.Provider == tracks[0].Provider)) return ids;
        foreach (var group in Recordings(tracks))
        {
            if (group.Count < 2) continue;
            var kept = tracks[Best(group, p => worth(tracks[p]))];
            ids.UnionWith(group.Where(p => tracks[p].Provider != kept.Provider).Select(p => tracks[p].Id));
        }
        return ids;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<Track>> CopyBook = new(StringComparer.Ordinal);

    /// <summary>The songs on other services a row of <see cref="OneRow"/> stands for (by the kept song's id), as last
    /// shown: taking the row out of Liked Songs takes them out too, or it would be back on the next load, from another
    /// service. Swift: <c>SameSongs.copies(of:)</c>.</summary>
    public static IReadOnlyList<Track> Copies(Track track) => CopyBook.TryGetValue(track.Id, out var copies) ? copies : [];

    /// <summary>The services a row also stands for (<see cref="OneRow"/>, a search's merged results).</summary>
    public static IReadOnlyList<ProviderId> AlsoOn(Track track) =>
        track.Extra.TryGetValue("alsoOn", out var also) ? [.. also.Split(',').Select(ProviderIdExtensions.Parse).OfType<ProviderId>()] : [];

    /// <summary>The place of the song to keep: the one worth most, the first of them when several are.</summary>
    public static int Best(IReadOnlyList<int> places, Func<int, int> worth)
    {
        var (best, most) = (places[0], worth(places[0]));
        foreach (var place in places.Skip(1))
            if (worth(place) is var value && value > most) (best, most) = (place, value);
        return best;
    }

    private readonly record struct Name(string Base, string Key, HashSet<string> Artists)
    {
        public bool IsKnown => Base.Length > 0 && Artists.Count > 0;
    }

    /// <summary>Names by the song's id, as worked out last: that takes far longer than comparing them, and the same songs
    /// are compared again and again (the queue for Autoplay, Liked Songs, Home).</summary>
    private static readonly Dictionary<string, (string Title, IReadOnlyList<ArtistRef> Artists, Name Name)> Names = new(StringComparer.Ordinal);
    private const int MostNames = 8000;

    /// <summary>Works the songs' names out ahead of time, off the UI thread: <see cref="NotAmong"/> with them is quick
    /// then. Swift: <c>SameSongs.learn</c>.</summary>
    public static void Learn(IReadOnlyList<Track> songs)
    {
        foreach (var song in songs.Select(s => s.Chosen())) NameOf(song, song.Id);
    }

    private static Name NameOf(Track track, string id)
    {
        lock (Names)
            if (Names.TryGetValue(id, out var known) && known.Title == track.Title
                && (ReferenceEquals(known.Artists, track.Artists) || known.Artists.Select(a => a.Name).SequenceEqual(track.Artists.Select(a => a.Name))))
                return known.Name;
        var name = NameOf(track);
        lock (Names)
        {
            if (Names.Count >= MostNames) Names.Clear();
            Names[id] = (track.Title, track.Artists, name);
        }
        return name;
    }

    private static Name NameOf(Track track)
    {
        var parts = SongMatching.Parts(SongMatching.OwnName(track.Title, track.Artists));
        var versions = string.Join(',', parts.Versions.Select(v => v.RawValue()).Order(StringComparer.Ordinal));
        var artists = track.Artists.SelectMany(a => SongMatching.Upload.Split(a.Name).Append(a.Name))
            .Select(n => SongMatching.Upload.Glued(SongMatching.Words(SongMatching.Fold(n)))).Where(n => n.Length > 0);
        return new Name(parts.Base, parts.Base + "|" + versions + "|" + parts.Which, artists.ToHashSet(StringComparer.Ordinal));
    }
}
