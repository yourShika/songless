namespace Songless.Hub.Protocol;

/// <summary>
/// A track cut to the hub's limits (PROTOCOL.md section 6 and 13), so one long value never has a whole state or queue
/// refused: at most 20 artists, titles and names of 500 characters, no artwork address over 2048, at most 16 extra
/// values (the first by key) of the allowed sizes, no artist or album id over 256 characters and no origin over 32. The track's own id is
/// left as it is: a cut id would name another song. Lengths count UTF-16 code units and never split a character.
/// Clients send tracks through it, and a hub that knows it cuts what older apps send. Swift: <c>HubTrack.withinLimits()</c>
/// in SonglessHubKit; both run <c>Tests/SonglessLogicTests/Fixtures/hub-track-limits.json</c>.
/// </summary>
public static class TrackLimits
{
    public const int MaxIdLength = 256;
    public const int MaxTitleLength = 500;
    public const int MaxArtists = 20;
    public const int MaxUrlLength = 2048;
    public const int MaxExtraEntries = 16;
    public const int MaxExtraKeyLength = 64;
    public const int MaxExtraValueLength = 1024;
    public const int MaxOriginLength = 32;

    public static Track Fit(Track track)
    {
        var artists = track.Artists ?? [];
        var fittedArtists = artists.Count <= MaxArtists && artists.All(Fits) ? artists
            : [.. artists.Where(a => a?.Name is not null).Take(MaxArtists).Select(a => new ArtistRef { Name = Cut(a.Name, MaxTitleLength), Id = Id(a.Id) })];
        var album = track.Album is { } a && (a.Title is null || a.Title.Length > MaxTitleLength || a.Id is { Length: > MaxIdLength })
            ? new AlbumRef { Title = Cut(a.Title ?? "", MaxTitleLength), Id = Id(a.Id) }
            : track.Album;
        var extra = track.Extra;
        if (extra is not null && (extra.Count > MaxExtraEntries || !extra.All(e => Fits(e.Key, e.Value))))
        {
            var kept = extra.Where(e => Fits(e.Key, e.Value)).OrderBy(e => e.Key, StringComparer.Ordinal).Take(MaxExtraEntries).ToDictionary(e => e.Key, e => e.Value);
            extra = kept.Count > 0 ? kept : null;
        }
        var title = track.Title is { Length: <= MaxTitleLength } fine ? fine : Cut(track.Title ?? "", MaxTitleLength);
        var artwork = track.ArtworkUrl is { Length: > MaxUrlLength } ? null : track.ArtworkUrl;
        var origin = track.Origin is { Length: > MaxOriginLength } ? null : track.Origin;
        if (ReferenceEquals(fittedArtists, artists) && ReferenceEquals(album, track.Album) && ReferenceEquals(extra, track.Extra)
            && ReferenceEquals(title, track.Title) && ReferenceEquals(artwork, track.ArtworkUrl) && ReferenceEquals(origin, track.Origin)) return track;
        return track with { Title = title, Artists = fittedArtists, Album = album, ArtworkUrl = artwork, Extra = extra, Origin = origin };
    }

    /// <summary>At most <paramref name="max"/> UTF-16 code units, without cutting a surrogate pair in two.</summary>
    public static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var length = max;
        if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length];
    }

    private static bool Fits(ArtistRef? artist) =>
        artist?.Name is { Length: <= MaxTitleLength } && artist.Id is null or { Length: <= MaxIdLength };

    private static bool Fits(string key, string? value) =>
        key.Length is > 0 and <= MaxExtraKeyLength && value is { Length: <= MaxExtraValueLength };

    private static string? Id(string? id) => id is { Length: > MaxIdLength } ? null : id;
}
