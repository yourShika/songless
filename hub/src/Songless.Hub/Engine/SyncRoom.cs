using Songless.Hub.Protocol;

namespace Songless.Hub.Engine;

/// <summary>
/// Devices that play the same song at the same time (PROTOCOL.md section 7c). The hub keeps the queue, the song and the
/// moment; each device loads the song itself. Every change is a new cue: the devices get ready, then the hub names the
/// moment the song is heard, a little ahead and the same for all. Guarded by the engine's lock; nothing here waits.
/// </summary>
internal sealed class SyncRoom(Func<long> now, Func<IEnumerable<string>> online, Action<string, SyncState?> send)
{
    /// <summary>From the last "ready" to the sound: the message's way to every device, and its player's start.</summary>
    internal const int LeadMs = 400;
    /// <summary>The others wait this long for a slow device once one is ready. It then comes in as soon as it can.</summary>
    internal const int WaitForOthersMs = 6_000;
    /// <summary>Nobody said a word about the song for this long: it is taken as one that can't play.</summary>
    internal const int GiveUpMs = 40_000;
    /// <summary>A device that dropped off is kept in this long.</summary>
    internal const int KeepAwayMs = 5 * 60_000;
    /// <summary>The song is over, but no device said so.</summary>
    internal const int OverdueMs = 8_000;
    internal const int MaxDelayMs = 2_000;
    internal const int MaxMembers = 16;
    /// <summary>So many songs in a row nobody could play: the group stops instead of running through its queue.</summary>
    private const int MaxSkips = 8;

    private sealed class Member(string id)
    {
        public string Id { get; } = id;
        public string Status { get; set; } = SyncMemberStatus.Loading;
        public string? Reason { get; set; }
        public int DelayMs { get; set; }
        public bool IsPrivate { get; set; }
        public long? AwaySince { get; set; }
        /// <summary>The queue it has.</summary>
        public long KnownQueue { get; set; }
    }

    private readonly List<Member> _members = [];
    private string _id = "";
    private List<Track> _queue = [];
    private long _seq;
    private long _rev;
    private long _queueRev;
    private string _phase = SyncPhases.Paused;
    private int _index;
    private long _positionMs;
    private long? _at;
    private string _repeat = "off";
    private string _lead = "";
    private long _cuedAt;
    private long? _firstReady;
    private int _skips;

    public bool IsOpen => _members.Count > 0;
    public bool Has(string device) => Find(device) is not null;

    private Member? Find(string device) => _members.Find(m => m.Id == device);

    private Member Required(string device) => Find(device) ?? throw new HubRequestException(ErrorCodes.NoSync, "this device doesn't play along");

    public SyncState? StateFor(string device, bool withQueue = false)
    {
        if (!IsOpen) return null;
        var member = Find(device);
        var queue = member is not null && (withQueue || member.KnownQueue != _queueRev) ? _queue : null;
        if (member is not null) member.KnownQueue = _queueRev;
        return new SyncState
        {
            Id = _id,
            Seq = ++_seq,
            Rev = _rev,
            Phase = _phase,
            Index = _index,
            PositionMs = _positionMs,
            At = _at,
            Repeat = _repeat,
            QueueRev = _queueRev,
            Queue = queue,
            Track = _queue.ElementAtOrDefault(_index),
            Lead = _lead,
            Members = [.. _members.Select(m => new SyncMember { DeviceId = m.Id, Status = m.Status, Reason = m.Reason, DelayMs = m.DelayMs, Private = m.IsPrivate ? true : null })],
        };
    }

    // MARK: What devices ask for

    public SyncState Start(string device, SyncStartData data)
    {
        if (IsOpen) throw new HubRequestException(ErrorCodes.SyncBusy, "others already play together; join them");
        var queue = Validation.Tracks(data.Queue);
        if (data.Index < 0 || data.Index >= queue.Count) throw Validation.Bad("index is outside the queue");
        _id = Guid.NewGuid().ToString("N")[..12];
        // Revisions go on from the last group's, so nothing late from it fits this one.
        _queue = queue;
        _queueRev++;
        _repeat = Repeat(data.Repeat) ?? "off";
        _skips = 0;
        _lead = device;
        _members.Add(new Member(device) { DelayMs = Delay(data.DelayMs), IsPrivate = data.Private == true, KnownQueue = _queueRev });
        Cue(data.Index, data.PositionMs, data.IsPlaying);
        Tell(except: device);
        return StateFor(device)!;
    }

    public SyncState Join(string device, SyncStartData data)
    {
        if (!IsOpen) throw new HubRequestException(ErrorCodes.NoSync, "nobody plays together right now");
        SomebodyIsBack();
        if (Find(device) is { } there) (there.DelayMs, there.IsPrivate) = (Delay(data.DelayMs), data.Private == true);
        else
        {
            if (_members.Count >= MaxMembers) throw Validation.Bad($"at most {MaxMembers} devices play together");
            _members.Add(new Member(device) { DelayMs = Delay(data.DelayMs), IsPrivate = data.Private == true });
        }
        Tell(except: device);
        return StateFor(device, withQueue: true)!;
    }

    public void Leave(string device)
    {
        if (Find(device) is not { } member) return;
        _members.Remove(member);
        Settle();
        Tell();
    }

    public void Set(string device, SyncSetData data)
    {
        var member = Required(device);
        if (data.BaseRev is { } expected && expected != _rev) throw new HubRequestException(ErrorCodes.SyncStale, "the group is further on");
        var queue = data.Queue is null ? _queue : Validation.Tracks(data.Queue);
        var index = data.Index ?? _index;
        if (index < 0 || index >= queue.Count) throw Validation.Bad("index is outside the queue");
        var position = data.PositionMs ?? (index == _index && data.Queue is null ? Math.Max(0, Live(now())) : 0);
        if (position < 0) throw Validation.Bad("positionMs must not be negative");
        var repeat = Repeat(data.Repeat) ?? _repeat;
        if (data.Queue is not null)
        {
            _queue = queue;
            _queueRev++;
            member.KnownQueue = _queueRev;
        }
        _repeat = repeat;
        _skips = 0;
        Cue(index, position, data.IsPlaying ?? _phase != SyncPhases.Paused);
        Tell();
    }

    public void SetQueue(string device, SyncQueueData data)
    {
        var member = Required(device);
        if (data.BaseRev != _queueRev) throw new HubRequestException(ErrorCodes.SyncStale, "the queue is another one by now");
        var queue = Validation.Tracks(data.Queue);
        if (data.Index < 0 || data.Index >= queue.Count) throw Validation.Bad("index is outside the queue");
        // The song that plays stays: only what is around it changes.
        if (queue[data.Index].Id != _queue[_index].Id || queue[data.Index].Provider != _queue[_index].Provider)
            throw new HubRequestException(ErrorCodes.SyncStale, "another song plays by now");
        _repeat = Repeat(data.Repeat) ?? _repeat;
        _queue = queue;
        _queueRev++;
        _index = data.Index;
        member.KnownQueue = _queueRev;
        Tell();
    }

    public void Report(string device, SyncReportData data)
    {
        var member = Required(device);
        var delay = Delay(data.DelayMs);
        var changed = delay != member.DelayMs || (data.Private == true) != member.IsPrivate;
        (member.DelayMs, member.IsPrivate) = (delay, data.Private == true);
        if (data.Rev == _rev && member.Status != SyncMemberStatus.Away)
        {
            var status = data.Status switch
            {
                SyncMemberStatus.Ready => SyncMemberStatus.Ready,
                SyncMemberStatus.Cannot => SyncMemberStatus.Cannot,
                SyncMemberStatus.Loading => SyncMemberStatus.Loading,
                _ => throw Validation.Bad("status must be loading, ready or cannot"),
            };
            var reason = status == SyncMemberStatus.Cannot ? Validation.Optional(data.Reason, Validation.MaxShortLength, "reason") ?? SyncReasons.Failed : null;
            changed |= status != member.Status || reason != member.Reason;
            (member.Status, member.Reason) = (status, reason);
            if (status == SyncMemberStatus.Ready) _firstReady ??= now();
            changed |= Settle();
        }
        if (changed) Tell();
    }

    // MARK: Devices come and go

    public void WentAway(string device)
    {
        if (Find(device) is not { AwaySince: null } member) return;
        (member.Status, member.Reason, member.AwaySince) = (SyncMemberStatus.Away, null, now());
        Settle();
        Tell();
    }

    /// <summary>A device is connected (again): it is told who plays together.</summary>
    public void CameBack(string device)
    {
        if (!IsOpen) return;
        if (Find(device) is { } member)
        {
            SomebodyIsBack();
            (member.Status, member.AwaySince) = (SyncMemberStatus.Loading, null);
            PickLead();
            Tell(except: device);
        }
        send(device, StateFor(device, withQueue: true));
    }

    /// <summary>The first one after a while without anybody: the wait for a song that is being cued starts now.</summary>
    private void SomebodyIsBack()
    {
        if (_members.All(m => m.Status == SyncMemberStatus.Away)) (_cuedAt, _firstReady) = (now(), null);
    }

    public void Sweep()
    {
        if (!IsOpen) return;
        var time = now();
        var changed = _members.RemoveAll(m => m.AwaySince is { } since && time - since >= KeepAwayMs) > 0;
        if (_phase == SyncPhases.Cueing && _firstReady is null && time - _cuedAt >= GiveUpMs)
            foreach (var member in _members.Where(m => m.Status == SyncMemberStatus.Loading))
                (member.Status, member.Reason, changed) = (SyncMemberStatus.Cannot, SyncReasons.Failed, true);
        changed |= Settle();
        if (_phase == SyncPhases.Playing && _queue.ElementAtOrDefault(_index)?.DurationMs is > 0 and var length && Live(time) > length + OverdueMs && NextIndex() is { } next)
        {
            Cue(next, 0, plays: true);
            changed = true;
        }
        if (changed) Tell();
    }

    // MARK: The timeline

    private long Live(long time) => _phase == SyncPhases.Playing && _at is { } at ? _positionMs + time - at : _positionMs;

    private int? NextIndex() => _repeat == "one" ? _index : _index + 1 < _queue.Count ? _index + 1 : _repeat == "all" ? 0 : null;

    private void Cue(int index, long position, bool plays)
    {
        _rev++;
        (_index, _positionMs, _at) = (index, position, null);
        _phase = plays ? SyncPhases.Cueing : SyncPhases.Paused;
        _cuedAt = now();
        _firstReady = null;
        foreach (var member in _members.Where(m => m.Status != SyncMemberStatus.Away)) (member.Status, member.Reason) = (SyncMemberStatus.Loading, null);
    }

    /// <summary>Brings the group on when it can: the moment once everybody is ready, the next song when nobody can play
    /// this one. True when something changed.</summary>
    private bool Settle()
    {
        if (!IsOpen) return false;
        var changed = PickLead();
        if (_phase == SyncPhases.Paused) return changed;
        var here = _members.Where(m => m.Status != SyncMemberStatus.Away).ToList();
        // All of them lost the hub (it can be the hub's own network): they play on by the timeline they know, so it runs on
        // here too, until they are back or were away for too long (KeepAwayMs).
        if (here.Count == 0) return changed;
        if (here.All(m => m.Status == SyncMemberStatus.Cannot))
        {
            if (_skips < MaxSkips && _repeat != "one" && NextIndex() is { } next && next != _index)
            {
                _skips++;
                Cue(next, 0, plays: true);
            }
            else
            {
                // Their reasons stay to be read.
                (_phase, _at) = (SyncPhases.Paused, null);
            }
            return true;
        }
        if (_phase != SyncPhases.Cueing || !here.Any(m => m.Status == SyncMemberStatus.Ready)) return changed;
        if (here.Any(m => m.Status == SyncMemberStatus.Loading) && now() - _firstReady < WaitForOthersMs) return changed;
        // A device whose speaker is late has to start that much earlier.
        _at = now() + LeadMs + Math.Max(0, here.Max(m => m.DelayMs));
        _phase = SyncPhases.Playing;
        _skips = 0;
        return true;
    }

    private bool PickLead()
    {
        if (Find(_lead) is { AwaySince: null }) return false;
        var next = _members.Find(m => m.AwaySince is null) ?? _members.FirstOrDefault();
        if (next is null || next.Id == _lead) return false;
        _lead = next.Id;
        return true;
    }

    /// <summary>Every connected device hears of it: those that don't play along show who does.</summary>
    private void Tell(string? except = null)
    {
        foreach (var device in online().ToList())
            if (device != except) send(device, StateFor(device));
    }

    private static int Delay(int delay) => Math.Clamp(delay, -MaxDelayMs, MaxDelayMs);

    private static string? Repeat(string? repeat) =>
        repeat is null or "off" or "all" or "one" ? repeat : throw Validation.Bad("repeat must be off, all or one");
}
