using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core;

/// <summary>
/// The one place playback is controlled from. Owns the queue and routes each track to its provider's engine.
/// Port of Sources/OpenMusicCore/Playback/PlayerController.swift with the same semantics.
/// <para>
/// Queue model: <see cref="Queue"/> holds the entries before <see cref="CurrentIndex"/> (<see cref="PreviousEntries"/>),
/// the current entry, and Up Next (after it). Entries come from the played context (album, playlist), from the user
/// (Play Next, Add to Queue, insert), or from autoplay radio. Shuffle reorders only context entries in Up Next;
/// user-queued entries stay in front and autoplay entries stay at the end. Only entries that were reached stand before the
/// current one: what a start further down a list or a jump skips waits behind the list's end (<see cref="QueueOrder"/>).
/// Earlier entries are never reordered, so Previous walks back through the queue in order. What the listener actually
/// heard is a separate list, <see cref="ListeningHistory"/>.
/// </para>
/// <para>
/// Threading: like Swift's <c>@MainActor</c>, use it from one thread that has a <see cref="SynchronizationContext"/>
/// (the UI thread; <see cref="Threading.MainThreadContext"/> elsewhere). Loads and radio fetches start on a later turn of
/// that context, as Swift's <c>Task { }</c> does, and resume on it.
/// </para>
/// </summary>
public sealed partial class PlayerController : INotifyPropertyChanged
{
    // MARK: Published state

    private readonly List<QueueEntry> _queue = [];
    private QueueEntry[]? _queueView;
    private int? _currentIndex;
    private PlaybackState _state = PlaybackState.Idle;
    private double _currentTime;
    private double? _duration;
    private string? _lastError;
    private List<PlayedTrack> _recentlyPlayed = [];
    private SleepTimer _sleepTimer = SleepTimer.Off;
    private RepeatMode _repeatMode = RepeatMode.Off;
    private bool _autoplay = true;
    private bool _normalizationEnabled = true;
    private string? _outputDeviceId;

    /// <summary>The whole queue, earlier entries included. A snapshot: it doesn't change under the caller.</summary>
    public IReadOnlyList<QueueEntry> Queue => _queueView ??= [.. _queue];

    /// <summary>Index into <see cref="Queue"/> of the current entry, null when nothing is loaded.</summary>
    public int? CurrentIndex
    {
        get => _currentIndex;
        private set
        {
            if (_currentIndex == value) return;
            _currentIndex = value;
            Raise();
            RaiseCursorDerived();
        }
    }

    public PlaybackState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            _state = value;
            Raise();
            Raise(nameof(IsPlaying));
        }
    }

    public double CurrentTime
    {
        get => _currentTime;
        private set
        {
            _timeSetAt = _scheduler.Now;
            if (_currentTime.Equals(value)) return;
            _currentTime = value;
            Raise();
        }
    }

    /// <summary>When <see cref="CurrentTime"/> was set last: <see cref="ExactTime"/> goes on from there.</summary>
    private DateTimeOffset? _timeSetAt;

    /// <summary>Where the song is at this moment, for what has to fit to a tenth of a second: <see cref="CurrentTime"/>
    /// moves with the engine's ticks, and the clock carries it on between them (at most a second).</summary>
    public double ExactTime
    {
        get
        {
            if (_state != PlaybackState.Playing || _timeSetAt is not { } at) return _currentTime;
            var since = Math.Clamp((_scheduler.Now - at).TotalSeconds, 0, 1);
            return Math.Min(_currentTime + since * HeardRate, Math.Max(_currentTime, _duration ?? double.PositiveInfinity));
        }
    }

    public double? Duration
    {
        get => _duration;
        private set
        {
            if (Nullable.Equals(_duration, value)) return;
            _duration = value;
            Raise();
        }
    }

    public string? LastError
    {
        get => _lastError;
        private set
        {
            if (_lastError == value) return;
            _lastError = value;
            Raise();
        }
    }

    /// <summary>Tracks the listener heard for 30 s (or half their length), newest first, one entry per track. Includes the
    /// current song once it counts; <see cref="ListeningHistory"/> is the list to show.</summary>
    public IReadOnlyList<PlayedTrack> RecentlyPlayed => _recentlyPlayed;

    public SleepTimer SleepTimer
    {
        get => _sleepTimer;
        private set
        {
            if (_sleepTimer == value) return;
            _sleepTimer = value;
            Raise();
            Raise(nameof(SleepTimerRemaining));
        }
    }

    public bool Shuffle
    {
        get => _shuffleEnabled;
        set => SetShuffle(value);
    }

    /// <summary>Shuffle, and whether it also brings songs that aren't in the queue but fit it
    /// (<see cref="ShuffleDiscovery"/>).</summary>
    public ShuffleMode ShuffleMode
    {
        get => !_shuffleEnabled ? ShuffleMode.Off : _discovers ? ShuffleMode.Discover : ShuffleMode.On;
        set
        {
            SetShuffle(value != ShuffleMode.Off);
            SetDiscovers(value == ShuffleMode.Discover);
        }
    }

    public RepeatMode RepeatMode
    {
        get => _repeatMode;
        set
        {
            if (_repeatMode == value) return;
            var rested = RepeatsPlaylist;
            _repeatMode = value;
            Raise();
            Raise(nameof(RepeatsPlaylist));
            Raise(nameof(DiscoverRests));
            QueueDidChange();
            // The playlist doesn't repeat any more: Autoplay and Shuffle & Discover go on.
            if (rested)
            {
                ExtendWithRadioIfNeeded();
                AddDiscoveries();
            }
        }
    }

    /// <summary>Continue with radio tracks when the queue runs out.</summary>
    public bool Autoplay
    {
        get => _autoplay;
        set
        {
            var old = _autoplay;
            _autoplay = value;
            if (old != value) Raise();
            if (value && !old) ExtendWithRadioIfNeeded();
            if (!value && old) AutoplayTurnedOff();
        }
    }

    /// <summary>Autoplay's entries the listener moved: they count as the listener's own and stay when Autoplay is turned off.</summary>
    private readonly HashSet<Guid> _movedAutoplay = [];

    /// <summary>Autoplay was turned off: "Autoplay picks similar songs when the queue ends" no longer holds. Its songs that
    /// haven't played leave Up Next (not those the listener moved), a fetch still running is dropped, and a queue that
    /// waited for it ends (audit 2026-12-20, BUG-31).</summary>
    private void AutoplayTurnedOff()
    {
        var waited = _pendingRadioAdvance;
        _radioCts?.Cancel();
        _radioCts = null;
        _radioTask = null;
        var doomed = UpNext.Where(e => e.IsAutoplay && !_movedAutoplay.Contains(e.Uid)).Select(e => e.Uid).ToHashSet();
        if (doomed.Count > 0) ClearUpNextWhere(e => doomed.Contains(e.Uid));
        if (waited is null) return;
        if (!StartPendingEntry())
        {
            CancelRadioAdvance();
            EndQueue();
        }
    }

    /// <summary>0…1</summary>
    public float Volume
    {
        get => _volumeLevel;
        set
        {
            _volumeLevel = Math.Clamp(value, 0, 1);
            if (_activeEngine is not null) _activeEngine.Volume = EngineVolume;
            Raise();
        }
    }

    /// <summary>Loudness normalization for engines that support it (<see cref="IConfigurableAudioEngine"/>).</summary>
    public bool NormalizationEnabled
    {
        get => _normalizationEnabled;
        set
        {
            _normalizationEnabled = value;
            ApplyAudioSettingsToAllEngines();
            Raise();
        }
    }

    /// <summary>Crossfade in seconds, 0…12. 0 (the default) means a gapless-style handoff with no overlap.</summary>
    public double CrossfadeDuration
    {
        get => _crossfadeSeconds;
        set
        {
            _crossfadeSeconds = Math.Clamp(value, 0, MaxCrossfade);
            ApplyAudioSettingsToAllEngines();
            Raise();
        }
    }

    /// <summary>Audio endpoint id, null for the system default.</summary>
    public string? OutputDeviceId
    {
        get => _outputDeviceId;
        set
        {
            _outputDeviceId = value;
            ApplyAudioSettingsToAllEngines();
            Raise();
        }
    }

    /// <summary>Called once each time a track counts as played (see <see cref="RecentlyPlayed"/>).</summary>
    public Action<PlayedTrack>? OnTrackPlayed { get; set; }

    /// <summary>Private Session: plays aren't added to History (nor passed to <see cref="OnTrackPlayed"/>), as Swift's
    /// <c>isPrivate</c>. While it plays in sync, another device's counts too.</summary>
    public bool IsPrivate
    {
        get => _isPrivate || _sync is { IsPrivate: true };
        set => _isPrivate = value;
    }

    private bool _isPrivate;

    /// <summary>Called once a song was heard for half a minute, with the one that comes after it (null: none): time to keep
    /// what will be heard again (<see cref="Library.PlayedSongs"/>). Not in a Private Session.</summary>
    public Action<Track, Track?>? OnListened { get; set; }

    /// <summary>Called with the entries <see cref="RemoveFromHistory"/> and <see cref="ClearHistory"/> took out (the play
    /// log forgets the same plays) and with the ones <see cref="MergeHistory"/> brought in (undo, a backup).</summary>
    public Action<IReadOnlyList<PlayedTrack>>? OnHistoryRemoved { get; set; }

    /// <inheritdoc cref="OnHistoryRemoved"/>
    public Action<IReadOnlyList<PlayedTrack>>? OnHistoryMerged { get; set; }

    /// <summary>Asked when a track fails to load: another service's copy to play in its place, or null to skip as usual
    /// (Swift: <c>substitute</c>). The stand-in carries <c>Extra["substituteFor"]</c>, so it is never asked about again.</summary>
    public Func<Track, Exception, Task<Track?>>? Substitute { get; set; }

    /// <summary>Asked before a song loads: true when its service only shows songs here, or another one is the Main Service
    /// (Settings › Playback), so the song plays from <see cref="Substitute"/>'s copy at once, without asking its own service
    /// (Swift: playsElsewhere). Without a copy it is skipped as any song that can't play, unless
    /// <see cref="PlaysItself"/>.</summary>
    public Func<Track, bool>? PlaysElsewhere { get; set; }

    /// <summary>The service's song one of the listener's own files is matched to, or null
    /// (<see cref="Library.OwnShare.Shared"/>): the radio and Autoplay start from it. Nothing is looked for.</summary>
    public Func<Track, Track?>? MatchOf { get; set; }

    /// <summary>Asked when a song that <see cref="PlaysElsewhere"/> has no copy there: true, it plays from its own service
    /// (Swift: playsItself).</summary>
    public Func<Track, bool>? PlaysItself { get; set; }
    /// <summary>The entries that had no copy and play from their own service: not looked for again.</summary>
    private readonly HashSet<Guid> _playsItself = [];
    private int _sources;

    /// <summary>Another service was chosen to play from: entries that hold a copy because of <see cref="PlaysElsewhere"/> are
    /// their own songs again, and all are looked for again, the next one now. What plays goes on as it is (Swift:
    /// sourcesChanged).</summary>
    public void SourcesChanged()
    {
        _sources++;
        var back = Enumerable.Range(0, _queue.Count).Where(i => i != _currentIndex && _queue[i].PlaysFor is not null).ToList();
        if (back.Count > 0)
        {
            MutateQueue(q =>
            {
                foreach (var i in back) q[i] = q[i] with { Track = q[i].PlaysFor!, PlaysFor = null };
            });
            Notify(PlayerChange.Queue);
        }
        _playsItself.Clear();
        _standInAsked.Clear();
        _standInRetried.Clear();
        var marked = _passedOver.Count > 0;
        ForgetAhead();
        _refusedCopies.Clear();
        ForgetAnswers?.Invoke(null);
        // The lists show the marks: none is left.
        if (marked) Notify(PlayerChange.Queue);
        UpdatePrepareNext();
    }

    private bool IsFromElsewhere(QueueEntry entry) => Substitute is not null && !IsStandIn(entry.Track)
        && !_playsItself.Contains(entry.Uid) && PlaysElsewhere?.Invoke(entry.Track) == true;

    /// <summary>A song's tempo as far as it is known (Flow's measurement), so Shuffle can let tempos follow each other
    /// (<see cref="SmartShuffle"/>; Swift: shuffleTempo).</summary>
    public Func<Track, double?>? ShuffleTempo { get; set; }

    /// <summary>Asked for the next song when it belongs to another engine than the one playing, or
    /// <see cref="PlaysElsewhere"/>: the copy it will play from (a Spotify song played from YouTube Music, as the current one
    /// is), or null. Given the next song and the
    /// current one. The copy goes into its queue entry ahead of time, so the playing engine can prepare it and blend
    /// into it (Flow, crossfade) and hand it over as the song the controller then loads. Asked once per entry (once
    /// more a minute after an answer of none).</summary>
    public Func<Track, Track, Task<Track?>>? StandInAhead { get; set; }
    /// <summary>The entries <see cref="StandInAhead"/> was asked about (in flight or answered).</summary>
    private readonly HashSet<Guid> _standInAsked = [];
    /// <summary>The entries whose answer was none once: asked once more after a while (a moment offline, a match that
    /// failed, YouTube's bot-check pause), not again after that.</summary>
    private readonly HashSet<Guid> _standInRetried = [];
    private static readonly TimeSpan StandInRetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>A track that failed for good. <paramref name="Skipped"/>: the player goes on to another one, else it stops
    /// here. <paramref name="Error"/> is null when the song failed while it played.</summary>
    public sealed record LoadFailure(Track Track, string Message, Exception? Error, bool IsNetwork, bool Skipped)
    {
        /// <summary>Its entry in the queue, for a button that offers another version (<see cref="ChooseCopy"/>).</summary>
        public Guid? Entry { get; init; }
        /// <summary>Another copy of the song was asked for and there is none, or it can't play either.</summary>
        public bool HasNoCopy { get; init; }
    }

    /// <summary>Told about every track that failed for good, just before it's skipped (the app shows why).</summary>
    public Action<LoadFailure>? OnLoadFailure { get; set; }

    /// <summary>Whether this PC has a connection; null: always.</summary>
    public Func<bool>? IsOnline { get; set; }

    /// <summary>Saved Only: offline on purpose, so nothing is tried over the network even though it is there.</summary>
    public Func<bool>? StaysOffline { get; set; }

    /// <summary>Whether a song plays without a connection (it is downloaded).</summary>
    public Func<Track, bool>? PlaysOffline { get; set; }

    /// <summary>Told which songs were passed over offline to get to a downloaded one.</summary>
    public Action<IReadOnlyList<Track>>? OnSkippedOffline { get; set; }

    /// <summary>The queue ran out and Autoplay couldn't load similar songs: the app offers to try again
    /// (<see cref="RetryAutoplay"/>).</summary>
    public Action? OnAutoplayFailed { get; set; }

    /// <summary>The queue ran out, and Autoplay has nothing to start from: it holds only files of the listener's that no service's
    /// song is known for. Told once, with the last of them.</summary>
    public Action<Track>? OnAutoplayWithoutMatch { get; set; }

    private bool _isWaitingForConnection;

    /// <summary>Offline, and nothing further on is downloaded: the player stays on its song and goes on by itself once
    /// <see cref="ConnectionChanged"/> says the connection is back. Pause ends the wait.</summary>
    public bool IsWaitingForConnection
    {
        get => _isWaitingForConnection;
        private set
        {
            if (_isWaitingForConnection == value) return;
            _isWaitingForConnection = value;
            _waitLimit?.Cancel();
            _waitRetry?.Cancel();
            // Music doesn't start by itself hours later.
            _waitLimit = value ? _scheduler.Schedule(ConnectionWaitLimit, Pause) : null;
            _waitRetry = value ? _scheduler.Schedule(ConnectionRetryInterval, TryWhileWaiting) : null;
            Raise();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // MARK: Derived state

    public Track? Current => CurrentEntry?.Track;

    public QueueEntry? CurrentEntry => _currentIndex is { } i && i >= 0 && i < _queue.Count ? _queue[i] : null;

    /// <summary>Where the current entry came from.</summary>
    public PlaybackContext? CurrentContext => CurrentEntry?.Context;

    /// <summary>An album plays, not shuffled: <see cref="CrossfadeStyle.KeepsTogether"/> leaves out the step from its end to its
    /// front, which waits there when it was started further down.</summary>
    public bool PlaysAlbumInOrder => CurrentContext?.Kind == PlaybackContextKind.Album && !_shuffleEnabled;

    /// <summary>"Playing from &lt;album/playlist&gt;", or null when the current entry has no context.</summary>
    public string? SourceLabel => CurrentContext?.Label;

    /// <summary>Index in <see cref="Queue"/> where Up Next begins. Converts Up Next offsets to queue indices.</summary>
    public int UpNextStartIndex => _currentIndex is { } i ? Math.Min(i + 1, _queue.Count) : 0;

    public IReadOnlyList<QueueEntry> UpNext => new ArraySegment<QueueEntry>((QueueEntry[])Queue, UpNextStartIndex, _queue.Count - UpNextStartIndex);

    /// <summary>What plays after the current entry: the next one that isn't passed over, from the front again with Repeat All.
    /// Null at the end. (Repeat One's own next time round isn't it.) Port: nextEntry.</summary>
    public QueueEntry? NextEntry => _currentIndex is { } i && NextIndex(_repeatMode == RepeatMode.All) is { } n && n != i ? _queue[n] : null;

    /// <summary>The same for a row of Up Next, in the queue as it stands. Port: entryAfter.</summary>
    public QueueEntry? EntryAfter(Guid uid)
    {
        var at = _queue.FindIndex(e => e.Uid == uid);
        if (at < 0) return null;
        if (_queue.FindIndex(at + 1, e => !IsPassedOver(e.Uid)) is var next and >= 0) return _queue[next];
        return _repeatMode == RepeatMode.All ? _queue.Take(at).FirstOrDefault(e => !IsPassedOver(e.Uid)) : null;
    }

    /// <summary>Queue entries before the current one, in queue order: songs that were current, or passed over because they
    /// can't play. Not a record of listening (<see cref="ListeningHistory"/>).</summary>
    public IReadOnlyList<QueueEntry> PreviousEntries =>
        _currentIndex is { } i ? new ArraySegment<QueueEntry>((QueueEntry[])Queue, 0, Math.Min(i, _queue.Count)) : Array.Empty<QueueEntry>();

    /// <summary>
    /// Songs the listener actually heard, newest first: the queue panel's History. A song is listed once it has played
    /// for 30 seconds of listening time, or half its length if that's shorter (Spotify's stream count). Seeking ahead
    /// doesn't add listening time. One entry per song; it outlives the queue; capped at <see cref="MaxRecentlyPlayed"/>.
    /// The song playing now isn't listed while it plays.
    /// </summary>
    public IReadOnlyList<PlayedTrack> ListeningHistory
    {
        get
        {
            if (Current?.Id is not { } id) return _recentlyPlayed;
            return _recentlyPlayed.Where(p => p.Track.Id != id).ToList();
        }
    }

    public bool IsPlaying => _state is PlaybackState.Playing or PlaybackState.Buffering || (_state == PlaybackState.Loading && LoadAutoplays);

    /// <summary>Whether the song sounds now, or waits for data in the middle of it: what the hub hears as playing
    /// (<c>isPlaying</c>, hub/PROTOCOL.md). A song that still loads doesn't, even when it will play: the iPhone says the same,
    /// and tells the others it loads (<see cref="LoadsToPlay"/>, <see cref="RemotePlaying"/>).</summary>
    public bool Sounds => _state is PlaybackState.Playing or PlaybackState.Buffering;

    /// <summary>It loads the current song to play it as soon as it can: what the hub hears as <c>loading</c>. Not a song it
    /// loads to stand paused at, also not the next one after the sleep timer's "after this song". The iPhone's
    /// <c>loadsToPlay</c> is the same.</summary>
    public bool LoadsToPlay => IsPlaying && !Sounds;

    /// <summary>Seconds until the sleep timer pauses playback, null when it isn't a timed one.</summary>
    public double? SleepTimerRemaining =>
        _sleepTimer is { Kind: SleepTimerKind.At, Deadline: { } d } ? Math.Max(0, (d - _scheduler.Now).TotalSeconds) : null;

    // MARK: Wiring

    private readonly Dictionary<ProviderId, IMusicProvider> _providers = [];
    private IPlaybackEngine? _activeEngine;
    private readonly IPlaybackScheduler _scheduler;
    private readonly Dictionary<Guid, Action<PlayerChange>> _changeHandlers = [];

    private bool _shuffleEnabled;
    private bool _discovers;
    private ShuffleDiscovery _discovery = new();
    private Task? _discoveryTask;
    private CancellationTokenSource? _discoveryCts;
    /// <summary>Radios asked since the current song started; after a few it waits for the next song.</summary>
    private int _discoveryTries;
    private float _volumeLevel = 0.8f;
    private double _crossfadeSeconds;
    /// <summary>Rank of each entry before shuffle was turned on. One removed from Up Next keeps its own, for Undo: later pages
    /// shift it with the others.</summary>
    private Dictionary<Guid, int>? _originalRank;
    /// <summary>The list's songs that wait behind its end, because it started further down, a jump skipped them or shuffle
    /// went off behind them: its later pages go before them. Once one of them plays, the ones after it are the list going on
    /// and leave them (<see cref="MovedReached"/>). Only in memory, for as long as pages can come; when shuffle goes on, a removed one
    /// stays here, for Undo.</summary>
    private readonly HashSet<Guid> _moved = [];
    /// <summary>What another device sent on (<see cref="AddSent"/>). The queue shows those as queued by the listener, but a jump
    /// and shuffle treat them like the list's own, until the listener moves one by hand. Only in memory; a removed one stays
    /// here, for Undo.</summary>
    private readonly HashSet<Guid> _sentHere = [];

    private Task? _loadTask;
    private CancellationTokenSource? _loadCts;
    private int _loadToken;
    private bool _loadAutoplaysValue = true;
    /// <summary>True after <see cref="Restore"/> (or <see cref="Stop"/>) until the current entry is loaded into an engine.</summary>
    private bool _needsLoad;
    private int _consecutiveFailures;
    /// <summary>The load (<see cref="_loadToken"/>) whose song couldn't play while another service's copy is looked for.
    /// The engine still holds the song that failed, so nothing is sent to it meanwhile.</summary>
    private int _standInLoad = -1;
    private bool IsFindingStandIn => _standInLoad == _loadToken;
    /// <summary>The current song is being loaded, and where the listener went meanwhile (null: nowhere).</summary>
    private bool _isLoading;
    private double? _seekWhileLoading;
    /// <summary>When a song failed offline: for <see cref="OfflineMemory"/> the others aren't tried either, unless the
    /// connection changes, a service answers or the listener starts something.</summary>
    private DateTimeOffset? _offlineAt;
    private bool KnownOffline => IsOffline && _offlineAt is { } at && _scheduler.Now - at < TimeSpan.FromSeconds(OfflineMemory);
    /// <summary>The first of the last songs in a row that failed for the network, and its position.</summary>
    private (Guid Uid, double Position, bool Autoplay)? _networkFailedAt;

    /// <summary>Counts what the listener started (see <see cref="BeginStart"/>).</summary>
    private int _startTicket;

    private Task? _radioTask;
    private CancellationTokenSource? _radioCts;
    /// <summary>Set while the queue ran out and the player waits on a radio fetch to move on: whether the next track should
    /// play (true) or be cued paused (false). Null when no advance is pending.</summary>
    private bool? _pendingRadioAdvance;
    /// <summary>Bumped whenever the queue is replaced, so a radio fetch for an old queue is discarded.</summary>
    private int _queueGeneration;
    private string? _exhaustedRadioSeed;
    /// <summary>Asks again after a failed fetch while the queue has run out.</summary>
    private ScheduledAction? _radioRetry;
    private int _radioRetries;
    private static readonly double[] RadioRetryDelays = [2, 6];

    private ScheduledAction? _sleepAction;
    /// <summary>The sleep timer's last minute: the music fades out instead of stopping at once.</summary>
    private ScheduledAction? _sleepFadeStep;
    private float _sleepFade = 1;

    private double _listenedSeconds;
    private double _lastTickTime;
    private bool _playRecorded;

    public const int MaxRecentlyPlayed = 100;
    public const int MaxRadioBatch = 25;
    private const int MaxNamesCompared = 500;
    public const double MaxCrossfade = 12;
    internal const int MaxConsecutiveFailures = 5;
    /// <summary>YouTube's bot check refuses this network, not the song, and each further try makes it worse.</summary>
    internal const int MaxBotCheckFailures = 2;
    /// <summary>Seconds after the connection is back before it is used: the first moment often still fails.</summary>
    internal const double ReconnectDelay = 1;
    /// <summary>Without a connection for longer than this, the song is paused where it stands (iOS
    /// <c>ConnectionWait.limit</c>).</summary>
    internal const double ConnectionWaitLimit = 30 * 60;
    private ScheduledAction? _waitLimit;
    /// <summary>How often the song is tried while the player waits for the connection: Windows can be wrong about being
    /// offline (a VPN or filter that blocks its check), and then never says that the connection is back.</summary>
    internal const double ConnectionRetryInterval = 45;
    private ScheduledAction? _waitRetry;
    internal const double OfflineMemory = 5 * 60;

    private bool LoadAutoplays
    {
        get => _loadAutoplaysValue;
        set
        {
            if (_loadAutoplaysValue == value) return;
            _loadAutoplaysValue = value;
            Raise(nameof(IsPlaying));
        }
    }

    public PlayerController(IPlaybackScheduler? scheduler = null) => _scheduler = scheduler ?? new SystemScheduler();

    public void Register(IMusicProvider provider)
    {
        _providers[provider.Id] = provider;
        var engine = provider.PlaybackEngine;
        ApplyAudioSettings(engine);
        WireAdjustments(engine);
        engine.OnEvent = ev =>
        {
            if (ReferenceEquals(engine, _activeEngine)) Handle(ev);
        };
        if (engine is IDurationReportingEngine reporting)
        {
            // Not limited to the active engine: the length of a prepared next track is worth keeping too.
            reporting.OnDurationResolved = (trackId, seconds) => LearnStreamDuration(seconds, trackId);
        }
        if (engine is IPrepareReportingEngine preparing) preparing.OnPrepareFailed = (trackId, error) => PrepareFailed(engine, trackId, error);
    }

    public IMusicProvider? Provider(ProviderId id) => _providers.GetValueOrDefault(id);

    public IReadOnlyCollection<IMusicProvider> Providers => _providers.Values;

    /// <summary>Subscribe to coarse player changes. Keep the returned id to unsubscribe.</summary>
    public Guid AddChangeHandler(Action<PlayerChange> handler)
    {
        var id = Guid.NewGuid();
        _changeHandlers[id] = handler;
        return id;
    }

    public void RemoveChangeHandler(Guid id) => _changeHandlers.Remove(id);

    // MARK: Queue commands

    /// <summary>The listener chose something to play whose songs have to be loaded first. After the wait the caller starts
    /// it only while <see cref="IsLatestStart"/>: what was chosen meanwhile stays.</summary>
    public int BeginStart()
    {
        if (!_choseBeforeRest || !Rests()) Commanded();
        _choseBeforeRest = false;
        // What the listener starts is tried, also when Windows says there is no connection.
        _offlineAt = null;
        LeaveRepeatOne();
        return ++_startTicket;
    }

    public bool IsLatestStart(int ticket)
    {
        if (ticket != _startTicket) return false;
        // A choice made during a rest would have ended it.
        if (Rest is not null) StartsFromBeforeRest();
        return true;
    }

    /// <summary>The ticket of what was started last: for a caller whose start took it itself (<see cref="PlayRadioAsync(Track)"/>).</summary>
    public int LatestStart => _startTicket;

    /// <summary>Asked with the queue and the place in it when the listener starts songs here: true when another device plays
    /// them instead. This player then stays as it is.</summary>
    /// <remarks>The songs come in the order they play in. The last argument: whether they were shuffled.</remarks>
    public Func<IReadOnlyList<QueueEntry>, int, bool, bool>? StartsElsewhere { get; set; }

    /// <summary>Whether shuffle is on where <see cref="StartsElsewhere"/> would play songs; null: here, or it isn't known.</summary>
    public Func<bool?>? ShufflesElsewhere { get; set; }

    /// <summary>Gets the later pages of a playlist that <see cref="StartsElsewhere"/> took, as they arrive.</summary>
    public Action<IReadOnlyList<Track>>? MoreElsewhere { get; set; }

    /// <summary>Counts the lists another device took: the later songs of one follow it only until the next.</summary>
    internal int ListsElsewhere { get; private set; }
    private bool _lastListIsElsewhere;
    /// <summary>The songs from the front of the list another device took, while its later pages still come: its queue
    /// goes on there with what is sent later, so these wait for the last page (<see cref="PagesEnd"/>).</summary>
    private List<Track> _frontElsewhere = [];

    /// <summary>Another device took a list. Those still loading here, to be played, are out of date.</summary>
    public void ListTakenElsewhere()
    {
        BeginStart();
        ListsElsewhere++;
        _lastListIsElsewhere = true;
        _frontElsewhere = [];
    }

    /// <summary>The list started last, here or on another device (<see cref="Started"/>).</summary>
    public readonly record struct StartedList(int Generation, int? Elsewhere);

    /// <summary>For a list whose later pages follow it (<see cref="Append(IReadOnlyList{Track}, StartedList, PlaybackContext?)"/>).</summary>
    public StartedList Started => new(ListGeneration, _lastListIsElsewhere ? ListsElsewhere : null);

    /// <summary>The next songs of a started list, where it plays. False (nothing added) once something else took its place.</summary>
    public bool Append(IReadOnlyList<Track> tracks, StartedList list, PlaybackContext? context = null)
    {
        if (list.Elsewhere is null) return Append(tracks, list.Generation, context);
        if (list != Started) return false;
        if (tracks.Where(t => t.IsPlayable).ToList() is { Count: > 0 } more) MoreElsewhere?.Invoke(more);
        return true;
    }

    /// <summary>No more pages of <paramref name="list"/> come (all are there, or loading stopped): what waited for them on its
    /// way to another device follows now. For every list started with <c>pagesFollow</c>.</summary>
    public void PagesEnd(StartedList list)
    {
        if (list.Elsewhere is null || list != Started || _frontElsewhere.Count == 0) return;
        var front = _frontElsewhere;
        _frontElsewhere = [];
        MoreElsewhere?.Invoke(front);
    }

    /// <summary>Replace the queue with <paramref name="tracks"/> and start playing.</summary>
    /// <param name="startAt">The track to start with: the ones before it follow after the last one. Null starts at the first
    /// track, or a random one when shuffling.</param>
    /// <param name="shuffled">True or false turns shuffle on or off; null keeps the current setting.</param>
    /// <param name="context">Shown as "Playing from &lt;title&gt;".</param>
    /// <param name="pagesFollow">Later pages of the list come (<see cref="Append(IReadOnlyList{Track}, StartedList, PlaybackContext?)"/>),
    /// and <see cref="PagesEnd"/> after them.</param>
    public void Play(IReadOnlyList<Track> tracks, int? startAt = null, bool? shuffled = null, PlaybackContext? context = null, bool pagesFollow = false) =>
        Play(tracks, startAt, shuffled, context, pagesFollow, here: false);

    /// <summary><see cref="Play(IReadOnlyList{Track}, int?, bool?, PlaybackContext?, bool)"/> on this device, whatever plays elsewhere:
    /// for songs put into an empty queue, and a party's.</summary>
    public void PlayHere(IReadOnlyList<Track> tracks, PlaybackContext? context = null) => Play(tracks, null, null, context, pagesFollow: false, here: true);

    private void Play(IReadOnlyList<Track> tracks, int? startAt, bool? shuffled, PlaybackContext? context, bool pagesFollow, bool here)
    {
        var playable = Enumerable.Range(0, tracks.Count).Where(i => tracks[i].IsPlayable).ToList();
        if (playable.Count == 0) return;
        BeginStart();
        var useShuffle = shuffled ?? (here ? null : ShufflesElsewhere?.Invoke()) ?? _shuffleEnabled;

        // The first playable track at or after the requested index.
        int startSource;
        if (startAt is { } index) startSource = playable.Cast<int?>().FirstOrDefault(i => i >= index) ?? playable[0];
        else if (useShuffle) startSource = playable[Random.Shared.Next(playable.Count)];
        else startSource = playable[0];

        LearnCatalogDurations(tracks);
        var entries = new List<QueueEntry>();
        var start = 0;
        foreach (var i in playable)
        {
            if (i == startSource) start = entries.Count;
            entries.Add(new QueueEntry(WithKnownDuration(tracks[i]), context: context));
        }
        var (inOrder, moved) = QueueOrder.Started(entries, start);
        if (!here && StartsElsewhere is { } elsewhere)
        {
            var there = inOrder.ToList();
            List<QueueEntry> front = [];
            if (useShuffle)
            {
                there = [.. entries];
                ShuffleFrom(there, start);
            }
            else if (pagesFollow)
            {
                front = there.GetRange(there.Count - start, start);
                there.RemoveRange(there.Count - start, start);
            }
            if (elsewhere(there, 0, useShuffle))
            {
                Commanded();
                ListsElsewhere++;
                _lastListIsElsewhere = true;
                _frontElsewhere = front.ConvertAll(e => e.Track);
                return;
            }
        }

        KeepEarlierQueue(entries);
        _queueIsPrivate = IsPrivate;
        ResetQueueState();
        SetShuffleEnabled(useShuffle);
        if (useShuffle)
        {
            _originalRank = RankMap(entries);
            ShuffleFrom(entries, start);
        }
        else
        {
            entries = inOrder;
            _moved.UnionWith(moved);
        }
        ReplaceQueue(entries);
        CurrentIndex = null;
        Notify(PlayerChange.Queue);
        AskAfresh(_queue[0]);
        StartEntry(0);
    }

    public void Play(Track track, PlaybackContext? context = null) => Play([track], context: context);

    /// <summary>Replace the queue with <paramref name="entries"/> exactly as given (uids, flags and contexts kept, nothing
    /// reshuffled), make <paramref name="index"/> current and load it at <paramref name="position"/>. With
    /// <paramref name="autoplay"/> false the track is cued paused once the engine is ready, so a caller can seek to a
    /// fresher position and then <see cref="Resume"/>. Used by cross-device handoff.</summary>
    public void Load(IReadOnlyList<QueueEntry> entries, int index, double position, bool shuffle, RepeatMode repeatMode, bool autoplay)
    {
        if (index < 0 || index >= entries.Count) return;
        BeginStart();
        LearnCatalogDurations(entries.Select(e => e.Track).ToList());
        KeepEarlierQueue(entries);
        _queueIsPrivate = IsPrivate;
        ResetQueueState();
        SetShuffleEnabled(shuffle);
        ReplaceQueue(entries.Select(e => e with { Track = WithKnownDuration(e.Track) }));
        SetRepeatQuietly(repeatMode);
        CurrentIndex = null;
        Notify(PlayerChange.Queue);
        StartEntry(index, Math.Max(0, position), autoplay);
    }

    /// <summary>What was heard last on another device goes on here: <paramref name="entries"/> take the queue's place (which is
    /// kept as an earlier one), paused at <paramref name="position"/>. Nothing is loaded until Play, as after
    /// <see cref="Restore"/>. With <paramref name="entries"/> null only the place in this queue changes. Not while
    /// something plays here, or is only paused for the transition editor.</summary>
    public bool Cue(IReadOnlyList<QueueEntry>? entries, int index, double position, RepeatMode repeatMode)
    {
        var queue = entries ?? _queue;
        if (IsPlaying || Rest?.IsOwed == true || _sync is not null || index < 0 || index >= queue.Count) return false;
        if (entries is not null)
        {
            LearnCatalogDurations(entries.Select(e => e.Track).ToList());
            KeepEarlierQueue(entries, offers: false);
        }
        var now = Snapshot();
        Restore(now with
        {
            Queue = entries is null ? now.Queue : [.. entries.Select(e => e with { Track = WithKnownDuration(e.Track) })],
            CurrentIndex = index,
            Position = Math.Max(0, position),
            RepeatMode = repeatMode,
            Shuffle = entries is null && now.Shuffle,
            Discover = entries is null ? now.Discover : null,
            OriginalOrder = entries is null ? now.OriginalOrder : null,
            IsPrivate = entries is null ? now.IsPrivate : null,
        });
        return true;
    }

    /// <summary>The songs of <paramref name="seed"/>'s radio, from the service it plays from here: with
    /// <see cref="PlaysElsewhere"/> its copy's, without the copy itself, which the seed stands for in the queue. Its own
    /// service's when there is no copy (Swift: <c>station(for:)</c>).</summary>
    private async Task<IReadOnlyList<Track>> StationAsync(Track seed, CancellationToken ct = default)
    {
        if (seed.IsOwn)
        {
            var match = StationMatch(seed) ?? throw ProviderException.NotSupported("A radio from a file without a match");
            return [.. (await StationAsync(match, ct)).Where(t => t.Id != match.Id)];
        }
        Track? copy = null;
        if (StandInAhead is { } ask && PlaysFromACopy(seed))
        {
            try { copy = await CopyAheadAsync(ask, seed, Current ?? seed); }
            // No connection is no answer, for its own service neither.
            catch (Exception e) when (!NetworkErrors.Is(e)) { }
            ct.ThrowIfCancellationRequested();
        }
        if (copy is null || !_providers.TryGetValue(copy.Provider, out var other) || !other.Capabilities.HasFlag(ProviderCapabilities.Radio))
            return await _providers[seed.Provider].RadioAsync(seed, ct);
        return [.. (await other.RadioAsync(copy, ct)).Where(t => t.Id != copy.Id)];
    }

    private bool HasStation(Track song) => song.IsOwn ? StationMatch(song) is not null
        : _providers.TryGetValue(song.Provider, out var provider) && provider.Capabilities.HasFlag(ProviderCapabilities.Radio);

    /// <summary>The match of one of the listener's files, when its service has radios here.</summary>
    private Track? StationMatch(Track song) => MatchOf?.Invoke(song) is { IsOwn: false } match && HasStation(match) ? match : null;

    /// <summary>Not a song that plays from its own service after all: its copy can't be found or played now.</summary>
    private bool PlaysFromACopy(Track track) => !track.Extra.ContainsKey("substituteFor") && PlaysElsewhere?.Invoke(track) == true
        && !_queue.Any(e => e.Track.Id == track.Id && _playsItself.Contains(e.Uid));

    /// <summary>Start a radio station seeded by <paramref name="seed"/>. The seed plays first. Something else started while
    /// the radio loads stays.</summary>
    public async Task PlayRadioAsync(Track seed)
    {
        if (!_providers.ContainsKey(seed.Provider))
        {
            Fail($"{seed.Provider.DisplayName()} isn't available.");
            return;
        }
        // Another device can't do anything with the file's id.
        var from = seed.IsOwn ? StationMatch(seed) : seed;
        var context = from is null ? null : PlaybackContext.Radio(seed.Title, from.ProviderID, from.Provider);
        var ticket = BeginStart();
        try
        {
            var tracks = await StationAsync(seed);
            if (!IsLatestStart(ticket)) return;
            LearnCatalogDurations(tracks);
            var seen = new HashSet<string> { seed.Id };
            Play([seed, .. tracks.Where(t => seen.Add(t.Id) && !Blocks(t))], startAt: 0, shuffled: false, context: context);
        }
        catch (Exception)
        {
            if (IsLatestStart(ticket)) Play([seed], context: context);
        }
    }

    /// <summary>Start a radio from an artist or playlist seed (<see cref="ArtistDetail.RadioSeed"/>, a playlist id).</summary>
    public async Task PlayRadioAsync(string seedId, ProviderId providerId, string title)
    {
        if (!_providers.TryGetValue(providerId, out var provider))
        {
            Fail($"{providerId.DisplayName()} isn't available.");
            return;
        }
        var ticket = BeginStart();
        try
        {
            var tracks = await provider.RadioAsync(seedId);
            if (!IsLatestStart(ticket)) return;
            var station = Dedupe(tracks);
            var wanted = station.Where(t => !Blocks(t)).ToList();
            Play(wanted.Count == 0 ? station : wanted, startAt: 0, shuffled: false, context: PlaybackContext.Radio(title, seedId, providerId));
        }
        catch (Exception e)
        {
            if (IsLatestStart(ticket)) Fail(e.Message);
        }
    }

    /// <summary>Play <paramref name="track"/> now, keeping the rest of the queue: it goes in right after the current entry
    /// and starts, and Up Next carries on after it. Used for songs picked from History.</summary>
    public void PlayNow(Track track, PlaybackContext? context = null)
    {
        if (!track.IsPlayable) return;
        if (_currentIndex is null)
        {
            Play([track], context: context);
            return;
        }
        BeginStart();
        _networkFailedAt = null;
        // It starts below, not as the song the end of the queue waited for.
        ClearWaits();
        var at = UpNextStartIndex;
        InsertUserEntries([track], at, context);
        AskAfresh(_queue[at]);
        StartEntry(at);
    }

    /// <summary>Insert right after the current entry ("Play Next"). Returns the new entries' uids, for
    /// <see cref="Unqueue"/>; none when nothing was playing (the songs start then).</summary>
    public IReadOnlyList<Guid> PlayNext(IReadOnlyList<Track> tracks, PlaybackContext? context = null)
    {
        if (_currentIndex is null)
        {
            PlayHere(tracks, context);
            return [];
        }
        return InsertUserEntries(tracks, UpNextStartIndex, context);
    }

    /// <summary>Add after everything the user and the context queued, before autoplay entries ("Play Later"). Returns the
    /// new entries' uids as <see cref="PlayNext"/> does.</summary>
    public IReadOnlyList<Guid> AddToQueue(IReadOnlyList<Track> tracks, PlaybackContext? context = null)
    {
        if (_currentIndex is null)
        {
            PlayHere(tracks, context);
            return [];
        }
        var firstAuto = _queue.Count;
        for (var i = UpNextStartIndex; i < _queue.Count; i++)
        {
            if (_queue[i].IsAutoplay)
            {
                firstAuto = i;
                break;
            }
        }
        return InsertUserEntries(tracks, firstAuto, context);
    }

    /// <summary>Songs another device sends on: the later songs of a list it started here, or ones added there by hand (they
    /// come alike). As <see cref="AddToQueue"/>, but before the list's songs that wait behind its end, so the list goes on
    /// after a song picked further down.</summary>
    public void AddSent(IReadOnlyList<Track> tracks)
    {
        // (While shuffling those stand anywhere.)
        var added = _currentIndex is null || _shuffleEnabled ? AddToQueue(tracks)
            : InsertUserEntries(tracks, UpNextStartIndex + QueueOrder.PlaceOfSent(UpNext, _moved), null);
        _sentHere.UnionWith(added);
        RankAsTheListsNext(added);
    }

    /// <summary>Undo <see cref="PlayNext"/> or <see cref="AddToQueue"/>: takes the entries that still wait out again. One
    /// playing now, or played already, stays.</summary>
    public void Unqueue(IEnumerable<Guid> uids, UndoStack? undo = null)
    {
        var waiting = UpNext.Select(e => e.Uid).ToHashSet();
        RemoveUpNext(uids.Where(waiting.Contains).ToList(), undo);
    }

    /// <summary>Which list the queue holds: changes when something else is played (or the queue is emptied or restored) and
    /// when Up Next is cleared. A playlist still loading its later pages stops adding them then (<see cref="Append"/>).</summary>
    public int ListGeneration { get; private set; }

    /// <summary>The next songs of the list playing now, as if they had been there when it started: after its own songs
    /// and the listener's, before autoplay's and before the list's songs that wait behind its end. With shuffle on they go in
    /// at random places among the ones still to come, and back to their own places when it's turned off. False (nothing
    /// added) once <see cref="ListGeneration"/> isn't <paramref name="generation"/> any more.</summary>
    public bool Append(IReadOnlyList<Track> tracks, int generation, PlaybackContext? context = null)
    {
        if (generation != ListGeneration || _currentIndex is null) return false;
        LearnCatalogDurations(tracks);
        var entries = tracks.Where(t => t.IsPlayable).Select(t => new QueueEntry(WithKnownDuration(t), context: context)).ToList();
        if (entries.Count == 0) return true;
        var start = UpNextStartIndex;
        var end = start;
        while (end < _queue.Count && !_queue[end].IsAutoplay) end++;
        if (!_shuffleEnabled)
        {
            MutateQueue(q => q.InsertRange(start + QueueOrder.PlaceOfPage(UpNext, _moved), entries));
        }
        else
        {
            // After the songs the listener queued, which are never shuffled.
            while (start < end && IsPutNext(_queue[start])) start++;
            MutateQueue(q =>
            {
                foreach (var entry in entries) q.Insert(Random.Shared.Next(start, ++end), entry);
            });
            RankAsTheListsNext(entries.ConvertAll(e => e.Uid));
        }
        QueueDidChange();
        return true;
    }

    /// <summary>Queued by the listener on this device, or moved by hand: shuffle leaves it where it is.</summary>
    private bool IsPutNext(QueueEntry entry) => entry.IsUserQueued && !_sentHere.Contains(entry.Uid);

    /// <summary>Later songs of the list, added while shuffling: in the order from before the shuffle too they go behind the
    /// list, before what waits behind its end.</summary>
    private void RankAsTheListsNext(IReadOnlyList<Guid> added)
    {
        if (added.Count == 0 || _originalRank is not { } rank) return;
        var next = rank.Count == 0 ? 0 : rank.Values.Max() + 1;
        foreach (var uid in _moved) if (rank.TryGetValue(uid, out var place)) next = Math.Min(next, place);
        foreach (var uid in rank.Keys.Where(uid => rank[uid] >= next).ToList()) rank[uid] += added.Count;
        foreach (var uid in added) rank[uid] = next++;
    }

    /// <summary>Insert at an absolute queue index. Indices at or before the current entry go to the start of Up Next.</summary>
    public void Insert(IReadOnlyList<Track> tracks, int index, PlaybackContext? context = null)
    {
        if (_currentIndex is null)
        {
            PlayHere(tracks, context);
            return;
        }
        InsertUserEntries(tracks, Math.Max(UpNextStartIndex, Math.Min(index, _queue.Count)), context);
    }

    /// <summary>Insert at an offset within Up Next (0 = play next). For drag and drop into the Up Next list.</summary>
    public void InsertAtUpNextOffset(IReadOnlyList<Track> tracks, int offset, PlaybackContext? context = null) =>
        Insert(tracks, UpNextStartIndex + Math.Max(0, offset), context);

    /// <summary>Remove an entry. Removing the current entry moves on to the next one (keeping play/pause state).</summary>
    public void Remove(Guid uid) => Remove([uid]);

    public void Remove(IEnumerable<Guid> uids)
    {
        var doomed = uids.ToHashSet();
        if (doomed.Count == 0 || !_queue.Any(e => doomed.Contains(e.Uid))) return;
        var currentUid = CurrentEntry?.Uid;
        var removingCurrent = currentUid is { } cu && doomed.Contains(cu);

        if (removingCurrent && _currentIndex is { } c)
        {
            // The new current is the first surviving entry after the old one that plays.
            var autoplay = ShouldAutoplayOnSkip;
            var left = _queue.Skip(c + 1).Where(e => !doomed.Contains(e.Uid)).ToList();
            var nextUid = left.Find(e => !IsPassedOver(e.Uid))?.Uid ?? AfterPick(doomed) ?? left.FirstOrDefault()?.Uid;
            MutateQueue(q => q.RemoveAll(e => doomed.Contains(e.Uid)));
            _originalRank = _originalRank?.Where(kv => !doomed.Contains(kv.Key)).ToDictionary();
            CurrentIndex = null;
            var n = nextUid is { } nu ? _queue.FindIndex(e => e.Uid == nu) : -1;
            if (n >= 0)
            {
                Notify(PlayerChange.Queue);
                Go(n, autoplay);
            }
            else if (_queue.Count == 0)
            {
                ClearQueue();
            }
            else
            {
                // The song before it is shown now, with its own length (audit 2026-12-20, BUG-31).
                CurrentIndex = _queue.Count - 1;
                Duration = _queue[^1].Track.Duration;
                EndQueue();
                Notify(PlayerChange.Queue);
                Notify(PlayerChange.Track);
            }
            return;
        }

        MutateQueue(q => q.RemoveAll(e => doomed.Contains(e.Uid)));
        _originalRank = _originalRank?.Where(kv => !doomed.Contains(kv.Key)).ToDictionary();
        CurrentIndex = currentUid is { } uid ? IndexOf(uid) : null;
        QueueDidChange();
    }

    /// <summary>Remove Up Next entries by their offsets within Up Next.</summary>
    public void RemoveUpNext(IEnumerable<int> offsets)
    {
        var b = UpNextStartIndex;
        Remove(offsets.Where(o => b + o >= 0 && b + o < _queue.Count).Select(o => _queue[b + o].Uid).ToList());
    }

    /// <summary>SwiftUI <c>onMove</c> semantics on absolute queue indices: the entries at <paramref name="source"/> move to
    /// before the entry that was at <paramref name="destination"/>.</summary>
    public void Move(IEnumerable<int> source, int destination)
    {
        var valid = source.Where(i => i >= 0 && i < _queue.Count).Distinct().Order().ToList();
        if (valid.Count == 0) return;
        destination = Math.Clamp(destination, 0, _queue.Count);
        var currentUid = CurrentEntry?.Uid;
        var validSet = valid.ToHashSet();
        var moving = valid.Select(i => _queue[i]).Select(e => PlaylistRepeat.PartOf(e) == PlaylistRepeat.Part.Pick ? e with { Origin = PlaylistRepeat.Listeners } : e).ToList();
        var remaining = _queue.Where((_, i) => !validSet.Contains(i)).ToList();
        var removedBefore = valid.Count(i => i < destination);
        remaining.InsertRange(Math.Min(destination - removedBefore, remaining.Count), moving);
        if (remaining.Select(e => e.Uid).SequenceEqual(_queue.Select(e => e.Uid))) return;
        foreach (var e in moving.Where(e => e.IsAutoplay)) _movedAutoplay.Add(e.Uid);
        _moved.ExceptWith(moving.Select(e => e.Uid));
        _sentHere.ExceptWith(moving.Select(e => e.Uid));
        ReplaceQueue(remaining);
        CurrentIndex = currentUid is { } uid ? IndexOf(uid) : null;
        QueueDidChange();
    }

    /// <summary><see cref="Move"/> on offsets within Up Next.</summary>
    public void MoveUpNext(IEnumerable<int> source, int destination)
    {
        var b = UpNextStartIndex;
        Move(source.Select(o => o + b).ToList(), destination + b);
    }

    /// <summary>What "Clear Up Next" removed, so it can be put back (<see cref="RestoreUpNext"/>).</summary>
    public sealed class ClearedUpNext
    {
        /// <summary>The removed entries, in queue order, flags and context unchanged.</summary>
        public IReadOnlyList<QueueEntry> Entries { get; }
        /// <summary>The current entry and every one after it before the clear, removed or kept, in order.</summary>
        internal IReadOnlyList<Guid> Order { get; }
        /// <summary>The removed entries' places in the order from before shuffle was turned on, if it was on.</summary>
        internal IReadOnlyDictionary<Guid, int> Ranks { get; }
        /// <summary>The ones of <see cref="Order"/> that waited behind the list's end (none while shuffling).</summary>
        internal IReadOnlySet<Guid> Moved { get; }
        /// <summary>The queue they came from: once another album or playlist replaced it, they don't come back.</summary>
        internal int Generation { get; }

        internal ClearedUpNext(IReadOnlyList<QueueEntry> entries, IReadOnlyList<Guid> order, IReadOnlyDictionary<Guid, int> ranks, IReadOnlySet<Guid> moved, int generation)
        {
            Entries = entries;
            Order = order;
            Ranks = ranks;
            Moved = moved;
            Generation = generation;
        }
    }

    /// <summary>
    /// Empty the Up Next group: everything after the current song that autoplay didn't add. Autoplay's entries stay, and
    /// the current song plays on. Returns what was removed, for undo; null when there was nothing to remove.
    /// <paramref name="includingAutoplay"/> empties everything after the current song and stops a radio fetch.
    /// </summary>
    public ClearedUpNext? ClearUpNext(bool includingAutoplay = false)
    {
        if (includingAutoplay)
        {
            // As before for that list: with nothing current, the whole queue goes.
            if (_currentIndex is null)
            {
                ClearQueue();
                return null;
            }
            CancelRadio();
        }
        ListGeneration++;
        return ClearUpNextWhere(e => includingAutoplay || !e.IsAutoplay);
    }

    /// <summary>Removes the Up Next entries <paramref name="include"/> picks (never the current one), keeping what's needed
    /// to put them back.</summary>
    private ClearedUpNext? ClearUpNextWhere(Func<QueueEntry, bool> include)
    {
        var before = _queue.Skip(Math.Max(0, _currentIndex ?? 0)).Select(e => e.Uid).ToList();
        var removed = UpNext.Where(include).ToList();
        if (removed.Count == 0) return null;
        var doomed = removed.Select(e => e.Uid).ToHashSet();
        var ranks = _originalRank?.Where(kv => doomed.Contains(kv.Key)).ToDictionary() ?? [];
        var currentUid = CurrentEntry?.Uid;
        MutateQueue(q => q.RemoveAll(e => doomed.Contains(e.Uid)));
        CurrentIndex = currentUid is { } uid ? IndexOf(uid) : null;
        // No radio fetch here: Autoplay carries on as it was, and Undo gets back exactly the queue from before.
        QueueDidChange();
        return new ClearedUpNext(removed, before, ranks, before.Where(uid => !_shuffleEnabled && _moved.Contains(uid)).ToHashSet(), _queueGeneration);
    }

    /// <summary>
    /// Undo <see cref="ClearUpNext"/>: the removed entries go back after the current song, each next to the ones it stood with
    /// (<see cref="QueueOrder.Restored"/>); what still waits and what was queued since keeps its order. The current song isn't
    /// touched. Entries already back in the queue are skipped, and nothing comes back once a new album or playlist replaced
    /// the queue.
    /// </summary>
    public void RestoreUpNext(ClearedUpNext cleared)
    {
        if (cleared.Generation != _queueGeneration) return;
        var present = _queue.Select(e => e.Uid).ToHashSet();
        var missing = cleared.Entries.Where(e => !present.Contains(e.Uid)).ToList();
        if (missing.Count == 0) return;
        var (upNext, moved) = QueueOrder.Restored(missing, [.. UpNext], cleared.Order, CurrentEntry?.Uid, _shuffleEnabled ? new HashSet<Guid>() : _moved, _sentHere,
            _shuffleEnabled ? null : cleared.Moved);
        ReplaceQueue([.. _queue.Take(UpNextStartIndex), .. upNext]);
        if (!_shuffleEnabled)
        {
            _moved.Clear();
            _moved.UnionWith(moved);
        }
        if (_originalRank is not null)
        {
            // (Only when shuffle was off in between: else they kept theirs, which later pages may have shifted.)
            foreach (var entry in missing)
            {
                if (cleared.Ranks.TryGetValue(entry.Uid, out var rank)) _originalRank.TryAdd(entry.Uid, rank);
            }
        }
        QueueDidChange();
    }

    public const string ClearUpNextActionName = "Clear Up Next";

    /// <summary><see cref="ClearUpNext"/>, registered with <paramref name="undo"/> as "Clear Up Next": Undo puts the songs
    /// back and Redo removes those same songs again (not ones queued since).</summary>
    public void ClearUpNext(UndoStack? undo, bool includingAutoplay = false)
    {
        if (ClearUpNext(includingAutoplay) is not { } cleared) return;
        RegisterUndo(cleared, undo);
    }

    /// <summary>Removes queued entries after the current song ("Remove from Queue"), registered with <paramref name="undo"/>
    /// as "Remove “&lt;song&gt;”" (or "Remove 3 Songs"). The current song or earlier entries are removed the plain way.</summary>
    public void RemoveUpNext(IEnumerable<Guid> uids, UndoStack? undo)
    {
        var doomed = uids.ToHashSet();
        var elsewhere = doomed.Except(UpNext.Select(e => e.Uid)).ToList();
        if (elsewhere.Count > 0) Remove(elsewhere);
        if (ClearUpNextWhere(e => doomed.Contains(e.Uid)) is not { } removed) return;
        RegisterUndo(removed, undo, RemoveActionName(removed.Entries));
    }

    /// <summary>"Remove “Espresso”", "Remove 3 Songs".</summary>
    public static string RemoveActionName(IReadOnlyList<QueueEntry> entries) =>
        entries.Count == 1 ? $"Remove “{entries[0].Track.Title}”" : $"Remove {entries.Count} Songs";

    private void RegisterUndo(ClearedUpNext cleared, UndoStack? undo, string actionName = ClearUpNextActionName)
    {
        if (undo is null) return;
        undo.Register(actionName, () =>
        {
            RestoreUpNext(cleared);
            undo.Register(actionName, () =>
            {
                var uids = cleared.Entries.Select(e => e.Uid).ToHashSet();
                if (ClearUpNextWhere(e => uids.Contains(e.Uid)) is not { } again) return;
                RegisterUndo(again, undo, actionName);
            });
        });
    }

    /// <summary>Stop and empty the queue.</summary>
    public void ClearQueue()
    {
        Commanded();
        _sync?.Stopped();
        _activeEngine?.Stop();
        ResetQueueState();
        ReplaceQueue([]);
        CurrentIndex = null;
        CurrentTime = 0;
        Duration = null;
        State = PlaybackState.Idle;
        _needsLoad = false;
        QueueDidChange();
        Notify(PlayerChange.Track);
        Notify(PlayerChange.State);
    }

    /// <summary>Plays a song of the queue. Further down it comes next, and the songs skipped still play: they go behind what
    /// follows it (<see cref="QueueOrder.Jumped"/>).</summary>
    public void Jump(Guid uid)
    {
        if (IndexOf(uid) is null) return;
        BeginStart();
        _networkFailedAt = null;
        if (IndexOf(uid) is not { } index) return;
        var (entries, at, moved) = JumpOrder(index);
        MovedReached(entries, at, moved);
        if (at != index)
        {
            ReplaceQueue(entries);
            Notify(PlayerChange.Queue);
        }
        AskAfresh(_queue[at]);
        StartEntry(at);
    }

    /// <summary>The song at <paramref name="current"/> is the current one now: which songs still wait behind the list's end
    /// (<see cref="QueueOrder.Reached"/>).</summary>
    private void MovedReached(IReadOnlyList<QueueEntry> queue, int current, IReadOnlyCollection<Guid>? skipped = null)
    {
        // (While shuffling, the list's own order is kept in _originalRank.)
        if (_shuffleEnabled || (_moved.Count == 0 && skipped is not { Count: > 0 })) return;
        var left = QueueOrder.Reached(queue, current, _moved, skipped);
        _moved.Clear();
        _moved.UnionWith(left);
    }

    /// <summary>The queue as <see cref="Jump"/> would leave it, and the song's place in it: for another device that plays it
    /// instead. Null when the song isn't there.</summary>
    public (IReadOnlyList<QueueEntry> Queue, int Index)? QueueForJump(Guid uid)
    {
        if (IndexOf(uid) is not { } index) return null;
        var (entries, at, _) = JumpOrder(index);
        return (entries, at);
    }

    /// <summary>Songs passed over stay where they are, and keep saying why.</summary>
    private (List<QueueEntry> Entries, int Current, List<Guid> Moved) JumpOrder(int to) =>
        QueueOrder.Jumped(_queue, _currentIndex, to, stay: e => IsPassedOver(e.Uid), sent: _sentHere);

    // MARK: Transport

    public void TogglePlayPause()
    {
        if (IsPlaying) Pause();
        else Resume();
    }

    public void Pause()
    {
        Rest?.Paused();
        if (_sync is not null) MakesRoom?.Paused();
        _syncWaits = false;
        _sync?.Paused();
        if (IsWaitingForConnection)
        {
            IsWaitingForConnection = false;
            LoadAutoplays = false;
            // A try for the connection may be running (TryWhileWaiting).
            if (_isLoading)
            {
                CancelLoad();
                _loadToken++;
                _activeEngine?.Stop();
                _needsLoad = true;
            }
            State = PlaybackState.Paused;
            Notify(PlayerChange.State);
        }
        if (_needsLoad) return;
        if (_state == PlaybackState.Loading) LoadAutoplays = false;
        if (_isLoading) _pausedLoad = _loadToken;
        if (IsFindingStandIn)
        {
            Notify(PlayerChange.State);
            return;
        }
        // Waiting on radio after the last track: cue the next one paused when it arrives.
        if (_pendingRadioAdvance is not null) _pendingRadioAdvance = false;
        _activeEngine?.Pause();
    }

    /// <summary>Play from the current position. Loads the current entry first if needed (after restore, stop, end or failure).</summary>
    public void Resume()
    {
        Commanded();
        _pausedLoad = null;
        if (_currentIndex is not { } i || i < 0 || i >= _queue.Count)
        {
            if (_queue.Count > 0) StartEntry(FirstIndex());
            return;
        }
        if (_sync is { } sync)
        {
            MakesRoom?.Played();
            sync.Resumes();
            return;
        }
        if (_pendingRadioAdvance is not null)
        {
            // The listener already moved past this track; play the next one once radio delivers it.
            _pendingRadioAdvance = true;
            if (_radioRetry is null) RequestRadio();
            return;
        }
        if (IsFindingStandIn)
        {
            LoadAutoplays = true;
            Notify(PlayerChange.State);
            return;
        }
        _offlineAt = null;
        if (_needsLoad || _activeEngine is null) StartEntry(i, _currentTime);
        else if (_state == PlaybackState.Ended) StartEntry(FirstIndex());
        else if (_state == PlaybackState.Failed) StartEntry(i, _currentTime);
        else if (_state == PlaybackState.Loading)
        {
            LoadAutoplays = true;
            _activeEngine.Play();
        }
        else _activeEngine.Play();
    }

    /// <summary>Stop playback but keep the queue. Play resumes the current entry from the start.</summary>
    public void Stop()
    {
        Commanded();
        _sync?.Stopped();
        _activeEngine?.Stop();
        CancelLoad();
        _loadToken++;
        ClearWaits();
        _needsLoad = true;
        CurrentTime = 0;
        State = PlaybackState.Paused;
        Notify(PlayerChange.State);
        Notify(PlayerChange.Timing);
    }

    /// <summary>Another song plays, also after a pause: the listener moved on. Repeat One ends with that song.</summary>
    public void Next()
    {
        Commanded();
        _networkFailedAt = null;
        LeaveRepeatOne();
        BlendIntoNext();
        Advance(true);
    }

    /// <summary>The listener chose another song: repeating one is about the song that was playing.</summary>
    private void LeaveRepeatOne()
    {
        if (_repeatMode == RepeatMode.One) RepeatMode = RepeatMode.Off;
    }

    /// <summary>Restarts the track if more than 3 seconds in (or at the start of the queue), else goes back one.</summary>
    public void Previous()
    {
        if (_currentIndex is not { } i) return;
        _networkFailedAt = null;
        // This song is over (or was skipped) and the next one isn't there yet: back to it.
        if (_pendingRadioAdvance is { } shouldPlay) StartEntry(i, autoplay: shouldPlay);
        else if (_currentTime > OwnStart + 3 || IndexBefore(i) is not { } before) Seek(OwnStart);
        else GoBack(i, before);
    }

    /// <summary>Goes back one entry whatever the position, and plays it as Next does: for a swipe that shows the song
    /// before as a card (Swift <c>backOneEntry</c>).</summary>
    public void BackOneEntry()
    {
        if (_currentIndex is not { } i || IndexBefore(i) is not { } before) return;
        _networkFailedAt = null;
        GoBack(i, before);
    }

    private void GoBack(int i, int before)
    {
        Commanded();
        LeaveRepeatOne();
        // Pressed again before the song it went to plays: still from where the listener set out.
        var from = _goingBack is { } back && back.To == _queue[i].Uid ? back.From : _queue[i].Uid;
        _goingBack = (_queue[before].Uid, from);
        Go(before, true);
    }

    /// <summary>The listener goes back to To, from From, and it hasn't played for <see cref="PlaysAfterBack"/> yet: if it
    /// can't play, the song before it is next. The one after it would only take the listener back to where they came from.</summary>
    private (Guid To, Guid From)? _goingBack;
    private const double PlaysAfterBack = 3;

    /// <summary>What plays when the current song can't. When none of the songs before can play either, it is the one the
    /// listener came from.</summary>
    private int? IndexAfterFailure()
    {
        var following = NextIndex(_repeatMode == RepeatMode.All);
        if (_currentIndex is not { } i || _goingBack is not { } back || back.To != _queue[i].Uid) return following;
        if (IndexBefore(i) is { } before)
        {
            _goingBack = (_queue[before].Uid, back.From);
            return before;
        }
        _goingBack = null;
        return IndexOf(back.From) ?? following;
    }

    public void Seek(double seconds)
    {
        var target = Math.Max(0, Math.Min(seconds, _duration ?? double.MaxValue));
        if (_sync is { } sync)
        {
            SyncSeeks(sync, target);
            return;
        }
        // Back into the song after Next at the end of the queue: it plays on, and the radio still being fetched only
        // fills Up Next.
        var playsOn = _pendingRadioAdvance == true;
        if (_pendingRadioAdvance is not null) ClearWaits();
        // Before the engine: it may answer at once.
        NoteOwnEnd(target);
        _sentTo = (target, _scheduler.Now);
        if (_isLoading) _seekWhileLoading = target;
        if (!_needsLoad && !IsFindingStandIn)
        {
            _activeEngine?.Seek(target);
            if (playsOn && !_isLoading && !Rests())
            {
                _activeEngine?.Play();
                // It waited for the connection while the song went on: an engine that plays already reports nothing new.
                if (_state == PlaybackState.Loading)
                {
                    State = PlaybackState.Playing;
                    Notify(PlayerChange.State);
                }
            }
        }
        CurrentTime = target;
        _lastTickTime = target;
        Notify(PlayerChange.Timing);
    }

    public void Skip(double seconds) => Seek(_currentTime + seconds);

    // MARK: Sleep timer

    /// <summary>Pause after <paramref name="minutes"/> of wall-clock time.</summary>
    public void SetSleepTimer(double minutes)
    {
        _sleepAction?.Cancel();
        var seconds = Math.Max(0, minutes * 60);
        SleepTimer = SleepTimer.At(_scheduler.Now.AddSeconds(seconds));
        _sleepAction = _scheduler.Schedule(seconds, SleepTimerFired);
        StopSleepFade();
        _sleepFadeStep = _scheduler.Schedule(Math.Max(0, seconds - SleepFadeSeconds), SleepFadeStep);
        UpdatePrepareNext();
    }

    /// <summary>Pause when the last song of the playlist or album ends (the last one Autoplay didn't add). Like
    /// <see cref="SetSleepTimerEndOfTrack"/> from that song on; until then everything plays as usual.</summary>
    public void SetSleepTimerEndOfList()
    {
        if (CurrentEntry is null) return;
        _sleepAction?.Cancel();
        _sleepAction = null;
        StopSleepFade();
        SleepTimer = SleepTimer.EndOfList;
        UpdatePrepareNext();
    }

    /// <summary>The sleep timer stops the music when this song ends: End of Song, or End of List on its last song.</summary>
    private bool StopsAfterThisSong => _sleepTimer.Kind == SleepTimerKind.EndOfTrack
        || (_sleepTimer.Kind == SleepTimerKind.EndOfList && _currentIndex is { } at && !_queue.Skip(at + 1).Any(e => !e.IsAutoplay && !IsPassedOver(e.Uid)));

    private const double SleepFadeSeconds = 60;
    private float EngineVolume => _volumeLevel * _sleepFade;

    /// <summary>One step of the last minute, about each second: the volume follows the time left, quieter faster towards the
    /// end. Only for a sound this device makes itself; Spotify's app or a Connect speaker keeps its own volume.</summary>
    private void SleepFadeStep()
    {
        _sleepFadeStep = null;
        if (SleepTimerRemaining is not { } left) return;
        var share = (float)Math.Clamp(left / SleepFadeSeconds, 0, 1);
        SetSleepFade(_activeEngine is IConfigurableAudioEngine && IsPlaying ? share * share : 1);
        if (left > 0.25) _sleepFadeStep = _scheduler.Schedule(Math.Min(1, left), SleepFadeStep);
    }

    private void SetSleepFade(float fade)
    {
        if (Math.Abs(_sleepFade - fade) < 0.001f) return;
        _sleepFade = fade;
        if (_activeEngine is not null) _activeEngine.Volume = EngineVolume;
    }

    /// <summary>Back to the full volume, set while paused after the timer stopped the music, so Play is as loud as before.</summary>
    private void StopSleepFade()
    {
        _sleepFadeStep?.Cancel();
        _sleepFadeStep = null;
        SetSleepFade(1);
    }

    /// <summary>Pause when the current track ends. The next entry is loaded paused, so Play continues from there (with Repeat
    /// One, the same song from its start). Without a song there is no end to wait for: nothing changes.</summary>
    public void SetSleepTimerEndOfTrack()
    {
        if (CurrentEntry is null) return;
        _sleepAction?.Cancel();
        _sleepAction = null;
        StopSleepFade();
        SleepTimer = SleepTimer.EndOfTrack;
        UpdatePrepareNext();
    }

    public void CancelSleepTimer()
    {
        _sleepAction?.Cancel();
        _sleepAction = null;
        StopSleepFade();
        SleepTimer = SleepTimer.Off;
        UpdatePrepareNext();
    }

    private void SleepTimerFired()
    {
        _sleepAction = null;
        SleepTimer = SleepTimer.Off;
        Pause();
        StopSleepFade();
        UpdatePrepareNext();
    }

    // MARK: Persistence

    public PlayerSnapshot Snapshot() => new()
    {
        Queue = Queue,
        CurrentIndex = _currentIndex,
        Position = _currentTime,
        Shuffle = _shuffleEnabled,
        Discover = _shuffleEnabled && _discovers ? true : null,
        RepeatMode = _repeatMode,
        OriginalOrder = OrderBeforeShuffle(),
        RecentlyPlayed = _recentlyPlayed.ToList(),
        SavedAt = _scheduler.Now,
        IsPrivate = _queueIsPrivate ? true : null,
        LongSpots = _longSpots.Count > 0 ? new Dictionary<string, double>(_longSpots) : null,
    };

    /// <summary>The queue's entries as they stood before shuffle was turned on; null while it is off.</summary>
    private List<Guid>? OrderBeforeShuffle()
    {
        if (_originalRank is not { } rank) return null;
        return [.. _queue.Select(e => e.Uid).Where(rank.ContainsKey).OrderBy(uid => rank[uid])];
    }

    /// <summary>Put back a saved queue, paused at the saved position. Nothing is resolved or loaded until Play, so launch
    /// stays instant and offline-safe.</summary>
    public void Restore(PlayerSnapshot snapshot)
    {
        Commanded();
        _sync?.Stopped();
        _activeEngine?.Stop();
        _activeEngine = null;
        FollowHeardRate();
        ResetQueueState();
        _startTicket++;
        _queueIsPrivate = snapshot.IsPrivate == true;
        RestoreLongSpots(snapshot.LongSpots);
        ReplaceQueue(snapshot.Queue);
        SetRecentlyPlayed(snapshot.RecentlyPlayed.Take(MaxRecentlyPlayed).ToList());
        SetShuffleEnabled(snapshot.Shuffle);
        SetDiscoversFlag(snapshot.Shuffle && snapshot.Discover == true);
        if (snapshot.Shuffle && snapshot.OriginalOrder is { } order)
        {
            _originalRank = [];
            for (var r = 0; r < order.Count; r++) _originalRank.TryAdd(order[r], r);
        }
        SetRepeatQuietly(snapshot.RepeatMode);
        if (snapshot.CurrentIndex is { } i && i >= 0 && i < _queue.Count)
        {
            CurrentIndex = i;
            Duration = _queue[i].Track.Duration;
            CurrentTime = Math.Max(0, Math.Min(snapshot.Position, _duration ?? snapshot.Position));
            State = PlaybackState.Paused;
            _needsLoad = true;
        }
        else
        {
            CurrentIndex = null;
            CurrentTime = 0;
            Duration = null;
            State = PlaybackState.Idle;
            _needsLoad = false;
        }
        _lastTickTime = _currentTime;
        FollowLongSet(_currentTime);
        KeepToPlaylist();
        Notify(PlayerChange.Queue);
        Notify(PlayerChange.Track);
        Notify(PlayerChange.State);
        Notify(PlayerChange.Timing);
    }

    // MARK: Internals: loading

    /// <param name="stillWaiting">A try while the player waits for the connection: it still shows as waiting until the song
    /// plays, and nobody is told about a new song.</param>
    private void StartEntry(int index, double startAt = 0, bool autoplay = true, bool stillWaiting = false)
    {
        if (index < 0 || index >= _queue.Count) return;
        if (autoplay && Rests()) autoplay = false;
        var track = _queue[index].Track;
        startAt = LongSetStart(track, startAt);
        CurrentIndex = index;
        MovedReached(_queue, index);
        CurrentTime = startAt;
        _lastTickTime = startAt;
        Duration = track.Duration;
        NoteOwnEnd(startAt);
        _sentTo = null;
        LastError = null;
        _listenedSeconds = 0;
        _playRecorded = false;
        _heardMost = false;
        _needsLoad = false;
        _discoveryTries = 0;
        if (!stillWaiting) ClearWaits();
        LoadAutoplays = autoplay;
        _loadToken++;
        var token = _loadToken;
        CancelLoad();
        if (KeepToPlaylist())
        {
            index = _currentIndex ?? index;
            Notify(PlayerChange.Queue);
        }
        SyncStarts(index, startAt, autoplay);
        _passedAhead = 0;
        _leftForItsTurn = null;
        _passedOver.Remove(_queue[index].Uid);

        // Looked for ahead already, or its own service isn't asked at all.
        var running = _ahead.GetValueOrDefault(_queue[index].Uid);
        if (running?.Search is not null || IsFromElsewhere(_queue[index]))
        {
            // Not asked of its own service: the song before goes quiet, and the copy is looked for at once.
            if (_activeEngine is { } playing)
            {
                playing.PrepareNext(null);
                playing.Stop();
                _activeEngine = null;
                FollowHeardRate();
            }
            State = PlaybackState.Loading;
            if (!stillWaiting) Notify(PlayerChange.Track);
            if (running is { Search: not null, Why: { } known }) SubstituteOrSkip(known.Message, known, token, network: false, running: running);
            else
            {
                var why = NoCopy(track);
                SubstituteOrSkip(why.Message, why, token, network: false, elsewhere: true);
            }
            return;
        }
        if (!_providers.TryGetValue(track.Provider, out var provider))
        {
            Notify(PlayerChange.Track);
            HandleLoadFailure($"{track.Provider.DisplayName()} isn't available.", token);
            return;
        }
        var engine = provider.PlaybackEngine;
        var previousEngine = _activeEngine;
        _activeEngine = engine;
        if (previousEngine is not null && !ReferenceEquals(previousEngine, engine))
        {
            // Switching providers: the old engine must go quiet before the new one starts.
            previousEngine.PrepareNext(null);
            previousEngine.Stop();
        }
        FollowHeardRate();
        engine.Volume = EngineVolume;
        ApplyAudioSettings(engine);
        State = PlaybackState.Loading;
        if (!stillWaiting)
        {
            Notify(PlayerChange.Track);
            Notify(PlayerChange.State);
        }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        _isLoading = true;
        _loadTask = RunLoad(engine, track, startAt, autoplay && _sync is null, token, cts.Token);
    }

    /// <summary>The load that was paused since it began.</summary>
    private int? _pausedLoad;

    private async Task RunLoad(IPlaybackEngine engine, Track track, double startAt, bool autoplay, int token, CancellationToken ct)
    {
        // Run on a later turn, as Swift's Task does. A newer command may have replaced this load before it got to run
        // (and already stopped this engine if it switched providers); starting it now would play over the new track.
        await Task.Yield();
        if (ct.IsCancellationRequested || token != _loadToken) return;
        // Nor does it play once it was paused before the engine was asked.
        if (_pausedLoad == token) autoplay = false;
        // A jump from before the engine was asked is simply where the song starts.
        if (_seekWhileLoading is { } moved) startAt = moved;
        try
        {
            if (_sync is not null && (engine is not ITimedPlaybackEngine || !track.IsPlayable)) throw new NotTimedException($"{track.Provider.DisplayName()} can't play in sync.");
            // (The engine may be in it already: Flow and gapless go into the next song by themselves.)
            var isIn = startAt <= 0 && engine.HandedOffTrackId == track.Id;
            if ((KnownOffline || StaysOffline?.Invoke() == true) && !isIn && !CanPlayOffline(track)) throw ProviderException.Network("No internet connection.");
            await engine.LoadAsync(track, StartFor(engine, track, startAt), autoplay, ct);
            if (token != _loadToken) return;
            _isLoading = false;
            if (!CanPlayOffline(track)) _offlineAt = null;
            if (IsWaitingForConnection)
            {
                IsWaitingForConnection = false;
                Notify(PlayerChange.State);
            }
            // For an engine that couldn't jump while it loaded.
            if (_sync is not null)
            {
                if (_seekWhileLoading is { } place && engine is ITimedPlaybackEngine timed && await timed.CueAsync(place) is not true) return;
                if (token != _loadToken) return;
                _sync?.Loaded();
            }
            else if (_seekWhileLoading is { } target && Math.Abs(engine.CurrentTime - target) > 2) engine.Seek(target);
            _seekWhileLoading = null;
            UpdatePrepareNext();
            ExtendWithRadioIfNeeded();
            AddDiscoveries();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            if (token != _loadToken) return;
            SubstituteOrSkip(e.Message, e, token, NetworkErrors.Is(e));
        }
    }

    private void CancelLoad()
    {
        _loadCts?.Cancel();
        _loadCts = null;
        _isLoading = false;
        _seekWhileLoading = null;
    }

    /// <summary>Nothing is waited for any more: the connection, or the radio that was to bring the next song.</summary>
    private void ClearWaits()
    {
        IsWaitingForConnection = false;
        CancelRadioAdvance();
    }

    private void CancelRadioAdvance()
    {
        _pendingRadioAdvance = null;
        _radioRetry?.Cancel();
        _radioRetry = null;
        _radioRetries = 0;
    }

    /// <summary>A track that can't play: first another service's copy of it (a Spotify song from YouTube Music when
    /// Spotify can't play), asked once per entry; else skip as usual. Pause, Play and a jump while the copy is looked for
    /// count for the copy.</summary>
    /// <param name="elsewhere">Its own service wasn't asked (<see cref="PlaysElsewhere"/>).</param>
    /// <param name="running">The copy is being looked for already (<see cref="LookAhead"/>): that search is waited for.</param>
    private void SubstituteOrSkip(string message, Exception? error, int token, bool network, bool elsewhere = false, Ahead? running = null)
    {
        if (token != _loadToken || IsFindingStandIn) return;
        _isLoading = false;
        _seekWhileLoading = null;
        if (network && WaitsOrSkipsOffline()) return;
        // The song's own fault: whatever Windows says, there may well be a connection for the others.
        if (!network) _offlineAt = null;
        if (Substitute is not { } substitute || _currentIndex is not { } i || i < 0 || i >= _queue.Count
            || (running is null && IsStandIn(_queue[i].Track)))
        {
            if (LoadFailures.IsFinal(error) && CurrentEntry?.Track is { } refused && IsStandIn(refused)) Refuse(refused);
            // The copy can't play either: the song itself, from its own service, unless that failed before.
            if (!network && _currentIndex is { } copy && copy >= 0 && copy < _queue.Count && _queue[copy].PlaysFor is { } own
                && !_ownFailed.ContainsKey(_queue[copy].Uid) && PlaysItself?.Invoke(own) == true)
            {
                _playsItself.Add(_queue[copy].Uid);
                SetTrack(copy, own, playsFor: null);
                Ordered(() => StartEntry(copy, _currentTime, LoadAutoplays));
                return;
            }
            HandleLoadFailure(message, token, error, network, noCopy: CurrentEntry is { } last && IsStandIn(last.Track));
            return;
        }
        var entry = _queue[i];
        var song = running?.Song ?? entry.Track;
        if (!elsewhere) _ownFailed.TryAdd(entry.Uid, error ?? ProviderException.Unplayable(message));
        _standInLoad = token;
        State = PlaybackState.Loading;
        Notify(PlayerChange.State);
        _ = Run();
        async Task Run()
        {
            Track? stand = null;
            var answered = false;
            // Set to play elsewhere, it may be looked for already (AskStandInAhead): asked once.
            var asked = elsewhere && _askedAhead is { } a && a.Id == song.Id && a.Sources == _sources && !a.Copy.IsCompleted ? a.Copy : null;
            try
            {
                stand = await (running?.Search ?? asked ?? substitute(song, error ?? ProviderException.Unplayable(message)));
                if (stand is not null && IsRefused(stand)) stand = null;
                answered = true;
            }
            catch (Exception e)
            {
                // No stand-in: skip below.
                network |= NetworkErrors.Is(e);
            }
            if (token != _loadToken) return;
            _standInLoad = -1;
            var at = _queue.FindIndex(e => e.Uid == entry.Uid);
            if (stand is not null && at >= 0 && _providers.ContainsKey(stand.Provider))
            {
                SetTrack(at, stand, playsFor: song);
                Ordered(() => StartEntry(at, _currentTime, LoadAutoplays));
            }
            else if (network && WaitsOrSkipsOffline()) return;
            else if (elsewhere && at >= 0 && PlaysItself?.Invoke(entry.Track) == true)
            {
                _playsItself.Add(entry.Uid);
                Ordered(() => StartEntry(at, _currentTime, LoadAutoplays));
            }
            else HandleLoadFailure(message, token, error, network, noCopy: answered);
        }
    }

    /// <summary>Plays <paramref name="track"/> in place of the current song (another copy of a stand-in, chosen in Now
    /// Playing) from <paramref name="position"/>, on when it was playing (Swift <c>replaceCurrent(with:at:)</c>).</summary>
    public void ReplaceCurrent(Track track, double position)
    {
        if (_currentIndex is not { } i || i < 0 || i >= _queue.Count || !_providers.ContainsKey(track.Provider)) return;
        var plays = State is PlaybackState.Playing or PlaybackState.Loading or PlaybackState.Buffering;
        SetTrack(i, track, IsStandIn(track) ? _queue[i].PlaysFor ?? SongOf(_queue[i]) : null);
        Ordered(() => StartEntry(i, Math.Max(0, position), plays));
    }

    /// <summary>Puts another copy of the song into the entry at <paramref name="index"/>.</summary>
    /// <param name="playsFor"><see cref="QueueEntry.PlaysFor"/>.</param>
    private void SetTrack(int index, Track track, Track? playsFor)
    {
        MutateQueue(q => q[index] = q[index] with { Track = track, PlaysFor = playsFor });
        Notify(PlayerChange.Queue);
    }

    private bool IsOffline => IsOnline?.Invoke() == false;

    private bool CanPlayOffline(Track track) => PlaysOffline?.Invoke(track) == true;

    /// <summary>The current song failed for want of a connection: <see cref="SkipOffline"/> when Windows says so too (or said
    /// so until a moment ago: <see cref="ConnectionChanged"/> starts the song again then).</summary>
    private bool WaitsOrSkipsOffline()
    {
        if (_sync is not null || !(IsOffline || IsWaitingForConnection) || Current is not { } current || CanPlayOffline(current)) return false;
        SkipOffline();
        return true;
    }

    /// <summary>Offline, and the current song isn't downloaded: on to the next one that is. The player only moves when
    /// there is one; else it stays on its song and position until the connection is back.</summary>
    private void SkipOffline()
    {
        if (_currentIndex is not { } at) return;
        _offlineAt = _scheduler.Now;
        var position = _currentTime;
        var autoplay = LoadAutoplays;
        // Only a try of a song that already waited: nothing changes.
        var still = IsWaitingForConnection && autoplay;
        // The connection went a moment before Windows noticed: back to the first song it took.
        if ((_consecutiveFailures > 0 || _state == PlaybackState.Failed) && _networkFailedAt is { } first && IndexOf(first.Uid) is { } i)
        {
            at = i;
            position = first.Position;
        }
        _networkFailedAt = null;
        _consecutiveFailures = 0;
        var order = Enumerable.Range(at + 1, _queue.Count - at - 1);
        if (_repeatMode == RepeatMode.All) order = order.Concat(Enumerable.Range(0, at));
        if (_goingBack is { } going && going.To == _queue[at].Uid)
        {
            var before = _queue.FindLastIndex(at, e => CanPlayOffline(e.Track));
            if (before >= 0)
            {
                _goingBack = (_queue[before].Uid, going.From);
                OnSkippedOffline?.Invoke(_queue.GetRange(before + 1, at - before).ConvertAll(e => e.Track));
                StartEntry(before, autoplay: autoplay);
                return;
            }
        }
        var next = order.FirstOrDefault(n => CanPlayOffline(_queue[n].Track), -1);
        if (next >= 0)
        {
            List<QueueEntry> passed = next > at ? _queue.GetRange(at, next - at) : [.. _queue.Skip(at), .. _queue.Take(next)];
            OnSkippedOffline?.Invoke(passed.ConvertAll(e => e.Track));
            StartEntry(next, autoplay: autoplay);
            return;
        }
        _activeEngine?.Stop();
        CancelLoad();
        _loadToken++;
        _needsLoad = true;
        CurrentIndex = at;
        Duration = _queue[at].Track.Duration;
        CurrentTime = _lastTickTime = position;
        LoadAutoplays = autoplay;
        IsWaitingForConnection = autoplay;
        State = autoplay ? PlaybackState.Loading : PlaybackState.Paused;
        if (still) return;
        Notify(PlayerChange.Track);
        Notify(PlayerChange.State);
        Notify(PlayerChange.Timing);
    }

    /// <summary>Now and then while waiting: whether the connection works after all.</summary>
    private void TryWhileWaiting()
    {
        if (!IsWaitingForConnection) return;
        _waitRetry = _scheduler.Schedule(ConnectionRetryInterval, TryWhileWaiting);
        _offlineAt = null;
        if (_pendingRadioAdvance is not null) RequestRadio();
        else if (!_isLoading && _currentIndex is { } i) StartEntry(i, _currentTime, stillWaiting: true);
    }

    /// <summary>The connection came or went (<see cref="IsOnline"/>). When it is back, what waited for it goes on.</summary>
    public void ConnectionChanged()
    {
        if (IsOffline)
        {
            // The player gave up on the network before Windows noticed that it was gone.
            if (_state == PlaybackState.Failed && _networkFailedAt is { Autoplay: true })
            {
                LoadAutoplays = true;
                SkipOffline();
            }
            return;
        }
        _offlineAt = null;
        ForgetWaits();
        if (_passedOver.Count > 0)
        {
            // What couldn't play may do so on this network. (A copy that stands ready is still told of once it is heard.)
            foreach (var uid in _passedOver.Keys.ToList()) ForgetAhead(uid);
            QueueDidChange();
        }
        // What couldn't be opened or looked for in the dropout is now, not only at its turn: else nothing goes into it.
        else UpdatePrepareNext();
        if (!IsWaitingForConnection) return;
        _scheduler.Schedule(ReconnectDelay, () =>
        {
            if (!IsWaitingForConnection || IsOffline || _currentIndex is not { } i) return;
            if (_pendingRadioAdvance is not null) RequestRadio();
            else StartEntry(i, _currentTime);
        });
    }

    /// <summary>Skips forward after a failed track (backward when the listener goes back: <see cref="_goingBack"/>), giving up after a few in a row (or once every entry failed), so a dead
    /// network or a queue of unplayable tracks can't loop forever.</summary>
    /// <param name="noCopy"><see cref="LoadFailure.HasNoCopy"/>.</param>
    private void HandleLoadFailure(string message, int token, Exception? error = null, bool network = false, bool noCopy = false)
    {
        if (token != _loadToken) return;
        IsWaitingForConnection = false;
        if (_sync is { } sync)
        {
            SyncFailed(sync, message, error, network);
            return;
        }
        LastError = message;
        if (!network) _networkFailedAt = null;
        else if ((_consecutiveFailures == 0 || _networkFailedAt is null) && CurrentEntry is { } first)
            _networkFailedAt = (first.Uid, _currentTime, LoadAutoplays);
        _consecutiveFailures++;
        var limit = Math.Min(YouTubeBotCheck.IsBotCheck(message) ? MaxBotCheckFailures : MaxConsecutiveFailures, _queue.Count);
        var following = _consecutiveFailures < limit ? IndexAfterFailure() : null;
        // All others are passed over: the song that just failed isn't tried again at once.
        if (following == _currentIndex) following = null;
        if (CurrentEntry is { } entry)
        {
            var (failed, why) = (entry.Track, error);
            // The song the listener chose, and why that one can't play, not what is wrong with its copy.
            if (IsStandIn(failed) && LoadFailures.IsFinal(error) && SongOf(entry) is { } song) (failed, why) = (song, WhyOf(entry, song, error!));
            if (LoadFailures.IsFinal(why) || why is PlaysElsewhereException) _told.Add(entry.Uid);
            OnLoadFailure?.Invoke(new LoadFailure(failed, ReferenceEquals(why, error) ? message : why!.Message, why, network, following is not null)
            {
                Entry = entry.Uid, HasNoCopy = noCopy && !network,
            });
        }
        if (following is { } next)
        {
            StartEntry(next, autoplay: LoadAutoplays);
            return;
        }
        _activeEngine?.Stop();
        _consecutiveFailures = 0;
        _needsLoad = true;
        // Given up for the network while Windows still says it's connected: back to the first song it took, where it
        // was, as SkipOffline does once Windows notices. Else every Play moved the queue on by a few songs (win-9).
        var moved = false;
        if (network && _networkFailedAt is { } firstFailed && IndexOf(firstFailed.Uid) is { } back && back != _currentIndex)
        {
            CurrentIndex = back;
            Duration = _queue[back].Track.Duration;
            CurrentTime = _lastTickTime = firstFailed.Position;
            moved = true;
        }
        State = PlaybackState.Failed;
        if (moved)
        {
            Notify(PlayerChange.Track);
            Notify(PlayerChange.Timing);
        }
        Notify(PlayerChange.State);
    }

    private void Handle(PlaybackEvent ev)
    {
        // What the engine still says about a song that failed.
        if (IsFindingStandIn || (IsWaitingForConnection && _needsLoad)) return;
        // Every event can come with another rate: a transition began or ended, a pause ended a bend.
        FollowHeardRate();
        switch (ev)
        {
            case PlaybackEvent.StateChanged { State: var s }:
                // Ended is decided by the controller (repeat, autoplay, sleep timer), not the engine.
                if (s == PlaybackState.Ended || s == _state) return;
                if (s == PlaybackState.Idle && CurrentEntry is not null && !_needsLoad) return;
                // Cued for the moment it starts everywhere.
                if (_syncWaits && s == PlaybackState.Paused) return;
                State = s;
                if (s == PlaybackState.Playing)
                {
                    _syncWaits = false;
                    _consecutiveFailures = 0;
                    _networkFailedAt = null;
                    LoadAutoplays = true;
                    TellStandInHeard();
                }
                if (s == PlaybackState.Paused) LoadAutoplays = false;
                Notify(PlayerChange.State);
                break;
            case PlaybackEvent.Time { Current: var told, Duration: var total }:
                // Until it starts everywhere it is where the group goes: fading out for a seek, the engine still tells
                // the old place.
                var current = _syncWaits ? CurrentTime : told;
                // In seconds of listening, whatever the song's tempo.
                var delta = (current - _lastTickTime) / HeardRate;
                if (delta > 0 && delta <= 2) _listenedSeconds += delta;
                if (_listenedSeconds >= PlaysAfterBack) _goingBack = null;
                _lastTickTime = current;
                CurrentTime = current;
                if (total is { } t && CurrentEntry is { } entry)
                {
                    // A no-op once known, so rows learn it even when the entry already agrees.
                    KnownLengths.Learn(t, entry.Track.Id);
                    // The stream's length wins when it's a different cut, and the queue entry follows it.
                    if (!Nullable.Equals(ReconciledDuration(entry.Track.Duration, t), entry.Track.Duration))
                        LearnStreamDuration(t, entry.Track.Id);
                    var shown = ReconciledDuration(CurrentEntry?.Track.Duration, t);
                    if (!Nullable.Equals(shown, _duration))
                    {
                        Duration = shown;
                        Notify(PlayerChange.Timing);
                    }
                }
                RecordPlayIfNeeded();
                NoteHeardMost();
                FollowLongSet(current);
                if (!_isLoading && ReachedOwnEnd(current)) TrackFinished();
                break;
            case PlaybackEvent.Finished:
                // The old song's end while the next one loads: the listener already moved on, and counting it would
                // skip one more (audit 2026-12-20, BUG-31; Swift drops events until the engine is asked, too).
                if (!_isLoading) TrackFinished();
                break;
            case PlaybackEvent.Failed { Message: var message, IsNetwork: var network }:
                SubstituteOrSkip(message, null, _loadToken, network);
                break;
        }
    }

    private void TrackFinished()
    {
        LongSetFinished();
        _syncAtEnd = true;
        try
        {
            AfterTrack();
        }
        finally
        {
            _syncAtEnd = false;
        }
    }

    private void AfterTrack()
    {
        if (StopsAfterThisSong)
        {
            SleepTimer = SleepTimer.Off;
            Rest?.Paused();
            // In sync this is an order, not just the song's end, which the first device to get there decides: with one that
            // was a moment earlier and plays on, the timer's stop would come to nothing.
            _syncAtEnd = false;
            // Repeat One: Play goes on with this song, not the next one.
            if (_repeatMode == RepeatMode.One && _currentIndex is { } same) StartEntry(same, autoplay: false);
            else if (NextIndex(_repeatMode == RepeatMode.All) is { } next) StartEntry(next, autoplay: false);
            else EndQueue(stops: true);
            return;
        }
        if (_repeatMode == RepeatMode.One && _sync is not null && _currentIndex is { } again)
        {
            StartEntry(again);
            return;
        }
        // A song that ended again right after Repeat One started it over can't be played (1.158.01 froze in that loop with a
        // song the player jumped to the end of): the next one plays instead.
        var endedAtOnce = RepeatTransition.EndedAtOnce(_repeatedAt, _scheduler.Now);
        _repeatedAt = null;
        if (_repeatMode == RepeatMode.One && !endedAtOnce)
        {
            _repeatedAt = _scheduler.Now;
            _listenedSeconds = 0;
            _playRecorded = false;
            _heardMost = false;
            _pastOwnEnd = false;
            if (_activeEngine is { } engine && Current is { } track && engine.HandedOffTrackId == track.Id)
            {
                // A crossfade or Flow went into the song's own start (the engine had it as the next song): the copy plays
                // already, from where it came in. No seek: the engine only catches up, as for a next song it handed over.
                var at = engine.CurrentTime;
                _sentTo = null;
                _lastTickTime = at;
                CurrentTime = at;
                Notify(PlayerChange.Timing);
                AdoptRepeat(engine, track);
                return;
            }
            var from = CurrentTrim.Start ?? _activeEngine?.StartPosition ?? 0;
            _sentTo = (from, _scheduler.Now);
            _lastTickTime = from;
            _activeEngine?.Seek(from);
            if (!Rests()) _activeEngine?.Play();
            CurrentTime = from;
            Notify(PlayerChange.Timing);
            return;
        }
        // Gone into its own start by itself (a crossfade or Flow): that copy stops before the next song, also when nothing
        // loads now (radio still coming, the queue's end), and a next entry of the same song loads afresh instead of adopting it.
        if (_repeatMode == RepeatMode.One && endedAtOnce && _activeEngine is { } handed && Current is { } song && handed.HandedOffTrackId == song.Id)
            handed.DropRepeat();
        Advance(true);
    }

    /// <summary>When Repeat One last started the song over (how soon after that its end means it can't be played:
    /// <see cref="RepeatTransition.Gap"/>).</summary>
    private DateTimeOffset? _repeatedAt;

    /// <summary>Repeat One went into the song's own start with a transition: the engine's load of the song adopts the
    /// copy that plays (as it adopts a next song it handed over), and the song is prepared again for its next end. The
    /// queue, the entry and the history stay as Repeat One leaves them.</summary>
    private void AdoptRepeat(IPlaybackEngine engine, Track track)
    {
        _loadToken++;
        var token = _loadToken;
        CancelLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        _isLoading = true;
        _loadTask = RunAdoptRepeat(engine, track, token, cts.Token);
    }

    private async Task RunAdoptRepeat(IPlaybackEngine engine, Track track, int token, CancellationToken ct)
    {
        // At once, unlike a load: the copy plays already, and nothing may come between it and the controller.
        try
        {
            await engine.LoadAsync(track, 0, autoplay: !Rests(), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e)
        {
            if (token != _loadToken) return;
            SubstituteOrSkip(e.Message, e, token, NetworkErrors.Is(e));
            return;
        }
        if (token != _loadToken) return;
        _isLoading = false;
        UpdatePrepareNext();
    }

    /// <summary>Skips keep the current play/pause intent: paused (or restored) stays paused, everything else plays. After
    /// the player gave up on failures, a skip tries the next track.</summary>
    private bool ShouldAutoplayOnSkip =>
        IsWaitingForConnection || (_state != PlaybackState.Paused && !(_needsLoad && _state != PlaybackState.Failed));

    /// <summary>Make <paramref name="index"/> current. When nothing is loaded (after restore or stop) and it shouldn't play,
    /// only the cursor moves and Play loads it later.</summary>
    private void Go(int index, bool autoplay)
    {
        if (index < 0 || index >= _queue.Count) return;
        if (_needsLoad && !autoplay && _sync is null)
        {
            ClearWaits();
            CurrentIndex = index;
            MovedReached(_queue, index);
            CurrentTime = 0;
            _lastTickTime = 0;
            Duration = _queue[index].Track.Duration;
            if (KeepToPlaylist()) Notify(PlayerChange.Queue);
            Notify(PlayerChange.Track);
            Notify(PlayerChange.Timing);
        }
        else
        {
            StartEntry(index, autoplay: autoplay);
        }
    }

    private void Advance(bool shouldPlay)
    {
        if (_currentIndex is null) return;
        if (NextIndex(_repeatMode == RepeatMode.All) is { } next) Go(next, shouldPlay);
        else if (_needsLoad || LeavesQueueToOthers) return;
        else if (_autoplay)
        {
            _pendingRadioAdvance = shouldPlay;
            if (_radioRetry is null) RequestRadio();
        }
        else EndQueue();
    }

    /// <summary>After <see cref="OnAutoplayFailed"/>: asks for Autoplay's songs again and goes on with them.</summary>
    public void RetryAutoplay()
    {
        if (_state == PlaybackState.Ended) Advance(true);
    }

    /// <summary>What plays after the current song. The one place that knows which entries are passed over
    /// (<see cref="IsPassedOver"/>): preparing, Next, the end of a song, Flow and History all ask here.</summary>
    private int? NextIndex(bool wrapping)
    {
        if (_currentIndex is not { } i) return _queue.Count == 0 ? null : FirstIndex();
        for (var n = i + 1; n < _queue.Count; n++)
            if (!IsPassedOver(_queue[n].Uid)) return n;
        if (!wrapping || _queue.Count == 0) return null;
        for (var n = 0; n < i; n++)
            if (!IsPassedOver(_queue[n].Uid)) return n;
        // Nothing else plays: this one starts over.
        return Math.Min(i, _queue.Count - 1);
    }

    /// <summary>Where the queue begins: its first song that isn't passed over.</summary>
    private int FirstIndex() => Math.Max(0, _queue.FindIndex(e => !IsPassedOver(e.Uid)));

    /// <summary>The song before <paramref name="index"/> that isn't passed over.</summary>
    private int? IndexBefore(int index)
    {
        for (var n = Math.Min(index, _queue.Count) - 1; n >= 0; n--)
            if (!IsPassedOver(_queue[n].Uid)) return n;
        return null;
    }

    /// <param name="stops">As <see cref="ISyncGate.QueueEnded"/> has it.</param>
    private void EndQueue(bool stops = false)
    {
        _activeEngine?.PrepareNext(null);
        _activeEngine?.Stop();
        _loadToken++;
        ClearWaits();
        State = PlaybackState.Ended;
        CurrentTime = 0;
        Notify(PlayerChange.State);
        _syncWaits = false;
        _sync?.QueueEnded(stops);
    }

    /// <summary>Tell the engine what plays after the current entry so it can resolve and buffer it early.</summary>
    private void UpdatePrepareNext()
    {
        if (_activeEngine is not { } engine || _needsLoad) return;
        EndOldMarks();
        _leftForSpot = false;
        Track? next = null;
        var elsewhere = false;
        if (_repeatMode == RepeatMode.One)
        {
            // Repeat One: the song itself, for an engine that can go into its own start with a crossfade or Flow
            // (RepeatTransition); it says itself whether one applies, else it starts the song over at its end.
            // Told it is a repeat, so the engine doesn't take it for the same song queued twice in a row.
            if (RepeatTransition.PreparesItself(repeatOne: true, inSync: _sync is not null, StopsAfterThisSong) && engine.PreparesItself
                && Current is { } current && ReferenceEquals(Provider(current.Provider)?.PlaybackEngine, engine))
                engine.PrepareNext(current, repeating: true);
            else
                engine.PrepareNext(null);
            return;
        }
        if (!StopsAfterThisSong && NextIndex(_repeatMode == RepeatMode.All) is { } n && n != _currentIndex)
        {
            next = _queue[n].Track;
            elsewhere = IsFromElsewhere(_queue[n]);
        }
        // A long set left in the middle loads at its spot: prepared, the engine would go into its beginning first.
        if (next is not null && StartsWhereLeft(next))
        {
            _leftForSpot = true;
            engine.PrepareNext(null);
            return;
        }
        // Known not to open: while a copy is looked for, or when it is left for its turn, there is nothing to prepare.
        if (next is not null && NextIndex(_repeatMode == RepeatMode.All) is { } at && IsHeldBack(_queue[at].Uid))
        {
            engine.PrepareNext(null);
            return;
        }
        if (next is not null && (elsewhere || !ReferenceEquals(Provider(next.Provider)?.PlaybackEngine, engine)))
        {
            engine.PrepareNext(null);
            // After it: a stand-in already known prepares at once (UpdatePrepareNext again).
            AskStandInAhead(next, engine);
            return;
        }
        engine.PrepareNext(next);
    }

    private (string Id, int Sources, Task<Track?> Copy)? _askedAhead;

    /// <summary>Asks <see cref="StandInAhead"/>, once while the answer isn't there yet: Autoplay wants the copy of the last
    /// song when that is prepared.</summary>
    private Task<Track?> CopyAheadAsync(Func<Track, Track, Task<Track?>> ask, Track next, Track current)
    {
        if (_askedAhead is { } asked && asked.Id == next.Id && asked.Sources == _sources && !asked.Copy.IsCompleted) return asked.Copy;
        var copy = ask(next, current);
        _askedAhead = (next.Id, _sources, copy);
        return copy;
    }

    /// <summary>The next entry plays on another engine, or not from its own service: its stand-in, when there will be one, goes into the entry now
    /// (see <see cref="StandInAhead"/>), and the playing engine prepares it.</summary>
    private void AskStandInAhead(Track next, IPlaybackEngine engine)
    {
        if (StandInAhead is not { } ask || IsStandIn(next) || Current is not { } current || _passedAhead >= MaxPassedAhead) return;
        if (NextIndex(_repeatMode == RepeatMode.All) is not { } n || n < 0 || n >= _queue.Count) return;
        var entry = _queue[n];
        if (!_standInAsked.Add(entry.Uid)) return;
        var sources = _sources;
        _ = Run();
        async Task Run()
        {
            Track? stand = null;
            var answered = false;
            try
            {
                stand = await CopyAheadAsync(ask, next, current);
                if (stand is not null && IsRefused(stand)) stand = null;
                answered = true;
            }
            catch (Exception)
            {
                // None: the song plays (or fails and gets its stand-in) when its turn comes.
            }
            // Asked again since, for another service.
            if (sources != _sources) return;
            if (stand is null)
            {
                // There is no copy: it plays from its own service, which can prepare it now.
                if (answered && _queue.Find(e => e.Uid == entry.Uid) is { } same && IsFromElsewhere(same) && PlaysItself?.Invoke(same.Track) == true)
                {
                    _playsItself.Add(entry.Uid);
                    UpdatePrepareNext();
                    return;
                }
                if (answered && MayPassOver(entry.Uid) is { } passed && passed.Track.Id == next.Id && IsFromElsewhere(passed))
                {
                    PassOver(passed, NoCopy(next));
                    return;
                }
                // None for now: asked once more in a minute (if it is still the next entry then, see UpdatePrepareNext).
                if (!_standInRetried.Add(entry.Uid)) return;
                await Task.Delay(StandInRetryDelay);
                if (_standInAsked.Remove(entry.Uid)) UpdatePrepareNext();
                return;
            }
            var at = _queue.FindIndex(e => e.Uid == entry.Uid);
            // Only into the entry it was asked for, still holding that song and not loading now, and only a copy the
            // playing engine plays.
            if (at < 0 || at == _currentIndex || _queue[at].Track.Id != next.Id
                || !ReferenceEquals(Provider(stand.Provider)?.PlaybackEngine, engine) || !ReferenceEquals(_activeEngine, engine))
                return;
            SetTrack(at, stand, playsFor: _queue[at].Track);
            UpdatePrepareNext();
        }
    }

    private void QueueDidChange()
    {
        KeepToPlaylist();
        UpdatePrepareNext();
        Notify(PlayerChange.Queue);
    }

    private void ResetQueueState()
    {
        CancelLoad();
        ForgetAhead();
        _playsItself.Clear();
        _standInAsked.Clear();
        _standInRetried.Clear();
        _loadToken++;
        _queueGeneration++;
        ListGeneration++;
        _lastListIsElsewhere = false;
        CancelRadio();
        ClearWaits();
        ResetDiscovery();
        _originalRank = null;
        _moved.Clear();
        _sentHere.Clear();
        _consecutiveFailures = 0;
        _networkFailedAt = null;
        _exhaustedRadioSeed = null;
    }

    private void Fail(string message)
    {
        LastError = message;
        Notify(PlayerChange.State);
    }

    private void Notify(PlayerChange change)
    {
        foreach (var handler in _changeHandlers.Values.ToList()) handler(change);
    }

    // MARK: Internals: audio settings

    private void ApplyAudioSettingsToAllEngines()
    {
        foreach (var p in _providers.Values) ApplyAudioSettings(p.PlaybackEngine);
    }

    private void ApplyAudioSettings(IPlaybackEngine engine)
    {
        if (engine is not IConfigurableAudioEngine e) return;
        if (e.NormalizationEnabled != _normalizationEnabled) e.NormalizationEnabled = _normalizationEnabled;
        if (!e.CrossfadeDuration.Equals(_crossfadeSeconds)) e.CrossfadeDuration = _crossfadeSeconds;
        if (e.OutputDeviceId != _outputDeviceId) e.OutputDeviceId = _outputDeviceId;
    }

    // MARK: Internals: queue editing

    private IReadOnlyList<Guid> InsertUserEntries(IReadOnlyList<Track> tracks, int index, PlaybackContext? context)
    {
        LearnCatalogDurations(tracks);
        var entries = tracks.Where(t => t.IsPlayable).Select(t => new QueueEntry(WithKnownDuration(t), isUserQueued: true, context: context)).ToList();
        if (entries.Count == 0) return [];
        _queueIsPrivate |= IsPrivate;
        MutateQueue(q => q.InsertRange(Math.Clamp(index, 0, q.Count), entries));
        if (_currentIndex is { } c && index <= c) CurrentIndex = c + entries.Count;
        QueueDidChange();
        StartPendingEntry();
        return entries.ConvertAll(e => e.Uid);
    }

    private static Dictionary<Guid, int> RankMap(IReadOnlyList<QueueEntry> entries)
    {
        var map = new Dictionary<Guid, int>();
        for (var i = 0; i < entries.Count; i++) map.TryAdd(entries[i].Uid, i);
        return map;
    }

    private static List<Track> Dedupe(IReadOnlyList<Track> tracks)
    {
        var seen = new HashSet<string>();
        return tracks.Where(t => seen.Add(t.Id)).ToList();
    }

    /// <summary>Shuffled as <see cref="SmartShuffle"/> does: artists apart, what was heard in the last days further back,
    /// tempos following each other.</summary>
    /// <summary>The song at <paramref name="start"/> first, the others shuffled after it.</summary>
    private void ShuffleFrom(List<QueueEntry> list, int start)
    {
        var first = list[start];
        list.RemoveAt(start);
        ShuffleInPlace(list);
        list.Insert(0, first);
    }

    private void ShuffleInPlace(List<QueueEntry> list)
    {
        var heard = new Dictionary<string, DateTimeOffset>();
        foreach (var played in _recentlyPlayed)
            if (!heard.TryGetValue(played.Track.Id, out var at) || played.PlayedAt > at) heard[played.Track.Id] = played.PlayedAt;
        var tempo = ShuffleTempo;
        var order = SmartShuffle.Order(list, e => e.Track.Artists.FirstOrDefault()?.Name,
            e => heard.TryGetValue(e.Track.Id, out var at) ? at : null, e => tempo?.Invoke(e.Track), DateTimeOffset.UtcNow, Random.Shared);
        list.Clear();
        list.AddRange(order);
    }

    private void SetShuffle(bool on)
    {
        if (on == _shuffleEnabled) return;
        if (!on) SetDiscovers(false);
        SetShuffleEnabled(on);
        if (!on)
        {
            if (_originalRank is { } rank)
            {
                var (entries, at, moved) = QueueOrder.Unshuffled(_queue, _currentIndex, rank, _moved, _sentHere);
                _moved.Clear();
                _moved.UnionWith(moved);
                // Both at once: the current song never reads as another one in between.
                _currentIndex = at;
                ReplaceQueue(entries);
                Raise(nameof(CurrentIndex));
                _originalRank = null;
            }
            QueueDidChange();
            return;
        }
        var start = UpNextStartIndex;
        var head = _queue.Take(start).ToList();
        var tail = _queue.Skip(start).ToList();
        var pinned = tail.TakeWhile(IsPutNext).ToList();
        var rest = tail.Skip(pinned.Count).ToList();
        var autoEntries = rest.Where(e => e.IsAutoplay).ToList();
        var body = rest.Where(e => !e.IsAutoplay).ToList();
        // Autoplay's songs stay behind the queue's own. With none of those left, they are what plays next: shuffle them.
        var onlyAutoplay = body.Count == 0;
        _originalRank = RankMap(_queue);
        // One that was reached has its place before the current song: a later page's songs don't go before that.
        _moved.ExceptWith(head.Select(e => e.Uid));
        ShuffleInPlace(onlyAutoplay ? autoEntries : body);
        ReplaceQueue([.. head, .. pinned, .. body, .. autoEntries]);
        QueueDidChange();
    }

    private void SetShuffleEnabled(bool on)
    {
        if (_shuffleEnabled == on) return;
        _shuffleEnabled = on;
        if (!on) _discovers = false;
        Raise(nameof(Shuffle));
        Raise(nameof(ShuffleMode));
    }

    // MARK: Internals: Shuffle & Discover

    private void SetDiscovers(bool on)
    {
        if (on == _discovers) return;
        SetDiscoversFlag(on);
        ResetDiscovery();
        if (on) AddDiscoveries();
        // The ones still waiting go; the queue's own songs stay as they are.
        else if (UpNext.Any(e => e.IsDiscovery)) ReplaceQueue([.. _queue.Take(UpNextStartIndex), .. UpNext.Where(e => !e.IsDiscovery)]);
        QueueDidChange();
    }

    private void SetDiscoversFlag(bool on)
    {
        if (_discovers == on) return;
        _discovers = on;
        Raise(nameof(ShuffleMode));
    }

    private void ResetDiscovery()
    {
        _discoveryCts?.Cancel();
        _discoveryCts = null;
        _discoveryTask = null;
        _discovery = new ShuffleDiscovery();
        _discoveryTries = 0;
    }

    /// <summary>Keeps the next few discoveries in Up Next, and asks for another song's radio when they run low.</summary>
    private void AddDiscoveries()
    {
        if (LeavesQueueToOthers || !_discovers || !_shuffleEnabled || _currentIndex is not { } index || index < 0 || index >= _queue.Count || RepeatsPlaylist) return;
        var start = UpNextStartIndex;
        var places = _queue.Skip(start).Select(e => IsPutNext(e) ? ShuffleDiscovery.Place.Queued : e.IsDiscovery ? ShuffleDiscovery.Place.Discovery : ShuffleDiscovery.Place.Own).ToList();
        var since = 0;
        for (var i = index; i >= 0 && since < 2 && !_queue[i].IsDiscovery; i--) since++;
        var heard = _recentlyPlayed.Select(p => p.Track).ToList();
        int? open = null;
        var changed = _queue.ToList();
        foreach (var spot in ShuffleDiscovery.Spots(places, since, () => Random.Shared.Next(1, 3)))
        {
            var at = start + spot + changed.Count - _queue.Count;
            if (_discovery.Take(changed[at - 1].Track, changed[at].Track, changed.ConvertAll(e => e.Track), heard) is not { } track)
            {
                open = at;
                break;
            }
            changed.Insert(at, new QueueEntry(WithKnownDuration(track), context: changed[at].Context) { IsDiscovery = true });
        }
        var added = changed.Count > _queue.Count;
        if (added)
        {
            ReplaceQueue(changed);
            QueueDidChange();
        }
        if (open is not null || (added && _discovery.WantsRadio)) AskForDiscoveries(open ?? index);
    }

    /// <summary>Asks for the radio of one of the queue's own songs, from <paramref name="place"/> on.</summary>
    private void AskForDiscoveries(int place)
    {
        if (_discoveryTask is not null || _discoveryTries >= 3) return;
        var from = Math.Max(0, place - 1);
        var seeds = _queue.Skip(from).Concat(_queue.Take(from)).Where(e => !e.IsDiscovery && HasStation(e.Track));
        // The others need their copy looked for first (StationAsync).
        seeds = seeds.Where(e => !IsFromElsewhere(e)).Concat(seeds.Where(IsFromElsewhere));
        if (_discovery.NextSeed(seeds.Select(e => e.Track)) is not { } seed) return;
        _discoveryTries++;
        var cts = new CancellationTokenSource();
        _discoveryCts = cts;
        _discoveryTask = RunDiscovery(seed, _queueGeneration, cts.Token);
    }

    private async Task RunDiscovery(Track seed, int generation, CancellationToken ct)
    {
        await Task.Yield();
        IReadOnlyList<Track> tracks;
        try
        {
            tracks = await StationAsync(seed, ct);
        }
        catch (Exception)
        {
            tracks = [];
        }
        if (ct.IsCancellationRequested || generation != _queueGeneration) return;
        _discoveryTask = null;
        _discoveryCts = null;
        LearnCatalogDurations(tracks);
        _discovery.Add(tracks.Where(t => !Blocks(t)).ToList());
        AddDiscoveries();
    }

    // MARK: Internals: autoplay radio

    private void ExtendWithRadioIfNeeded()
    {
        if (LeavesQueueToOthers || !_autoplay || _repeatMode == RepeatMode.All || _currentIndex is null
            || _queue.Skip(UpNextStartIndex).Where(e => !IsPassedOver(e.Uid)).Take(2).Count() == 2) return;
        RequestRadio();
    }

    private void RequestRadio()
    {
        if (_radioTask is not null) return; // a fetch is already running; it will honor _pendingRadioAdvance
        _radioRetry?.Cancel();
        _radioRetry = null;
        if (StartPendingEntry()) return;
        // The last song, or the last one before the listener's files that no service's song is known for.
        var seed = _queue.FindLast(e => !e.Track.IsOwn || HasStation(e.Track))?.Track;
        if (!_autoplay || seed is null || seed.Id == _exhaustedRadioSeed || !HasStation(seed))
        {
            if (_pendingRadioAdvance is null) return;
            EndQueue();
            if (_autoplay && seed is null && _queue.Count > 0) OnAutoplayWithoutMatch?.Invoke(_queue[^1].Track);
            return;
        }
        // While the service answers: AppendRadio compares names with these.
        var queued = _queue.TakeLast(MaxNamesCompared).Select(e => e.Track).ToList();
        _ = Task.Run(() => SameSongs.Learn(queued));
        var generation = _queueGeneration;
        var cts = new CancellationTokenSource();
        _radioCts = cts;
        _radioTask = RunRadio(seed, generation, cts.Token);
    }

    private async Task RunRadio(Track seed, int generation, CancellationToken ct)
    {
        await Task.Yield();
        IReadOnlyList<Track> tracks = [];
        Exception? failure = null;
        try
        {
            tracks = await StationAsync(seed, ct);
        }
        catch (Exception e)
        {
            // "No radio for this song" is an answer; anything else may work a moment later.
            if (e is not ProviderException { Kind: ProviderErrorKind.NotFound or ProviderErrorKind.NotSupported }) failure = e;
        }
        if (ct.IsCancellationRequested || generation != _queueGeneration) return;
        _radioTask = null;
        _radioCts = null;
        if (failure is not null) RadioFailed(NetworkErrors.Is(failure));
        else AppendRadio(tracks, seed);
    }

    /// <summary>The radio couldn't be loaded. It is asked for again with the next song and once the queue has run out; then
    /// twice more before playback ends, or, offline, when the connection is back.</summary>
    private void RadioFailed(bool network)
    {
        if (StartPendingEntry() || _pendingRadioAdvance is not { } shouldPlay) return;
        if (IsOffline && network)
        {
            if (!shouldPlay || IsWaitingForConnection) return;
            LoadAutoplays = true;
            IsWaitingForConnection = true;
            State = PlaybackState.Loading;
            Notify(PlayerChange.State);
        }
        else if (_radioRetries < RadioRetryDelays.Length)
        {
            _radioRetry = _scheduler.Schedule(RadioRetryDelays[_radioRetries++], RequestRadio);
        }
        else
        {
            EndQueue();
            OnAutoplayFailed?.Invoke();
        }
    }

    /// <summary>The end of the queue waited for Autoplay, and a song is there by now (the listener queued one): it starts.</summary>
    private bool StartPendingEntry()
    {
        if (_pendingRadioAdvance is not { } shouldPlay || _currentIndex is null || NextIndex(false) is not { } next) return false;
        StartEntry(next, autoplay: shouldPlay);
        return true;
    }

    private void AppendRadio(IReadOnlyList<Track> tracks, Track seed)
    {
        // Turned off while the fetch ran, or the playlist repeats by now: its songs don't come any more.
        if (!_autoplay || RepeatsPlaylist)
        {
            if (_pendingRadioAdvance is not null && !StartPendingEntry()) EndQueue();
            return;
        }
        // Radio listings carry lengths. Learn them before dropping songs already queued, so a queued copy that arrived
        // without one (artist top songs) gets it.
        LearnCatalogDurations(tracks);
        var seen = _queue.Select(e => e.Track.Id).ToHashSet();
        // Nor another service's copy, or another upload, of a song that is there (the last ones).
        var fresh = SameSongs.NotAmong([.. _queue.TakeLast(MaxNamesCompared).Select(e => e.Track)], [.. tracks.Where(t => t.IsPlayable && seen.Add(t.Id) && !Blocks(t))])
            .Take(MaxRadioBatch).ToList();
        if (fresh.Count == 0)
        {
            _exhaustedRadioSeed = seed.Id;
        }
        else
        {
            MutateQueue(q => q.AddRange(fresh.Select(t => new QueueEntry(WithKnownDuration(t), isAutoplay: true, context: PlaybackContext.Autoplay))));
            QueueDidChange();
            AddDiscoveries();
        }
        if (_pendingRadioAdvance is not null && !StartPendingEntry()) EndQueue();
    }

    private void CancelRadio()
    {
        _radioCts?.Cancel();
        _radioCts = null;
        _radioTask = null;
        CancelRadioAdvance();
    }

    // MARK: Durations

    /// <summary>Within this many seconds a stream's length and the catalog's describe the same recording, rounded
    /// differently. Beyond it the stream is a different cut, and the stream's length is what the listener will hear.</summary>
    public const double DurationTolerance = 2;

    /// <summary>The length to show for a song whose listing says <paramref name="catalog"/> and whose stream says
    /// <paramref name="stream"/>: the catalog's when the two agree within <see cref="DurationTolerance"/>, otherwise the
    /// stream's. Either alone is used as is.</summary>
    public static double? ReconciledDuration(double? catalog, double? stream)
    {
        var c = catalog is { } cv && double.IsFinite(cv) && cv > 0 ? catalog : null;
        if (stream is not { } s || !double.IsFinite(s) || s <= 0) return c;
        if (c is not { } cat) return s;
        return Math.Abs(s - cat) > DurationTolerance ? s : cat;
    }

    /// <summary>Lengths learned for songs by <see cref="Track.Id"/>: from streams and from listings that came with one.
    /// Fills queue entries that arrived without a length. Session only.</summary>
    private readonly Dictionary<string, double> _knownDurations = [];
    internal const int MaxKnownDurations = 2000;

    /// <summary>Real lengths heard from streams, for album, playlist, search and queue rows. Observed per song, so learning
    /// a length never redraws rows on the time tick.</summary>
    public KnownLengths KnownLengths { get; } = new();

    /// <summary>A song's real length was found out other than by playing it.</summary>
    public void LearnLength(double seconds, string trackId) => LearnStreamDuration(seconds, trackId);

    /// <summary>Records the length of the stream for <paramref name="trackId"/> and updates every queued and played copy.</summary>
    internal void LearnStreamDuration(double seconds, string trackId)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return;
        Remember(seconds, trackId);
        KnownLengths.Learn(seconds, trackId);
        var changed = false;
        var queueChanged = false;
        for (var i = 0; i < _queue.Count; i++)
        {
            if (_queue[i].Track.Id != trackId) continue;
            var d = ReconciledDuration(_queue[i].Track.Duration, seconds);
            if (Nullable.Equals(d, _queue[i].Track.Duration)) continue;
            _queue[i] = _queue[i] with { Track = _queue[i].Track with { Duration = d } };
            changed = queueChanged = true;
        }
        var historyChanged = false;
        for (var i = 0; i < _recentlyPlayed.Count; i++)
        {
            if (_recentlyPlayed[i].Track.Id != trackId) continue;
            var d = ReconciledDuration(_recentlyPlayed[i].Track.Duration, seconds);
            if (Nullable.Equals(d, _recentlyPlayed[i].Track.Duration)) continue;
            _recentlyPlayed[i] = _recentlyPlayed[i] with { Track = _recentlyPlayed[i].Track with { Duration = d } };
            changed = historyChanged = true;
        }
        if (queueChanged) QueueMutated();
        if (historyChanged) RecentlyPlayedMutated();
        if (changed) Notify(PlayerChange.Queue);
        // Resolved before the item reports a length: show it now rather than jump at the first tick.
        if (CurrentEntry is { } entry && entry.Track.Id == trackId && entry.Track.Duration is { } dur
            && !Nullable.Equals(ReconciledDuration(_duration, dur), _duration))
        {
            Duration = dur;
            Notify(PlayerChange.Timing);
        }
    }

    /// <summary>Keeps the lengths a listing came with, and gives them to queued copies that have none.</summary>
    private void LearnCatalogDurations(IReadOnlyList<Track> tracks)
    {
        var learned = new Dictionary<string, double>();
        foreach (var t in tracks)
        {
            if (t.Duration is not { } d || !double.IsFinite(d) || d <= 0) continue;
            // A stream's length is better than a listing's: don't replace one.
            if (!_knownDurations.ContainsKey(t.Id))
            {
                Remember(d, t.Id);
                learned[t.Id] = d;
            }
        }
        if (learned.Count == 0) return;
        var changed = false;
        for (var i = 0; i < _queue.Count; i++)
        {
            if (_queue[i].Track.Duration is not null || !learned.TryGetValue(_queue[i].Track.Id, out var d)) continue;
            _queue[i] = _queue[i] with { Track = _queue[i].Track with { Duration = d } };
            changed = true;
        }
        if (changed)
        {
            QueueMutated();
            Notify(PlayerChange.Queue);
        }
    }

    private void Remember(double seconds, string trackId)
    {
        if (_knownDurations.Count >= MaxKnownDurations && !_knownDurations.ContainsKey(trackId)) _knownDurations.Clear();
        _knownDurations[trackId] = seconds;
    }

    /// <summary><paramref name="track"/> with the length learned for it, when its own is missing or a known stream says otherwise.</summary>
    private Track WithKnownDuration(Track track) =>
        _knownDurations.TryGetValue(track.Id, out var known) ? track with { Duration = ReconciledDuration(track.Duration, known) } : track;

    // MARK: Internals: history

    private void RecordPlayIfNeeded()
    {
        if (_playRecorded || CurrentEntry is not { } entry) return;
        var length = HeardLength(_duration ?? entry.Track.Duration);
        var threshold = Math.Min(30, (length ?? double.PositiveInfinity) / 2);
        if (_listenedSeconds < Math.Max(1, threshold)) return;
        _playRecorded = true;
        if (IsPrivate) return;
        var played = new PlayedTrack(entry.Track, _scheduler.Now, entry.Context);
        _recentlyPlayed.RemoveAll(p => p.Track.Id == entry.Track.Id);
        _recentlyPlayed.Insert(0, played);
        if (_recentlyPlayed.Count > MaxRecentlyPlayed) _recentlyPlayed.RemoveRange(MaxRecentlyPlayed, _recentlyPlayed.Count - MaxRecentlyPlayed);
        RecentlyPlayedMutated();
        OnTrackPlayed?.Invoke(played);
        OnListened?.Invoke(entry.Track, _repeatMode != RepeatMode.One && NextIndex(_repeatMode == RepeatMode.All) is { } n && n != _currentIndex ? _queue[n].Track : null);
        Notify(PlayerChange.Queue);
    }

    // MARK: Internals: change notification

    private int? IndexOf(Guid uid)
    {
        var i = _queue.FindIndex(e => e.Uid == uid);
        return i < 0 ? null : i;
    }

    private void ReplaceQueue(IEnumerable<QueueEntry> entries)
    {
        var list = entries.ToList();
        _queue.Clear();
        _queue.AddRange(list);
        QueueMutated();
    }

    private void MutateQueue(Action<List<QueueEntry>> change)
    {
        change(_queue);
        QueueMutated();
    }

    private void QueueMutated()
    {
        _queueView = null;
        Raise(nameof(Queue));
        RaiseCursorDerived();
    }

    /// <summary>History from a backup: merged with what's here, newest first, one entry per song, capped as usual.</summary>
    public void MergeHistory(IEnumerable<PlayedTrack> played)
    {
        var incoming = played.ToList();
        var merged = _recentlyPlayed.Concat(incoming).OrderByDescending(p => p.PlayedAt)
            .DistinctBy(p => p.Track.Id).Take(MaxRecentlyPlayed).ToList();
        SetRecentlyPlayed(merged);
        Notify(PlayerChange.Queue);
        if (incoming.Count > 0) OnHistoryMerged?.Invoke(incoming);
    }

    /// <summary>Takes songs out of the history (History › Remove from History). Windows-only for now: the iPhone app has
    /// no such action, so this adds to the port rather than mirroring Swift.</summary>
    public void RemoveFromHistory(IEnumerable<string> trackIds)
    {
        var ids = trackIds.ToHashSet(StringComparer.Ordinal);
        var kept = _recentlyPlayed.Where(p => !ids.Contains(p.Track.Id)).ToList();
        if (kept.Count == _recentlyPlayed.Count) return;
        var removed = _recentlyPlayed.Where(p => ids.Contains(p.Track.Id)).ToList();
        SetRecentlyPlayed(kept);
        Notify(PlayerChange.Queue);
        OnHistoryRemoved?.Invoke(removed);
    }

    /// <summary>Empties the history (History › Clear History). <see cref="MergeHistory"/> with the old list undoes it.</summary>
    public void ClearHistory()
    {
        if (_recentlyPlayed.Count == 0) return;
        var removed = _recentlyPlayed;
        SetRecentlyPlayed([]);
        Notify(PlayerChange.Queue);
        OnHistoryRemoved?.Invoke(removed);
    }

    private void SetRecentlyPlayed(List<PlayedTrack> list)
    {
        _recentlyPlayed = list;
        RecentlyPlayedMutated();
    }

    private void RecentlyPlayedMutated()
    {
        Raise(nameof(RecentlyPlayed));
        Raise(nameof(ListeningHistory));
    }

    private void RaiseCursorDerived()
    {
        Raise(nameof(Current));
        Raise(nameof(CurrentEntry));
        Raise(nameof(CurrentContext));
        Raise(nameof(SourceLabel));
        Raise(nameof(UpNext));
        Raise(nameof(UpNextStartIndex));
        Raise(nameof(PreviousEntries));
        Raise(nameof(ListeningHistory));
        Raise(nameof(Tempo));
        Raise(nameof(Rate));
        Raise(nameof(RemembersTempo));
        Raise(nameof(CurrentTrim));
        Raise(nameof(RepeatsPlaylist));
        Raise(nameof(DiscoverRests));
    }

    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // MARK: Test support

    /// <summary>Waits for the in-flight load and radio fetch. Used by tests and probes.</summary>
    public async Task SettleAsync()
    {
        for (var n = 0; n < 10; n++)
        {
            var load = _loadTask;
            var radio = _radioTask;
            if (load is not null) await load;
            if (radio is not null) await radio;
            var discovered = _discoveryTask;
            if (discovered is not null) await discovered;
            await Task.Yield();
            if (ReferenceEquals(load, _loadTask) && ReferenceEquals(radio, _radioTask) && ReferenceEquals(discovered, _discoveryTask)) return;
        }
    }
}
