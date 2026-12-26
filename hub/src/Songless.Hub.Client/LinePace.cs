namespace Songless.Hub.Client;

/// <summary>
/// How much of the shared library goes into one message, so that it also gets through a thin line (PROTOCOL.md 7a, "Slow
/// lines"): a little at first, four times as much while that comes quickly, less when it takes long or doesn't come at all.
/// Swift: <c>LinePace</c> in SonglessHubKit; both run <c>Tests/SonglessLogicTests/Fixtures/hub-line-pace.json</c>.
/// </summary>
public sealed class LinePace
{
    /// <summary>A page of the hub's when nobody asks for less, and what the apps put at most.</summary>
    public const int FullPage = 768 * 1024, FullPut = 700 * 1024;
    /// <summary>Below this the messages around it weigh more. One record alone may always be bigger.</summary>
    public const int Least = 16 * 1024;
    /// <summary>A quick message came within this, a slow one took longer than that, and a slow line gets what it carries in
    /// <see cref="AimMs"/>.</summary>
    public const long QuickMs = 4_000, SlowMs = 12_000, AimMs = 8_000;
    /// <summary>A connection that broke sooner says nothing about the size.</summary>
    public const long FaultMs = 10_000;
    public const int MostPatience = 4;
    /// <summary>What a line carries at least while it isn't known to be thinner: 64 kbit/s.</summary>
    public const int BytesPerSecond = 8 * 1024;
    private const int FullLimit = 500;

    private long? _recordBytes;

    /// <summary>Bytes to ask for in the next page.</summary>
    public int Page { get; private set; } = FullPage / 4;
    /// <summary>Bytes to send in the next put.</summary>
    public int Put { get; private set; } = FullPut / 4;
    /// <summary>How many times as long the line may be quiet while a page or a put is on its way (<see cref="QuietMs"/>).</summary>
    public int Patience { get; private set; } = 1;
    /// <summary>The last page or put took long, or didn't get through.</summary>
    public bool IsSlow { get; private set; }

    /// <summary>How long the line may be quiet while so many bytes may be under way unseen: a system that takes a whole message
    /// at once doesn't tell how far it is, and the iPhone's not what is coming in either.</summary>
    public long QuietMs(long usualMs, long bytes) => (usualMs + bytes * 1000 / BytesPerSecond) * Patience;

    /// <summary>What to put into <c>library.sync</c>: bytes for a hub that knows them, else as many records as probably fit.</summary>
    public (int? MaxBytes, int? Limit) Ask(bool byBytes)
    {
        if (Page == FullPage) return (null, null);
        if (byBytes) return (Page, null);
        // Nothing known about the records yet: all of them, unless that failed already.
        if (_recordBytes is null && Page >= FullPage / 4) return (null, null);
        var limit = Math.Max(1, Page / (_recordBytes ?? Least));
        return (null, limit < FullLimit ? (int)limit : null);
    }

    public void PageCame(int bytes, int records, long ms)
    {
        if (records > 0) _recordBytes = Math.Max(1, bytes / records);
        Page = Next(Page, FullPage, bytes, ms);
    }

    public void PutCame(int bytes, long ms) => Put = Next(Put, FullPut, bytes, ms);

    public void PageFailed(long ms)
    {
        if (!Failed(ms)) return;
        Page = Math.Max(Least, Page / 4);
        _recordBytes = null;
    }

    public void PutFailed(long ms)
    {
        if (Failed(ms)) Put = Math.Max(Least, Put / 4);
    }

    private int Next(int now, int full, int bytes, long ms)
    {
        IsSlow = ms > QuickMs;
        if (ms > SlowMs) return (int)Math.Clamp(bytes * AimMs / ms, Least, now);
        // A few bytes are quick on any line.
        if (IsSlow || bytes < now / 2) return now;
        var next = Math.Min(full, now * 4);
        if (next == full) Patience = 1;
        return next;
    }

    private bool Failed(long ms)
    {
        if (ms < FaultMs) return false;
        IsSlow = true;
        Patience = Math.Min(MostPatience, Patience * 2);
        return true;
    }
}
