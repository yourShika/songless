using Songless.Hub.Protocol;

namespace Songless.Hub.Engine;

/// <summary>Which way a connection came in. It follows from the port alone, never from what the other side says.</summary>
internal enum HubDoor
{
    /// <summary>The hub's own port: the home network, Tailscale, this machine.</summary>
    Home,
    /// <summary>The port behind the proxy or tunnel (<see cref="Hosting.InternetServer"/>).</summary>
    Internet,
}

/// <summary>The transport under a session: a WebSocket in the host, a fake in tests.</summary>
internal interface IHubPeer
{
    /// <summary>Queues a text message. False when the peer's send queue is full or closed.</summary>
    bool TrySend(string json);

    /// <summary>Sends what is queued, then closes with <paramref name="code"/>. Safe to call more than once.</summary>
    void Close(int code, string reason);

    /// <summary>Drops the connection at once, without a close frame and without waiting for an answer.</summary>
    void Abort();
}

/// <summary>One connection. Guarded by the engine's lock.</summary>
internal sealed class HubSession(IHubPeer peer, string source, long openedAt, HubDoor door = HubDoor.Home, bool libraryOnly = false)
{
    private const double BucketSize = 200;
    private const double RefillPerMs = 50 / 1000.0;   // 50 messages per second sustained

    private double _tokens = BucketSize;
    private long _refilledAt = openedAt;

    public IHubPeer Peer { get; } = peer;
    /// <summary>Remote address (for logs and rate limits).</summary>
    public string Source { get; } = source;
    public long OpenedAt { get; } = openedAt;
    public HubDoor Door { get; } = door;
    /// <summary>It only syncs the shared records (<see cref="HubAccess.Library"/>): from the internet, unless the owner allows more.</summary>
    public bool LibraryOnly { get; } = libraryOnly;
    public long LastMessageAt { get; set; } = openedAt;
    /// <summary>How large the pieces are in which changed records go to the device: as its last <c>library.sync</c> asked.</summary>
    public int PieceBytes { get; set; } = Storage.LibraryStore.PageBytes;
    /// <summary>Set once hello succeeded.</summary>
    public string? DeviceId { get; set; }
    /// <summary>The commands beyond the first seven its app runs (hello). They belong to the connection: another app
    /// version says them anew.</summary>
    public List<string>? Commands { get; set; }
    /// <summary>The hub asked the peer to close; nothing more is sent.</summary>
    public bool Closing { get; set; }
    /// <summary>Dropped to make room for another (<see cref="HubEngine.MaxWaitingFromInternet"/>).</summary>
    public bool Aborted { get; set; }

    public bool TryConsume(long now)
    {
        _tokens = Math.Min(BucketSize, _tokens + (now - _refilledAt) * RefillPerMs);
        _refilledAt = now;
        if (_tokens < 1) return false;
        _tokens -= 1;
        return true;
    }
}

internal readonly record struct CommandOutcome(bool Ok, string? ErrorCode = null, string? Reason = null, string? Message = null)
{
    public static readonly CommandOutcome Success = new(true);
}

internal sealed class PendingCommand(string commandId, string from, string target, long expiresAt)
{
    public string CommandId { get; } = commandId;
    public string From { get; } = from;
    public string Target { get; } = target;
    public long ExpiresAt { get; } = expiresAt;
    public TaskCompletionSource<CommandOutcome> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>A transfer the hub keeps an eye on (HubEngine): from the playTrack it sent the target until the target answered,
/// and after a failure for the connection or the time (<see cref="Failed"/>) for <see cref="SettlesWithinMs"/>, in case the
/// target plays after all.</summary>
internal sealed class OpenTransfer(string transferId, string initiator, string from, string to, string track)
{
    public const long SettlesWithinMs = 60_000;
    public string TransferId { get; } = transferId;
    public string Initiator { get; } = initiator;
    public string From { get; } = from;
    public string To { get; } = to;
    /// <summary><c>provider:id</c> of the song sent.</summary>
    public string Track { get; } = track;
    public bool Failed { get; set; }
    public long ExpiresAt { get; set; } = long.MaxValue;
}
