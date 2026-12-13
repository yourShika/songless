using Songless.Hub.Protocol;

namespace Songless.Hub.Client.Sync;

/// <summary>The player of a device that plays in sync. Times in ms.</summary>
public interface ISyncPlayer
{
    /// <summary>Takes the queue and gets the song at <paramref name="index"/> ready at <paramref name="positionMs"/>, silent.
    /// Then it calls <see cref="SyncFollower.Loaded"/> or <see cref="SyncFollower.Failed"/>.</summary>
    /// <param name="plays">It will play once everybody is ready (for what the player shows).</param>
    void Load(IReadOnlyList<Track> queue, int index, double positionMs, bool plays, string repeat);

    /// <summary>Other songs around the one that is loaded, which stays as it is.</summary>
    void SetQueue(IReadOnlyList<Track> queue, int index, string repeat);

    /// <summary>The loaded song silent at another place. Then as after <see cref="Load"/>.</summary>
    void Cue(double positionMs, bool plays);

    /// <summary><paramref name="positionMs"/>, where it was cued, is to be heard in <paramref name="inMs"/>.</summary>
    void StartAt(double positionMs, double inMs);

    /// <summary>Where the song is right now; null while nothing is heard (it loads, it ran dry).</summary>
    double? PositionMs { get; }

    /// <summary>Plays a little faster or slower; 1 is normal.</summary>
    void Bend(double rate);

    /// <summary>Hops <paramref name="ms"/> ahead in the song (below 0: back) while it plays. Only for a player that can't
    /// <see cref="SyncLimits.Bends"/>.</summary>
    void Nudge(double ms);

    /// <summary>The group is left or over: the player is the device's own again.</summary>
    /// <param name="pause">The others play on.</param>
    void Left(bool pause);
}

/// <summary>What a device tells the hub. Nothing comes back here: <c>sync.changed</c> does.</summary>
public interface ISyncLink
{
    void Set(SyncSetData data);
    void SetQueue(SyncQueueData data);
    void Report(SyncReportData data);
    void Leave();
}

/// <summary>
/// One device that plays in sync: follows the hub's timeline, says when its song is ready, starts it at the agreed
/// moment, keeps it there, and passes on what is done on this device. Knows no player and no network, so the tests run
/// several of them with a clock of their own. Used on one thread. The same as SyncFollower.swift.
/// </summary>
public sealed class SyncFollower(string deviceId, ISyncPlayer player, ISyncLink link, SyncClock clock, Func<double> localNow, SyncLimits limits)
{
    /// <summary>After a start or a correction the position says little for a moment.</summary>
    private const double SettleMs = 1_000;
    /// <summary>A start this late is made at once; what is missing is caught up.</summary>
    private const double LateMs = 60;
    private const double FirstLiveLeadMs = 700;
    private const double MaxLiveLeadMs = 6_000;
    private const int Readings = 5;

    private IReadOnlyList<Track> _queue = [];
    private long _appliedQueue;
    private long _rev = -1;
    private string? _loaded;
    /// <summary>Where the song stands, silent. NaN: somewhere else by now, it has to be cued anew.</summary>
    private double _cuedAt;
    /// <summary>The player waits there for the group's moment, and shows that.</summary>
    private bool _cuedToPlay;
    private bool _ready;
    private string? _failed;
    private bool _started;
    private double _rate = 1;
    private double _quietUntil;
    private readonly List<double> _drifts = [];
    /// <summary>Coming in while the others play: the hub time at which the cued place is due.</summary>
    private double? _liveAt;
    private double _liveLead = FirstLiveLeadMs;
    /// <summary>This device asked for another cue: the timeline it knows is over.</summary>
    private bool _asked;

    public SyncState? Room { get; private set; }
    /// <summary>This device plays along.</summary>
    public bool IsActive { get; private set; }
    public int DelayMs { get; private set; }
    /// <summary>This device is in a Private Session.</summary>
    public bool IsPrivateHere { get; private set; }
    /// <summary>One of the devices is in a Private Session: none of them remembers the songs.</summary>
    public bool IsPrivate => IsActive && (IsPrivateHere || Room?.Members.Any(m => m.Private == true) == true);
    /// <summary>The group plays, or is about to.</summary>
    public bool Plays => IsActive && Room is { Phase: not SyncPhases.Paused };
    /// <summary>The song is being made ready for the group's moment.</summary>
    public bool IsCueing => Plays && !_started;
    /// <summary>This device fills the queue up for everybody (Autoplay).</summary>
    public bool IsLead => IsActive && Room?.Lead == deviceId;
    /// <summary>How far off this device was at last (for the log).</summary>
    public double? LastDriftMs { get; private set; }

    private double HubNow => clock.HubNow(localNow());
    /// <summary>An order of this device is on its way: what the hub said last is over.</summary>
    public bool IsAsking => _asked;
    private static string KeyOf(Track track) => track.Provider + ":" + track.Id;

    /// <summary>When the group's position is due in this device's player: earlier by its speaker's delay.</summary>
    private double Due(double hubTime) => hubTime - DelayMs;

    /// <summary>Where the group is now.</summary>
    public double GroupPositionMs => Room is not { } room ? 0
        : room.Phase == SyncPhases.Playing && room.At is { } at ? Math.Max(room.PositionMs, room.PositionMs + HubNow - at) : room.PositionMs;

    // MARK: The group

    /// <summary>This device starts a group with what it plays, or joins one: <paramref name="room"/> is the hub's answer.</summary>
    /// <param name="own">It started it, so its player has the song already.</param>
    public void Begin(SyncState room, int delayMs, IReadOnlyList<Track>? own = null)
    {
        // Told of already, before the answer got here.
        var latest = Room is { } known && known.Id == room.Id && known.Seq > room.Seq ? known : null;
        Reset();
        Room = null;
        IsActive = true;
        DelayMs = delayMs;
        if (own is not null)
        {
            _queue = own;
            _appliedQueue = room.QueueRev;
            // Played until now: it has to be cued.
            (_loaded, _ready, _cuedAt) = (KeyOf(own[room.Index]), true, double.NaN);
        }
        Apply(room);
        if (latest is not null) Apply(latest);
    }

    private void Reset()
    {
        (_queue, _appliedQueue, _rev, _loaded, _cuedAt, _ready, _failed, _started, _liveAt, _liveLead, _asked) = ([], 0, -1, null, 0, false, null, false, null, FirstLiveLeadMs, false);
        Settled();
        _rate = 1;
    }

    private void Settled()
    {
        _drifts.Clear();
        _quietUntil = localNow() + SettleMs;
    }

    /// <summary>The hub's latest (<c>sync.changed</c>).</summary>
    public void Apply(SyncState? room)
    {
        var before = Room;
        // Overtaken by what came after it.
        if (room is not null && before is not null && before.Id == room.Id && room.Seq < before.Seq) return;
        Room = room;
        if (!IsActive) return;
        if (room is null || room.Members.All(m => m.DeviceId != deviceId))
        {
            End(pause: false);
            return;
        }
        if (room.Queue is not null) _queue = room.Queue;
        if (room.Index < 0 || room.Index >= _queue.Count) return;
        var plays = room.Phase != SyncPhases.Paused;
        if (room.Rev != _rev)
        {
            _rev = room.Rev;
            _asked = false;
            (_started, _liveAt, _liveLead) = (false, null, FirstLiveLeadMs);
            StopBending();
            var key = KeyOf(_queue[room.Index]);
            if (_loaded == key && _failed is null)
            {
                if (room.QueueRev != _appliedQueue) player.SetQueue(_queue, room.Index, room.Repeat);
                // Also when the group paused while it got ready: the player doesn't wait for anything any more.
                if (_cuedAt != room.PositionMs || (_cuedToPlay && !plays)) CueAt(room.PositionMs, plays);
                else if (_ready) Report();
            }
            else
            {
                (_loaded, _ready, _failed, _cuedAt, _cuedToPlay) = (key, false, null, room.PositionMs, plays);
                player.Load(_queue, room.Index, room.PositionMs, plays, room.Repeat);
            }
        }
        else
        {
            if (room.QueueRev != _appliedQueue || (before is not null && before.Repeat != room.Repeat)) player.SetQueue(_queue, room.Index, room.Repeat);
            // The hub lost sight of this device for a moment, or its word was lost.
            if ((_ready || _failed is not null) && room.Members.Any(m => m.DeviceId == deviceId && m.Status == SyncMemberStatus.Loading)) Report();
        }
        _appliedQueue = room.QueueRev;
        StartIfDue();
    }

    private void CueAt(double positionMs, bool plays)
    {
        (_ready, _cuedAt, _cuedToPlay) = (false, positionMs, plays);
        player.Cue(positionMs, plays);
    }

    /// <summary>The song is ready where it was asked for.</summary>
    public void Loaded()
    {
        if (!IsActive || Room is null) return;
        (_ready, _failed) = (true, null);
        Report();
        StartIfDue();
    }

    /// <summary>The song can't play here: the others play it, this device waits for the next one.</summary>
    /// <param name="reason">One of <see cref="SyncReasons"/>.</param>
    public void Failed(string reason)
    {
        if (!IsActive) return;
        (_ready, _failed, _started, _liveAt) = (false, reason, false, null);
        _cuedAt = double.NaN;
        Report();
    }

    private void Report() => link.Report(new SyncReportData
    {
        Rev = _rev,
        Status = _failed is not null ? SyncMemberStatus.Cannot : _ready || _started ? SyncMemberStatus.Ready : SyncMemberStatus.Loading,
        Reason = _failed,
        DelayMs = DelayMs,
        Private = IsPrivateHere ? true : null,
    });

    private void StartIfDue()
    {
        if (_started || !_ready || _asked || Room is not { Phase: SyncPhases.Playing, At: { } at } room) return;
        var due = Due(_liveAt ?? at);
        var left = due - HubNow;
        if (left >= -LateMs && !double.IsNaN(_cuedAt))
        {
            _started = true;
            _cuedToPlay = true;
            player.StartAt(_cuedAt, Math.Max(0, left));
            // It moves on from there: the same place again is another cue.
            _cuedAt = double.NaN;
            _quietUntil = Math.Max(localNow(), localNow() + left) + SettleMs;
            _drifts.Clear();
            return;
        }
        // The others are further on already: in where they are in a moment.
        if (_liveAt is not null) _liveLead = Math.Min(_liveLead * 2, MaxLiveLeadMs);
        GoLive(room, at);
    }

    private void GoLive(SyncState room, long at)
    {
        _liveAt = HubNow + _liveLead;
        var position = room.PositionMs + _liveAt.Value - at;
        // So close to the end it waits for the next song.
        if (room.Track?.DurationMs is > 0 and var length && position > length - 500) return;
        CueAt(position, plays: true);
    }

    // MARK: Staying together

    /// <summary>Several times a second: how far off this device is, and what it does about it.</summary>
    public void Tick()
    {
        if (!IsActive || !_started || Room is not { Phase: SyncPhases.Playing, At: { } at } room) return;
        if (player.PositionMs is not { } position)
        {
            // It ran dry: nothing it said before counts.
            Settled();
            return;
        }
        if (localNow() < _quietUntil) return;
        _drifts.Add(room.PositionMs + HubNow - Due(at) - position);
        if (_drifts.Count < Readings) return;
        if (_drifts.Count > Readings) _drifts.RemoveAt(0);
        var drift = _drifts.Order().ElementAt(Readings / 2);
        LastDriftMs = drift;
        var correction = SyncCorrector.Decide(drift, _rate, limits);
        switch (correction.Kind)
        {
            case SyncCorrectionKind.Bend:
                _rate = correction.Rate;
                player.Bend(_rate);
                Settled();
                break;
            case SyncCorrectionKind.EndBend:
                StopBending();
                Settled();
                break;
            case SyncCorrectionKind.Nudge:
                player.Nudge(drift);
                Settled();
                break;
            case SyncCorrectionKind.Jump:
                StopBending();
                _started = false;
                _liveLead = FirstLiveLeadMs;
                GoLive(room, at);
                break;
        }
    }

    private void StopBending()
    {
        if (_rate == 1) return;
        _rate = 1;
        player.Bend(1);
    }

    // MARK: What is done on this device

    /// <summary>The player went to another song (or from the start of this one) by itself or by the listener's hand, and
    /// loads it silently: the others follow. Afterwards as with <see cref="ISyncPlayer.Load"/>.</summary>
    /// <param name="atEnd">Because the last one ended: every device comes to that, the first one counts.</param>
    public void LocalStarted(IReadOnlyList<Track> queue, int index, double positionMs, bool plays, string repeat, bool atEnd)
    {
        if (!IsActive || index < 0 || index >= queue.Count) return;
        StopBending();
        var changed = !SameSongs(queue, _queue);
        positionMs = Math.Round(positionMs);
        (_loaded, _ready, _failed, _started, _liveAt, _cuedAt, _cuedToPlay) = (KeyOf(queue[index]), false, null, false, null, positionMs, plays);
        Ask(new SyncSetData
        {
            BaseRev = atEnd ? _rev : null,
            Queue = changed ? [.. queue] : null,
            Index = index,
            PositionMs = (long)positionMs,
            IsPlaying = plays,
            Repeat = repeat,
        });
        if (changed) _queue = queue;
    }

    private void Ask(SyncSetData data)
    {
        _asked = true;
        link.Set(data);
    }

    /// <summary>The queue is over, and nothing follows: everybody stops, at its start again.</summary>
    /// <param name="stops">The listener wants quiet now (the sleep timer): it holds even when another device went on
    /// first.</param>
    public void LocalEnded(bool stops = false)
    {
        if (!IsActive || _queue.Count == 0) return;
        _started = false;
        _cuedAt = double.NaN;
        Ask(new SyncSetData { BaseRev = stops ? null : _rev, Index = 0, PositionMs = 0, IsPlaying = false });
    }

    /// <summary>Paused on this device: everybody pauses where the group is.</summary>
    public void LocalPaused()
    {
        if (!Plays) return;
        var position = (long)Math.Round(GroupPositionMs);
        _started = false;
        _cuedAt = double.NaN;
        Ask(new SyncSetData { PositionMs = position, IsPlaying = false });
    }

    /// <summary>Play on this device: everybody plays. When they do already (this device was stopped by a call, an unplugged
    /// speaker), it comes back in.</summary>
    public void LocalResumed()
    {
        if (!IsActive || Room is not { } room) return;
        if (room.Phase == SyncPhases.Paused)
        {
            Ask(new SyncSetData { IsPlaying = true });
            return;
        }
        if (_failed is not null || _loaded is null)
        {
            var key = KeyOf(_queue[room.Index]);
            (_loaded, _ready, _failed, _cuedAt, _cuedToPlay) = (key, false, null, room.PositionMs, true);
            player.Load(_queue, room.Index, room.PositionMs, true, room.Repeat);
            return;
        }
        (_started, _liveAt) = (false, null);
        if (_ready && room.Phase == SyncPhases.Playing) StartIfDue();
    }

    public void LocalSeeked(double positionMs)
    {
        if (!IsActive) return;
        _started = false;
        _cuedAt = double.NaN;
        Ask(new SyncSetData { PositionMs = (long)Math.Round(Math.Max(0, positionMs)) });
    }

    /// <summary>Songs were added, moved or taken out around the one that plays.</summary>
    public void LocalQueue(IReadOnlyList<Track> queue, int index, string repeat)
    {
        if (!IsActive || Room is not { } room || index < 0 || index >= queue.Count) return;
        if (SameSongs(queue, _queue) && repeat == room.Repeat) return;
        link.SetQueue(new SyncQueueData { BaseRev = room.QueueRev, Queue = [.. queue], Index = index, Repeat = repeat });
        _queue = queue;
    }

    /// <summary>The group was further on than this device's last order (<c>syncStale</c>): the whole state, asked for again
    /// (<c>sync.join</c>), comes over what this device did.</summary>
    public void Refused(SyncState room)
    {
        _asked = false;
        _appliedQueue = -1;
        Apply(room);
    }

    /// <summary>The delay of this device's speaker changed: the others hear nothing of it.</summary>
    public void SetDelay(int delayMs)
    {
        if (DelayMs == delayMs) return;
        DelayMs = delayMs;
        if (!IsActive) return;
        Report();
        // Not bit by bit while the slider moves: the next tick after it rests sees how far off it is.
        Settled();
    }

    /// <summary>A Private Session began or ended on this device: the others follow it.</summary>
    public void SetPrivate(bool isPrivate)
    {
        if (IsPrivateHere == isPrivate) return;
        IsPrivateHere = isPrivate;
        if (IsActive) Report();
    }

    public void Leave()
    {
        if (!IsActive) return;
        link.Leave();
        End(pause: Room is { Members.Count: > 1 });
    }

    /// <summary>The group is over without this device's doing (the hub started anew).</summary>
    public void Lost() => End(pause: false);

    private void End(bool pause)
    {
        if (!IsActive) return;
        StopBending();
        IsActive = false;
        Reset();
        player.Left(pause);
    }

    private static bool SameSongs(IReadOnlyList<Track> a, IReadOnlyList<Track> b) =>
        ReferenceEquals(a, b) || (a.Count == b.Count && a.Zip(b).All(p => p.First.Id == p.Second.Id && p.First.Provider == p.Second.Provider));
}
