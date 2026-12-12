namespace OpenMusic.Core.Support;

// Port of Sources/SonglessLogic/SongVersions.swift, with the same cases in Fixtures/song-versions.json.

/// <summary>Other Versions: what else there is of a song (remixes, live, acoustic, sped up and slowed, instrumental,
/// covers), told apart by the version words in the titles (<see cref="SongMatching"/>).</summary>
public static class SongVersions
{
    /// <summary>In the order of the page. Original: the plain song, when the one asked about is a version itself. Other:
    /// demos, extended mixes and radio edits.</summary>
    public enum Group { Original, Remix, Live, Acoustic, Speed, Instrumental, Cover, Other }

    public sealed record Section(Group Group, IReadOnlyList<Track> Tracks);

    /// <summary>What a search for more of a group adds to the song's name.</summary>
    public static string SearchWord(Group group) => group switch
    {
        Group.Remix => "remix", Group.Live => "live", Group.Acoustic => "acoustic", Group.Speed => "sped up",
        Group.Instrumental => "instrumental", Group.Cover => "cover", Group.Other => "extended", _ => "",
    };

    /// <summary>The name alone with the main artist; with the group's word for a search for more of that group.</summary>
    public static string Query(Track song, Group? more = null) =>
        string.Join(' ', new[] { SongMatching.SecondQuery(song, nothingFound: false), more is { } group ? SearchWord(group) : "" }.Where(w => w.Length > 0));

    internal static Group GroupOf(IReadOnlySet<SongMatching.Version> versions)
    {
        // A sped up remix is a remix, a live cover a cover: the first of these decides.
        if (versions.Contains(SongMatching.Version.Cover)) return Group.Cover;
        if (versions.Contains(SongMatching.Version.Remix)) return Group.Remix;
        if (versions.Contains(SongMatching.Version.SpedUp) || versions.Contains(SongMatching.Version.Slowed)) return Group.Speed;
        if (versions.Contains(SongMatching.Version.Instrumental)) return Group.Instrumental;
        if (versions.Contains(SongMatching.Version.Live)) return Group.Live;
        if (versions.Contains(SongMatching.Version.Acoustic)) return Group.Acoustic;
        return versions.Count == 0 ? Group.Original : Group.Other;
    }

    private static string Plain(string text) => string.Join(' ', SongMatching.Words(SongMatching.Fold(text)));

    private static string OwnName(Track track, Track song) => SongMatching.OwnName(track.Title, track.Artists.Concat(song.Artists));

    /// <summary>One of the song's artists is named in the title ("Hallelujah (Leonard Cohen Cover)") or uploaded it
    /// ("AdeleVEVO").</summary>
    private static bool IsBy(Track track, Track song)
    {
        var names = song.Artists.Select(a => Plain(a.Name)).Where(n => n.Length > 0).ToList();
        if (names.Count == 0) return true;
        var line = $" {Plain(string.Join(' ', track.Artists.Select(a => a.Name).Append(track.Title)))} ";
        var uploaders = track.Artists.Select(a => Plain(a.Name).Replace(" ", "", StringComparison.Ordinal)).ToList();
        return names.Any(name =>
        {
            var glued = name.Replace(" ", "", StringComparison.Ordinal);
            return line.Contains($" {name} ", StringComparison.Ordinal) || (glued.Length >= 3 && uploaders.Any(u => u.StartsWith(glued, StringComparison.Ordinal)));
        });
    }

    private static bool IsSameLength(Track a, Track b) => a.Duration is not { } x || b.Duration is not { } y || Math.Abs(x - y) <= 3;

    /// <summary>The services' results in groups. Only the same song: its name is the same, and its main artist is named in
    /// the title or is the uploader. The recording asked about isn't among them, and one found twice is there once (the
    /// earlier service's).</summary>
    /// <param name="results">Each service's hits, the one preferred first.</param>
    public static IReadOnlyList<Section> Sections(IReadOnlyList<IReadOnlyList<Track>> results, Track song, int limit = 12)
    {
        var own = SongMatching.Parts(OwnName(song, song));
        if (own.Base.Length == 0) return [];
        var ownGroup = GroupOf(own.Versions);
        var ownWords = Plain(OwnName(song, song));
        var squashed = own.Base.Replace(" ", "", StringComparison.Ordinal);
        var found = new SortedDictionary<Group, List<(Track Track, string Words)>>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { song.Id };
        if (song.Extra.TryGetValue("substituteFor", out var original)) seen.Add(original);
        // The services' first hits first, then their second ones.
        for (var place = 0; place < results.Select(r => r.Count).DefaultIfEmpty(0).Max(); place++)
            foreach (var hits in results)
            {
                if (place >= hits.Count || hits[place] is not { IsPlayable: true } track || !seen.Add(track.Id)) continue;
                var parts = SongMatching.Parts(OwnName(track, song));
                if (parts.Base.Replace(" ", "", StringComparison.Ordinal) != squashed || !IsBy(track, song)) continue;
                var group = GroupOf(parts.Versions);
                var words = Plain(OwnName(track, song));
                // The same recording, or the plain song beside the plain song ("2011 Remaster").
                if (group == ownGroup && (group == Group.Original || (words == ownWords && IsSameLength(track, song)))) continue;
                if (!found.TryGetValue(group, out var list)) found[group] = list = [];
                if (list.Count >= limit || list.Any(f => f.Words == words && IsSameLength(f.Track, track))) continue;
                list.Add((track, words));
            }
        return [.. found.Select(f => new Section(f.Key, [.. f.Value.Select(v => v.Track)]))];
    }
}
