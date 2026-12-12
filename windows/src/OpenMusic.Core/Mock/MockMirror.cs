namespace OpenMusic.Core.Mock;

public sealed partial class MockCatalog
{
    /// <summary>
    /// Demo runs: gives this catalog <paramref name="name"/> from <paramref name="other"/> as well, the way two services
    /// both have an artist, so the cross-service artist and album pages have something to merge. The artist comes over
    /// with every release but the last one (each service has something the other doesn't), under this service's ids.
    /// Not part of the Swift catalog: added after the catalog is built, so parity with it is untouched.
    /// </summary>
    /// <returns>The artist's id here, or null when <paramref name="other"/> has no such artist.</returns>
    public string? Mirror(MockCatalog other, string name)
    {
        if (other.Artists.FirstOrDefault(a => a.Name == name) is not { } source) return null;
        var s = Provider.Short();
        string Id(string theirs) => $"{s}-m-{theirs}";
        var artistId = Id(source.ProviderID);
        if (Artist(artistId) is not null) return artistId;
        ArtistRef Ref(ArtistRef r) => r with { Id = r.Id is null ? null : Id(r.Id) };
        var releases = other.AlbumsBy(source.ProviderID);
        foreach (var album in releases.Take(Math.Max(1, releases.Count - 1)))
        {
            var albumId = Id(album.ProviderID);
            var tracks = (other.AlbumTracks.GetValueOrDefault(album.ProviderID) ?? []).Select(t => t with
            {
                ProviderID = Id(t.ProviderID), Provider = Provider, Artists = t.Artists.Select(Ref).ToList(),
                Album = t.Album is { } a ? new AlbumRef(albumId, a.Title) : null,
            }).ToList();
            AlbumTracks[albumId] = tracks;
            Albums.Add(album with { ProviderID = albumId, Provider = Provider, Artists = album.Artists.Select(Ref).ToList() });
        }
        Artists.Add(source with { ProviderID = artistId, Provider = Provider });
        if (other.Bios.GetValueOrDefault(source.ProviderID) is { } bio) Bios[artistId] = bio;
        return artistId;
    }
}
