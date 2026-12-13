namespace OpenMusic.Core;

/// <summary>
/// How loud a whole song is (ITU-R BS.1770 integrated loudness: K-weighted, quiet passages left out), as the services give
/// it: dB above −14 LUFS (<see cref="PlayableStream.LoudnessDb"/>). For saved songs whose service or sender didn't say.
/// Takes interleaved samples bit by bit, so a song needn't be in memory as a whole.
/// </summary>
public sealed class LoudnessMeter
{
    /// <summary>The services' reference level.</summary>
    public const double Reference = -14;
    private const double Silent = -70, BelowMean = -10;

    private readonly int _channels;
    private readonly (double B0, double B1, double B2, double A1, double A2) _shelf, _highPass;
    /// <summary>Four values by channel: the state of both filters.</summary>
    private readonly double[] _state;
    /// <summary>A tenth of a second; four of them are a block, so the blocks overlap by three quarters.</summary>
    private readonly int _step;
    private readonly List<double> _blocks = [];
    private readonly double[] _last = new double[4];
    private double _sum;
    private int _inStep, _steps;

    /// <param name="channels">1 counts as the same sound on both speakers.</param>
    public LoudnessMeter(int rate, int channels)
    {
        _channels = channels;
        _step = rate / 10;
        _state = new double[channels * 4];
        _shelf = Shelf(rate);
        _highPass = HighPass(rate);
    }

    /// <param name="samples">Interleaved, −1…1, whole frames.</param>
    public void Add(ReadOnlySpan<float> samples)
    {
        for (var i = 0; i + _channels <= samples.Length; i += _channels)
        {
            for (var c = 0; c < _channels; c++)
            {
                var s = _state.AsSpan(c * 4, 4);
                var x = Filter(Filter(samples[i + c], _shelf, s), _highPass, s[2..]);
                _sum += x * x;
            }
            if (++_inStep == _step) EndStep();
        }
    }

    private void EndStep()
    {
        _last[_steps++ % 4] = _sum / _step * (_channels == 1 ? 2 : 1);
        (_sum, _inStep) = (0, 0);
        if (_steps >= 4) _blocks.Add(_last.Sum() / 4);
    }

    /// <summary>dB above the reference; null for silence, or when there was less than one block.</summary>
    public double? Result()
    {
        var heard = _blocks.Where(b => Level(b) > Silent).ToList();
        if (heard.Count == 0) return null;
        var gate = Level(heard.Average()) + BelowMean;
        return Math.Round(Level(heard.Where(b => Level(b) > gate).Average()) - Reference, 2);
    }

    private static double Level(double power) => -0.691 + 10 * Math.Log10(Math.Max(power, 1e-20));

    private static double Filter(double x, in (double B0, double B1, double B2, double A1, double A2) f, Span<double> state)
    {
        var y = f.B0 * x + state[0];
        state[0] = f.B1 * x - f.A1 * y + state[1];
        state[1] = f.B2 * x - f.A2 * y;
        return y;
    }

    // The standard gives the two filters for 48 kHz only; these are the same curves at any rate.

    private static (double, double, double, double, double) Shelf(int rate)
    {
        const double q = 0.7071752369554196;
        var k = Math.Tan(Math.PI * 1681.974450955533 / rate);
        var high = Math.Pow(10, 3.999843853973347 / 20);
        var band = Math.Pow(high, 0.4996667741545416);
        var a0 = 1 + k / q + k * k;
        return ((high + band * k / q + k * k) / a0, 2 * (k * k - high) / a0, (high - band * k / q + k * k) / a0, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
    }

    private static (double, double, double, double, double) HighPass(int rate)
    {
        const double q = 0.5003270373238773;
        var k = Math.Tan(Math.PI * 38.13547087602444 / rate);
        var a0 = 1 + k / q + k * k;
        return (1, -2, 1, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
    }
}
