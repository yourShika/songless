using OpenMusic.Core;
using OpenMusic.Core.Support;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>Songs between the app's model and the hub's wire shape (HubTrack in HubSession.swift).</summary>
public static class HubTracks
{
    /// <summary>Provider values the other devices need travel in <c>extra</c>; long ones (stream data) stay here. Within the
    /// hub's limits (<see cref="H.TrackLimits.Fit"/>): one song with 21 artists would have an older hub refuse the whole state.</summary>
    public static H.Track ToHub(Track track) => H.TrackLimits.Fit(new()
    {
        Id = track.ProviderID,
        Provider = track.Provider.RawValue(),
        Title = track.Title,
        Artists = [.. track.Artists.Select(a => new H.ArtistRef { Name = a.Name, Id = a.Id })],
        Album = track.Album is { } album ? new H.AlbumRef { Title = album.Title, Id = album.Id } : null,
        ArtworkUrl = track.Artwork?.Url(600)?.ToString() is { } url && url.StartsWith("http", StringComparison.Ordinal) ? url : null,
        DurationMs = track.Duration is { } d ? (long)Math.Round(d * 1000) : null,
        Extra = track.Extra.Where(e => e.Value.Length <= 256).ToDictionary(e => e.Key, e => e.Value) is { Count: > 0 } extra ? extra : null,
    });

    /// <summary>An entry of the queue: also what it is there (<see cref="PlaylistRepeat"/>).</summary>
    public static H.Track ToHub(QueueEntry entry) => ToHub(entry.Track) with { Origin = PlayerController.OriginOf(entry) };

    /// <summary>Null for a service this app doesn't have.</summary>
    public static Track? FromHub(H.Track track)
    {
        if (ProviderIdExtensions.Parse(track.Provider) is not { } provider || string.IsNullOrEmpty(track.Id)) return null;
        return new Track
        {
            ProviderID = track.Id,
            Provider = provider,
            Title = track.Title,
            Artists = [.. track.Artists.Select(a => new ArtistRef(a.Id, a.Name))],
            Album = track.Album is { } album ? new AlbumRef(album.Id, album.Title) : null,
            Duration = track.DurationMs / 1000.0,
            Artwork = ArtworkOf(track),
            Extra = track.Extra ?? [],
        };
    }

    public static Artwork? ArtworkOf(H.Track track) => Uri.TryCreate(track.ArtworkUrl, UriKind.Absolute, out var art) ? Artwork.FromUrl(art) : null;
    public static string ArtistLine(H.Track track) => string.Join(", ", track.Artists.Select(a => a.Name));
    public static string DisplayTitle(H.Track track) => TitleNoise.Display(track.Title);

    /// <summary>A song's id as the hub and the app write it (<c>provider:id</c>).</summary>
    public static string Key(H.Track track) => $"{track.Provider}:{track.Id}";
    public static string Key(Track track) => $"{track.Provider.RawValue()}:{track.ProviderID}";

    /// <summary>The song that was asked for: a device that plays a copy from another service says which one it stands for.</summary>
    public static string Original(H.Track track) => track.Extra?.GetValueOrDefault("substituteFor") ?? Key(track);
}
