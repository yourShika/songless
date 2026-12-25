using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Services;

/// <summary>
/// Saves songs for offline listening (the iPhone's <c>DownloadCenter</c>): each song's audio is fetched the way the
/// player streams it (the same stream resolvers, headers and 4 MB ranges, YouTube's fragmented MP4 written out as the
/// flat file the player builds anyway), a Spotify song's from its YouTube Music copy, into <c>&lt;data&gt;\Downloads</c>.
/// Two at a time; a YouTube bot check pauses everything for an hour. A downloaded song then plays from disk
/// (<see cref="ServiceStreamResolver.Local"/>), online or not. UI thread.
/// </summary>
public sealed partial class DownloadCenter
{
    public enum Status { None, Queued, Downloading, Downloaded, Failed }

    private static DownloadCenter? _shared;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly DownloadQueue _queue = new();
    private readonly Dictionary<string, Active> _active = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _resume;
    private long _lastProgressTick;

    private sealed class Active(Track track, CancellationTokenSource cts)
    {
        public Track Track { get; } = track;
        public CancellationTokenSource Cts { get; } = cts;
        public double Progress { get; set; }
        /// <summary>The kind of device it comes from, while it does.</summary>
        public string? Device { get; set; }
    }

    public static DownloadCenter Shared => _shared ??= new DownloadCenter(App.Services);

    public DownloadStore Store { get; }

    /// <summary>Songs that can't be saved, and until when nothing here tries them of its own accord.</summary>
    internal DownloadRestStore Rests { get; }

    /// <summary>Anything changed: a song saved, removed, queued, progressed or failed.</summary>
    public event Action? Changed;

    /// <summary>Downloads wait for YouTube until then (it asked to confirm this isn't a bot, a download or anything
    /// else that asked it).</summary>
    public DateTimeOffset? PausedUntil => _queue.PausedUntil ?? (_queue.Waiting.Count > 0 ? YouTubeBotCheck.PausedUntil : null);

    public IReadOnlyDictionary<string, string> Failures => _queue.Failed;
    /// <summary>The ones that failed because of the song itself.</summary>
    public IEnumerable<KeyValuePair<string, string>> Unplayable => _queue.Unplayable;

    /// <summary>Waiting and running songs with their progress (0…1; waiting ones 0).</summary>
    public IReadOnlyList<(Track Track, double Progress, bool Running)> Pending =>
        [.. _active.Values.Select(a => (a.Track, a.Progress, true)), .. _queue.Waiting.Select(j => (j.Track, 0.0, false))];

    /// <summary>"From your iPhone" while a song comes from there.</summary>
    public string? ComesFrom(Track track) => FromDevice(_active.GetValueOrDefault(DownloadStore.SongId(track))?.Device);

    /// <summary>Remembers the failed songs themselves, for Retry.</summary>
    private readonly Dictionary<string, Track> _failedTracks = [];

    public IReadOnlyList<(Track Track, string Message)> FailedSongs =>
        [.. _queue.Failed.Where(f => _failedTracks.ContainsKey(f.Key)).Select(f => (_failedTracks[f.Key], f.Value))];

    private readonly AppServices _services;

    private DownloadCenter(AppServices services)
    {
        _services = services;
        Store = new DownloadStore(Path.Combine(AppPaths.Root, services.IsDemo ? "Downloads-demo" : "Downloads"), gathers: TimeSpan.FromMilliseconds(500),
            chosen: services.StandInChoices.Choice);
        Store.WriteFailed += DiskSaid;
        services.ReportFileProblem("Downloads", Store.Problem);
        Rests = new DownloadRestStore(Store.Folder, services.StandInChoices.All, log: Log.Info);
        Smart = new SmartDownloader(this, services);
        _ = ReceivedSong.CleanUp(Store.Folder); // what a song from another device left when Songless was closed
        Store.Changed += () => services.Dispatcher.TryEnqueue(Raise);
        ResumeQueue();
        WatchNetwork();
    }

    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _atStart;

    /// <summary>Hooks the store into playback: called once at launch, so downloaded songs play from disk.</summary>
    public static void Start(AppServices services)
    {
        var center = Shared;
        services.Streams.Local = center.LocalStream;
        // What is measured is kept by the audio that plays: the same file.
        services.FlowAnalyzer.AudioOf = track => DownloadedSong.AudioIdOf(track, center.Playing(track));
        services.Engine.DownloadBroken = (track, file) => !track.IsOwn && (center.MarkDamaged(track, file) || services.Played.Drop(track, file));
        services.Player.IsOnline = () => center.IsOnline;
        services.Player.StaysOffline = () => center.SavedOnly;
        services.Player.PlaysOffline = track => IsOnThisPC(track) || services.Own.MatchOf(track) is { } match && !services.Own.IsHere(track) && IsOnThisPC(match);
        bool IsOnThisPC(Track track) => services.Own.IsHere(track) || center.LocalStream(track) is not null || services.Played.Has(track);
        center.OnlineChanged += services.Player.ConnectionChanged;
        // Download Liked Songs and Keep Downloaded once the services restored their sign-ins; songs added to a kept
        // Songless playlist (here or on another device) download too. What the services have is looked at again when
        // nothing holds it back any more, and when Songless comes to the front.
        services.Mixes.Changed += () => services.Dispatcher.TryEnqueue(center.MixesChanged);
        services.Smart.Changed += () => services.Dispatcher.TryEnqueue(center.MixesChanged);
        OwnAccord.Connected += () => center.SyncKept();
        OwnAccord.Resumed += center.MeasureLoudness;
        // Held in a field: nothing else keeps a timer from being collected before it ticks.
        var later = _atStart = services.Dispatcher.CreateTimer();
        later.IsRepeating = false;
        later.Interval = TimeSpan.FromSeconds(8);
        later.Tick += (_, _) =>
        {
            center._started = true;
            center.Pump(); // the songs still waiting when the app was closed
            center.SyncLiked();
            center.SyncKeptMixes();
            center.SyncKept(force: true);
            center.Smart.Start();
            center.MeasureLoudness();
        };
        later.Start();
        // A song whose own service can't play it now (Spotify offline or without Connect) plays its saved copy. Not a song
        // saved from its own service: that file is what just failed.
        var inner = services.Player.Substitute;
        services.Player.Substitute = async (track, error) => (OwnShare.IsOwnOrFor(track) ? null : center.SavedCopy(track)) ?? (inner is null ? null : await inner(track, error));
    }

    /// <summary>The copy from another service that was saved for a song; not when the listener picked another version since, which
    /// can be reached.</summary>
    internal Track? SavedCopy(Track track) =>
        Store.Get(DownloadStore.SongId(track)) is { Source: not null } song && LocalStream(track) is not null
            && !song.MakesWayFor(_services.StandInChoices.Choice(song.Id, _services.Player.RefusedCopies), IsOnline)
            ? song.PlayableTrack : null;

    /// <summary>The download that plays for a song, unless its file is damaged or holds another version of it, or
    /// <paramref name="track"/> is another one the listener picked since it was saved. Any thread.</summary>
    internal DownloadedSong? Playing(Track track)
    {
        if (Usable(DownloadStore.SongId(track)) is not { } song) return null;
        // (The choice is read from its file: only when a copy that isn't the saved one is asked for.)
        if (track.Id == song.Id || track.Id == song.AudioId || !IsOnline) return song;
        return _services.StandInChoices.Choice(song.Id) is { } chosen && chosen.Id == track.Id && song.MakesWayFor(chosen, IsOnline) ? null : song;
    }

    private DownloadedSong? Usable(string songId) =>
        Store.Get(songId) is { } song && !_damaged.ContainsKey(songId) && !Store.HoldsAnotherVersion(songId) ? song : null;

    private PlayableStream? LocalStream(Track track)
    {
        if (Playing(track) is not { } song) return null;
        var path = Store.PathOf(song);
        if (!File.Exists(path)) return null;
        return new PlayableStream(new Uri(path)) { Duration = song.Duration, MimeType = MimeFor(Path.GetExtension(path)), LoudnessDb = song.LoudnessDb, AudioId = song.AudioId };
    }

    /// <summary>Saved songs whose file can't be played, until they are downloaded again or the app restarts. They stream;
    /// the files stay.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _damaged = [];

    /// <summary>The player couldn't play <paramref name="file"/>. When it is the song's download it isn't used any more,
    /// and a notice offers to download the song again; false for any other file.</summary>
    private bool MarkDamaged(Track track, Uri file)
    {
        var id = DownloadStore.SongId(track);
        if (Store.Get(id) is not { } song || !string.Equals(Path.GetFullPath(Store.PathOf(song)), Path.GetFullPath(file.LocalPath), StringComparison.OrdinalIgnoreCase)) return false;
        if (!_damaged.TryAdd(id, true)) return true;
        Log.Info($"downloads: the file of a {song.Track.Provider.RawValue()} song can't be played, it streams instead");
        Raise();
        ShellPage.Current?.ShowNotice(Strings.F("The download of “{0}” is damaged.", song.Track.DisplayTitle), InfoBarSeverity.Informational,
            Strings.T("Download Again"), () => Download([song.Track]));
        return true;
    }

    public Status StatusOf(Track track, out double progress)
    {
        var id = DownloadStore.SongId(track);
        progress = 0;
        if (Usable(id) is not null) return Status.Downloaded;
        if (_active.TryGetValue(id, out var a))
        {
            progress = a.Progress;
            return Status.Downloading;
        }
        if (_queue.IsQueued(id)) return Status.Queued;
        return _queue.Failed.ContainsKey(id) ? Status.Failed : Status.None;
    }

    public bool IsDownloaded(Track track) => Store.IsDownloaded(track) && !_damaged.ContainsKey(DownloadStore.SongId(track));

    /// <summary>Puts songs in line (ones already saved or waiting are skipped) and says how many. <paramref name="auto"/>
    /// (Download Liked Songs, Keep Downloaded): songs that failed are left until tried again by hand or, when it was because of
    /// the song, until their rest is over (<see cref="Rests"/>).</summary>
    public int Download(IEnumerable<Track> tracks, string? what = null, bool auto = false)
    {
        var list = CollectionDownloads.Downloadable(tracks).Where(t => t.IsPlayable).ToList();
        Smart.Claim(list);
        if (auto)
        {
            LeaveResting(list);
            list = [.. list.Where(t => !_queue.Failed.ContainsKey(DownloadStore.SongId(t)))];
        }
        else
        {
            Rests.Forget(list.Select(DownloadStore.SongId));
            foreach (var t in list) _failedTracks.Remove(DownloadStore.SongId(t));
        }
        var added = _queue.Enqueue(list, IsDownloaded);
        if (what is not null)
        {
            var text = added == 0
                ? Strings.F("“{0}” is already downloaded.", what)
                : added == 1 ? Strings.F("Downloading “{0}”", what) : Strings.F("Downloading {0} songs", added);
            ShellPage.Current?.ShowNotice(text, InfoBarSeverity.Informational, Strings.T("Downloads"), () => ShellPage.Current.Navigate("downloads"));
        }
        if (added > 0) WriteQueue(); // at once: the app may quit right after
        Pump();
        Raise();
        return added;
    }

    /// <summary>Of songs a setting asks for, those that rest are shown as failed, as if they had been tried again. One whose
    /// rest is over, or that has another copy now, may go.</summary>
    private void LeaveResting(IEnumerable<Track> tracks)
    {
        var (resting, over) = Rests.Look(tracks.Where(t => !IsDownloaded(t)));
        foreach (var track in over) _queue.DismissFailure(DownloadStore.SongId(track));
        var fresh = resting.Count(r => !_queue.Failed.ContainsKey(DownloadStore.SongId(r.Song)));
        foreach (var (track, why) in resting)
            if (_queue.LeaveOut(DownloadStore.SongId(track), why)) _failedTracks[DownloadStore.SongId(track)] = track;
        if (fresh > 0) Log.Info($"downloads: {fresh} songs couldn't be saved lately and rest");
    }

    public void Cancel(Track track)
    {
        var id = DownloadStore.SongId(track);
        if (_queue.IsSmart(id)) Smart.Decline(track);
        if (_active.Remove(id, out var a)) a.Cts.Cancel();
        if (_queue.Cancel(id)) WriteQueue(); // at once: what was cancelled must not come back at the next start
        Pump();
        Raise();
    }

    public void CancelAll()
    {
        foreach (var a in _active.Values) a.Cts.Cancel();
        _active.Clear();
        _queue.CancelAll();
        Smart.Rest();
        WriteQueue();
        Raise();
    }

    public void Remove(Track track)
    {
        Cancel(track);
        Smart.Decline(track);
        Store.Remove(DownloadStore.SongId(track));
        // At once: it must not come back. Once for many songs removed together.
        if (_line?.NamesSaved == true || !_queueWrite.IsCompleted || _queueSave is { IsRunning: true }) WriteQueueIn(TimeSpan.FromMilliseconds(1));
    }

    public void RemoveAll()
    {
        CancelAll();
        Smart.Rest(removed: true);
        Store.RemoveAll();
        WriteQueue(); // the line may name saved songs
    }

    public void DismissFailure(Track track)
    {
        _queue.DismissFailure(DownloadStore.SongId(track));
        _failedTracks.Remove(DownloadStore.SongId(track));
        Raise();
    }

    /// <summary>What is on screen follows the downloads at most this often: many songs may come from another device each
    /// second, with several changes each, and drawing for every one left no time for clicks.</summary>
    private static readonly TimeSpan BetweenChanges = TimeSpan.FromMilliseconds(400);

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _raiseLater;
    private long _raisedAt = -1000;

    /// <summary>Something changed (UI thread): told at once, or, shortly after the last time, a moment later for everything
    /// since then.</summary>
    internal void Raise()
    {
        var since = Environment.TickCount64 - _raisedAt;
        if (since >= BetweenChanges.TotalMilliseconds)
        {
            _raiseLater?.Stop();
            Tell();
            return;
        }
        if (_raiseLater is null)
        {
            _raiseLater = _services.Dispatcher.CreateTimer();
            _raiseLater.IsRepeating = false;
            _raiseLater.Tick += (_, _) => Tell();
        }
        if (_raiseLater.IsRunning) return;
        _raiseLater.Interval = BetweenChanges - TimeSpan.FromMilliseconds(since);
        _raiseLater.Start();
    }

    private void Tell()
    {
        _raisedAt = Environment.TickCount64;
        Changed?.Invoke();
        // From its end on: however long drawing took, there is time for something else before the next one.
        _raisedAt = Environment.TickCount64;
    }

    private void Pump()
    {
        // Offline: everything waits until the connection is back (CheckNetwork pumps then).
        if (!IsOnline) return;
        // A full-screen game runs (Game Mode): the next ones start once it's over.
        if (GameMode.HoldsBack(Pump)) return;
        // YouTube's bot-check pause, whoever met it (a played song, a Canvas lookup): downloads wait it out without asking.
        if (YouTubeBotCheck.PausedUntil is { } botPause)
        {
            if (PausedUntil != _savedPause) SaveQueue();
            ScheduleResume(botPause);
            PumpFromDevices();
            return;
        }
        if (_queue.PausedUntil is null) _askedInPause.Clear();
        while (_queue.TakeNext() is { } job)
        {
            var cts = new CancellationTokenSource();
            _active[job.Id] = new Active(job.Track, cts);
            _ = StartAsync(job, cts.Token);
        }
        ScheduleResume();
        if (_queue.PausedUntil is not null) PumpFromDevices();
    }

    /// <summary>After a bot check or a network failure: one timer for the end of the pause (nothing runs until then).</summary>
    private void ScheduleResume(DateTimeOffset? botPause = null)
    {
        if ((botPause ?? _queue.PausedUntil ?? _queue.RetryAt) is not { } until)
        {
            _resume?.Stop();
            return;
        }
        if (_resume is null)
        {
            _resume = _services.Dispatcher.CreateTimer();
            _resume.IsRepeating = false;
            _resume.Tick += (_, _) => Pump();
        }
        _resume.Stop();
        var wait = until - DateTimeOffset.UtcNow;
        _resume.Interval = (wait > TimeSpan.Zero ? wait : TimeSpan.Zero) + TimeSpan.FromSeconds(1);
        _resume.Start();
    }

    private async Task RunAsync(DownloadQueue.Job job, CancellationToken ct)
    {
        var track = job.Track;
        // Whether a failure says all there is to say about the song, and which copy it is about.
        var (isSure, version) = (true, Rests.VersionOf(job.Asked));
        try
        {
            var (target, source) = await SourceAsync(job, ct);
            PlayableStream stream;
            // Background work: a download never takes the bot-check pause's one try (that's the played song's).
            using var background = YouTubeBotCheck.Background();
            try
            {
                if (target.Provider == ProviderId.YouTubeMusic) await Task.Delay(YouTubeRequests.TakeDownloadTurn(), ct);
                stream = await _services.Streams.ResolveStreamAsync(target, forceRefresh: false, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException && target.Provider == ProviderId.YouTubeMusic)
            {
                // Age-restricted or removed on YouTube: the SoundCloud copy is saved (YouTube Music, Then SoundCloud).
                Track? copy = null;
                try { copy = await _services.SoundCloudCopyAsync(target, e, forDownload: true); }
                catch (Exception unasked) when (unasked is ProviderException or HttpRequestException or OperationCanceledException) { isSure = false; }
                if (copy is null) throw;
                source = WebLinks.AsItself(copy);
                stream = await _services.Streams.ResolveStreamAsync(source, forceRefresh: false, ct);
            }
            isSure = !stream.MayComeAsFile;
            var progress = new Progress<double>(p =>
            {
                if (!_active.TryGetValue(job.Id, out var a)) return;
                a.Progress = p;
                var now = Environment.TickCount64;
                if (now - _lastProgressTick < 250 && p < 1) return;
                _lastProgressTick = now;
                Raise();
            });
            string file;
            long bytes;
            try
            {
                (file, bytes) = await Task.Run(() => FetchAsync(stream, Store.Folder, job.Id, progress, ct), ct);
            }
            catch (HttpRequestException e) when (e.StatusCode is not null && (source ?? target).Provider == ProviderId.YouTubeMusic)
            {
                // The remembered link is dead: Retry asks for another.
                _services.YouTube?.StreamResolver.Invalidate((source ?? target).ProviderID);
                throw;
            }
            if (!_active.ContainsKey(job.Id))
            {
                // Cancelled as it finished.
                File.Delete(Path.Combine(Store.Folder, file));
                return;
            }
            Saved(job, new DownloadedSong
            {
                Track = track,
                Source = source,
                File = file,
                Bytes = bytes,
                Date = DateTimeOffset.UtcNow,
                Duration = stream.Duration ?? source?.Duration ?? track.Duration,
                LoudnessDb = stream.LoudnessDb,
            });
            Log.Info($"downloads: saved a {track.Provider.RawValue()} song, {bytes / 1024} KB{(source is null ? "" : $" from its {source.Provider.DisplayName()} copy")}");
            _queue.Complete(job.Id);
            // The Canvas clip goes with it (in the background: the next song needn't wait), when the song was downloaded
            // on its own (decided when it was queued, so the last song of a batch doesn't count). Many songs at once would
            // each cost a search and a player request: their Canvas is looked up when they play.
            if (job.Single) _ = SaveCanvasAsync(track, job.Id, CancellationToken.None);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _queue.Complete(job.Id);
        }
        catch (Exception e)
        {
            var message = e.Message;
            var smart = _queue.IsSmart(job.Id);
            var (why, network) = (Why(e, track), DownloadQueue.IsNetworkFailure(e) || LostConnection(e));
            var lasting = isSure && !network && DownloadRests.IsLasting(e) && why != Strings.T("The download came back empty.");
            switch (_queue.Fail(job.Id, why, network, DownloadQueue.IsAboutSong(e)))
            {
                case DownloadQueue.Outcome.Paused:
                    Log.Info("downloads: YouTube asks to confirm this isn't a bot: downloads pause for an hour");
                    if (smart) Smart.Failed(job.Id, SmartDownloader.Failure.BotCheck);
                    if (smart && _queue.Waiting.Count == 0) break;
                    ShellPage.Current?.ShowNotice(Strings.T("YouTube asks to confirm this isn't a bot. Downloads wait an hour."), InfoBarSeverity.Warning);
                    break;
                case DownloadQueue.Outcome.Retrying:
                    Log.Info($"downloads: the network failed a {track.Provider.RawValue()} song, it's tried again: {Log.Redact(message)}");
                    break;
                default:
                    if (lasting) Rests.Failed(job.Id, version, why);
                    if (smart)
                        Smart.Failed(job.Id, e is IOException and not HttpIOException or UnauthorizedAccessException ? SmartDownloader.Failure.Disk
                            : lasting ? SmartDownloader.Failure.Lasting : SmartDownloader.Failure.Passing);
                    else _failedTracks[job.Id] = job.Asked; // Retry saves the same copy
                    Log.Info($"downloads: couldn't save a {track.Provider.RawValue()} song: {Log.Redact(message)}");
                    if (!smart && DownloadQueue.IsAboutSong(e)) _ = SaveCopyAsync(track);
                    break;
            }
        }
        finally
        {
            _active.Remove(job.Id);
        }
        Ended(job);
    }

    /// <summary>What the list of downloads says about a song that couldn't be saved, in the app's language.</summary>
    private static string Why(Exception e, Track track) => e switch
    {
        // Its reason alone: "can't play this song" isn't what went wrong here.
        ProviderException { Kind: ProviderErrorKind.Unplayable, Detail: { Length: > 0 } reason } => reason,
        ProviderException { Kind: ProviderErrorKind.NotFound } => Strings.T("Not found."),
        ProviderException { Kind: ProviderErrorKind.NotSignedIn } => Strings.T("Sign in to use this."),
        ProviderException { Kind: ProviderErrorKind.Server } server => Strings.F("Server error {0}: {1}", server.StatusCode, server.Detail),
        ProviderException { Kind: ProviderErrorKind.Decoding } unread => Strings.F("Unexpected response: {0}", unread.Detail),
        _ => OpenMusic.App.ViewModels.PageViewModel.Friendly(e, track.Provider),
    };

    /// <summary>The song's file is there, from its service or another device. One of Smart Downloads is known as theirs first:
    /// it counts for their limit and goes when others need the space.</summary>
    private void Saved(DownloadQueue.Job job, DownloadedSong song)
    {
        if (_queue.IsSmart(job.Id)) Smart.Finished(job.Id);
        Rests.Forget([job.Id]);
        Store.Save(song);
        _damaged.TryRemove(job.Id, out _);
        if (LacksLoudness(song)) MeasureLoudness();
    }

    /// <summary>A download is through, whatever became of it: on with the next one.</summary>
    private void Ended(DownloadQueue.Job job)
    {
        SaveQueue();
        Pump();
        Raise();
        if (job.Smart) Smart.Step();
    }

    /// <summary>The track whose audio is saved, and the YouTube Music copy when that isn't the song itself (Spotify
    /// has no audio to save, so its match on YouTube Music is saved, as the player's stand-in plays it).</summary>
    private async Task<(Track Target, Track? Source)> SourceAsync(DownloadQueue.Job job, CancellationToken ct)
    {
        // Asked for while a copy played it: that one.
        if (job.Source is { } known) return (known, known);
        var track = job.Track;
        // Spotify's own audio is DRM-protected and never saved: its YouTube Music copy is.
        if (track.Provider != ProviderId.Spotify) return (track, null);
        Track? match;
        if (_services.YouTube is { } youtube) match = await youtube.MatchSongAsync(track, ct, throwFailed: true, refused: _services.Player.RefusedCopies);
        else
        {
            var mock = _services.ProviderFor(ProviderId.YouTubeMusic);
            var query = string.Join(' ', new[] { track.Artists.FirstOrDefault()?.Name, track.Title }.Where(s => !string.IsNullOrEmpty(s)));
            var results = await mock.SearchAsync(query, SearchScope.Songs, ct);
            match = OpenMusic.Providers.YouTube.SongMatcher.Best(results.Tracks, track, 10, minimum: 4);
        }
        if (match is null) throw ProviderException.Unplayable(Strings.T("No copy of this song on YouTube Music to download."));
        var source = WebLinks.AsItself(match);
        return (source, source);
    }

    /// <summary>Saves a resolved stream as one file: a local file is copied, YouTube's fragmented MP4 is written flat
    /// (as the player reads it), anything else is fetched as it is. HLS can't be saved this way.</summary>
    internal static async Task<(string File, long Bytes)> FetchAsync(PlayableStream stream, string folder, string songId, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var url = stream.Url;
        if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true || url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            throw ProviderException.Unplayable(Strings.T("This song only streams in pieces (HLS) and can't be downloaded."));
        Stream source;
        long length;
        string extension;
        HttpResponseMessage? response = null;
        if (url.IsFile)
        {
            source = File.OpenRead(url.LocalPath);
            length = source.Length;
            extension = Path.GetExtension(url.LocalPath).TrimStart('.');
        }
        else if (stream.HttpHeaders.Count > 0 && await RemuxedStream.OpenAsync(url, stream.HttpHeaders, ct).ConfigureAwait(false) is { } flat)
        {
            source = flat;
            length = flat.Length;
            extension = "m4a";
        }
        else
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (name, value) in stream.HttpHeaders) request.Headers.TryAddWithoutValidation(name, value);
            response = await StallLimit.RunAsync(t => Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, t), ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            length = response.Content.Headers.ContentLength ?? 0;
            var type = response.Content.Headers.ContentType?.MediaType ?? stream.MimeType ?? "";
            extension = ExtensionFor(type, url);
            source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        }
        var file = DownloadStore.FileName(songId, extension.Length == 0 ? "m4a" : extension);
        var path = Path.Combine(folder, file);
        var part = path + ".part";
        try
        {
            await using (source.ConfigureAwait(false))
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 18];
                long done = 0;
                int read;
                // The other sources have their own limit, and open the connection again.
                while ((read = response is null ? await source.ReadAsync(buffer, ct).ConfigureAwait(false)
                    : await StallLimit.RunAsync(t => source.ReadAsync(buffer, t).AsTask(), ct).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    if (length > 0) progress.Report(Math.Min(1, (double)done / length));
                }
                if (done == 0) throw ProviderException.Unplayable(Strings.T("The download came back empty."));
            }
            File.Move(part, path, overwrite: true);
            return (file, new FileInfo(path).Length);
        }
        catch
        {
            try { File.Delete(part); } catch (IOException) { }
            throw;
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static string ExtensionFor(string mime, Uri url) => mime.ToLowerInvariant() switch
    {
        "audio/mpeg" or "audio/mp3" => "mp3",
        "audio/mp4" or "audio/m4a" or "audio/aac" or "audio/x-m4a" => "m4a",
        "audio/webm" => "webm",
        "audio/ogg" or "audio/opus" => "ogg",
        "audio/wav" or "audio/x-wav" => "wav",
        _ => Path.GetExtension(url.AbsolutePath).TrimStart('.') is { Length: > 0 and <= 4 } ext ? ext : "m4a",
    };

    private static string MimeFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".webm" => "audio/webm",
        ".ogg" => "audio/ogg",
        _ => "audio/mp4",
    };

    /// <summary>"84.2 MB".</summary>
    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : value.ToString(value >= 100 ? "0" : "0.0", System.Globalization.CultureInfo.CurrentCulture) + " " + units[unit];
    }
}
