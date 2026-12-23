using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>The network, Download Liked Songs, and Keep Downloaded: albums, playlists and the listener's own playlists whose
/// new songs download by themselves.</summary>
public sealed partial class DownloadCenter
{
    private static readonly TimeSpan LikedEvery = TimeSpan.FromHours(6), KeptEvery = TimeSpan.FromMinutes(10);
    private CancellationTokenSource? _likedSync, _keptSync;
    private DateTime _keptSynced;
    private DispatcherTimer? _mixesSoon;
    private bool? _forcedOffline;

    // MARK: The network

    /// <summary>There is a connection. Without one downloads wait, and only saved songs play.</summary>
    public bool IsOnline { get; private set; } = true;
    public bool IsMetered { get; private set; }
    public event Action? OnlineChanged;

    private void CheckNetwork()
    {
        var (online, metered) = ((_forcedOffline is { } forced ? !forced : Platform.Current.IsOnline) && !SavedOnly, Platform.Current.IsMetered);
        if (online == IsOnline && metered == IsMetered) return;
        var changed = online != IsOnline;
        (IsOnline, IsMetered) = (online, metered);
        if (metered && !OverCellular) HoldBack(j => _auto.Contains(j.Id));
        if (changed)
        {
            Log.Info(online ? "network: online again" : "network: offline");
            if (online) _queue.NetworkIsBack();
            OnlineChanged?.Invoke();
        }
        Pump();
        if (online)
        {
            SyncLiked(atStart: true);
            SyncKept();
        }
        Smart.Step();
        Raise();
    }

    /// <summary>For screenshots: as if the connection were gone.</summary>
    public void ForceOffline(bool? offline)
    {
        _forcedOffline = offline;
        CheckNetwork();
    }

    // MARK: Download Liked Songs

    public bool DownloadLiked
    {
        get => _model.Settings.DownloadLiked;
        set
        {
            if (DownloadLiked == value) return;
            _model.Settings.DownloadLiked = value;
            _model.Settings.Save();
            if (value) SyncLiked();
            else _likedSync?.Cancel();
            Raise();
        }
    }

    /// <summary>A song got its heart here.</summary>
    public void Liked(Track track)
    {
        if (DownloadLiked) Download([track], auto: true);
        else Smart.Liked(track);
    }

    /// <summary>Queues every liked song that isn't saved yet. <paramref name="atStart"/>: at most every six hours, since the
    /// whole list is many requests, not on mobile data, and not while YouTube asks for a pause.</summary>
    private async void SyncLiked(bool atStart = false)
    {
        if (!_started || !DownloadLiked || !IsOnline) return;
        if (atStart && (DateTimeOffset.UtcNow - _model.Settings.LikedSynced < LikedEvery || YouTubeBotCheck.IsPaused || IsMetered && !OverCellular)) return;
        _likedSync?.Cancel();
        var cts = _likedSync = new CancellationTokenSource();
        var all = new List<Track>();
        var whole = true;
        foreach (var provider in _model.Providers.Where(p => p.IsSignedIn && p.Capabilities.HasFlag(ProviderCapabilities.Like)).ToList())
        {
            string? next = null;
            for (var page = 0; page == 0 || next is not null && page < 50; page++)
            {
                try
                {
                    var loaded = await provider.LibraryAsync(LibraryKind.LikedSongs, next, cts.Token);
                    all.AddRange(loaded.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track));
                    next = loaded.Continuation == next ? null : loaded.Continuation;
                }
                catch (Exception e)
                {
                    if (cts.IsCancellationRequested) return;
                    Log.Error("liked songs to download", e);
                    whole = false;
                    break;
                }
            }
        }
        if (cts.IsCancellationRequested || !DownloadLiked) return;
        if (whole)
        {
            _model.Settings.LikedSynced = DateTimeOffset.UtcNow;
            _model.Settings.Save();
        }
        LeaveResting(all.Where(t => t.IsPlayable));
        var copies = await CopiesAsync([.. all.Where(t => t.IsPlayable && !_queue.Failed.ContainsKey(t.Id))]);
        if (cts.IsCancellationRequested || !DownloadLiked) return;
        _leftOut = [.. all.Where(t => copies.Contains(t.Id))];
        Log.Info($"downloads: {all.Count} liked songs, {Download([.. all.Where(t => !copies.Contains(t.Id))], auto: true)} queued");
    }

    /// <summary>The liked songs left out of what is saved by itself, since another service's copy of them is: the one that is
    /// downloaded, else the one Liked Songs shows. <paramref name="liked"/>: only songs that can be saved (one that failed
    /// doesn't stand for the others) or that the listener took off this phone (<paramref name="declined"/>).</summary>
    internal async Task<HashSet<string>> CopiesAsync(IReadOnlyList<Track> liked, IReadOnlySet<string>? declined = null)
    {
        if (liked.Select(t => t.Provider).Distinct().Count() < 2) return [];
        var main = _model.MainService;
        var elsewhere = liked.Where(t => _model.Player.PlaysElsewhere?.Invoke(t) == true).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var saved = liked.Where(IsDownloaded).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        return await Task.Run(() => SameSongs.LeftOut(liked, t => main.Worth(t, elsewhere.Contains(t.Id), saved.Contains(t.Id), declined?.Contains(t.Id) == true)));
    }

    /// <summary>What <see cref="CopiesAsync"/> left out of Download Liked Songs last.</summary>
    private List<Track> _leftOut = [];

    /// <summary>A song that can't be saved doesn't stand for its copies: with Download Liked Songs, the one left out for it
    /// is saved now.</summary>
    private async Task SaveCopyAsync(Track failed)
    {
        var left = _leftOut;
        if (!DownloadLiked || left.Count == 0) return;
        List<Track> others = await Task.Run(() => SameSongs.Recordings([failed, .. left])[0].Where(p => p > 0).Select(p => left[p - 1]).ToList());
        others.RemoveAll(t => t.Provider == failed.Provider || _queue.Failed.ContainsKey(t.Id));
        var copies = await CopiesAsync(others);
        if (DownloadLiked && others.Count > 0) Download(others.Where(t => !copies.Contains(t.Id)), auto: true);
    }

    // MARK: Keep Downloaded

    public IReadOnlyList<KeptCollection> Kept => _model.Settings.KeptCollections;
    public bool IsKept(KeptCollection collection) => Kept.Any(k => k.Id == collection.Id);

    /// <summary>Downloads what is missing now, and whatever is added later. Says how many are new in line.</summary>
    public int Keep(KeptCollection collection, IEnumerable<Track> tracks)
    {
        if (!IsKept(collection))
        {
            _model.Settings.KeptCollections.Add(collection);
            _model.Settings.Save();
        }
        return Download(tracks, kept: collection.Id);
    }

    /// <summary>New songs aren't fetched any more; what is saved stays.</summary>
    public void StopKeeping(KeptCollection collection)
    {
        if (_model.Settings.KeptCollections.RemoveAll(k => k.Id == collection.Id) == 0) return;
        _model.Settings.Save();
        Raise();
    }

    /// <summary>A restored backup's list joins the one here; what is new downloads, as after turning it on.</summary>
    public void RestoreKept(IEnumerable<KeptCollection> kept)
    {
        var added = kept.Where(k => !IsKept(k)).DistinctBy(k => k.Id).ToList();
        if (added.Count == 0) return;
        _model.Settings.KeptCollections.AddRange(added);
        _model.Settings.Save();
        Raise();
        SyncKept(force: true);
    }

    /// <summary>One of the listener's own playlists changed: the kept ones are looked at a moment later, once for all
    /// changes until then.</summary>
    internal void MixesChanged()
    {
        if (!_started || !Kept.Any(k => k.Kind == "mix")) return;
        if (_mixesSoon is null)
        {
            _mixesSoon = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _mixesSoon.Tick += (_, _) => { _mixesSoon.Stop(); SyncKeptMixes(); };
        }
        if (!_mixesSoon.IsEnabled) _mixesSoon.Start();
    }

    private void SyncKeptMixes()
    {
        foreach (var collection in Kept.Where(k => k.Kind == "mix").ToList())
            if (Guid.TryParse(collection.ProviderID, out var id) && _model.Mixes.Get(id) is { } mix) Queue(collection, mix.Tracks);
    }

    private void Queue(KeptCollection collection, IReadOnlyList<Track> tracks)
    {
        var added = Download(tracks, auto: true, kept: collection.Id);
        if (added > 0) Log.Info($"downloads: kept {collection.Kind}: {added} new songs");
    }

    /// <summary>Queues the new songs of everything that is kept: the own playlists as they are here, the services' loaded
    /// again, at most every ten minutes.</summary>
    public async void SyncKept(bool force = false)
    {
        if (!_started || !IsOnline || Kept.Count == 0) return;
        SyncKeptMixes();
        var theirs = Kept.Where(k => k.Kind != "mix").ToList();
        if (theirs.Count == 0 || !force && DateTime.UtcNow - _keptSynced < KeptEvery) return;
        // A long playlist is many requests: not on mobile data, where its songs would wait anyway.
        if (IsMetered && !OverCellular) return;
        _keptSynced = DateTime.UtcNow;
        _keptSync?.Cancel();
        var cts = _keptSync = new CancellationTokenSource();
        foreach (var collection in theirs)
        {
            if (!IsOnline || collection.Service == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused)
            {
                // The rest another time.
                _keptSynced = default;
                continue;
            }
            var tracks = await SongsOfAsync(collection, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (tracks is not null && IsKept(collection)) Queue(collection, tracks);
        }
    }

    /// <summary>Every song of a collection as it is now. Null when it can't be had.</summary>
    internal async Task<IReadOnlyList<Track>?> SongsOfAsync(KeptCollection collection, CancellationToken ct)
    {
        if (collection.Kind == "mix") return Guid.TryParse(collection.ProviderID, out var id) ? _model.Mixes.Get(id)?.Tracks : null;
        if (collection.Service is not { } service || _model.Provider(service) is not { } provider) return null;
        try
        {
            if (collection.Kind == "album") return (await provider.AlbumAsync(collection.ProviderID, ct)).Tracks;
            var pager = new PlaylistPager(await provider.UncachedPlaylistAsync(collection.ProviderID, ct));
            if (!await pager.LoadRestAsync((token, c) => provider.UncachedPlaylistTracksAsync(token, c), maxPages: 60, ct: ct) && pager.Error is { } error)
                Log.Info($"downloads: {pager.Tracks.Count} of {pager.EntryTotal} songs of a kept playlist loaded: {error}");
            return pager.Tracks;
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested) Log.Error("kept " + collection.Kind, e);
            return null;
        }
    }

    // MARK: Collections

    /// <summary>How many of these songs are saved, and how many wait or download.</summary>
    public CollectionDownloads StateOf(IEnumerable<Track> tracks) =>
        CollectionDownloads.Of(tracks, IsDownloaded, t => StatusOf(t) is Status.Queued or Status.Downloading);

    /// <summary>Remove Downloads of an album or playlist: it isn't kept any more either.</summary>
    public void RemoveAll(IReadOnlyList<Track> tracks, KeptCollection? collection)
    {
        if (collection is not null) StopKeeping(collection);
        Remove(tracks.Where(t => StatusOf(t) is not (Status.None or Status.Failed)).ToList());
    }
}
