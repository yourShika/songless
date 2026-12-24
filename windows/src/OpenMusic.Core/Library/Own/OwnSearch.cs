using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnSearch.swift; both run Fixtures/own-search.json (docs/own-files.md, "Search").

/// <summary>A song of the listener's as Search has it.</summary>
/// <param name="IsHere">It plays from its file now: not missing, and its folder can be reached.</param>
public sealed record OwnHit(OwnSong Song, bool IsHere);

/// <summary>Your Files above the services' results.</summary>
/// <param name="Own">At most three rows, each with the services that have it too in <c>Extra["alsoOn"]</c>.</param>
/// <param name="Services">The services' songs without those.</param>
/// <param name="HasMore">There are more own songs than are shown.</param>
public sealed record OwnSearch(IReadOnlyList<Track> Own, IReadOnlyList<Track> Services, bool HasMore)
{
    public const int Rows = 3;
    /// <summary>Hits looked at for the rows: a word like "the" finds thousands, and each letter typed asks again.</summary>
    private const int Looked = 500;

    /// <summary>Two files of one recording are one row, and a service's song goes when a file here is the same recording. One
    /// that isn't sure stays: a live version, another length, names that come from the file's name.</summary>
    /// <param name="own"><see cref="OwnLibrary.Search"/>, in its order.</param>
    public static OwnSearch Join(IReadOnlyList<OwnHit> own, IReadOnlyList<Track> services)
    {
        var tracks = own.Take(Looked).Select(h => h.Song.Track).ToList();
        var groups = SameSongs.Recordings(tracks);
        var shown = groups.Take(Rows).Select(g => g.OrderByDescending(at => own[at].IsHere).ThenByDescending(at => own[at].Song.IsLossless)
            .ThenByDescending(at => own[at].Song.Kbps ?? 0).First()).ToList();
        var rows = new List<Track>();
        var left = services.ToList();
        foreach (var at in shown)
        {
            var row = tracks[at];
            if (own[at] is { IsHere: true, Song.IsGuessed: false })
            {
                var also = new List<string>();
                left.RemoveAll(theirs =>
                {
                    if (!IsSame(row, theirs)) return false;
                    foreach (var service in SameSongs.AlsoOn(theirs).Prepend(theirs.Provider).Select(s => s.RawValue()))
                        if (!also.Contains(service)) also.Add(service);
                    return true;
                });
                if (also.Count > 0) row = row with { Extra = new Dictionary<string, string>(row.Extra) { ["alsoOn"] = string.Join(',', also) } };
            }
            rows.Add(row);
        }
        return new OwnSearch(rows, left, groups.Count > Rows || own.Count > Looked);
    }

    private static bool IsSame(Track own, Track theirs) => own.Duration is { } a && theirs.Duration is > 0 and var b && Math.Abs(a - b) <= SameSongs.SameLength
        && SameSongs.Recordings([own, theirs]).Count == 1;
}
