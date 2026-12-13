using System.Text.Json;

namespace OpenMusic.Providers.SoundCloud;

// The parts of api-v2's JSON that Songless reads (Swift: SoundCloudModels.swift). Everything but ids is optional,
// because the same object comes in full and stub forms (a playlist's later tracks are {id, kind, policy}). Read by hand
// from JsonElement, so nothing depends on reflection (the app is trimmed).

internal static class J
{
    public static JsonElement? Prop(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    public static string? Str(this JsonElement e, string name) => e.Prop(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static int? Int(this JsonElement e, string name) =>
        e.Prop(name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt64(out var n) ? (int)Math.Clamp(n, int.MinValue, int.MaxValue) : null;

    public static bool? Bool(this JsonElement e, string name) => e.Prop(name) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        _ => null,
    };

    /// <summary>Track and user ids are numbers, system playlists' ids are URN strings: both read as a string.</summary>
    public static string? Id(this JsonElement e, string name = "id") => e.Prop(name) switch
    {
        { ValueKind: JsonValueKind.Number } v => v.GetRawText(),
        { ValueKind: JsonValueKind.String } v => v.GetString(),
        _ => null,
    };

    /// <summary>An array's elements that <paramref name="read"/> takes; odd ones (a new kind in a mixed list) are left out.</summary>
    public static List<T> Lossy<T>(this JsonElement? array, Func<JsonElement, T?> read) where T : class
    {
        var list = new List<T>();
        if (array is not { ValueKind: JsonValueKind.Array } a) return list;
        foreach (var item in a.EnumerateArray())
        {
            try
            {
                if (read(item) is { } v) list.Add(v);
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException)
            {
                // Skipped.
            }
        }
        return list;
    }
}

internal sealed record SCUser(string Id)
{
    public string? Kind { get; init; }
    public string? Username { get; init; }
    public string? FullName { get; init; }
    public string? AvatarUrl { get; init; }
    public int? FollowersCount { get; init; }
    public string? Description { get; init; }
    public string? Permalink { get; init; }
    /// <summary>Its page on soundcloud.com.</summary>
    public string? PermalinkUrl { get; init; }

    public static SCUser? From(JsonElement e) => e.Id() is { } id
        ? new SCUser(id)
        {
            Kind = e.Str("kind"), Username = e.Str("username"), FullName = e.Str("full_name"), AvatarUrl = e.Str("avatar_url"),
            FollowersCount = e.Int("followers_count"), Description = e.Str("description"), Permalink = e.Str("permalink"),
            PermalinkUrl = e.Str("permalink_url"),
        }
        : null;
}

internal sealed record SCTranscoding(string Url, string Protocol, string MimeType)
{
    public string? Preset { get; init; }
    public bool? Snipped { get; init; }

    public static SCTranscoding? From(JsonElement e) =>
        e.Str("url") is { } url && e.Prop("format") is { } f && f.Str("protocol") is { } protocol && f.Str("mime_type") is { } mime
            ? new SCTranscoding(url, protocol, mime) { Preset = e.Str("preset"), Snipped = e.Bool("snipped") }
            : null;
}

internal sealed record SCTrack(string Id)
{
    public string? Kind { get; init; }
    /// <summary>Null on a stub.</summary>
    public string? Title { get; init; }
    /// <summary>Milliseconds of what plays: 30 000 for a Go+ preview.</summary>
    public int? Duration { get; init; }
    /// <summary>Milliseconds of the whole song.</summary>
    public int? FullDuration { get; init; }
    public string? ArtworkUrl { get; init; }
    /// <summary>The song's loudness over time, as a small file (<see cref="LoopCheck"/>).</summary>
    public string? WaveformUrl { get; init; }
    /// <summary>"ALLOW", "MONETIZE", "SNIP" (a 30-second preview without Go+), "BLOCK".</summary>
    public string? Policy { get; init; }
    public bool? Streamable { get; init; }
    public SCUser? User { get; init; }
    public string? PublisherArtist { get; init; }
    public string? PublisherAlbum { get; init; }
    public bool? PublisherExplicit { get; init; }
    public IReadOnlyList<SCTranscoding> Transcodings { get; init; } = [];
    public string? TrackAuthorization { get; init; }
    /// <summary>"2026-03-14T10:00:00Z"; the second is the upload's when the first isn't given.</summary>
    public string? ReleaseDate { get; init; }
    public string? DisplayDate { get; init; }
    public string? PermalinkUrl { get; init; }
    /// <summary>What the uploader wrote, where long sets list their songs (<c>Tracklist</c>).</summary>
    public string? Description { get; init; }

    public bool IsStub => Title is null;

    public static SCTrack? From(JsonElement e)
    {
        if (e.Id() is not { } id) return null;
        var publisher = e.Prop("publisher_metadata");
        return new SCTrack(id)
        {
            Kind = e.Str("kind"), Title = e.Str("title"), Duration = e.Int("duration"), FullDuration = e.Int("full_duration"),
            ArtworkUrl = e.Str("artwork_url"), WaveformUrl = e.Str("waveform_url"), Policy = e.Str("policy"), Streamable = e.Bool("streamable"),
            User = e.Prop("user") is { } u ? SCUser.From(u) : null,
            PublisherArtist = publisher?.Str("artist"), PublisherAlbum = publisher?.Str("album_title"), PublisherExplicit = publisher?.Bool("explicit"),
            Transcodings = e.Prop("media")?.Prop("transcodings").Lossy(SCTranscoding.From) ?? [],
            TrackAuthorization = e.Str("track_authorization"), ReleaseDate = e.Str("release_date"), DisplayDate = e.Str("display_date"),
            PermalinkUrl = e.Str("permalink_url"),
            Description = e.Str("description"),
        };
    }
}

internal sealed record SCPlaylist(string Id)
{
    /// <summary>"playlist" or "system-playlist" (SoundCloud's own mixes and charts, id is a URN).</summary>
    public string? Kind { get; init; }
    public string? Title { get; init; }
    public string? ShortTitle { get; init; }
    public string? ArtworkUrl { get; init; }
    public string? CalculatedArtworkUrl { get; init; }
    public SCUser? User { get; init; }
    public int? TrackCount { get; init; }
    public IReadOnlyList<SCTrack>? Tracks { get; init; }
    public bool? IsAlbum { get; init; }
    /// <summary>"album", "ep", "single", "compilation" or "" for a plain playlist.</summary>
    public string? SetType { get; init; }
    public string? Description { get; init; }
    public string? ShortDescription { get; init; }
    public string? ReleaseDate { get; init; }
    public string? DisplayDate { get; init; }
    public string? PermalinkUrl { get; init; }

    public static SCPlaylist? From(JsonElement e) => e.Id() is { } id
        ? new SCPlaylist(id)
        {
            Kind = e.Str("kind"), Title = e.Str("title"), ShortTitle = e.Str("short_title"), ArtworkUrl = e.Str("artwork_url"),
            CalculatedArtworkUrl = e.Str("calculated_artwork_url"), User = e.Prop("user") is { } u ? SCUser.From(u) : null,
            TrackCount = e.Int("track_count"), Tracks = e.Prop("tracks") is { } t ? ((JsonElement?)t).Lossy(SCTrack.From) : null,
            IsAlbum = e.Bool("is_album"), SetType = e.Str("set_type"), Description = e.Str("description"),
            ShortDescription = e.Str("short_description"), ReleaseDate = e.Str("release_date"), DisplayDate = e.Str("display_date"),
            PermalinkUrl = e.Str("permalink_url"),
        }
        : null;
}

/// <summary>An entry of <c>track_likes</c> / <c>playlist_likes</c> / <c>play-history</c>.</summary>
internal sealed record SCLike(SCTrack? Track, SCPlaylist? Playlist)
{
    public static SCLike? From(JsonElement e) => new(
        e.Prop("track") is { } t ? SCTrack.From(t) : null,
        e.Prop("playlist") is { } p ? SCPlaylist.From(p) : null);
}

/// <summary>One row of <c>/mixed-selections</c>: a titled list of playlists.</summary>
internal sealed record SCSelection(string? Urn, string? Title, IReadOnlyList<SCPlaylist> Items)
{
    public static SCSelection? From(JsonElement e) =>
        new(e.Str("urn"), e.Str("title"), e.Prop("items")?.Prop("collection").Lossy(SCPlaylist.From) ?? []);
}

internal sealed record SCCollection<T>(IReadOnlyList<T> Items, string? NextHref) where T : class
{
    public static SCCollection<T> From(JsonElement root, Func<JsonElement, T?> read) =>
        new(root.ValueKind == JsonValueKind.Array ? ((JsonElement?)root).Lossy(read) : root.Prop("collection").Lossy(read), root.Str("next_href"));
}
