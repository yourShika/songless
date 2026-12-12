namespace OpenMusic.Core.Support;

/// <summary>Public web links for "Copy Link" (Swift: <c>WebLinks</c>). SoundCloud's items keep the page they came with in
/// <c>Extra["webURL"]</c>.</summary>
public static class WebLinks
{
    public static Uri? For(MediaItem item)
    {
        var extra = item switch
        {
            MediaItem.TrackItem t => t.Track.Extra,
            MediaItem.AlbumItem a => a.Album.Extra,
            MediaItem.ArtistItem a => a.Artist.Extra,
            MediaItem.PlaylistItem p => p.Playlist.Extra,
            _ => null,
        };
        if (Page(extra?.GetValueOrDefault("webURL")) is { } page) return page;
        if (Page(extra?.GetValueOrDefault("url")) is { } given) return given;
        // A stand-in is shared as the song it stands in for.
        if (item is MediaItem.TrackItem && extra?.GetValueOrDefault("substituteFor") is { } original && original.IndexOf(':') is var colon and > 0)
            return ProviderIdExtensions.Parse(original[..colon]) is { } service ? Track(service, original[(colon + 1)..]) : null;
        // SoundCloud's pages are names, not ids: only what came with its page has one.
        if (item.Provider == ProviderId.SoundCloud) return null;
        if (item is MediaItem.PlaylistItem { Playlist: var list } && (list.IsLikedSongs || list.ProviderID.StartsWith("category:", StringComparison.Ordinal))) return null;
        var text = item switch
        {
            MediaItem.TrackItem { Track: var t } => Track(t.Provider, t.ProviderID)?.AbsoluteUri,
            MediaItem.AlbumItem { Album: var a } when a.Provider == ProviderId.YouTubeMusic =>
                (a.Extra.GetValueOrDefault("playlistId") ?? a.Extra.GetValueOrDefault("audioPlaylistId")) is { } songs
                    ? $"https://music.youtube.com/playlist?list={songs}"
                    : $"https://music.youtube.com/browse/{a.ProviderID}",
            MediaItem.AlbumItem { Album: var a } => $"https://open.spotify.com/album/{a.ProviderID}",
            MediaItem.ArtistItem { Artist: var a } when a.Provider == ProviderId.YouTubeMusic => $"https://music.youtube.com/channel/{a.ProviderID}",
            MediaItem.ArtistItem { Artist: var a } => $"https://open.spotify.com/artist/{a.ProviderID}",
            MediaItem.PlaylistItem { Playlist: var p } when p.Provider == ProviderId.YouTubeMusic =>
                $"https://music.youtube.com/playlist?list={(p.ProviderID.StartsWith("VL", StringComparison.Ordinal) ? p.ProviderID[2..] : p.ProviderID)}",
            MediaItem.PlaylistItem { Playlist: var p } => $"https://open.spotify.com/playlist/{p.ProviderID}",
            _ => null,
        };
        return text is null ? null : new Uri(text);
    }
    /// <summary>A stand-in as the recording it is, without the song it stands in for.</summary>
    public static Track AsItself(Track track) =>
        track.Extra.ContainsKey("substituteFor") ? track with { Extra = track.Extra.Where(e => e.Key != "substituteFor").ToDictionary(e => e.Key, e => e.Value) } : track;

    private static Uri? Page(string? text) =>
        text is not null && Uri.TryCreate(text, UriKind.Absolute, out var page) && page.Scheme is "https" or "http" ? page : null;

    private static Uri? Track(ProviderId service, string id) => id.Length == 0 ? null : service switch
    {
        ProviderId.YouTubeMusic => new Uri($"https://music.youtube.com/watch?v={id}"),
        ProviderId.Spotify => new Uri($"https://open.spotify.com/track/{id}"),
        _ => null,
    };
}
