namespace OpenMusic.Core.Support;

/// <summary>When the playing position is worth a log line: when playback starts, when it jumps (a seek, another song), and
/// once a minute in between.</summary>
public sealed class PositionLog
{
    /// <summary>More than a late tick or a short stall.</summary>
    private const double Jump = 3;
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private DateTime? _logged;
    private DateTime _seenAt;
    private double _seen;

    /// <summary>Playback stopped: the next position is a start again.</summary>
    public void Reset() => _logged = null;

    /// <param name="position">Where the song is now, in seconds; asked on every tick.</param>
    /// <param name="now">The time of the tick.</param>
    public bool IsDue(double position, DateTime now)
    {
        var expected = _seen + (now - _seenAt).TotalSeconds;
        var due = _logged is not { } logged || Math.Abs(position - expected) > Jump || now - logged >= Every;
        (_seen, _seenAt) = (position, now);
        if (due) _logged = now;
        return due;
    }
}
