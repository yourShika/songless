using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Controls;
using Windows.Networking.Connectivity;

namespace OpenMusic.App.Services;

/// <summary>
/// The iPhone's DownloadCenter extras: Download Liked Songs (every liked song of every signed-in service, and each new
/// like), Keep Downloaded collections (new songs of an album, playlist or Songless playlist download by themselves),
/// whether this PC is online (downloads wait, the shell shows the offline banner), and the Canvas clip saved with a song.
/// </summary>
public sealed partial class DownloadCenter
{
    private CancellationTokenSource? _likedSync;
    private CancellationTokenSource? _keptSync;
    private DateTime? _keptSyncedAt;
    private bool? _forcedOffline;

    /// <summary>The internet is reachable (Windows' connectivity level). Offline, downloads wait and only saved songs play.</summary>
    public bool IsOnline { get; private set; } = true;

    /// <summary><see cref="IsOnline"/> changed (UI thread).</summary>
    public event Action? OnlineChanged;

    private AppSettings.Data Values => _services.Settings.Values;

    // MARK: Online

    private void WatchNetwork()
    {
        try
        {
            NetworkInformation.NetworkStatusChanged += _ => _services.Dispatcher.TryEnqueue(CheckNetwork);
        }
        catch (Exception e)
        {
            Log.Info($"downloads: can't watch the network ({e.GetType().Name})");
        }
        CheckNetwork();
    }

    private void CheckNetwork()
    {
        var online = (_forcedOffline is { } forced ? !forced : Connected()) && !SavedOnly;
        if (online == IsOnline) return;
        IsOnline = online;
        Log.Info(online ? "network: online again" : "network: offline");
        OnlineChanged?.Invoke();
        Raise();
        if (!online) return;
        _queue.NetworkIsBack();
        Pump();
        SyncLiked();
        // The playlists on the services follow once the connection is known not to be metered (OwnAccord.Connected).
        SyncKeptMixes();
    }

    private static bool Connected()
    {
        try
        {
            return NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel()
                is NetworkConnectivityLevel.InternetAccess or NetworkConnectivityLevel.ConstrainedInternetAccess;
        }
        catch (Exception)
        {
            return true; // can't tell: try as if online
        }
    }

    /// <summary>Debug self-test (<c>offline on|off|auto</c>): pretends the network is gone, for the banner.</summary>
    public void ForceOffline(bool? offline)
    {
        _forcedOffline = offline;
        CheckNetwork();
    }

    /// <summary>Saved Only (iOS <c>DownloadCenter.savedOnly</c>): the app acts as offline on purpose, only downloads play and
    /// nothing downloads.</summary>
    public bool SavedOnly
    {
        get => Values.SavedOnly;
        set
        {
            if (Values.SavedOnly == value) return;
            Values.SavedOnly = value;
            _services.Settings.Save();
            Log.Info($"downloads: saved only {(value ? "on" : "off")}");
            CheckNetwork();
            Raise();
        }
    }

    // MARK: Download Liked Songs

    public bool DownloadLiked
    {
        get => Values.DownloadLiked;
        set
        {
            if (Values.DownloadLiked == value) return;
            Values.DownloadLiked = value;
            _services.Settings.Save();
            if (value) SyncLiked();
            else _likedSync?.Cancel();
            Raise();
        }
    }

    /// <summary>A song was liked here: with Download Liked Songs on, it's saved too.</summary>
    public void Liked(Track track)
    {
        if (DownloadLiked) Download([track], auto: true);
        else Smart.Liked(track);
    }

    /// <summary>Queues every liked song (all signed-in services, up to 50 pages each) that isn't saved yet.</summary>
    public async void SyncLiked()
    {
        if (!DownloadLiked || !IsOnline) return;
        _likedSync?.Cancel();
        var cts = _likedSync = new CancellationTokenSource();
        var all = new List<Track>();
        foreach (var provider in _services.Providers.ToList())
        {
            if (!provider.AuthStatus.IsSignedIn || !provider.Capabilities.HasFlag(ProviderCapabilities.Like)) continue;
            string? continuation = null;
            var pages = 0;
            do
            {
                Page<MediaItem> page;
                try
                {
                    page = await provider.LibraryAsync(LibraryKind.LikedSongs, continuation, cts.Token);
                }
                catch (Exception e)
                {
                    if (cts.IsCancellationRequested) return;
                    Log.Info($"downloads: liked songs of {provider.Id.RawValue()}: {Log.Redact(e.Message)}");
                    break;
                }
                all.AddRange(page.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track));
                continuation = page.Continuation;
                pages++;
            } while (continuation is not null && pages < 50 && !cts.IsCancellationRequested);
        }
        if (cts.IsCancellationRequested || !DownloadLiked) return;
        LeaveResting(all.Where(t => t.IsPlayable));
        var copies = await CopiesAsync([.. all.Where(t => t.IsPlayable && !_queue.Failed.ContainsKey(t.Id))]);
        if (cts.IsCancellationRequested || !DownloadLiked) return;
        _leftOut = [.. all.Where(t => copies.Contains(t.Id))];
        var added = Download(all.Where(t => !copies.Contains(t.Id)), auto: true);
        Log.Info($"downloads: liked songs: {all.Count}, {added} queued");
    }

    /// <summary>The liked songs left out of what is saved by itself, since another service's copy of them is: the one that is
    /// downloaded, else the one Liked Songs shows. <paramref name="liked"/>: only songs that can be saved (one that failed
    /// doesn't stand for the others) or that the listener took off this PC (<paramref name="declined"/>).</summary>
    internal async Task<HashSet<string>> CopiesAsync(IReadOnlyList<Track> liked, IReadOnlySet<string>? declined = null)
    {
        if (liked.Select(t => t.Provider).Distinct().Count() < 2) return [];
        var main = _services.MainService;
        var elsewhere = liked.Where(t => _services.Player.PlaysElsewhere?.Invoke(t) == true).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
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

    public IReadOnlyList<KeptCollection> Kept => Values.KeptCollections;

    public bool IsKept(KeptCollection collection) => Values.KeptCollections.Any(k => k.Id == collection.Id);

    /// <summary>Keep Downloaded on: downloads what's missing now and whatever is added later.</summary>
    public void Keep(KeptCollection collection, IEnumerable<Track> tracks)
    {
        if (!IsKept(collection))
        {
            Values.KeptCollections.Add(collection);
            _services.Settings.Save();
        }
        // A smart playlist has other songs every day: Smart Downloads save them bit by bit, and older ones make room.
        if (IsSmartPlaylist(collection))
        {
            Smart.KeptChanged();
            ShellPage.Current?.ShowNotice(Strings.T("Its songs are saved as smart downloads: one every few minutes, up to their limit."), InfoBarSeverity.Informational);
            Raise();
            return;
        }
        Download(tracks, collection.Title);
    }

    /// <summary>Whether Keep Downloaded is on offer: not for a smart playlist that asks what is downloaded, which would feed
    /// itself.</summary>
    public bool CanStayDownloaded(KeptCollection collection) => RulesOf(collection) is not { AsksForDownloads: true };

    /// <summary>Kept downloaded by <see cref="SmartDownloader"/>, not all at once and for good.</summary>
    public bool IsSmartPlaylist(KeptCollection collection) => RulesOf(collection) is not null;

    private SmartRules? RulesOf(KeptCollection collection) =>
        collection.Kind == "mix" && Guid.TryParse(collection.ProviderID, out var id) ? _services.Smart.Get(id) : null;

    /// <summary>The smart playlists that are kept downloaded.</summary>
    internal IEnumerable<KeptCollection> KeptSmart => Values.KeptCollections.Where(k => RulesOf(k) is { AsksForDownloads: false });

    /// <summary>Keep Downloaded off: new songs aren't fetched any more; what is saved stays.</summary>
    public void StopKeeping(KeptCollection collection)
    {
        if (Values.KeptCollections.RemoveAll(k => k.Id == collection.Id) == 0) return;
        _services.Settings.Save();
        Smart.KeptChanged();
        Raise();
    }

    /// <summary>A restored backup's list (this PC's with the file's): what is new is downloaded, as after turning Keep
    /// Downloaded on.</summary>
    public void RestoreKept(IReadOnlyList<KeptCollection> kept)
    {
        var added = kept.Where(k => !IsKept(k)).ToList();
        if (added.Count == 0) return;
        Values.KeptCollections.AddRange(added);
        _services.Settings.Save();
        Raise();
        SyncKeptMixes();
        SyncKept(force: true);
    }

    /// <summary>A Songless playlist changed: the kept ones are looked at a moment later, once for all changes until then. No
    /// service is asked.</summary>
    private void MixesChanged()
    {
        if (!Values.KeptCollections.Any(k => k.Kind == "mix")) return;
        if (_mixesSoon is null)
        {
            _mixesSoon = _services.Dispatcher.CreateTimer();
            _mixesSoon.IsRepeating = false;
            _mixesSoon.Interval = TimeSpan.FromSeconds(3);
            _mixesSoon.Tick += (_, _) => SyncKeptMixes();
        }
        if (!_mixesSoon.IsRunning) _mixesSoon.Start();
    }

    /// <summary>Queues the new songs of the kept Songless playlists. Smart ones are <see cref="Smart"/>'s.</summary>
    private void SyncKeptMixes()
    {
        Smart.KeptChanged();
        if (!IsOnline) return;
        foreach (var collection in Values.KeptCollections.Where(k => k.Kind == "mix" && !IsSmartPlaylist(k)).ToList())
            if (Guid.TryParse(collection.ProviderID, out var id) && _services.Mixes.Get(id) is { } mix) Queue(collection, mix.Tracks);
    }

    private void Queue(KeptCollection collection, IReadOnlyList<Track> tracks)
    {
        var added = Download(tracks, auto: true);
        if (added > 0) Log.Info($"downloads: kept {collection.Kind}: {added} new songs");
    }

    /// <summary>Songless came to the front: what the services have is looked at again, an hour after the last time at the
    /// earliest (a PC's windows come and go all day, and a long playlist is many requests).</summary>
    public void CameToFront()
    {
        if (_refused.CameBack()) WriteQueue();
        if (_keptSyncedAt is not { } last || DateTime.UtcNow - last >= TimeSpan.FromHours(1)) SyncKept();
    }

    /// <summary>Loads every collection kept from a service again and queues its new songs. <paramref name="force"/>: also
    /// within ten minutes of the last time. What the connection or a game (<see cref="OwnAccord.MayLoadKept"/>) holds back
    /// or a bot check leaves out is asked for later.</summary>
    public async void SyncKept(bool force = false)
    {
        if (!_started) return; // the services' sign-ins aren't back yet: Start's timer does it
        var collections = Values.KeptCollections.Where(k => k.Kind != "mix").ToList();
        if (collections.Count == 0) return;
        if (force) _keptSyncedAt = null;
        if (_keptSyncedAt is { } last && DateTime.UtcNow - last < TimeSpan.FromMinutes(10)) return;
        if (!OwnAccord.MayLoadKept(_resumeKept ??= () => SyncKept())) return;
        _keptSyncedAt = DateTime.UtcNow;
        _keptSync?.Cancel();
        _botCheckOver?.Stop();
        var cts = _keptSync = new CancellationTokenSource();
        var leftOut = false;
        foreach (var collection in collections)
        {
            if (collection.Service == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused)
            {
                leftOut = true;
                continue;
            }
            if (!OwnAccord.MayLoadKept(_resumeKept))
            {
                _keptSyncedAt = null;
                return;
            }
            var tracks = await KeptTracksAsync(collection, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (tracks is not null && IsKept(collection)) Queue(collection, tracks);
        }
        if (leftOut) AfterBotCheck();
    }

    /// <summary>The playlists of YouTube Music that were left out are asked for when its pause is over, and nobody else's
    /// again and again until then.</summary>
    private void AfterBotCheck()
    {
        if (_botCheckOver is null)
        {
            _botCheckOver = _services.Dispatcher.CreateTimer();
            _botCheckOver.IsRepeating = false;
            _botCheckOver.Tick += (_, _) => SyncKept(force: true);
        }
        _botCheckOver.Stop();
        _botCheckOver.Interval = (YouTubeBotCheck.PausedUntil is { } until && until > DateTimeOffset.UtcNow ? until - DateTimeOffset.UtcNow : TimeSpan.Zero) + TimeSpan.FromMinutes(1);
        _botCheckOver.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _mixesSoon, _botCheckOver;
    private Action? _resumeKept;
    /// <summary>The first look after the start was (<see cref="Start"/>).</summary>
    private bool _started;

    /// <summary>Every song of a kept collection as it is now (playlists loaded fresh, past the page cache).</summary>
    internal async Task<IReadOnlyList<Track>?> KeptTracksAsync(KeptCollection collection, CancellationToken ct)
    {
        if (collection.Kind == "mix")
            return Guid.TryParse(collection.ProviderID, out var id) && _services.Mixes.Get(id) is { } mix ? mix.Tracks : null;
        if (collection.Service is not { } service || !_services.Has(service)) return null;
        var provider = _services.ProviderFor(service);
        try
        {
            if (collection.Kind == "album") return (await provider.AlbumAsync(collection.ProviderID, ct)).Tracks;
            var detail = await provider.UncachedPlaylistAsync(collection.ProviderID, ct);
            var pager = new PlaylistPager(detail);
            if (!await pager.LoadRestAsync((token, c) => provider.UncachedPlaylistTracksAsync(token, c), maxPages: 40, ct: ct) && pager.Error is { } error)
            {
                // The songs loaded so far download; the rest is asked for at the next sync.
                Log.Info($"downloads: kept playlist: {pager.Tracks.Count} of {pager.EntryTotal} songs loaded: {Log.Redact(error)}");
            }
            return pager.Tracks;
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested) Log.Info($"downloads: kept {collection.Kind}: {Log.Redact(e.Message)}");
            return null;
        }
    }

    // MARK: Collections

    /// <summary>How many of <paramref name="tracks"/> are saved, and how many are waiting or downloading.</summary>
    public CollectionDownloads StateOf(IEnumerable<Track> tracks)
    {
        var queued = _queue.QueuedIds;
        return CollectionDownloads.Of(tracks, IsDownloaded, t => queued.Contains(DownloadStore.SongId(t)) && !IsDownloaded(t));
    }

    /// <summary>Remove Downloads for an album or playlist: its saved songs go (they stay in it and play online), and it
    /// isn't kept downloaded any more. Asks first.</summary>
    public async Task RemoveCollectionAsync(string title, IReadOnlyList<Track> tracks, KeptCollection? collection)
    {
        var saved = tracks.Where(IsDownloaded).ToList();
        var dialog = new ContentDialog
        {
            Title = Strings.T("Remove these downloads?"),
            Content = Strings.T("The songs stay in the album or playlist and play online."),
            PrimaryButtonText = Strings.T("Remove Downloads"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        if (collection is not null) StopKeeping(collection);
        foreach (var track in tracks.Where(t => StatusOf(t, out _) is Status.Queued or Status.Downloading)) Cancel(track);
        foreach (var track in saved) Remove(track);
        ShellPage.Current?.ShowNotice(Strings.F("Removed the downloads of “{0}”", title), InfoBarSeverity.Informational);
    }

    // MARK: Canvas

    /// <summary>Saves the song's Canvas clip beside it (as the iPhone does), so it loops offline too.</summary>
    private async Task SaveCanvasAsync(Track track, string songId, CancellationToken ct)
    {
        try
        {
            if (await _services.CanvasAsync(track, ct) is not OpenMusic.Providers.YouTube.CanvasClip.File { Path: var clip } || !File.Exists(clip)) return;
            if (Store.Get(songId) is not { } song) return;
            var name = Path.GetFileNameWithoutExtension(song.File) + "-canvas" + Path.GetExtension(clip);
            await Task.Run(() => File.Copy(clip, Path.Combine(Store.Folder, name), overwrite: true), ct);
            if (Store.Get(songId) is { } current) Store.Save(current with { CanvasFile = name });
            Log.Info("downloads: saved the Canvas clip with the song");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
        }
    }
}
