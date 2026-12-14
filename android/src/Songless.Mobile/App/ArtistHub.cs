using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Devices;

namespace Songless.Mobile.App;

public sealed partial class AppModel
{
    private static string? Saved(string name, bool demo) => demo ? null : Path.Combine(Platform.Current.DataDirectory, name);
    internal ServiceLinkStore<Artist> ArtistLinkStore => field ??= new(Saved("artistLinks.v1.json", IsDemo), OpenMusicJsonContext.Default.Artist);
    private ServiceLinkStore<Album> AlbumLinkStore => field ??= new(Saved("albumLinks.v1.json", IsDemo), OpenMusicJsonContext.Default.Album);

    public Task<ArtistDetail> ArtistAsync(Artist artist) => CachedAsync("artist:" + artist.Id, async () =>
    {
        await ReadyAsync();
        return await (Provider(artist.Provider) ?? throw ProviderException.NotFound()).ArtistAsync(artist.ProviderID);
    });

    public Task<AlbumDetail> AlbumAsync(Album album, bool fresh = false) => CachedAsync("album:" + album.Id, async () =>
    {
        await ReadyAsync();
        return await (Provider(album.Provider) ?? throw ProviderException.NotFound()).KeptAlbumAsync(album.ProviderID, fresh);
    }, force: fresh);

    /// <summary>The same album on another service: the same name, an artist of the same name and the same number of songs
    /// (AlbumLinks.swift). A failed search isn't remembered.</summary>
    public async Task<Album?> AlbumOnAsync(Album album, int songs, IMusicProvider service)
    {
        switch (AlbumLinkStore.Lookup(album.Id, service.Id))
        {
            case LinkLookup<Album>.Found(var found, _): return found;
            case LinkLookup<Album>.Missing: return null;
        }
        SearchResults results;
        try { results = await service.SearchAsync(AlbumLinks.Query(album), SearchScope.Albums); }
        catch (Exception e) { Log.Error("album link", e); return null; }
        Album? match = null;
        foreach (var candidate in results.Albums.Where(a => AlbumLinks.TitleMatches(a.Title, album.Title) && AlbumLinks.ArtistMatches(a, album)).Take(4))
        {
            var count = candidate.TrackCount;
            if (count is null)
                try { count = (await AlbumAsync(candidate)).Tracks.Count; } catch (Exception e) { Log.Error("album link", e); }
            if (count != songs) continue;
            match = candidate;
            break;
        }
        AlbumLinkStore.Save(match is null ? null : (match, 100), album.Id, service.Id, match is null ? null : (album, match.Id, album.Provider));
        return match;
    }
}

/// <summary>The artist page across services: the artist it was opened with, the same artist on the other services the
/// listener can use (found by name, remembered), each service's page loaded on its own, and the follow state per service
/// (ArtistHub.swift). <see cref="Changed"/> comes as each arrives. Use it on the UI thread.</summary>
public sealed class ArtistHub(AppModel model, Artist origin)
{
    private enum Slot { Searching, Loading, Loaded, Missing }

    private readonly Dictionary<ProviderId, Slot> _slots = new() { [origin.Provider] = Slot.Loading };
    private readonly Dictionary<ProviderId, ArtistDetail> _details = [];
    /// <summary>Follow state after a tap.</summary>
    private readonly Dictionary<ProviderId, bool> _followed = [];
    /// <summary>Matched by a looser name ("ArtistVEVO"): shown only once they share a song or release with the origin.</summary>
    private readonly HashSet<ProviderId> _loose = [];
    private List<ProviderId> _order = [origin.Provider];
    private bool _asked;

    public Artist Origin => origin;
    public event Action? Changed;

    public ArtistDetail? Detail(ProviderId service) => _details.GetValueOrDefault(service);
    public ArtistDetail? OriginDetail => Detail(origin.Provider);

    /// <summary>Services with a page to show, in order: the origin's first.</summary>
    public IReadOnlyList<ProviderId> Loaded => [.. _order.Where(s => Detail(s) is not null && IsConfirmed(s))];

    /// <summary>For the switcher: loaded, or found and still loading.</summary>
    public IReadOnlyList<ProviderId> Switcher => [.. _order.Where(s => _slots.GetValueOrDefault(s, Slot.Missing) switch
    {
        Slot.Loaded => IsConfirmed(s), Slot.Loading => !_loose.Contains(s), _ => false,
    })];

    private bool IsConfirmed(ProviderId service) => !_loose.Contains(service) || service == origin.Provider
        || OriginDetail is { } mine && Detail(service) is { } theirs && ArtistMerge.SharesMusic(mine, theirs);

    /// <summary>The origin's own page is there; looks for the artist on the other services and loads those side by side. One
    /// failing doesn't stop the others.</summary>
    public async void Start(ArtistDetail own)
    {
        _details[origin.Provider] = own;
        _slots[origin.Provider] = Slot.Loaded;
        if (_asked) return;
        _asked = true;
        var others = model.BrowseProviders(ProviderCapabilities.Search).Where(p => p.Id != origin.Provider).ToList();
        _order = [origin.Provider, .. others.Select(p => p.Id)];
        await Task.WhenAll(others.Select(p => LinkAsync(own.Artist, p)));
    }

    private async Task LinkAsync(Artist artist, IMusicProvider service)
    {
        try
        {
            var known = model.ArtistLinkStore.Lookup(artist.Id, service.Id);
            if (known is LinkLookup<Artist>.Unknown)
            {
                Set(service.Id, Slot.Searching);
                var best = ArtistLinks.Best((await service.SearchAsync(artist.Name, SearchScope.Artists)).Artists, artist.Name);
                model.ArtistLinkStore.Save(best is { } m ? (m.Artist, m.Score) : null, artist.Id, service.Id, best is { } b ? (artist, b.Artist.Id, artist.Provider) : null);
                known = best is { } found ? new LinkLookup<Artist>.Found(found.Artist, found.Score) : new LinkLookup<Artist>.Missing();
            }
            if (known is not LinkLookup<Artist>.Found(var there, var score)) { Set(service.Id, Slot.Missing); return; }
            if (score < 100) _loose.Add(service.Id);
            Set(service.Id, Slot.Loading);
            _details[service.Id] = await model.ArtistAsync(there);
            Set(service.Id, Slot.Loaded);
        }
        catch (Exception e)
        {
            Log.Error("artist on " + service.Id.RawValue(), e);
            Set(service.Id, Slot.Missing);
        }
    }

    private void Set(ProviderId service, Slot slot)
    {
        if (_slots.TryGetValue(service, out var now) && now == slot) return;
        _slots[service] = slot;
        Changed?.Invoke();
    }

    // MARK: Follow

    public bool? IsFollowed(ProviderId service) => _followed.TryGetValue(service, out var now) ? now
        : Detail(service) is { } d ? model.IsSaved(MediaItem.Of(d.Artist)) ?? d.IsFollowed : null;

    public bool CanFollow(ProviderId service) =>
        model.Provider(service) is { IsSignedIn: true } p && p.Capabilities.HasFlag(ProviderCapabilities.Follow) && IsFollowed(service) is not null;

    /// <summary>Shown at once; goes back if the service says no.</summary>
    public async void ToggleFollow(ProviderId service)
    {
        if (Detail(service) is not { } detail || IsFollowed(service) is not { } before) return;
        _followed[service] = !before;
        Changed?.Invoke();
        if (await model.SetSavedAsync(MediaItem.Of(detail.Artist), !before)) return;
        _followed[service] = before;
        Changed?.Invoke();
    }
}
