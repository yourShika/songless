using System.Diagnostics;
using Songless.Hub.Protocol;

namespace Songless.Hub.Client;

/// <summary>Playing in sync (PROTOCOL.md section 7c): the group as the hub tells of it, the orders, and the pings the
/// clocks are compared with.</summary>
public sealed partial class HubClient
{
    private SyncState? _sync;

    /// <summary>The hub keeps devices in sync (<see cref="HubFeatures.Sync"/>). False before the first welcome.</summary>
    public bool HasSync { get; private set; }

    /// <summary>Who plays together now; null: nobody.</summary>
    public SyncState? Sync
    {
        get
        {
            lock (_gate) return _sync;
        }
    }

    public event Action<SyncState?>? SyncChanged;

    private void OnSyncChanged(SyncState? state)
    {
        lock (_gate) _sync = state;
        SyncChanged?.Invoke(state);
    }

    public async Task<SyncState> SyncStartAsync(SyncStartData data, CancellationToken ct = default) => await SyncAnswerAsync(MessageTypes.SyncStart, data, ct).ConfigureAwait(false);

    /// <summary>Plays along, or asks for the whole state again when this device does already.</summary>
    public async Task<SyncState> SyncJoinAsync(int delayMs, bool isPrivate = false, CancellationToken ct = default) =>
        await SyncAnswerAsync(MessageTypes.SyncJoin, new SyncStartData { DelayMs = delayMs, Private = isPrivate ? true : null }, ct).ConfigureAwait(false);

    private async Task<SyncState> SyncAnswerAsync(string type, SyncStartData data, CancellationToken ct)
    {
        var reply = await RequestAsync(type, data, _options.RequestTimeout, ct).ConfigureAwait(false);
        return reply.DataAs<SyncChangedData>()?.Sync ?? throw new HubException(ErrorCodes.Internal, $"empty answer to {type}");
    }

    public Task SyncLeaveAsync(CancellationToken ct = default) => RequestAsync<object?>(MessageTypes.SyncLeave, null, _options.RequestTimeout, ct);
    public Task SyncSetAsync(SyncSetData data, CancellationToken ct = default) => RequestAsync(MessageTypes.SyncSet, data, _options.RequestTimeout, ct);
    public Task SyncQueueAsync(SyncQueueData data, CancellationToken ct = default) => RequestAsync(MessageTypes.SyncQueue, data, _options.RequestTimeout, ct);
    public Task SyncReportAsync(SyncReportData data, CancellationToken ct = default) => RequestAsync(MessageTypes.SyncReport, data, _options.RequestTimeout, ct);

    /// <summary>This device's time in ms on a clock that never jumps.</summary>
    public static double MonotonicMs => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// <summary>One ping for <see cref="Client.Sync.SyncClock"/>: sent and answered (<see cref="MonotonicMs"/>), and the
    /// hub's time in between.</summary>
    public async Task<(double Sent, double ServerTime, double Received)> MeasureClockAsync(CancellationToken ct = default)
    {
        var sent = MonotonicMs;
        var reply = await RequestAsync<object?>(MessageTypes.Ping, null, _options.RequestTimeout, ct).ConfigureAwait(false);
        var received = MonotonicMs;
        return (sent, (reply.DataAs<PongData>() ?? throw new HubException(ErrorCodes.Internal, "empty pong")).ServerTime, received);
    }
}
