namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnCover.swift (docs/own-files.md, "The song").

/// <summary>The cover of a song from the listener's own files: an address only this device's picture loader can answer, always the
/// first one of the song, with the match's web picture behind it.</summary>
public static class OwnCover
{
    public const string Scheme = "songless-own";

    /// <summary><c>songless-own://cover/&lt;the song's id there&gt;</c>.</summary>
    public static Uri Address(string providerId) => new($"{Scheme}://cover/{providerId}");

    public static bool IsOwn(Uri? address) => address is { IsAbsoluteUri: true } && address.Scheme == Scheme;

    /// <summary>The song (<see cref="Track.ProviderID"/>) an address belongs to; null for any other address.</summary>
    public static string? SongOf(Uri? address) => IsOwn(address) && address!.Host == "cover" && address.AbsolutePath.Trim('/') is { Length: > 0 } id ? id : null;

    /// <summary>The pictures of an own song: its own address, then the <paramref name="web"/> ones that lead to the web.</summary>
    public static Artwork Of(string providerId, IEnumerable<ArtworkImage>? web = null) => new([new ArtworkImage(Address(providerId)), .. (web ?? []).Where(i => IsWeb(i.Url))]);

    /// <summary>A song that came from another device or a file: an own one gets its address back in front, which never travels.
    /// Every other song stays as it is. Each place that takes songs in calls this.</summary>
    public static Track Received(Track track) => track.IsOwn ? track with { Artwork = Of(track.ProviderID, track.Artwork?.Images) } : track;

    /// <summary>An address that may leave the device (<see cref="Artwork.WebUrl"/>).</summary>
    public static bool IsWeb(Uri? address) => address is { IsAbsoluteUri: true } && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp);
}
