using OpenMusic.Core.Library;

namespace OpenMusic.Core.Support;

/// <summary>One search's results from every service as one list (Swift: <c>SearchMerge</c>; both run
/// Fixtures/search-merge.json). The services take turns, so the first rows aren't all one service's; a song several
/// services have is one row naming the others (<see cref="SameSongs.OneRow"/>), a copy that plays before one that doesn't, and another recording of it (live,
/// instrumental, nightcore) stays a row of its own. An album or single several services have is one card, the first
/// service's; its page leads to the others.</summary>
public static class SearchMerge
{
    /// <summary>The first of each list, then the second of each, and so on.</summary>
    public static List<T> Turns<T>(IEnumerable<IReadOnlyList<T>> lists)
    {
        var all = lists.ToList();
        var found = new List<T>(all.Sum(l => l.Count));
        var longest = all.Count == 0 ? 0 : all.Max(l => l.Count);
        for (var i = 0; i < longest; i++)
            foreach (var list in all)
                if (i < list.Count) found.Add(list[i]);
        return found;
    }

    /// <summary>The services' results, in the order the services were asked: the first service's top result, everything
    /// else taking turns.</summary>
    public static SearchResults Merge(IReadOnlyList<SearchResults> results) => new()
    {
        Top = results.Select(r => r.Top).FirstOrDefault(t => t is not null),
        Tracks = SameSongs.OneRow(Turns(results.Select(r => r.Tracks)), t => t.IsPlayable ? 1 : 0),
        Albums = ShelfMerge.OnceAcrossServices(Turns(results.Select(r => r.Albums))),
        Artists = Turns(results.Select(r => r.Artists)),
        Playlists = Turns(results.Select(r => r.Playlists)),
    };
}
