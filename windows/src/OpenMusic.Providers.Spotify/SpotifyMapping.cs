using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.Providers.Spotify;

/// <summary>Spotify Web API objects (as of the February/March 2026 changes) to Songless's models (Swift:
/// <c>SpotifyMapping</c>). Every field Spotify deprecated or removed for development-mode apps is optional.</summary>
internal static partial class SpotifyMapping
{
    public static Artwork? Artwork(JsonElement? images)
    {
        var list = images.Lossy(i => i.Str("url") is { } u && System.Uri.TryCreate(u, UriKind.Absolute, out var url)
            ? new ArtworkImage(url, i.Int("width"), i.Int("height")) : null);
        return list.Count == 0 ? null : new Artwork(list);
    }

    public static List<ArtistRef> Artists(JsonElement? artists) =>
        artists.Lossy(a => a.Str("name") is { } name ? new ArtistRef(a.Str("id"), name) : null);

    public static int? Year(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : null;

    /// <summary>Spotify files EPs under "single": 4+ track singles are EPs, the way Spotify's own apps label them.</summary>
    public static AlbumKind Kind(string? albumType, int? trackCount) => albumType?.ToLowerInvariant() switch
    {
        "album" => AlbumKind.Album,
        "single" => (trackCount ?? 1) >= 4 ? AlbumKind.Ep : AlbumKind.Single,
        "compilation" => AlbumKind.Compilation,
        _ => AlbumKind.Unknown,
    };

    public static bool IsPlayable(JsonElement t)
    {
        if (t.Bool("is_local") == true) return false;
        if (t.Bool("is_playable") is { } flag) return flag;
        return t.Prop("restrictions") is null;
    }

    /// <summary>A full track (album included). Episodes and local files give null.</summary>
    public static Track? Track(JsonElement t, JsonElement? albumOverride = null)
    {
        if (t.Str("id") is not { } id || t.Str("name") is not { } name) return null;
        if (t.Str("type") is { } type && type != "track") return null;
        var album = albumOverride ?? t.Prop("album");
        var extra = new Dictionary<string, string> { ["uri"] = t.Str("uri") ?? "spotify:track:" + id };
        if (t.Int("disc_number") is { } disc) extra["disc"] = disc.ToString(CultureInfo.InvariantCulture);
        if (t.Prop("external_ids")?.Str("isrc") is { } isrc) extra["isrc"] = isrc;
        if (album?.Prop("artists") is { } albumArtists && albumArtists.ValueKind == JsonValueKind.Array && albumArtists.GetArrayLength() > 0
            && albumArtists[0].Str("name") is { } albumArtist) extra["albumArtist"] = albumArtist;
        return new Track
        {
            ProviderID = id, Provider = ProviderId.Spotify, Title = name, Artists = Artists(t.Prop("artists")),
            Album = album is { } a && a.Str("name") is { } albumName ? new AlbumRef(a.Str("id"), albumName) : null,
            Duration = t.Int("duration_ms") / 1000.0, Artwork = Artwork(album?.Prop("images")), IsExplicit = t.Bool("explicit") ?? false,
            IsPlayable = IsPlayable(t), TrackNumber = t.Int("track_number"), Extra = extra,
        };
    }

    public static Album? Album(JsonElement a)
    {
        if (a.Str("id") is not { } id || a.Str("name") is not { } name) return null;
        var extra = new Dictionary<string, string> { ["uri"] = a.Str("uri") ?? "spotify:album:" + id };
        if (a.Str("release_date") is { } date) extra["releaseDate"] = date;
        return new Album
        {
            ProviderID = id, Provider = ProviderId.Spotify, Title = name, Artists = Artists(a.Prop("artists")), Year = Year(a.Str("release_date")),
            Artwork = Artwork(a.Prop("images")), Kind = Kind(a.Str("album_type"), a.Int("total_tracks")), TrackCount = a.Int("total_tracks"), Extra = extra,
        };
    }

    public static Artist? Artist(JsonElement a)
    {
        if (a.Str("id") is not { } id || a.Str("name") is not { } name) return null;
        var extra = new Dictionary<string, string> { ["uri"] = a.Str("uri") ?? "spotify:artist:" + id };
        var genres = a.Prop("genres").Lossy(g => g.ValueKind == JsonValueKind.String ? g.GetString() : null);
        if (genres.Count > 0) extra["genres"] = string.Join(',', genres);
        return new Artist { ProviderID = id, Provider = ProviderId.Spotify, Name = name, Artwork = Artwork(a.Prop("images")), Subtitle = "Artist", Extra = extra };
    }

    public static Playlist? Playlist(JsonElement p, string? currentUserId)
    {
        if (p.Str("id") is not { } id || p.Str("name") is not { } name) return null;
        var extra = new Dictionary<string, string> { ["uri"] = p.Str("uri") ?? "spotify:playlist:" + id };
        if (p.Str("snapshot_id") is { } snapshot) extra["snapshot"] = snapshot;
        var owner = p.Prop("owner");
        if (owner?.Str("id") is { } ownerId) extra["ownerID"] = ownerId;
        var isOwner = currentUserId is not null && owner?.Str("id") == currentUserId;
        return new Playlist
        {
            ProviderID = id, Provider = ProviderId.Spotify, Title = name, Owner = owner?.Str("display_name") ?? owner?.Str("id"),
            Artwork = Artwork(p.Prop("images")), TrackCount = (p.Prop("items") ?? p.Prop("tracks"))?.Int("total"),
            Summary = CleanDescription(p.Str("description")), IsEditable = isOwner || p.Bool("collaborative") == true, Extra = extra,
        };
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    /// <summary>Playlist descriptions are HTML-escaped and may contain links.</summary>
    public static string? CleanDescription(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var text = WebUtility.HtmlDecode(Tags().Replace(html, "")).Trim();
        return text.Length == 0 ? null : text;
    }

    public static AccountInfo Account(JsonElement user)
    {
        var id = user.Str("id") ?? "";
        var detail = user.Str("product")?.ToLowerInvariant() switch
        {
            "premium" => "Premium",
            "free" or "open" => "Free",
            null => null,
            var other => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(other),
        };
        var avatar = user.Prop("images").Lossy(i => i.Str("url") is { } u ? (Url: u, Width: i.Int("width") ?? 0).ToTuple() : null)
            .OrderByDescending(i => i.Item2).FirstOrDefault()?.Item1;
        return new AccountInfo(user.Str("display_name") ?? id, avatar is null ? null : new System.Uri(avatar), detail, id);
    }

    /// <summary>"12 songs, 48 minutes · 2021" (plus the ℗ line when Spotify sends one), in the app's language.</summary>
    public static string AlbumFootnote(int trackCount, double totalSeconds, string? releaseDate, string? copyright, CultureInfo? culture = null)
    {
        var minutes = (int)Math.Round(totalSeconds / 60);
        var songs = Core.Support.AlbumFootnote.Songs(trackCount);
        var parts = new List<string> { $"{songs}, {(minutes >= 60 ? Core.Support.AlbumFootnote.Hours(minutes / 60, minutes % 60) : Core.Support.AlbumFootnote.Minutes(minutes))}" };
        if (releaseDate is not null && FormattedDate(releaseDate, culture) is { } date) parts.Add(date);
        var line = string.Join(" · ", parts);
        if (!string.IsNullOrEmpty(copyright)) line += "\n" + copyright;
        return line;
    }

    /// <summary>"2021-03-05" → "March 5, 2021", "5. März 2021"; "2021" → "2021".</summary>
    public static string? FormattedDate(string value, CultureInfo? culture = null)
    {
        var parts = value.Split('-').Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (int?)null).ToList();
        if (parts.Count == 0 || parts[0] is not { } year) return null;
        if (parts.Count != 3 || parts[1] is not { } month || parts[2] is not { } day) return year.ToString(CultureInfo.InvariantCulture);
        try
        {
            return RegionFormats.LongDay(new DateTime(year, month, day), culture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return year.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The Spotify URI of a track.</summary>
    public static string Uri(Track t) => t.Extra.GetValueOrDefault("uri") ?? "spotify:track:" + t.ProviderID;

    public static string Uri(MediaItem item) => item switch
    {
        MediaItem.TrackItem t => Uri(t.Track),
        MediaItem.AlbumItem a => a.Album.Extra.GetValueOrDefault("uri") ?? "spotify:album:" + a.Album.ProviderID,
        MediaItem.ArtistItem a => a.Artist.Extra.GetValueOrDefault("uri") ?? "spotify:artist:" + a.Artist.ProviderID,
        MediaItem.PlaylistItem p => p.Playlist.Extra.GetValueOrDefault("uri") ?? "spotify:playlist:" + p.Playlist.ProviderID,
        _ => throw new InvalidOperationException(),
    };
}
