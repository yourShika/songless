using System.Globalization;
using OpenMusic.Core;

namespace OpenMusic.Providers.SoundCloud;

/// <summary>api-v2 objects to Songless's models (Swift: <c>SCMap</c>).
/// Ids: a track's ProviderID is its numeric id, an artist's the uploader's user id, a playlist's or album's its numeric
/// id, or the URN of one of SoundCloud's own playlists (<c>soundcloud:system-playlists:…</c>).</summary>
internal static class SCMap
{
    /// <summary>Track.Extra key for the track's policy; "SNIP" is a 30-second Go+ preview.</summary>
    public const string PolicyKey = "policy";
    /// <summary>The item's page, for Copy Link (<see cref="OpenMusic.Core.Support.WebLinks"/>).</summary>
    public const string PageKey = "webURL";

    /// <summary>Told about every song that is listed: long ones may hold the same song several times.</summary>
    public static Action<SCTrack>? Listed { get; set; }

    private static Dictionary<string, string> Extra(string? page) => page is null ? [] : new() { [PageKey] = page };

    public static Track? Track(SCTrack t)
    {
        if (t.Title is not { } title) return null;
        var uploader = t.User is { } u ? new ArtistRef(u.Id, u.Username ?? "SoundCloud") : null;
        // Labels and distributors upload in the artist's name: name the artist first (YouTube stand-ins and lyrics search
        // by it), and keep the uploader, whose page Go to Artist opens.
        var artists = new List<ArtistRef>();
        if (t.PublisherArtist?.Trim() is { Length: > 0 } artist && !string.Equals(artist, uploader?.Name, StringComparison.OrdinalIgnoreCase))
            artists.Add(new ArtistRef(null, artist));
        if (uploader is not null) artists.Add(uploader);
        var extra = new Dictionary<string, string>();
        if (t.Policy is { } policy) extra[PolicyKey] = policy;
        // Label uploads SoundCloud only plays in its own apps: known from the search already, so no stand-in is one.
        if (SoundCloudStreamResolver.IsProtected(t.Transcodings)) extra["protected"] = "1";
        if (t.PermalinkUrl is { } page) extra[PageKey] = page;
        // A preview plays 30 s; the listing shows the song's own length (a stand-in plays all of it).
        Listed?.Invoke(t);
        return new Track
        {
            ProviderID = t.Id, Provider = ProviderId.SoundCloud, Title = title, Artists = artists,
            Album = t.PublisherAlbum is { Length: > 0 } album ? new AlbumRef(null, album) : null,
            Duration = LoopCheck.LengthOf(t), Artwork = Artwork(t.ArtworkUrl ?? t.User?.AvatarUrl),
            IsExplicit = t.PublisherExplicit ?? false, IsPlayable = t.Streamable != false && t.Policy != "BLOCK", Extra = extra,
        };
    }

    public static Artist Artist(SCUser u) => new()
    {
        ProviderID = u.Id, Provider = ProviderId.SoundCloud, Name = u.Username ?? "SoundCloud", Artwork = Artwork(u.AvatarUrl),
        Subtitle = u.FollowersCount is { } n ? n == 1 ? "1 follower" : $"{Compact(n)} followers" : null,
        Extra = Extra(u.PermalinkUrl),
    };

    public static Playlist Playlist(SCPlaylist p) => new()
    {
        ProviderID = p.Id, Provider = ProviderId.SoundCloud, Title = p.Title ?? p.ShortTitle ?? "Playlist",
        Owner = p.User?.Username ?? (p.Kind == "system-playlist" ? "SoundCloud" : null), Artwork = PlaylistArtwork(p),
        TrackCount = p.TrackCount ?? p.Tracks?.Count, Summary = (p.Description ?? p.ShortDescription) is { Length: > 0 } d ? d : null,
        IsEditable = false, Extra = Extra(p.PermalinkUrl),
    };

    public static Album Album(SCPlaylist p) => new()
    {
        ProviderID = p.Id, Provider = ProviderId.SoundCloud, Title = p.Title ?? "Album",
        Artists = p.User is { } u ? [new ArtistRef(u.Id, u.Username ?? "SoundCloud")] : [],
        Year = Year(p.ReleaseDate ?? p.DisplayDate), Artwork = PlaylistArtwork(p), TrackCount = p.TrackCount,
        Kind = p.SetType switch { "ep" => AlbumKind.Ep, "single" => AlbumKind.Single, "compilation" => AlbumKind.Compilation, _ => AlbumKind.Album },
        Extra = Extra(p.PermalinkUrl),
    };

    /// <summary>An album (or EP, single) shows as an album; any other set as a playlist.</summary>
    public static MediaItem Item(SCPlaylist p) => IsAlbum(p) ? MediaItem.Of(Album(p)) : MediaItem.Of(Playlist(p));

    public static bool IsAlbum(SCPlaylist p) => p.IsAlbum == true || p.SetType is "album" or "ep" or "single" or "compilation";

    /// <summary>The set's own cover, else its first track's (most playlists have none of their own).</summary>
    public static Artwork? PlaylistArtwork(SCPlaylist p) =>
        Artwork(p.ArtworkUrl ?? p.CalculatedArtworkUrl ?? p.Tracks?.FirstOrDefault(t => t.ArtworkUrl is not null)?.ArtworkUrl);

    private static readonly (string Name, int Px)[] Sizes = [("t67x67", 67), ("large", 100), ("t300x300", 300), ("t500x500", 500)];
    private static readonly string[] Markers = ["-large.", "-t500x500.", "-t300x300.", "-crop.", "-original."];

    /// <summary>SoundCloud's image URLs name their size ("-large" is 100 px); the same image comes in other sizes by name.</summary>
    public static Artwork? Artwork(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var plain)) return null;
        var marker = Markers.FirstOrDefault(m => raw.Contains(m, StringComparison.Ordinal));
        if (marker is null) return new Artwork([new ArtworkImage(plain)]);
        var images = Sizes.Select(s => Uri.TryCreate(raw.Replace(marker, $"-{s.Name}.", StringComparison.Ordinal), UriKind.Absolute, out var u) ? new ArtworkImage(u, s.Px, s.Px) : null)
            .OfType<ArtworkImage>().ToList();
        return images.Count == 0 ? null : new Artwork(images);
    }

    public static int? Year(string? date) => date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : null;

    public static string Compact(int n) => n switch
    {
        >= 1_000_000 => (n / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 10_000 => $"{n / 1000}K",
        _ => n.ToString(CultureInfo.InvariantCulture),
    };
}
