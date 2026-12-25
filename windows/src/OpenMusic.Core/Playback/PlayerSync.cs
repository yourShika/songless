namespace OpenMusic.Core;

/// <summary>What the player tells while it plays in sync with other devices (<see cref="PlayerController.StartSync"/>):
/// the song starts for all of them, so it is only made ready here and starts when it is told to.</summary>
public interface ISyncGate
{
    /// <summary>This device fills the queue up for everybody (Autoplay, Shuffle &amp; Discover).</summary>
    bool Extends { get; }

    /// <summary>One of the devices is in a Private Session: this one remembers nothing of the songs either.</summary>
    bool IsPrivate { get; }

    /// <summary>The player went to a song, by the listener's hand or by itself, and loads it.</summary>
    /// <param name="atEnd">The song before it was over.</param>
    void Starts(int index, double position, bool plays, bool atEnd);

    /// <summary>The song is ready where it was asked for, and silent.</summary>
    void Loaded();
    void Failed(Exception? error);
    void Resumes();
    void Paused();
    void Seeks(double position);

    /// <summary>The last song is over and nothing follows.</summary>
    /// <param name="stops">The listener wants quiet now (the sleep timer), whatever another device went on to.</param>
    void QueueEnded(bool stops);

    /// <summary>The player was stopped or emptied: it doesn't play along any more.</summary>
    void Stopped();
}

/// <summary>Another recording than the others play (a stand-in of another length).</summary>
public sealed class OtherVersionException(string message) : Exception(message);

/// <summary>Which songs of a long queue the others get: everything of one with up to <see cref="Max"/> songs, else a piece
/// around the current one that stays the same for a hundred songs (and has room to grow).</summary>
public static class SyncWindow
{
    public const int Max = 450;
    private const int Piece = 300;

    public static (int Start, int End) Of(int count, int index)
    {
        if (count <= Max) return (0, count);
        var start = Math.Max(0, index / 100 * 100 - 50);
        return (start, Math.Min(count, start + Piece));
    }
}

/// <summary>The song's service can't start at an exact moment (Spotify's own app plays it).</summary>
public sealed class NotTimedException(string message) : Exception(message);

// Playing in sync with other devices. Port of Sources/OpenMusicCore/Playback/PlayerSync.swift.

public sealed partial class PlayerController
{
    private ISyncGate? _sync;
    /// <summary>The player moves by the group's order: nobody is told.</summary>
    private bool _syncOrdered;
    private bool _syncAtEnd;
    /// <summary>The song is to play, but waits, silent, for the moment it starts everywhere.</summary>
    private bool _syncWaits;

    public bool IsInSync => _sync is not null;

    /// <summary>From now on songs start and stop with the other devices. What makes a song different here (own tempo, own
    /// start and end, crossfade, Flow, Skip Silence) rests meanwhile.</summary>
    public void StartSync(ISyncGate gate)
    {
        Commanded();
        _sync = gate;
        foreach (var engine in TimedEngines) engine.InTime = true;
        AdjustmentsChanged();
        // Repeat One's song itself isn't the next one any more: in sync the group starts it again.
        if (_repeatMode == RepeatMode.One) UpdatePrepareNext();
    }

    /// <summary>The player is this device's own again. What waited for its moment plays now, unless
    /// <paramref name="pause"/>.</summary>
    public void EndSync(bool pause)
    {
        if (_sync is null) return;
        _sync = null;
        var waited = _syncWaits;
        _syncWaits = false;
        foreach (var engine in TimedEngines) engine.InTime = false;
        AdjustmentsChanged();
        if (pause) Pause();
        else if (waited)
        {
            // It was loaded to stay silent: again, to play.
            if (_isLoading && _currentIndex is { } index) StartEntry(index, _seekWhileLoading ?? _currentTime);
            else
            {
                _activeEngine?.Seek(_currentTime);
                Resume();
            }
        }
        if (KeepToPlaylist()) Notify(PlayerChange.Queue);
        UpdatePrepareNext();
        ExtendWithRadioIfNeeded();
    }

    private IEnumerable<ITimedPlaybackEngine> TimedEngines => _providers.Values.Select(p => p.PlaybackEngine).OfType<ITimedPlaybackEngine>().Distinct();

    private bool LeavesQueueToOthers => _sync is { Extends: false };

    /// <summary>The group's queue, and its song at <paramref name="index"/> made ready at <paramref name="position"/>,
    /// silent. Entries that are there already keep their place in the listener's mind (who queued them, from where).</summary>
    /// <param name="origins">What the device that sent them knows of each song (<see cref="QueueEntry.Origin"/>).</param>
    public void SyncLoad(IReadOnlyList<Track> tracks, int index, double position, bool plays, RepeatMode repeatMode, IReadOnlyList<string?>? origins = null)
    {
        if (index < 0 || index >= tracks.Count) return;
        if (plays && SleepsInstead(position)) plays = false;
        var entries = Adopt(tracks, origins: origins);
        if (!entries.Any(e => IndexOf(e.Uid) is not null))
        {
            KeepEarlierQueue(entries);
            _queueIsPrivate = IsPrivate;
            ResetQueueState();
            SetShuffleEnabled(false);
        }
        else NotePrivate(entries);
        BeginStart();
        ReplaceQueue(entries);
        SetRepeatQuietly(repeatMode);
        CurrentIndex = null;
        Notify(PlayerChange.Queue);
        Ordered(() => StartEntry(index, Math.Max(0, position), plays));
    }

    /// <summary>The group's queue around the song that stays.</summary>
    public void SyncQueue(IReadOnlyList<Track> tracks, int index, RepeatMode repeatMode, IReadOnlyList<string?>? origins = null)
    {
        if (index < 0 || index >= tracks.Count) return;
        var entries = Adopt(tracks, index, origins);
        NotePrivate(entries);
        ReplaceQueue(entries);
        SetRepeatQuietly(repeatMode);
        CurrentIndex = index;
        MovedReached(_queue, index);
        QueueDidChange();
    }

    /// <summary>Songs somebody added in a Private Session: the queue isn't kept, as when they were added here.</summary>
    private void NotePrivate(List<QueueEntry> entries)
    {
        if (IsPrivate && entries.Any(e => IndexOf(e.Uid) is null)) _queueIsPrivate = true;
    }

    /// <summary>The loaded song ready at another place, silent.</summary>
    public async void SyncCue(double position, bool plays)
    {
        if (_currentIndex is not { } index) return;
        if (plays && SleepsInstead(position)) plays = false;
        if (_isLoading)
        {
            _seekWhileLoading = position;
            (_syncWaits, LoadAutoplays) = (plays, plays);
            return;
        }
        if (IsFindingStandIn)
        {
            (_syncWaits, LoadAutoplays, CurrentTime) = (plays, plays, position);
            return;
        }
        if (_needsLoad || _state is PlaybackState.Ended or PlaybackState.Failed or PlaybackState.Idle || _activeEngine is not ITimedPlaybackEngine engine)
        {
            Ordered(() => StartEntry(index, position, plays));
            return;
        }
        WaitHere(plays);
        CurrentTime = _lastTickTime = position;
        Notify(PlayerChange.Timing);
        var token = _loadToken;
        var cued = await engine.CueAsync(position);
        if (token != _loadToken || _sync is not { } sync || cued is null) return;
        if (cued == true) sync.Loaded();
        // Its stream died: loaded again.
        else Ordered(() => StartEntry(index, position, plays));
    }

    /// <summary>How far (s) this device's song may be from its end when another device's was over already, and how far into
    /// the next one the others may be then.</summary>
    private const double SleepReach = 3.5;

    /// <summary>The sleep timer waits for the end of this song, and another device was there a moment earlier and went on to
    /// the next (or to this one again): here the song counts as over too, and everybody stops where the group is now.</summary>
    private bool SleepsInstead(double position)
    {
        if (!StopsAfterThisSong || position >= SleepReach || _needsLoad || _isLoading || _syncWaits) return false;
        // Paused shortly before the end, and somebody went on to another song: this one isn't over.
        if (_state is not (PlaybackState.Playing or PlaybackState.Buffering or PlaybackState.Loading)) return false;
        if (_duration is not { } length || length <= 2 * SleepReach || (SyncPosition ?? _currentTime) < length - SleepReach) return false;
        SleepTimer = SleepTimer.Off;
        _sync?.Paused();
        return true;
    }

    /// <summary>The song cued at <paramref name="position"/> is heard in <paramref name="inSeconds"/>.</summary>
    public void SyncStartAt(double position, double inSeconds)
    {
        if (_isLoading || _activeEngine is not ITimedPlaybackEngine engine) return;
        WaitHere(plays: true);
        engine.PlayAt(position, inSeconds);
    }

    /// <summary>Where the song is, exactly; null while nothing is heard.</summary>
    public double? SyncPosition => !_syncWaits && !_isLoading && _activeEngine is ITimedPlaybackEngine engine ? engine.PreciseTime : null;

    public void SyncNudge(double seconds) => (_activeEngine as ITimedPlaybackEngine)?.Nudge(seconds);

    /// <summary>The song loaded, but isn't what the others play.</summary>
    public void SyncRefuse(Exception why)
    {
        if (_sync is { } sync) SyncFailed(sync, why.Message, why, network: false);
    }

    private void WaitHere(bool plays)
    {
        (_syncWaits, LoadAutoplays) = (plays, plays);
        State = plays ? PlaybackState.Loading : PlaybackState.Paused;
        Notify(PlayerChange.State);
    }

    private void Ordered(Action action)
    {
        _syncOrdered = true;
        try
        {
            action();
        }
        finally
        {
            _syncOrdered = false;
        }
    }

    private void SetRepeatQuietly(RepeatMode mode)
    {
        if (_repeatMode == mode) return;
        _repeatMode = mode;
        Raise(nameof(RepeatMode));
        Raise(nameof(DiscoverRests));
    }

    /// <summary>The group's songs as this queue's entries.</summary>
    private List<QueueEntry> Adopt(IReadOnlyList<Track> tracks, int? current = null, IReadOnlyList<string?>? origins = null)
    {
        LearnCatalogDurations(tracks);
        static string Key(Track track) => track.Extra.GetValueOrDefault("substituteFor") ?? track.Id;
        var here = _queue.Where(e => current is null || e.Uid != CurrentEntry?.Uid).GroupBy(e => Key(e.Track)).ToDictionary(g => g.Key, g => new Queue<QueueEntry>(g));
        var entries = new List<QueueEntry>(tracks.Count);
        for (var i = 0; i < tracks.Count; i++)
        {
            if (i == current && CurrentEntry is { } playing) entries.Add(playing);
            else if (here.TryGetValue(Key(tracks[i]), out var same) && same.TryDequeue(out var entry)) entries.Add(entry);
            else entries.Add(new QueueEntry(WithKnownDuration(tracks[i])) { Origin = origins?.ElementAtOrDefault(i) });
        }
        return entries;
    }

    // MARK: Hooks of the player

    /// <summary>The listener (or the player itself) started a song: the others follow.</summary>
    private void SyncStarts(int index, double position, bool plays)
    {
        if (_sync is null) return;
        _syncWaits = plays;
        if (_syncOrdered) return;
        if (plays && !_syncAtEnd) MakesRoom?.Played();
        _sync.Starts(index, position, plays, _syncAtEnd);
    }

    private void SyncSeeks(ISyncGate sync, double target)
    {
        if (_isLoading) _seekWhileLoading = target;
        else if (_state is PlaybackState.Playing or PlaybackState.Buffering)
        {
            WaitHere(plays: true);
            _activeEngine?.Pause();
        }
        CurrentTime = _lastTickTime = target;
        Notify(PlayerChange.Timing);
        sync.Seeks(target);
    }

    /// <summary>A song that can't play here doesn't move the queue on: the others play it.</summary>
    private void SyncFailed(ISyncGate sync, string message, Exception? error, bool network)
    {
        _networkFailedAt = null;
        _consecutiveFailures = 0;
        _syncWaits = false;
        LoadAutoplays = false;
        LastError = message;
        if (CurrentEntry?.Track is { } failed) OnLoadFailure?.Invoke(new LoadFailure(failed, message, error, network, false));
        _activeEngine?.Stop();
        _needsLoad = true;
        State = PlaybackState.Failed;
        Notify(PlayerChange.State);
        sync.Failed(error);
    }
}
