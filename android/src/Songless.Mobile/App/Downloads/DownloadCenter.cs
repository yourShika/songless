using System.Collections.Concurrent;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;

namespace Songless.Mobile.App;

/// <summary>Saves songs for listening without a connection (the iPhone's DownloadCenter, on the Windows app's queue): each
/// song's audio is fetched the way the player streams it, a Spotify song's from its YouTube Music copy, into the app's own
/// folder. Two at a time. What waits is on the disk, so it goes on at the next start. A saved song then plays from its file,
/// online or not. Everything on the UI thread; only the fetching and what is written to the disk aren't, and what says it
/// answers any thread.</summary>
public sealed partial class DownloadCenter
{
    public enum Status { None, Queued, Downloading, Downloaded, Failed }

    private sealed class Active(DownloadQueue.Job job)
    {
        public DownloadQueue.Job Job { get; } = job;
        public CancellationTokenSource Cts { get; } = new();
        public double Progress { get; set; }
        /// <summary>The kind of the listener's device it comes from.</summary>
        public string? Device { get; set; }
        /// <summary>The copy the listener had chosen for the song when it began (<see cref="DownloadRestStore.VersionOf(Track)"/>).</summary>
        public string? Version { get; set; }
        /// <summary>Whether a failure says all there is to say about the song (<see cref="PlayableStream.MayComeAsFile"/>).</summary>
        public bool IsSure { get; set; } = true;
    }

    private readonly AppModel _model;
    private readonly DownloadQueue _queue = new();
    private readonly Dictionary<string, Active> _active = [];
    private readonly Dictionary<string, Track> _failedTracks = [];
    /// <summary>Songs a setting asked for (liked, or new in a kept list): these wait for Wi-Fi.</summary>
    private readonly HashSet<string> _auto = [];
    /// <summary>The kept list a waiting song came from.</summary>
    private readonly Dictionary<string, string> _from = [];
    private readonly ConcurrentDictionary<string, bool> _damaged = new(StringComparer.Ordinal);
    /// <summary>Songs whose file holds another version of them, saved by older rules (<see cref="DownloadStore.HoldsAnotherVersion"/>):
    /// it isn't played, and can be downloaded again.</summary>
    private readonly ConcurrentDictionary<string, bool> _anotherVersion = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _playedFromFile = new(StringComparer.Ordinal);
    /// <summary>The saved songs, newest first, and by their id (that one is read by any thread: songs are measured and opened
    /// away from this one). The store's own list is behind for as long as something is written (<see cref="OnDisk"/>).</summary>
    private readonly List<DownloadedSong> _songs;
    private readonly ConcurrentDictionary<string, DownloadedSong> _saved;
    /// <summary>Every song running or waiting, made when it is asked for: a playlist's page asks for each of its songs.</summary>
    private HashSet<string>? _inLine;
    private readonly RedrawPace _pace = new();
    private DispatcherTimer? _resume, _showSoon;
    private long _lastProgress;
    private bool _started;

    public DownloadStore Store { get; }
    /// <summary>Songs that can't be saved, and until when nothing here tries them of its own accord.</summary>
    internal DownloadRestStore Rests { get; }
    public SmartDownloader Smart { get; }

    /// <summary>A song was saved, removed, queued, failed; the network or a pause changed.</summary>
    public event Action? Changed;
    /// <summary>A running download got further: the song's id.</summary>
    public event Action<string>? Progressed;

    public DownloadCenter(AppModel model, string folder)
    {
        _model = model;
        Store = new DownloadStore(folder, gathers: TimeSpan.FromSeconds(1), chosen: id => model.Choices.Choice(id));
        Store.WriteFailed += DiskSaid;
        if (Store.LoadError is { } error) Log.Info("downloads: the list couldn't be read in full: " + error);
        _line = new DownloadLine(Store, new DownloadQueueFile(folder), new DownloadQueueFile(Path.Combine(folder, "auto")));
        var waiting = _line.Read();
        _songs = [.. Store.All];
        _saved = new(_songs.Select(s => KeyValuePair.Create(s.Id, s)), StringComparer.Ordinal);
        foreach (var id in _saved.Keys) if (Store.HoldsAnotherVersion(id)) _anotherVersion[id] = true;
        if (_anotherVersion.Count > 0) Log.Info($"downloads: {_anotherVersion.Count} files hold another version of their song");
        Rests = new DownloadRestStore(folder, () => model.Choices.All(), log: Log.Info);
        Smart = new SmartDownloader(this, model);
        Store.Changed += () => _covers = null;
        (IsOnline, IsMetered) = (Platform.Current.IsOnline, Platform.Current.IsMetered);
        Platform.Current.NetworkChanged += CheckNetwork;
        ResumeLine(waiting[0], waiting[1]);
    }

    /// <summary>Once the services have their sign-ins back.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        SongFetch.CleanUp(Store.Folder);
        CheckNetwork();
        Pump();
        SyncLiked(atStart: true);
        SyncKept();
        Smart.Start();
    }

    // MARK: Questions

    /// <remarks>A match that plays for a file of the listener's is kept as itself: own files are never downloaded.</remarks>
    public static string SongId(Track track) => !track.IsOwn && OwnShare.IsOwnOrFor(track) ? track.Extra.GetValueOrDefault(OwnShare.LinkKey) ?? track.Id : DownloadStore.SongId(track);

    /// <summary>The saved songs, newest first.</summary>
    public IReadOnlyList<DownloadedSong> SavedSongs => _songs;
    public long TotalBytes => _songs.Sum(s => s.Bytes);
    /// <summary>Any thread.</summary>
    public DownloadedSong? Get(string id) => _saved.GetValueOrDefault(id);

    /// <summary>Any thread.</summary>
    public bool IsDownloaded(Track track) => SongId(track) is var id && _saved.ContainsKey(id) && !IsUseless(id);

    private bool IsUseless(string id) => _damaged.ContainsKey(id) || _anotherVersion.ContainsKey(id);

    /// <summary>Its file holds another version of the song. Any thread.</summary>
    public bool HoldsAnotherVersion(Track track) => _anotherVersion.ContainsKey(SongId(track));

    private HashSet<string> InLine => _inLine ??= _queue.Running.Concat(_queue.Waiting).Select(j => j.Id).ToHashSet(StringComparer.Ordinal);

    public Status StatusOf(Track track) => StatusOf(track, out _);

    public Status StatusOf(Track track, out double progress)
    {
        var id = SongId(track);
        progress = 0;
        if (IsDownloaded(track)) return Status.Downloaded;
        if (_active.TryGetValue(id, out var active))
        {
            progress = active.Progress;
            return Status.Downloading;
        }
        if (InLine.Contains(id)) return Status.Queued;
        return _queue.Failed.ContainsKey(id) ? Status.Failed : Status.None;
    }

    /// <summary>Running songs, then the waiting ones in order.</summary>
    public IReadOnlyList<Track> Pending => [.. _active.Values.Select(a => a.Job.Track), .. _queue.Waiting.Select(j => j.Track)];
    public int PendingCount => _active.Count + _queue.Waiting.Count;

    public IReadOnlyList<(Track Track, string Message)> Failures =>
        [.. _queue.Failed.Where(f => _failedTracks.ContainsKey(f.Key)).Select(f => (_failedTracks[f.Key], f.Value))];

    /// <summary>YouTube asked to confirm this isn't a bot: downloads wait until then.</summary>
    public DateTimeOffset? PausedUntil => Later(_queue.PausedUntil) ?? (_queue.Waiting.Count > 0 ? YouTubeBotCheck.PausedUntil : null);
    private static DateTimeOffset? Later(DateTimeOffset? at) => at > DateTimeOffset.UtcNow ? at : null;

    /// <summary>A setting's song, held back until there is Wi-Fi.</summary>
    public bool WaitsForWifi(Track track) => IsMetered && !OverCellular && _auto.Contains(SongId(track));

    /// <summary>"84.2 MB", counted as iOS does.</summary>
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1) (value, unit) = (value / 1000, unit + 1);
        return value.ToString(unit < 2 || value >= 100 ? "0" : unit == 2 ? "0.#" : "0.##", L.Culture) + " " + units[unit];
    }

    /// <summary>"12 songs · 84 MB".</summary>
    public string Summary => Songs(_songs.Count) + " · " + Size(TotalBytes);
    public static string Songs(int count) => count == 1 ? L.T("1 song") : L.F("%lld songs", count);

    // MARK: Playing

    /// <summary>The saved file for a song the player asks for. A copy from another service only stands in: it plays where it
    /// is one, and for the song itself while there is no connection. A file that was just handed out and is asked for
    /// <paramref name="again"/> couldn't be played: the song streams, and can be downloaded again. Any thread.</summary>
    public PlayableStream? Local(Track track, bool again)
    {
        var id = SongId(track);
        if (Playing(track) is not { } song) return null;
        var path = Store.PathOf(song);
        if (!File.Exists(path)) return null;
        if (again && _playedFromFile.ContainsKey(id))
        {
            Damaged(song);
            return null;
        }
        _playedFromFile[id] = true;
        return new PlayableStream(new Uri(path)) { Duration = song.Duration, MimeType = SongFetch.MimeOf(path), LoudnessDb = song.LoudnessDb, AudioId = song.AudioId };
    }

    /// <summary>The download that plays for exactly this track now. Any thread.</summary>
    private DownloadedSong? Playing(Track track)
    {
        var id = SongId(track);
        if (Get(id) is not { } song || IsUseless(id) || song.Source is not null && track.Id == song.Id && IsOnline) return null;
        // Another version was picked since it was saved: that one streams.
        return IsOnline && _model.Choices.Choice(id) is { } picked && picked.Id == track.Id && picked.Id != song.AudioId ? null : song;
    }

    /// <summary>The id of the audio that plays for it, null for Spotify's own. Any thread.</summary>
    public string? AudioId(Track track) => DownloadedSong.AudioIdOf(track, Playing(track));

    private void Damaged(DownloadedSong song)
    {
        if (!_damaged.TryAdd(song.Id, true)) return;
        Log.Info($"downloads: the file of a {song.Track.Provider.RawValue()} song can't be played, it streams instead");
        Dispatcher.UIThread.Post(() =>
        {
            _model.Show(L.F("The download of “%@” is damaged. Download it again.", song.Track.DisplayTitle), "exclamationmark.triangle");
            Raise();
        });
    }

    public bool PlaysOffline(Track track) => IsDownloaded(track) && Get(SongId(track)) is { } song && File.Exists(Store.PathOf(song));

    /// <summary>The saved copy that plays a song its own service can't.</summary>
    public Track? StandInFor(Track track) => Get(SongId(track)) is { Source: not null } song && PlaysOffline(track) ? song.PlayableTrack : null;

    // MARK: Commands

    /// <summary>Puts songs in line and says how many are new. <paramref name="auto"/>: a setting asked, not the listener; these
    /// wait for Wi-Fi, go after the others, and aren't tried again by themselves once they failed, also after a restart while
    /// they rest (<see cref="Rests"/>). <paramref name="kept"/>: the kept list they come from.</summary>
    public int Download(IEnumerable<Track> tracks, bool auto = false, string? kept = null)
    {
        var songs = new List<Track>();
        foreach (var track in CollectionDownloads.Downloadable(tracks))
        {
            // A stand-in is saved as the song it stands in for, with the audio it plays now (DownloadQueue.Job).
            if (track.IsPlayable || track.Extra.ContainsKey("substituteFor")) songs.Add(track);
        }
        Smart.Claim(songs);
        if (auto)
        {
            LeaveResting(songs);
            songs.RemoveAll(t => _queue.Failed.ContainsKey(SongId(t)));
        }
        else Rests.Forget(songs.Select(SongId));
        foreach (var song in songs)
        {
            var id = SongId(song);
            if (kept is not null && !IsDownloaded(song)) _from[id] = kept;
            if (auto)
            {
                if (!InLine.Contains(id) && !IsDownloaded(song)) _auto.Add(id);
                continue;
            }
            _auto.Remove(id);
            _failedTracks.Remove(id);
        }
        // Most songs of a kept playlist are there already: only the others are looked for in the line.
        var smart = _queue.Smart?.Id;
        songs.RemoveAll(t => SongId(t) is var id && id != smart && (InLine.Contains(id) || IsDownloaded(t)));
        var added = _queue.Enqueue(songs, IsDownloaded);
        _inLine = null;
        if (added > 0) WriteLine(); // at once: the app may be closed right after
        Pump();
        Raise();
        return added;
    }

    /// <summary>Of songs a setting asks for, those that rest count as failed, as if they had been tried again. One whose rest is
    /// over, or that has another copy now, may go.</summary>
    private void LeaveResting(IEnumerable<Track> tracks)
    {
        var (resting, over) = Rests.Look(tracks.Where(t => !IsDownloaded(t)));
        foreach (var track in over) _queue.DismissFailure(SongId(track));
        var fresh = resting.Count(r => !_queue.Failed.ContainsKey(SongId(r.Song)));
        foreach (var (track, why) in resting) _queue.LeaveOut(SongId(track), why);
        if (fresh > 0) Log.Info($"downloads: {fresh} songs couldn't be saved lately and rest");
    }

    public void Cancel(Track track)
    {
        var id = SongId(track);
        if (_queue.IsSmart(id)) Smart.Decline([track]);
        Stop(id);
        WriteLine(); // at once: what was cancelled must not come back at the next start
        Pump();
        Raise();
    }

    private void Stop(string id)
    {
        if (_active.Remove(id, out var active)) active.Cts.Cancel();
        _queue.Cancel(id);
        _inLine = null;
        Forget(id);
    }

    /// <summary>It isn't in line any more.</summary>
    private void Forget(string id)
    {
        _auto.Remove(id);
        _from.Remove(id);
    }

    /// <summary>What would queue the waiting songs again later: the kept lists they came from, and Download Liked Songs.</summary>
    public (IReadOnlyList<KeptCollection> Kept, bool Liked) QueueAgain
    {
        get
        {
            var ids = _from.Values.ToHashSet();
            return ([.. Kept.Where(k => ids.Contains(k.Id))], DownloadLiked && _auto.Any(id => !_from.ContainsKey(id)));
        }
    }

    /// <summary>Ends every waiting and running download. What it returns puts them back.</summary>
    public Action CancelAll()
    {
        var gone = _active.Values.Select(a => a.Job).Concat(_queue.Waiting).Where(j => !_queue.IsSmart(j.Id))
            .Select(j => (Track: j.Asked, Auto: _auto.Contains(j.Id), Kept: _from.GetValueOrDefault(j.Id))).ToList();
        foreach (var active in _active.Values) active.Cts.Cancel();
        _active.Clear();
        _queue.CancelAll();
        _inLine = null;
        _auto.Clear();
        _from.Clear();
        Smart.Rest();
        WriteLine();
        Pump();
        Raise();
        return () =>
        {
            foreach (var list in gone.GroupBy(g => (g.Auto, g.Kept)).OrderBy(g => g.Key.Auto)) Download(list.Select(g => g.Track), list.Key.Auto, list.Key.Kept);
        };
    }

    public void Remove(Track track) => Remove([track]);

    public void Remove(IReadOnlyList<Track> tracks)
    {
        foreach (var track in tracks) Stop(SongId(track));
        Smart.Decline(tracks);
        Drop([.. tracks.Select(SongId)]);
        WriteLine();
        Pump();
        Raise();
    }

    /// <summary>Takes saved songs away, with their files.</summary>
    internal void Drop(IReadOnlyList<string> ids)
    {
        var gone = new List<DownloadedSong>();
        foreach (var id in ids)
        {
            if (_saved.TryRemove(id, out var song)) gone.Add(song);
            _damaged.TryRemove(id, out _);
            _anotherVersion.TryRemove(id, out _);
            _playedFromFile.TryRemove(id, out _);
        }
        if (gone.Count == 0) return;
        var all = gone.ToHashSet(ReferenceEqualityComparer.Instance);
        _songs.RemoveAll(all.Contains);
        _removing = OnDisk(() =>
        {
            // The files first: a song without its file is gone at the next start, should Android end the app in between.
            foreach (var song in gone)
            {
                Delete(Store.PathOf(song));
                DeleteCover(song);
            }
            foreach (var song in gone) Store.Remove(song.Id);
        });
    }

    public void RemoveAll()
    {
        CancelAll();
        Smart.Rest(removed: true);
        List<DownloadedSong> gone = [.. _songs];
        _songs.Clear();
        _saved.Clear();
        _damaged.Clear();
        _anotherVersion.Clear();
        _playedFromFile.Clear();
        _removing = OnDisk(() =>
        {
            foreach (var song in gone) DeleteCover(song);
            Store.RemoveAll();
        });
        WriteLine(); // the line may name saved songs
        Raise();
    }

    public void DismissFailure(Track track)
    {
        _queue.DismissFailure(SongId(track));
        _failedTracks.Remove(SongId(track));
        Raise();
    }

    /// <summary>The listener's own pause: running songs go back in line until he goes on, also after a restart.</summary>
    public bool IsPaused
    {
        get => _model.Settings.DownloadsPaused;
        set
        {
            if (IsPaused == value) return;
            _model.Settings.DownloadsPaused = value;
            _model.Settings.Save();
            if (value) HoldBack(_ => true);
            Pump();
            Raise();
        }
    }

    /// <summary>Download over Cellular.</summary>
    /// <summary>Saved Only (iOS <c>DownloadCenter.savedOnly</c>): the app acts as offline on purpose, only downloads play and
    /// nothing downloads.</summary>
    public bool SavedOnly
    {
        get => _model.Settings.SavedOnly;
        set
        {
            if (SavedOnly == value) return;
            _model.Settings.SavedOnly = value;
            _model.Settings.Save();
            Log.Info($"downloads: saved only {(value ? "on" : "off")}");
            CheckNetwork();
            Raise();
        }
    }

    public bool OverCellular
    {
        get => _model.Settings.OverCellular;
        set
        {
            if (OverCellular == value) return;
            _model.Settings.OverCellular = value;
            _model.Settings.Save();
            if (IsMetered && !value) HoldBack(j => _auto.Contains(j.Id));
            Pump();
            Raise();
        }
    }

    /// <summary>The listener did something: shown at once.</summary>
    internal void Raise()
    {
        _showSoon?.Stop();
        _pace.Shown(Uptime);
        Changed?.Invoke();
    }

    /// <summary>A song came or failed by itself: songs that come quickly are shown together.</summary>
    private void RaiseSoon()
    {
        if (_pace.Changed(Uptime) is not { } wait) return;
        if (wait <= TimeSpan.Zero)
        {
            Raise();
            return;
        }
        if (_showSoon is null)
        {
            _showSoon = new DispatcherTimer();
            _showSoon.Tick += (_, _) => Raise();
        }
        _showSoon.Interval = wait;
        _showSoon.Start();
    }

    private static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    // MARK: Running

    /// <summary>Running songs stop and wait again, where they were in line.</summary>
    private void HoldBack(Func<DownloadQueue.Job, bool> which)
    {
        foreach (var active in _active.Values.Where(a => which(a.Job)).ToList())
        {
            _active.Remove(active.Job.Id);
            active.Cts.Cancel();
            _queue.PutBack(active.Job);
        }
    }

    /// <summary>Starts what may start now.</summary>
    private void Pump()
    {
        if (_started && IsOnline && !IsPaused && YouTubeBotCheck.PausedUntil is null)
        {
            _askedInPause.Clear();
            while (Next() is { } job) _ = RunAsync(_active[job.Id] = new Active(job));
        }
        else if (_started && IsOnline && !IsPaused) PumpFromDevices();
        ScheduleResume();
        KeepAlive();
    }

    /// <summary>The next song: the listener's own before what a setting asked for, which may have to wait for Wi-Fi.</summary>
    private DownloadQueue.Job? Next()
    {
        if (_queue.TakeNext() is not { } job) return null;
        bool IsOwn(DownloadQueue.Job j) => !j.Smart && !_auto.Contains(j.Id);
        bool MayRun(DownloadQueue.Job j) => IsOwn(j) || !IsMetered || !j.Smart && OverCellular;
        if (IsOwn(job) || MayRun(job) && !_queue.Waiting.Any(IsOwn)) return job;
        _queue.PutBack(job);
        return _queue.TakeWaiting(IsOwn) ?? _queue.TakeWaiting(MayRun);
    }

    /// <summary>One timer for the end of a pause after a bot check or a lost connection; nothing runs until then.</summary>
    private void ScheduleResume()
    {
        _resume?.Stop();
        if (!_started || !IsOnline || IsPaused || _queue.Waiting.Count == 0) return;
        if ((YouTubeBotCheck.PausedUntil ?? Later(_queue.PausedUntil) ?? _queue.RetryAt) is not { } until) return;
        if (_resume is null)
        {
            _resume = new DispatcherTimer();
            _resume.Tick += (_, _) => { _resume.Stop(); Pump(); Raise(); };
        }
        var wait = until - DateTimeOffset.UtcNow;
        _resume.Interval = (wait > TimeSpan.Zero ? wait : TimeSpan.Zero) + TimeSpan.FromSeconds(1);
        _resume.Start();
    }

    private string? _told;

    /// <summary>Android keeps the app running while the listener's songs download. Smart ones have time.</summary>
    private void KeepAlive()
    {
        var running = _active.Values.FirstOrDefault(a => !_queue.IsSmart(a.Job.Id));
        // Between two tries after a dropped connection it stays, too: it is a matter of seconds.
        var works = running is not null || _queue.RetryAt is not null && _queue.Waiting.Count > 0 && IsOnline && !IsPaused;
        var line = !works ? null : PendingCount == 1 ? Pending[0].DisplayTitle : L.F("%lld downloading", PendingCount);
        if (line == _told) return;
        _told = line;
        Platform.Current.KeepDownloading(line);
    }

    private async Task RunAsync(Active active)
    {
        var job = active.Job;
        var (track, ct) = (job.Track, active.Cts.Token);
        bool IsCurrent() => _active.GetValueOrDefault(job.Id) == active;
        try
        {
            await _removing;
            var song = await FromDeviceAsync(active, ct) ?? await FromServiceAsync(active, ct);
            if (!IsCurrent())
            {
                // Cancelled as it finished.
                if (Get(job.Id) is null && !_active.ContainsKey(job.Id)) File.Delete(Path.Combine(Store.Folder, song.File));
                return;
            }
            Saved(job, song);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception e)
        {
            if (!IsCurrent()) return;
            CheckNetwork();
            // That may have put it back in line already.
            if (!IsCurrent()) return;
            Failed(active, e);
        }
        _active.Remove(job.Id);
        SaveLine();
        Pump();
        RaiseSoon();
        if (job.Smart) Smart.Step();
    }

    private void Saved(DownloadQueue.Job job, DownloadedSong song)
    {
        // Known as Smart Downloads' first: it counts for their limit, and goes when others need the space.
        if (_queue.IsSmart(job.Id)) Smart.Finished(job.Id);
        Rests.Forget([job.Id]);
        if (_saved.TryGetValue(song.Id, out var old)) _songs.RemoveAll(s => ReferenceEquals(s, old));
        _saved[song.Id] = song;
        _songs.Insert(_songs.FindIndex(s => s.Date <= song.Date) is >= 0 and var at ? at : _songs.Count, song);
        _damaged.TryRemove(job.Id, out _);
        _anotherVersion.TryRemove(job.Id, out _);
        OnDisk(() =>
        {
            Store.Save(song);
            // Another device may still have one.
            if (!Store.HoldsAnotherVersion(song.Id) || !ReferenceEquals(Get(song.Id), song)) return;
            _anotherVersion[song.Id] = true;
            Dispatcher.UIThread.Post(Raise);
        });
        _playedFromFile.TryRemove(job.Id, out _);
        _queue.Complete(job.Id);
        _inLine = null;
        Forget(job.Id);
        Log.Info($"downloads: saved a {song.Track.Provider.RawValue()} song, {song.Bytes / 1024} KB{(song.FromDevice is { } device ? $" from another device ({device})" : song.Source is null ? "" : " from its copy")}");
        _ = WithItAsync(song);
    }

    private async Task<DownloadedSong> FromServiceAsync(Active active, CancellationToken ct)
    {
        var (job, track) = (active.Job, active.Job.Track);
        active.Version = Rests.VersionOf(job.Asked);
        var (target, source) = await SourceAsync(job, ct);
        // Background work: a download never takes the one try a bot-check pause leaves the played song.
        using var background = YouTubeBotCheck.Background();
        PlayableStream stream;
        if (target.Provider == ProviderId.YouTubeMusic) await Task.Delay(YouTubeRequests.TakeDownloadTurn(), ct);
        try { stream = _model.Played.StreamOf(target) ?? await _model.Streams.ResolveOnlineAsync(target, ct); }
        catch (Exception e) when (target.Provider == ProviderId.SoundCloud && LoadFailures.IsFinal(e))
        {
            // A Go+ preview, protected, or blocked here: the YouTube Music copy, as when it plays.
            if (!_model.TakesCopies(target) || await CopyAsync(target, ct) is not { } copy) throw e as ProviderException ?? ProviderException.Unplayable(e.Message);
            (target, source) = (copy, copy);
            stream = await _model.Streams.ResolveOnlineAsync(copy, ct);
        }
        active.IsSure = !stream.MayComeAsFile;
        var progress = new Progress<double>(p =>
        {
            if (_active.GetValueOrDefault(job.Id) != active) return;
            active.Progress = p;
            var now = Environment.TickCount64;
            if (now - _lastProgress < 250 && p < 1) return;
            _lastProgress = now;
            Progressed?.Invoke(job.Id);
        });
        var folder = Store.Folder;
        string file;
        long bytes;
        try { (file, bytes) = await Task.Run(() => SongFetch.SaveAsync(stream, folder, job.Id, target.Provider == ProviderId.SoundCloud, progress, ct), ct); }
        catch (HttpRequestException e) when (e.StatusCode is not null && target.Provider == ProviderId.YouTubeMusic)
        {
            // The remembered link is dead: the next try asks for another.
            _model.YouTube?.StreamResolver.Invalidate(target.ProviderID);
            throw;
        }
        return new DownloadedSong
        {
            Track = track, Source = source, File = file, Bytes = bytes, Date = DateTimeOffset.UtcNow,
            Duration = stream.Duration ?? source?.Duration ?? track.Duration, LoudnessDb = stream.LoudnessDb,
        };
    }

    private void Failed(Active active, Exception e)
    {
        var job = active.Job;
        var provider = job.Track.Provider.RawValue();
        var disk = e is UnauthorizedAccessException || IsDiskFull(e);
        if (!IsOnline && !disk)
        {
            // No connection: that is why, whatever it says. It waits for the next one.
            _queue.PutBack(job);
            return;
        }
        var smart = _queue.IsSmart(job.Id);
        _inLine = null;
        var why = Why(e);
        var lasting = active.IsSure && !DownloadQueue.IsNetworkFailure(e) && DownloadRests.IsLasting(e) && why != L.T("The download came back empty.");
        switch (_queue.Fail(job.Id, why, DownloadQueue.IsNetworkFailure(e), DownloadQueue.IsAboutSong(e)))
        {
            case DownloadQueue.Outcome.Paused:
                Log.Info("downloads: YouTube asks to confirm this isn't a bot: downloads pause");
                if (smart) Smart.Failed(job.Id, SmartDownloader.Failure.BotCheck);
                break;
            case DownloadQueue.Outcome.Retrying:
                Log.Info($"downloads: the network failed a {provider} song, it's tried again: {e.GetType().Name}");
                break;
            default:
                if (lasting) Rests.Failed(job.Id, active.Version, why);
                if (smart) Smart.Failed(job.Id, disk ? SmartDownloader.Failure.Disk : lasting ? SmartDownloader.Failure.Lasting : SmartDownloader.Failure.Passing);
                // What a setting asked for fails quietly, as on the iPhone, and is tried again after the next start, or its rest.
                else if (!_auto.Contains(job.Id)) _failedTracks[job.Id] = job.Asked;
                Forget(job.Id);
                if (!smart && DownloadQueue.IsAboutSong(e)) _ = SaveCopyAsync(job.Track);
                Log.Info($"downloads: couldn't save a {provider} song: {e.GetType().Name}: {e.Message}");
                break;
        }
    }

    private static bool IsDiskFull(Exception e) => e is IOException { HResult: SongFetch.DiskFull or SongFetch.DiskFullHere };

    /// <summary>What the list says about a song that couldn't be saved.</summary>
    private static string Why(Exception e) => e switch
    {
        // The queue knows a bot check by its words.
        _ when YouTubeBotCheck.IsBotCheck(e.Message) => e.Message,
        // Its reason alone: "can't play this song" isn't what went wrong here.
        ProviderException { Kind: ProviderErrorKind.Unplayable, Detail: { Length: > 0 } reason } => L.T(reason),
        _ when IsDiskFull(e) => L.T("There isn't enough free space on this phone."),
        HttpRequestException { StatusCode: not null } => L.T("The service didn't hand over the song. Try again later."),
        IOException or HttpRequestException => L.T("The connection broke off."),
        _ => AppModel.Describe(e),
    };

    // MARK: The audio

    /// <summary>The track whose audio is saved, and the copy when that isn't the song itself. Spotify's own audio is
    /// protected and never saved: the same song on YouTube Music is.</summary>
    private async Task<(Track Target, Track? Source)> SourceAsync(DownloadQueue.Job job, CancellationToken ct)
    {
        if (job.Source is { } known) return (known, known);
        var track = job.Track;
        if (track.Provider != ProviderId.Spotify) return (track, null);
        var copy = await CopyAsync(track, ct) ?? throw ProviderException.Unplayable("No copy of this song on YouTube Music to download.");
        return (copy, copy);
    }

    private async Task<Track?> CopyAsync(Track track, CancellationToken ct)
    {
        if (_model.YouTube is { } youtube) return await youtube.MatchSongAsync(track, ct, throwFailed: true) is { } found ? WebLinks.AsItself(found) : null;
        var results = await _model.Provider(ProviderId.YouTubeMusic)!.SearchAsync($"{track.Artists.FirstOrDefault()?.Name} {track.Title}", SearchScope.Songs, ct);
        return SongMatcher.Best(results.Tracks, track, 10, minimum: 4);
    }
}
