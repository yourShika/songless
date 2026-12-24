namespace OpenMusic.Core;

/// <summary>
/// How fast a player really goes through its song: its position against the clock, over the last seconds. A player
/// can be told a rate and keep the one before (Windows' MediaPlayer, seen once after a tempo change); a transition timed
/// by the rate it was told drifts off the beat by as much. Fed a few times a second while the song plays; a jump (a
/// seek, a hold-up) or a new rate starts it over.
/// </summary>
public sealed class PaceMeter
{
    /// <summary>The span looked at (s of the clock), and the least that gives a rate.</summary>
    public const double Window = 6, Least = 2.5;

    private readonly List<(double Clock, double Position)> _samples = [];
    private double _told = double.NaN;
    private bool _wasOff;
    /// <summary>The one sample there is may be from before the song moved on.</summary>
    private bool _starts;

    /// <summary>Where the player is (<paramref name="position"/>, s of the song) at <paramref name="clock"/> (s), told
    /// to play at <paramref name="told"/>.</summary>
    public void Add(double clock, double position, double told)
    {
        if (told != _told && !double.IsNaN(_told)) _wasOff = false;
        if (_samples.Count > 0)
        {
            var (c, p) = _samples[^1];
            var jump = position - p - (clock - c) * told;
            // (After a seek the player says "playing" and stands for some 40 ms more. That one look in 2.5 s read as 0.7 %
            // slow, and the transition the listener had just gone to ran off the beat by as much: the first look is dropped.)
            var moved = told != _told || Math.Abs(jump) > 0.06 || clock - c > 1.5 || clock <= c;
            if (moved || _starts) _samples.Clear();
            _starts = moved;
        }
        else _starts = true;
        _told = told;
        _samples.Add((clock, position));
        while (_samples.Count > 2 && clock - _samples[0].Clock > Window) _samples.RemoveAt(0);
    }

    /// <summary>Paused, moved or another song: what was measured no longer counts.</summary>
    public void Clear()
    {
        _samples.Clear();
        _told = double.NaN;
        _wasOff = false;
    }

    /// <summary>The rate it really plays at (song seconds per second); null until it has played long enough.</summary>
    public double? Rate
    {
        get
        {
            if (_samples.Count < 4 || _samples[^1].Clock - _samples[0].Clock < Least) return null;
            // The slope of the best straight line: a late tick or two don't move it much.
            double n = _samples.Count, sc = 0, sp = 0;
            foreach (var (c, p) in _samples) (sc, sp) = (sc + c, sp + p);
            double mc = sc / n, mp = sp / n, cov = 0, var = 0;
            foreach (var (c, p) in _samples)
            {
                cov += (c - mc) * (p - mp);
                var += (c - mc) * (c - mc);
            }
            return var > 0 ? cov / var : null;
        }
    }

    /// <summary>The rate it was last told.</summary>
    public double Told => _told;

    /// <summary>It plays off the rate it was told by more than <paramref name="tolerance"/> (a share of it).</summary>
    public bool IsOff(double tolerance = 0.0015) => Rate is { } rate && !double.IsNaN(_told) && Math.Abs(rate / _told - 1) > tolerance;

    /// <summary>It is off, and was the last time this was asked too. A player held up once by a few milliseconds reads as
    /// 0.15 % slow for some seconds, and telling it its rate again costs a gap that is heard. The first time, what was
    /// measured is forgotten, so the second answer comes from other seconds.</summary>
    public bool StaysOff()
    {
        var off = IsOff();
        if (off && _wasOff)
        {
            _wasOff = false;
            return true;
        }
        _wasOff = off;
        if (off) _samples.Clear();
        return false;
    }
}
