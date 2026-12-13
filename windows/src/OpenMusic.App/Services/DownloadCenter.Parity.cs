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
        var online = _forcedOffline is { } forced ? !forced : Connected();
        if (online == IsOnline) return;
        IsOnline = online;
        Log.Info(online ? "network: online again" : "network: offline");
        OnlineChanged?.Invoke();
        Raise();
        if (!online) return;
        _queue.NetworkIsBack();
        Pump();
        SyncLiked();
        SyncKept(force: true);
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
        var added = Download(all, auto: true);
        Log.Info($"downloads: liked songs: {all.Count}, {added} queued");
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
        Download(tracks, collection.Title);
    }

    /// <summary>Keep Downloaded off: new songs aren't fetched any more; what is saved stays.</summary>
    public void StopKeeping(KeptCollection collection)
    {
        if (Values.KeptCollections.RemoveAll(k => k.Id == collection.Id) == 0) return;
        _services.Settings.Save();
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
        SyncKept(force: true);
    }

    /// <summary>Loads every kept collection again and queues its new songs. <paramref name="force"/>: also within ten
    /// minutes of the last time.</summary>
    public async void SyncKept(bool force = false)
    {
        if (Values.KeptCollections.Count == 0 || !IsOnline) return;
        if (!force && _keptSyncedAt is { } last && DateTime.UtcNow - last < TimeSpan.FromMinutes(10)) return;
        _keptSyncedAt = DateTime.UtcNow;
        _keptSync?.Cancel();
        var cts = _keptSync = new CancellationTokenSource();
        foreach (var collection in Values.KeptCollections.ToList())
        {
            if (cts.IsCancellationRequested) return;
            var tracks = await KeptTracksAsync(collection, cts.Token);
            if (tracks is null || cts.IsCancellationRequested || !IsKept(collection)) continue;
            var added = Download(tracks, auto: true);
            if (added > 0) Log.Info($"downloads: kept {collection.Kind}: {added} new songs");
        }
    }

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
                // The songs loaded so far download; the rest is asked for at the next sync, without its ten minutes' wait.
                _keptSyncedAt = null;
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
    public CollectionDownloads StateOf(IEnumerable<Track> tracks) =>
        CollectionDownloads.Of(tracks, IsDownloaded, t => StatusOf(t, out _) is Status.Queued or Status.Downloading);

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
