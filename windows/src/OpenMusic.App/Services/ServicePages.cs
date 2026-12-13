using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// The same song or album on the other services, for Share Links (iOS <c>ServicePages</c>): found by the matching Convert
/// Playlist and the album page use, asked when the dialog opens, and remembered (<see cref="ServiceLinks"/>), so a service is
/// asked once a month. Use it on the UI thread.
/// </summary>
internal static class ServicePages
{
    private static AppServices S => App.Services;

    /// <summary>The services that can be asked: every one with a search, the item's own first.</summary>
    public static IReadOnlyList<IMusicProvider> Services(ProviderId own) =>
        [.. S.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search)).OrderBy(p => p.Id == own ? 0 : 1)];

    /// <summary>The service the item's own page is on (a stand-in's is the song's it stands in for).</summary>
    public static ProviderId OwnService(MediaItem item) =>
        item is MediaItem.TrackItem { Track: var t } && t.Extra.GetValueOrDefault("substituteFor") is { } original && original.IndexOf(':') is var colon and > 0
            && ProviderIdExtensions.Parse(original[..colon]) is { } service ? service : item.Provider;

    /// <summary>The item's own page (a stand-in's is the song's it stands in for). One saved before its page was kept (a
    /// SoundCloud song in an older playlist) is asked for again.</summary>
    public static async Task<Uri?> OwnAsync(MediaItem item)
    {
        if (WebLinks.For(item) is { } url) return url;
        if (OwnService(item) != ProviderId.SoundCloud || !S.Has(ProviderId.SoundCloud)) return null;
        var service = S.ProviderFor(ProviderId.SoundCloud);
        return item switch
        {
            MediaItem.TrackItem { Track: var t } => WebLinks.For(MediaItem.Of(await service.TrackAsync(
                t.Extra.GetValueOrDefault("substituteFor") is { } original ? original[(original.IndexOf(':') + 1)..] : t.ProviderID))),
            MediaItem.AlbumItem { Album: var a } => WebLinks.For(MediaItem.Of((await service.AlbumAsync(a.ProviderID)).Album)),
            MediaItem.PlaylistItem { Playlist: var p } => WebLinks.For(MediaItem.Of((await service.PlaylistAsync(p.ProviderID)).Playlist)),
            _ => null,
        };
    }

    /// <summary>The item's link on <paramref name="service"/>, or null when it has none. Throws when it can't be asked.</summary>
    public static async Task<ShareLinks.Link?> FindAsync(MediaItem item, IMusicProvider service) => item switch
    {
        MediaItem.TrackItem { Track: var t } => await SongAsync(t, service) is var (song, sure) && WebLinks.For(MediaItem.Of(song)) is { } url ? new(service.Id, url, sure) : null,
        MediaItem.AlbumItem { Album: var a } => await AlbumAsync(a, service) is var (album, sure) && WebLinks.For(MediaItem.Of(album)) is { } url ? new(service.Id, url, sure) : null,
        _ => null,
    };

    private static async Task<(Track Track, bool IsSure)?> SongAsync(Track song, IMusicProvider service)
    {
        // Chosen by hand in a conversion: that one.
        if (PlaylistTransfer.Choice(song, service.Id) is { } chosen) return (chosen, true);
        switch (ServiceLinks.Songs.Lookup(song.Id, service.Id))
        {
            case LinkLookup<Track>.Found(var found, var score): return (found, score >= 100);
            case LinkLookup<Track>.Missing: return null;
        }
        // The stand-in that plays is the song there: its own page, not the original's.
        if (song.Provider == service.Id)
        {
            var itself = WebLinks.AsItself(song);
            if (WebLinks.For(MediaItem.Of(itself)) is null)
            {
                // SoundCloud's pages are names, not ids: it has to say this one's.
                itself = await service.TrackAsync(song.ProviderID);
                ServiceLinks.Songs.Save((itself, 100), song.Id, service.Id);
            }
            return (itself, true);
        }
        var hits = (await service.SearchAsync(SongMatching.Query(song), SearchScope.Songs)).Tracks;
        var (ranked, confidence) = SongMatching.Rank(hits, song);
        if (confidence != SongMatching.Confidence.Confident)
        {
            var more = (await service.SearchAsync(SongMatching.SecondQuery(song, confidence == SongMatching.Confidence.NotFound), SearchScope.Songs)).Tracks;
            (ranked, confidence) = SongMatching.Rank(hits.Concat(more), song);
        }
        (Track, bool)? match = confidence == SongMatching.Confidence.NotFound ? null : (ranked[0].Track, confidence == SongMatching.Confidence.Confident);
        ServiceLinks.Songs.Save(match is var (track, sure) ? (track, sure ? 100 : 50) : null, song.Id, service.Id);
        return match;
    }

    private static async Task<(Album Album, bool IsSure)?> AlbumAsync(Album album, IMusicProvider service)
    {
        // The album page has looked already, song by song.
        if (ServiceLinks.Albums.Lookup(album.Id, service.Id) is LinkLookup<Album>.Found(var known, _)) return (known, true);
        switch (ServiceLinks.ShareAlbums.Lookup(album.Id, service.Id))
        {
            case LinkLookup<Album>.Found(var found, var score): return (found, score >= 100);
            case LinkLookup<Album>.Missing: return null;
        }
        var results = await service.SearchAsync(ShareLinks.Query(album), SearchScope.Albums);
        var count = S.Cache.TryGet<AlbumDetail>($"album:{AppServices.PageId(album.Provider, album.ProviderID)}", out var open) ? open.Tracks.Count : (int?)null;
        var match = ShareLinks.Find(results.Albums, album, count);
        ServiceLinks.ShareAlbums.Save(match is var (copy, sure) ? (copy, sure ? 100 : 50) : null, album.Id, service.Id);
        return match;
    }
}
