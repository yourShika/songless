namespace OpenMusic.Core.Support;

// Port of Sources/SonglessLogic/ShareLinks.swift, with the same cases in Fixtures/share-links.json.

/// <summary>A song's, an album's or a playlist's links on the services, and the songless:// link that plays it.</summary>
public static class ShareLinks
{
    /// <summary>One service's link. Not sure: the matching found something like it, maybe another recording.</summary>
    public sealed record Link(ProviderId Service, Uri Url, bool IsSure = true);

    /// <summary><c>songless://open?url=&lt;page&gt;&amp;play=1&amp;q=&lt;words&gt;</c>: plays what the page is about. Where its service
    /// can't be used (no account there), the best match for the words plays.</summary>
    public static string Songless(Uri page, string words = "") =>
        $"songless://open?url={Uri.EscapeDataString(page.AbsoluteUri)}&play=1" + (words.Length == 0 ? "" : $"&q={Uri.EscapeDataString(words)}");

    /// <summary>"Title – Artist", then a line for each service and the songless:// link. <paramref name="unsure"/> stands
    /// behind a service whose link may be another recording.</summary>
    public static string Text(string title, IEnumerable<Link> links, string? songless, string unsure)
    {
        List<string> lines = [title];
        foreach (var link in links) lines.Add($"{link.Service.DisplayName()}{(link.IsSure ? "" : $" ({unsure})")}: {link.Url.AbsoluteUri}");
        if (songless is not null) lines.Add($"Songless: {songless}");
        return string.Join('\n', lines);
    }

    /// <summary>The words that find it again elsewhere: the title and the first artist.</summary>
    public static string Query(Album album) => string.Join(' ', new[] { album.Title, album.Artists.FirstOrDefault()?.Name ?? "" }.Where(w => w.Length > 0));

    /// <summary>The album among a service's search results: the same name by the same artist. Sure when both have the same
    /// number of songs, or only one such album is there and a count is missing.</summary>
    public static (Album Album, bool IsSure)? Find(IEnumerable<Album> candidates, Album album, int? trackCount)
    {
        static string Glued(string name) => SongMatching.Normalize(name).Replace(" ", "", StringComparison.Ordinal);
        var title = SongMatching.Normalize(album.Title);
        if (title.Length == 0) return null;
        var names = album.Artists.Select(a => Glued(a.Name)).Where(n => n.Length > 0).ToList();
        var same = candidates.Where(c => SongMatching.Normalize(c.Title) == title && (names.Count == 0 || c.Artists.Any(a => names.Contains(Glued(a.Name))))).ToList();
        if (same.Count == 0) return null;
        var count = trackCount ?? album.TrackCount;
        if (count is not null && same.FirstOrDefault(c => c.TrackCount == count) is { } exact) return (exact, true);
        var unknown = count is null || same[0].TrackCount is null;
        return (same[0], unknown && same.Count == 1 && names.Count > 0);
    }
}
