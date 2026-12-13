using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.ViewModels;

/// <summary>
/// The artist page across services (port of ArtistHub.swift): the artist it was opened with, the same artist found on
/// the other services the listener can use (by name, remembered in <see cref="ServiceLinks.Artists"/>), each service's
/// page loaded on its own, and the follow state per service. <see cref="Changed"/> fires as each service arrives.
/// Use it on the UI thread.
/// </summary>
public sealed class ArtistHub
{
    public abstract record Slot
    {
        /// <summary>Looking for the artist on this service.</summary>
        public sealed record Searching : Slot;
        /// <summary>Found (or opened): its page is loading.</summary>
        public sealed record Loading : Slot;
        public sealed record Loaded(ArtistDetail Detail) : Slot;
        /// <summary>The service has no artist by that name.</summary>
        public sealed record Missing : Slot;
        public sealed record Failed(string Message) : Slot;
    }

    /// <summary>The page id the page was opened with ("spotify~…" for services other than the main one).</summary>
    public string OriginPageId { get; }
    public ProviderId OriginService { get; }
    private readonly Dictionary<ProviderId, Slot> _slots = [];
    /// <summary>Page-cache key each service's detail was loaded under.</summary>
    private readonly Dictionary<ProviderId, string> _keys = [];
    /// <summary>Services matched by a looser name ("ArtistVEVO"): shown only once they share a song or release with the origin.</summary>
    private readonly HashSet<ProviderId> _loose = [];
    private int _generation;

    /// <summary>The services in the order the page shows them: the origin's first.</summary>
    public IReadOnlyList<ProviderId> Order { get; private set; }

    /// <summary>Something arrived or changed (a service's page, a follow).</summary>
    public event Action? Changed;

    public ArtistHub(string pageId)
    {
        OriginPageId = pageId;
        OriginService = App.Services.Resolve(pageId).Provider.Id;
        Order = [OriginService];
        _slots[OriginService] = new Slot.Loading();
    }

    public ArtistDetail? Detail(ProviderId service) => _slots.GetValueOrDefault(service) is Slot.Loaded l ? l.Detail : null;

    public ArtistDetail? OriginDetail => Detail(OriginService);

    /// <summary>Services with a page to show (loaded and confirmed), in order.</summary>
    public IReadOnlyList<ProviderId> LoadedServices => Order.Where(s => Detail(s) is not null && IsConfirmed(s)).ToList();

    /// <summary>Services for the switcher: loaded, or found and still loading.</summary>
    public IReadOnlyList<ProviderId> SwitcherServices => Order.Where(s => _slots.GetValueOrDefault(s) switch
    {
        Slot.Loaded => IsConfirmed(s),
        Slot.Loading => s == OriginService || !_loose.Contains(s),
        _ => false,
    }).ToList();

    public bool IsLoading(ProviderId service) => _slots.GetValueOrDefault(service) is Slot.Searching or Slot.Loading;

    public bool IsLoadingAny => Order.Any(IsLoading);

    /// <summary>Nothing to show and nothing coming: every service failed or found nothing.</summary>
    public string? Failure
    {
        get
        {
            if (IsLoadingAny || LoadedServices.Count > 0) return null;
            return _slots.GetValueOrDefault(OriginService) is Slot.Failed f ? f.Message : Strings.T("Not found.");
        }
    }

    private bool IsConfirmed(ProviderId service)
    {
        if (!_loose.Contains(service) || service == OriginService) return true;
        return OriginDetail is { } mine && Detail(service) is { } theirs && ArtistMerge.SharesMusic(mine, theirs);
    }

    /// <summary>Followed on <paramref name="service"/>: changed here, else what the service said (null: unknown).</summary>
    public bool? IsFollowed(ProviderId service) =>
        Detail(service) is { } d ? MediaMenus.IsSaved(MediaItem.Of(d.Artist), d.IsFollowed) : null;

    public bool CanFollow(ProviderId service) =>
        App.Services.ProviderFor(service) is { IsSignedIn: true } p && p.Id == service && p.Capabilities.HasFlag(ProviderCapabilities.Follow)
        && IsFollowed(service) is not null;

    // MARK: Loading

    /// <summary>Loads the origin's page, then looks for the artist on the other services the listener can use and loads
    /// those side by side. Each service shows as soon as it's ready; one failing doesn't stop the others.</summary>
    public async Task LoadAsync(bool force = false)
    {
        var generation = ++_generation;
        var others = ServiceSets.Browse(ProviderCapabilities.Search).Select(p => p.Id).Where(id => id != OriginService).ToList();
        Order = [OriginService, .. others];
        foreach (var gone in _slots.Keys.Where(k => !Order.Contains(k)).ToList()) _slots.Remove(gone);
        var (service, raw) = App.Services.Resolve(OriginPageId);
        await LoadDetail(service, OriginPageId, raw, force, generation);
        if (generation != _generation) return;
        // The other services need the artist's name: from its page.
        if (OriginDetail?.Artist is not { } origin)
        {
            foreach (var id in others) Set(id, new Slot.Missing());
            return;
        }
        await Task.WhenAll(others.Select(id => Link(origin, id, force, generation)));
    }

    private void Set(ProviderId service, Slot slot)
    {
        if (_slots.GetValueOrDefault(service) == slot) return;
        _slots[service] = slot;
        Changed?.Invoke();
    }

    private async Task LoadDetail(IMusicProvider provider, string pageId, string raw, bool force, int generation)
    {
        var key = $"artist:{pageId}";
        if (Detail(provider.Id) is null) Set(provider.Id, new Slot.Loading());
        try
        {
            var due = !force && Refresh.IsDue(key);
            // A failed refresh leaves what's kept.
            var detail = force ? await App.Services.Cache.LoadAsync(key, () => provider.ArtistAsync(raw))
                : await App.Services.Cache.GetAsync(key, () => provider.ArtistAsync(raw));
            if (generation != _generation) return;
            _keys[provider.Id] = key;
            Set(provider.Id, new Slot.Loaded(detail));
            if (due) _ = FreshenAsync(provider, key, raw, detail, generation);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Error($"artist ({provider.Id.DisplayName()}): {e.GetType().Name}: {e.Message}");
            if (generation != _generation) return;
            // A failed refresh keeps what's shown.
            if (Detail(provider.Id) is null) Set(provider.Id, new Slot.Failed(ViewModels.PageViewModel.Friendly(e, provider.Id)));
            if (provider.Id == OriginService && e is ProviderException { Kind: ProviderErrorKind.NotSignedIn }) throw;
        }
    }

    /// <summary>The page was kept for long: the service is asked again behind it, and what's new is shown.</summary>
    private async Task FreshenAsync(IMusicProvider provider, string key, string raw, ArtistDetail shown, int generation)
    {
        App.Services.Cache.Touch(key);
        try
        {
            var detail = await App.Services.Cache.LoadAsync(key, () => provider.ArtistAsync(raw));
            if (generation == _generation && Signature(detail) != Signature(shown)) Set(provider.Id, new Slot.Loaded(detail));
        }
        catch (Exception e)
        {
            Log.Info($"artist ({provider.Id.DisplayName()}): couldn't ask again: {Log.Redact(e.Message)}");
        }

        static string Signature(ArtistDetail d) => string.Join(' ', d.TopTracks.Select(t => t.Id).Append("|").Concat(d.Albums.Concat(d.Singles).Concat(d.AppearsOn).Select(a => a.Id)));
    }

    private async Task Link(Artist origin, ProviderId service, bool force, int generation)
    {
        var provider = App.Services.ProviderFor(service);
        if (provider.Id != service) return;
        var lookup = force ? new LinkLookup<Artist>.Unknown() : ServiceLinks.Artists.Lookup(origin.Id, service);
        if (lookup is LinkLookup<Artist>.Unknown)
        {
            if (Detail(service) is null) Set(service, new Slot.Searching());
            try
            {
                var results = await provider.SearchAsync(origin.Name, SearchScope.Artists);
                if (generation != _generation) return;
                var match = ArtistLinks.Best(results.Artists, origin.Name);
                ServiceLinks.Artists.Save(match is { } m ? (m.Artist, m.Score) : null, origin.Id, service, match is { } b ? (origin, b.Artist.Id, origin.Provider) : null);
                lookup = match is { } found ? new LinkLookup<Artist>.Found(found.Artist, found.Score) : new LinkLookup<Artist>.Missing();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                Log.Error($"artist link ({service.DisplayName()}): {e.GetType().Name}: {e.Message}");
                if (generation == _generation && Detail(service) is null) Set(service, new Slot.Failed(ViewModels.PageViewModel.Friendly(e, service)));
                return;
            }
        }
        if (lookup is not LinkLookup<Artist>.Found(var artist, var score))
        {
            Set(service, new Slot.Missing());
            return;
        }
        if (score < 100) _loose.Add(service);
        else _loose.Remove(service);
        await LoadDetail(provider, AppServices.PageId(service, artist.ProviderID), artist.ProviderID, force, generation);
    }

    // MARK: Follow

    /// <summary>Follows or unfollows the artist on <paramref name="service"/>; the page shows the new state at once and
    /// goes back if the service says no.</summary>
    public async Task ToggleFollowAsync(ProviderId service)
    {
        if (Detail(service) is not { } detail || IsFollowed(service) is not { } current) return;
        var follow = !current;
        if (!await MediaMenus.SetSavedAsync(MediaItem.Of(detail.Artist), follow)) return;
        var updated = detail with { IsFollowed = follow };
        if (_keys.GetValueOrDefault(service) is { } key) App.Services.Cache.Set(key, updated);
        _slots[service] = new Slot.Loaded(updated);
        Changed?.Invoke();
    }
}

/// <summary>The cross-service links, remembered per item and service (as the iPhone's <c>artistLinks.v1</c> and
/// <c>albumLinks.v1</c>): in the data folder, or only in memory for demo runs.</summary>
public static class ServiceLinks
{
    private static ServiceLinkStore<Artist>? _artists;
    private static ServiceLinkStore<Album>? _albums;

    public static ServiceLinkStore<Artist> Artists => _artists ??= new(File("artistLinks.v1.json"), OpenMusicJsonContext.Default.Artist);
    public static ServiceLinkStore<Album> Albums => _albums ??= new(File("albumLinks.v1.json"), OpenMusicJsonContext.Default.Album);

    private static ServiceLinkStore<Track>? _songs;
    private static ServiceLinkStore<Album>? _shareAlbums;

    /// <summary>Share Links' finds (score 100: sure). Its albums have their own file: the album page asks more exactly.</summary>
    public static ServiceLinkStore<Track> Songs => _songs ??= new(File("songLinks.v1.json"), OpenMusicJsonContext.Default.Track);
    public static ServiceLinkStore<Album> ShareAlbums => _shareAlbums ??= new(File("shareAlbumLinks.v1.json"), OpenMusicJsonContext.Default.Album);

    private static string? File(string name) => App.Services.IsDemo ? null : Path.Combine(AppServices.DataDirectory, name);
}
