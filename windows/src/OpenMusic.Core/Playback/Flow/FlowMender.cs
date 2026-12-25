namespace OpenMusic.Core;

/// <summary>
/// Tells when two songs that lie beat on beat have come apart: a player was held up for a moment (a PC with too much to do,
/// a sound that came late), and from then on one song lies as much behind for as long as both are heard. Fed with their
/// distance as often as it is looked at. The readings tremble, and while a player stands still they run: only what several
/// readings agree on counts, and only from <see cref="Apart"/> on.
/// </summary>
public sealed class FlowWatch
{
    /// <summary>From where two beats are heard as two (s), and how far the readings may lie from each other.</summary>
    public const double Apart = 0.03, Tremble = 0.02;
    /// <summary>How long they have to agree (s), and at least how many.</summary>
    public const double Window = 0.3;
    public const int Least = 5;
    /// <summary>How often the songs of one transition are brought together again: twice is a PC that can't keep up.</summary>
    public const int Most = 2;

    private readonly List<(double Clock, double Off)> _readings = [];
    private double _from = double.NegativeInfinity;
    private double _whole;

    /// <summary>How often they were brought together.</summary>
    public int Mended { get; private set; }

    /// <summary>The next song is <paramref name="off"/> behind its beat (s; negative: ahead) at <paramref name="clock"/>
    /// (s). Returns by how much the songs have come apart, null while they are together or it isn't certain.</summary>
    public double? Add(double clock, double off)
    {
        if (Mended >= Most || clock < _from || !double.IsFinite(off)) return null;
        _readings.Add((clock, off - _whole));
        while (_readings.Count > Least && clock - _readings[1].Clock >= Window) _readings.RemoveAt(0);
        if (_readings.Count < Least || clock - _readings[0].Clock < Window) return null;
        var sorted = _readings.Select(r => r.Off).Order().ToList();
        // One look in ten may be off (the thread that looks was held up between the two players).
        var cut = sorted.Count / 10;
        if (sorted[^(1 + cut)] - sorted[cut] > Tremble) return null;
        var middle = sorted[sorted.Count / 2];
        return Math.Abs(middle) >= Apart ? middle : null;
    }

    /// <summary>They are being brought together, which is heard from <paramref name="clock"/> on: what is read before says
    /// nothing. <paramref name="whole"/>: whole beats that stay between them.</summary>
    public void Mend(double clock, double whole = 0)
    {
        Mended++;
        _whole += whole;
        Resume(clock);
    }

    /// <summary>Looks again from <paramref name="clock"/> on.</summary>
    public void Resume(double clock)
    {
        _from = clock;
        _readings.Clear();
    }
}

/// <summary>
/// Brings two songs of a transition that have come apart (<see cref="FlowWatch"/>) back on one beat, for players whose sound
/// goes through <see cref="FlowDelay"/>. The quieter of the two jumps by exactly the distance, right before a beat, where the
/// other song's kick covers it: forward by letting go of what is held back of it, or back by holding back more. The effect
/// works some two seconds ahead of what is heard, so until then whichever song is the quieter one at the moment is turned down
/// (the louder one would leave a hole). Where it can't be the quieter one that jumps, or the transition is nearly over, the
/// last song goes early instead, as soon as the next one carries. Without a hold-up it does nothing at all.
/// </summary>
/// <param name="rateA">A's own tempo (<see cref="FlowPlan.AtB"/>).</param>
public sealed class FlowMender(FlowPlan plan, double rateA, FlowFXControl a, FlowFXControl b)
{
    /// <summary>The quieter song's volume while the beats lie apart (−12 dB), and how long a volume takes from full to nothing (s),
    /// for good and for a while.</summary>
    public const double Low = 0.25, Turn = 0.25, Leave = 0.5;
    /// <summary>The next song is let up so long before it is the louder one (s): where a bass changes hands within a beat, both
    /// turned down for a moment would be a hole, and both up are one beat heard twice.</summary>
    private const double Early = 0.3;
    /// <summary>The jump is planned at least so far ahead of the effect (s): it works in blocks of up to 0.16 s.</summary>
    private const double Notice = 0.25;
    /// <summary>The jump is over this long before the beat (s).</summary>
    private const double BeforeBeat = 0.005;
    /// <summary>Further apart than so many beats, they are put on the nearest beat instead: nobody misses the bars then.</summary>
    private const double Whole = 2;

    private readonly FlowWatch _watch = new();
    private FlowFXControl? _jumps;
    private bool _goes;
    /// <summary>The next song is the louder one by now, and will be in a moment (it only grows, the last one only fades: each
    /// changes once).</summary>
    private bool _turned, _turns;
    private double _last = double.NaN;

    /// <summary>To be multiplied with the two players' volumes.</summary>
    public double VolumeA { get; private set; } = 1;
    public double VolumeB { get; private set; } = 1;

    /// <summary>How often the songs were brought together, the early end included.</summary>
    public int Mended => _watch.Mended;

    /// <summary>Both songs have a beat, and the plan plays them at one tempo (or one at half or twice the other's): only then
    /// does their distance matter.</summary>
    public static bool OnBeat(FlowPlan plan, double rateA, BeatGrid? gridA, BeatGrid? gridB)
    {
        if (plan.RunsFree || plan.Style is TransitionStyle.Fade or TransitionStyle.Cut || gridA is not { IsTrusted: true } || gridB is not { IsTrusted: true }) return false;
        var ratio = gridB.Bpm * plan.Rate / (gridA.Bpm * rateA);
        return new[] { 0.5, 1, 2 }.Any(whole => Math.Abs(ratio / whole - 1) < 0.007);
    }

    /// <summary>As often as the players are looked at, while both songs are heard.</summary>
    /// <param name="clock">Any clock, in seconds.</param>
    /// <param name="positionA">Both players' positions (s of their songs).</param>
    /// <param name="off">How far the next song is behind its beat (s by the clock).</param>
    /// <returns>What it does, for the log; null: nothing new.</returns>
    public string? Step(double clock, double positionA, double positionB, double off)
    {
        var step = double.IsNaN(_last) ? 0 : Math.Clamp(clock - _last, 0, 0.1) / (_goes ? Leave : Turn);
        _last = clock;
        var (soundA, soundB) = (positionA - a.DelayAt(positionA), positionB - b.DelayAt(positionB));
        _turned |= LoudA(soundA) <= LoudB(soundB);
        _turns |= _turned || LoudA(soundA + Early * rateA) <= LoudB(soundB + Early * plan.Rate);
        var mends = _goes || _jumps is not null;
        VolumeA = Toward(VolumeA, !mends || !_turned ? 1 : _goes ? 0 : Low, step);
        VolumeB = Toward(VolumeB, mends && !_turns ? Low : 1, step);
        if (_goes) return null;
        if (_jumps is { } jumps)
        {
            if (jumps.Jumps || jumps.JumpedAt is { } at && (jumps == a ? positionA : positionB) < at) return null;
            _jumps = null;
            _watch.Resume(clock);
            return null;
        }
        if (_watch.Add(clock, off) is not { } apart) return null;
        var beat = plan.Beat / rateA;
        var whole = Math.Abs(apart) > Whole * beat ? Math.Round(apart / beat) * beat : 0;
        var by = apart - whole;
        if (Math.Abs(by) < FlowWatch.Apart)
        {
            _watch.Mend(clock, whole);
            return FormattableString.Invariant($"the songs came apart by {apart * 1000:+0;-0} ms, whole beats: left so");
        }
        // B can go either way as far as it is held back; A only back, unless it is held back itself.
        var forA = Jump(a, plan.OutStart, plan.Beat, by * rateA);
        var forB = Jump(b, plan.InStart, beat * plan.Rate, -by * plan.Rate);
        var when = (forA ?? forB)?.Beat ?? plan.Beats;
        var (loudA, loudB) = (LoudA(plan.OutStart + when * plan.Beat), LoudB(plan.InStart + when * beat * plan.Rate));
        // Not for a beat or two at the end.
        var last = plan.Length / plan.Beat - 2;
        if (forA?.Beat > last) forA = null;
        if (forB?.Beat > last) forB = null;
        var picked = loudA >= loudB ? forB ?? forA : forA ?? (loudA > loudB / 2 ? forB : null);
        if (picked is not { } jump)
        {
            // Nothing helps while the last song is the louder one.
            if (loudA >= loudB) return null;
            _goes = true;
            _watch.Mend(clock);
            return FormattableString.Invariant($"the songs came apart by {apart * 1000:+0;-0} ms: the last one goes early");
        }
        _jumps = picked == forA ? a : b;
        _jumps.Jump(jump.At, jump.To);
        _watch.Mend(clock, whole);
        return FormattableString.Invariant($"the songs came apart by {apart * 1000:+0;-0} ms: the {(_jumps == a ? "last" : "next")} one jumps to {jump.To - jump.From:+0.000;-0.000} s behind its place at beat {jump.Beat}, heard in {(jump.At - (_jumps == a ? positionA : positionB)) / (_jumps == a ? rateA : plan.Rate):F1} s");
    }

    /// <summary>The song's sound <paramref name="by"/> further behind (s of the song), right before the first of its beats that
    /// can still be met. Null: it can't.</summary>
    private static (double At, double From, double To, int Beat)? Jump(FlowFXControl song, double first, double beat, double by)
    {
        var (from, to) = (song.Delay, song.Delay + by);
        if (to < 0 || to > FlowDelay.Longest || song.DelayFalls) return null;
        // Whichever of the two places is further on: up to there the song was heard already, or it is where it goes on. Before
        // the beat with it, no kick is left out and none comes twice.
        var ahead = Math.Min(from, to) - FlowDelay.JumpTime - BeforeBeat;
        // What is to be heard again has to be in the line: it begins to fill with the block that comes next.
        var soonest = song.ReachedTo + Notice + (from > 0 ? 0 : to);
        var k = Math.Max(1, (int)Math.Ceiling((soonest - ahead - first) / beat));
        return (first + k * beat + ahead, from, to, k);
    }

    /// <summary>How much of each song is heard there (s of the song).</summary>
    private double LoudA(double at) => Loud(plan.AtA(at));
    private double LoudB(double at) => Loud(plan.AtB(at, rateA));

    /// <summary>How much of the song is heard, the kick above all.</summary>
    private static double Loud(FlowFX fx) => fx.Gain * fx.Dry * fx.Body * Math.Min(1, 0.4 + 0.6 * fx.Tone.Bass) * (fx.HighPass > 80 ? 0.4 : 1);

    /// <summary>Up twice as fast as down: where the two change places, one is there before the other has gone.</summary>
    private static double Toward(double value, double to, double step) => value < to ? Math.Min(to, value + 2 * step) : Math.Max(to, value - step);
}
