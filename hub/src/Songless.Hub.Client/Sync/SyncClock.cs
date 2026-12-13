namespace Songless.Hub.Client.Sync;

/// <summary>
/// How far the hub's clock is from this device's, measured with pings. An answer that took long says little (one way may
/// have been slow), so the median of the faster half of the last ones counts. Local times come from a clock that never
/// jumps. The same as SyncClock.swift (shared cases: sync.json).
/// </summary>
public sealed class SyncClock
{
    private const int Window = 16;
    /// <summary>So far off and the same way three times in a row: the hub's clock was set anew.</summary>
    private const double SteppedMs = 150;

    private readonly List<(double Rtt, double Offset)> _samples = [];

    public bool HasEstimate => _samples.Count > 0;
    /// <summary>Hub time minus local time, ms.</summary>
    public double OffsetMs { get; private set; }

    /// <summary>One ping: sent and answered in local ms, and the hub's time (ms) in between.</summary>
    public void Add(double sent, double serverTime, double received)
    {
        var rtt = received - sent;
        if (rtt < 0) return;
        _samples.Add((rtt, serverTime + rtt / 2 - received));
        if (_samples.Count >= 3 && HasStepped()) _samples.RemoveRange(0, _samples.Count - 3);
        if (_samples.Count > Window) _samples.RemoveAt(0);
        var fast = _samples.OrderBy(s => s.Rtt).Take((_samples.Count + 1) / 2).Select(s => s.Offset).Order().ToList();
        OffsetMs = fast.Count % 2 == 1 ? fast[fast.Count / 2] : (fast[fast.Count / 2 - 1] + fast[fast.Count / 2]) / 2;
    }

    private bool HasStepped()
    {
        var last = _samples.TakeLast(3).ToList();
        // Their own uncertainty is half of the way there and back.
        return last.All(s => s.Offset - OffsetMs > SteppedMs + s.Rtt / 2) || last.All(s => OffsetMs - s.Offset > SteppedMs + s.Rtt / 2);
    }

    public double HubNow(double localNow) => localNow + OffsetMs;
}
