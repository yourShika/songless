namespace Songless.Hub.Protocol;

// Playing in sync ("Gemeinsam hören", PROTOCOL.md section 7c): several paired devices play the same song at the same
// time. The hub keeps what plays and when; every device loads the songs itself.

/// <summary>Values of <see cref="SyncState.Phase"/>.</summary>
public static class SyncPhases
{
    /// <summary>It is to play: the devices get the song ready and say so. Then the hub names the moment.</summary>
    public const string Cueing = "cueing";
    /// <summary><see cref="SyncState.PositionMs"/> is heard at hub time <see cref="SyncState.At"/>, which may still be
    /// ahead, and the song goes on from there at its normal speed.</summary>
    public const string Playing = "playing";
    public const string Paused = "paused";
}

/// <summary>Values of <see cref="SyncMember.Status"/>.</summary>
public static class SyncMemberStatus
{
    /// <summary>It gets the song ready.</summary>
    public const string Loading = "loading";
    /// <summary>The song is there: it plays with the others, or will.</summary>
    public const string Ready = "ready";
    /// <summary>It can't play this song and waits for the next one (<see cref="SyncMember.Reason"/>).</summary>
    public const string Cannot = "cannot";
    /// <summary>Not connected. It is back in when it returns within a few minutes.</summary>
    public const string Away = "away";
}

/// <summary>Values of <see cref="SyncMember.Reason"/>. Unknown ones may appear.</summary>
public static class SyncReasons
{
    /// <summary>The device doesn't have the song's service, or isn't signed in there.</summary>
    public const string Service = "service";
    /// <summary>The service's own app plays there (Spotify): it can't be timed.</summary>
    public const string NotTimed = "notTimed";
    /// <summary>It only has another recording of the song, of another length.</summary>
    public const string OtherVersion = "otherVersion";
    public const string Failed = "failed";
}

public sealed record SyncMember
{
    public string DeviceId { get; init; } = "";
    /// <summary>See <see cref="SyncMemberStatus"/>.</summary>
    public string Status { get; init; } = SyncMemberStatus.Loading;
    public string? Reason { get; init; }
    /// <summary>How much later than others its sound is heard, as set there (a Bluetooth speaker): it plays that much ahead.</summary>
    public int DelayMs { get; init; }
    /// <summary>It is in a Private Session: no device of the group remembers the songs meanwhile.</summary>
    public bool? Private { get; init; }
}

/// <summary>What plays together, and when.</summary>
public sealed record SyncState
{
    public string Id { get; init; } = "";
    /// <summary>One more with every state the hub sends: what is older than the last one read is dropped.</summary>
    public long Seq { get; init; }
    /// <summary>One more with every cue: another song or place, play, pause. Orders that belong to an older one don't count.</summary>
    public long Rev { get; init; }
    public string Phase { get; init; } = SyncPhases.Paused;
    /// <summary>The song's place in the queue.</summary>
    public int Index { get; init; }
    public long PositionMs { get; init; }
    /// <summary>Hub time at which <see cref="PositionMs"/> is heard, while playing.</summary>
    public long? At { get; init; }
    /// <summary><c>off</c>, <c>all</c> or <c>one</c>.</summary>
    public string Repeat { get; init; } = "off";
    public long QueueRev { get; init; }
    /// <summary>Only for members, and only when they don't have this <see cref="QueueRev"/> yet.</summary>
    public List<Track>? Queue { get; init; }
    /// <summary>The song at <see cref="Index"/>.</summary>
    public Track? Track { get; init; }
    /// <summary>The member that fills the queue up (Autoplay): the one who started, then who joined next.</summary>
    public string Lead { get; init; } = "";
    public List<SyncMember> Members { get; init; } = [];

    /// <summary>Where the song is at <paramref name="hubNow"/>: before <see cref="At"/> that's earlier than its start.</summary>
    public long PositionAt(long hubNow) => Phase == SyncPhases.Playing && At is { } at ? PositionMs + hubNow - at : PositionMs;
}

// ---------------------------------------------------------------------------------------------------------------
// Messages

/// <summary><c>sync.start</c>: this device begins with its queue. <c>sync.join</c> has only <see cref="DelayMs"/> and
/// <see cref="Private"/>. The reply to both is a <see cref="SyncChangedData"/>.</summary>
public sealed record SyncStartData
{
    public List<Track> Queue { get; init; } = [];
    public int Index { get; init; }
    public long PositionMs { get; init; }
    public bool IsPlaying { get; init; }
    public string? Repeat { get; init; }
    public int DelayMs { get; init; }
    /// <summary>See <see cref="SyncMember.Private"/>.</summary>
    public bool? Private { get; init; }
}

/// <summary><c>sync.set</c>: another song or place, play or pause, for everyone. What isn't there stays.</summary>
public sealed record SyncSetData
{
    /// <summary>Only when the group is still at this <see cref="SyncState.Rev"/>: the end of a song, which every device
    /// reaches. The first one counts; the others get <c>syncStale</c>.</summary>
    public long? BaseRev { get; init; }
    public List<Track>? Queue { get; init; }
    public int? Index { get; init; }
    public long? PositionMs { get; init; }
    public bool? IsPlaying { get; init; }
    public string? Repeat { get; init; }
}

/// <summary><c>sync.queue</c>: the queue around the song changed; it plays on.</summary>
public sealed record SyncQueueData
{
    /// <summary>The queue this one was made from; another one now: <c>syncStale</c>.</summary>
    public long BaseRev { get; init; }
    public List<Track> Queue { get; init; } = [];
    public int Index { get; init; }
    public string? Repeat { get; init; }
}

/// <summary><c>sync.report</c>: how this device gets on with <see cref="Rev"/>.</summary>
public sealed record SyncReportData
{
    public long Rev { get; init; }
    /// <summary><c>loading</c>, <c>ready</c> or <c>cannot</c>.</summary>
    public string Status { get; init; } = SyncMemberStatus.Loading;
    public string? Reason { get; init; }
    public int DelayMs { get; init; }
    /// <summary>See <see cref="SyncMember.Private"/>.</summary>
    public bool? Private { get; init; }
}

/// <summary><c>sync.changed</c>, to every device. Null: nobody plays together (any more).</summary>
public sealed record SyncChangedData
{
    public SyncState? Sync { get; init; }
}
