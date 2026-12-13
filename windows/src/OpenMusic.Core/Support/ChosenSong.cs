namespace OpenMusic.Core.Support;

/// <summary>Port of Sources/SonglessLogic/ChosenSong.swift.</summary>
public static class ChosenSong
{
    /// <summary>The song the listener chose. A song that can't play where it was chosen plays as a copy from another service
    /// (a stand-in, <c>Extra["substituteFor"]</c>); what is kept of it is about the song itself. The copy's artist and album
    /// links are its own service's, so they are left out. A song that is nobody's stand-in is itself.</summary>
    public static Track Chosen(this Track track)
    {
        if (track.Extra.GetValueOrDefault("substituteFor") is not { } id || id.IndexOf(':') is not (> 0 and var colon)
            || ProviderIdExtensions.Parse(id[..colon]) is not { } service) return track;
        var own = service == track.Provider;
        return new Track
        {
            ProviderID = id[(colon + 1)..], Provider = service, Title = track.Title,
            Artists = own ? track.Artists : [.. track.Artists.Select(a => new ArtistRef(null, a.Name))],
            Album = own || track.Album is null ? track.Album : new AlbumRef(null, track.Album.Title),
            Duration = track.Duration, Artwork = track.Artwork, IsExplicit = track.IsExplicit,
            Extra = track.Extra.GetValueOrDefault("url") is { } page ? new Dictionary<string, string> { ["url"] = page } : new Dictionary<string, string>(),
        };
    }
}
