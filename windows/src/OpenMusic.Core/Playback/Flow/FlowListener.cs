namespace OpenMusic.Core;

/// <summary>
/// Listens to a transition while it is mixed: both songs' sound as it comes out of their effects, by the place in the
/// song (A's time), loudness weighted as the ear hears it (K weighting). Where the two together fall more than 3 dB under
/// how loud A was before, the next song is turned up a little (6 dB at most), slowly enough not to pump, and back to its
/// own level over two seconds after the transition. The players work on their sound ahead of time, each by itself: by
/// the place, A's sound is there when B's is (or A's latest is taken).
/// <para>In Flow Experimental the next song is turned up only by what its transition still holds it down; over its own level
/// it goes only where the two fall more than 6 dB under. Once it plays alone it only goes back down: a song that begins
/// quietly is quiet, that is no hole.</para>
/// </summary>
public sealed class FlowListener
{
    /// <summary>Seconds per measured piece.</summary>
    public const double Bin = 0.05;
    /// <summary>The most the next song is turned up (×, 6 dB), and how far under A's loudness the two may fall.</summary>
    public const float MostLift = 2f;
    private const double Allowed = 0.5; // −3 dB in power
    /// <summary>Flow Experimental: how far they may fall before the next song goes over its own level (−6 dB).</summary>
    private const double Deep = 0.25;
    // Up 0.5 dB, down 0.25 dB per piece at most; back to its own level 0.15 dB per piece after the end.
    private static readonly float Up = (float)Math.Pow(10, 0.5 / 20), Down = (float)Math.Pow(10, -0.25 / 20), Release = (float)Math.Pow(10, -0.15 / 20);

    private readonly FlowPlan _plan;
    private readonly double _rateA, _balance;
    private readonly double _from, _begin, _end;
    private readonly double[] _a, _b;
    private readonly int[] _aCount, _bCount;
    private readonly float[] _lift;
    private readonly object _lock = new();
    private double _reference = double.NaN;
    private int _lastA = -1, _lastLift = -1;
    private Weighting? _weightA, _weightB;

    /// <param name="rateA">A's own tempo (<see cref="FlowPlan.AtB"/>): the plan is in the songs' own time.</param>
    /// <param name="balance">How much louder B's player is than A's (× the one volume over the other: Sound Check). The two
    /// are heard here before their players' volumes: a loud song Sound Check turns down is no louder than a quiet one it leaves.</param>
    public FlowListener(FlowPlan plan, double rateA = 1, double balance = 1)
    {
        _plan = plan;
        _rateA = rateA;
        _balance = balance > 0 && double.IsFinite(balance) ? balance * balance : 1;
        // A's loudness before is taken from the 6 s before anything happens to it.
        _begin = plan.LeadStart;
        _from = _begin - 6;
        _end = plan.OutEnd + 2;
        var bins = (int)Math.Ceiling((_end - _from) / Bin) + 1;
        (_a, _b, _aCount, _bCount, _lift) = (new double[bins], new double[bins], new int[bins], new int[bins], new float[bins]);
    }

    /// <summary>Where B's <paramref name="seconds"/> are in A's time.</summary>
    public double OfB(double seconds) => _plan.OutStart + (seconds - _plan.InStart) / _plan.Rate * _rateA;

    private int BinOf(double aTime) => (int)Math.Floor((aTime - _from) / Bin);

    /// <summary>The last song's sound at <paramref name="seconds"/> of it, after its effects.</summary>
    public void HeardA(double seconds, ReadOnlySpan<float> samples, int channels, double sampleRate) =>
        Heard(seconds, samples, channels, sampleRate, true);

    /// <summary>The next song's sound at <paramref name="seconds"/> of it, after its effects, before it is turned up.</summary>
    public void HeardB(double seconds, ReadOnlySpan<float> samples, int channels, double sampleRate) =>
        Heard(OfB(seconds), samples, channels, sampleRate, false);

    private void Heard(double aTime, ReadOnlySpan<float> samples, int channels, double sampleRate, bool isA)
    {
        var frames = samples.Length / Math.Max(1, channels);
        if (frames == 0) return;
        var k = BinOf(aTime);
        if (k < 0 || k >= _a.Length) return;
        lock (_lock)
        {
            ref var weight = ref isA ? ref _weightA : ref _weightB;
            weight ??= new Weighting(sampleRate);
            var power = 0.0;
            for (var f = 0; f < frames; f++)
            {
                double mono = 0;
                for (var c = 0; c < channels; c++) mono += samples[f * channels + c];
                var y = weight.Run(mono / channels);
                power += y * y;
            }
            if (isA)
            {
                _a[k] += power;
                _aCount[k] += frames;
                _lastA = Math.Max(_lastA, k);
            }
            else
            {
                _b[k] += power;
                _bCount[k] += frames;
            }
        }
    }

    /// <summary>How much the next song is turned up at <paramref name="seconds"/> of it (1: not at all).</summary>
    public float LiftB(double seconds)
    {
        var aTime = OfB(seconds);
        lock (_lock)
        {
            var k = BinOf(aTime);
            if (k < 0 || aTime < _plan.OutStart) return 1;
            var endBin = Math.Min(_lift.Length - 1, BinOf(_end));
            if (k > endBin)
            {
                // After the transition: back to its own level.
                var last = _lastLift >= 0 ? _lift[_lastLift] : 1;
                return Math.Max(1, last * MathF.Pow(Release, k - endBin));
            }
            if (k <= _lastLift) return _lift[k];
            // Pieces not asked for (a jump): from the last one.
            var lift = _lastLift >= 0 ? _lift[_lastLift] : 1;
            var alone = _plan.Score is null ? int.MaxValue : BinOf(_plan.OutEnd);
            for (var i = _lastLift + 1; i <= k; i++)
            {
                var want = Wanted(i, Allowed);
                if (_plan.Score is { } score)
                {
                    // As much as the transition holds it down there; more only out of a hole.
                    var gain = score.Fx((_from + (i + 1) * Bin - _plan.OutStart) / Math.Max(0.01, _plan.Length)).B.Gain;
                    want = Math.Max(Math.Min(want, 1 / Math.Clamp(gain, 1 / MostLift, 1)), Wanted(i, Deep));
                    // The last song is gone: from where it is only down, faster where the song is loud enough by itself.
                    if (i >= alone) want = Math.Max(1, Math.Min(want, lift * Release));
                }
                lift = want > lift ? Math.Min(want, lift * Up) : Math.Max(want, lift * Down);
                _lift[i] = lift;
            }
            _lastLift = k;
            return lift;
        }
    }

    /// <summary>Flow Experimental: B is past its transition at <paramref name="seconds"/> of it and still listened to, so that it
    /// goes back faster where it is loud enough by itself.</summary>
    public bool Carries(double seconds) => _plan.Score is not null && OfB(seconds) is var at && at >= _plan.OutEnd && at < _end;

    /// <summary>What B would have to be turned up by at piece <paramref name="k"/> (its last 0.4 s and A's), for the
    /// two to be at <paramref name="allowed"/> of A's loudness before.</summary>
    private float Wanted(int k, double allowed)
    {
        if (double.IsNaN(_reference)) _reference = Reference();
        if (!(_reference > 0)) return 1;
        double a = 0, b = 0;
        int na = 0, nb = 0;
        for (var i = Math.Max(0, k - 7); i <= k; i++)
        {
            // A's sound not there yet at that place: its latest.
            var ai = _aCount[i] > 0 ? i : Math.Min(i, _lastA);
            if (ai >= 0 && _aCount[ai] > 0) { a += _a[ai] / _aCount[ai]; na++; }
            if (_bCount[i] > 0) { b += _b[i] / _bCount[i]; nb++; }
        }
        if (nb == 0) return 1;
        (a, b) = (na > 0 ? a / na : 0, b / nb * _balance);
        var target = _reference * allowed;
        // Nothing to turn up (B silent there), or loud enough together.
        if (b < _reference * 1e-4 || a + b >= target) return 1;
        return (float)Math.Clamp(Math.Sqrt((target - a) / b), 1, MostLift);
    }

    /// <summary>How loud A was before (power): the middle of its pieces in the 6 s before.</summary>
    private double Reference()
    {
        var values = new List<double>();
        for (var i = 0; i < _a.Length && _from + i * Bin < _begin - 0.5; i++)
            if (_aCount[i] > 0) values.Add(_a[i] / _aCount[i]);
        if (values.Count < 20) return 0;
        values.Sort();
        return values[values.Count / 2];
    }

    /// <summary>K weighting, near enough: a high-pass at 38 Hz and a shelf of +4 dB from 1.5 kHz.</summary>
    private sealed class Weighting(double sampleRate)
    {
        private Biquad _high = Biquad.Pass(PassKind.HighPass, 38, sampleRate);
        private Biquad _shelf = Biquad.Make(BiquadShape.HighShelf, 1500, 4, sampleRate);

        public double Run(double x) => _shelf.Run(_high.Run(x));
    }
}
