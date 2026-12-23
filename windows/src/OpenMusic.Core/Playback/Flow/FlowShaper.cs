namespace OpenMusic.Core;

// Port of Sources/OpenMusicCore/Playback/Flow/FlowShaper.swift (FlowTone: Sources/SonglessLogic/Flow/FlowTone.swift): the
// sound of Flow Experimental. Same corners and numbers on both.

/// <summary>How much of a song's five bands is heard, 0…1 each (1: as it is), on top of its volume. Flow Experimental
/// hands songs over band by band with it; Flow Classic leaves it flat.</summary>
public record struct FlowTone
{
    public FlowTone() { }

    public FlowTone(float bass, float lowMid, float mid, float presence, float air) =>
        (Bass, LowMid, Mid, Presence, Air) = (bass, lowMid, mid, presence, air);

    /// <summary>Under 150 Hz: kick, bass line, sub.</summary>
    public float Bass { get; set; } = 1;
    /// <summary>150 to 500 Hz: the body of voices, keys and guitars.</summary>
    public float LowMid { get; set; } = 1;
    /// <summary>500 Hz to 2 kHz: melody and voice.</summary>
    public float Mid { get; set; } = 1;
    /// <summary>2 to 6 kHz: words, attack.</summary>
    public float Presence { get; set; } = 1;
    /// <summary>Over 6 kHz: hats, breath, shine.</summary>
    public float Air { get; set; } = 1;

    public static FlowTone Flat => new();

    public readonly bool IsFlat => Bass >= 0.9995f && LowMid >= 0.9995f && Mid >= 0.9995f && Presence >= 0.9995f && Air >= 0.9995f;

    public readonly float this[int band] => band switch { 0 => Bass, 1 => LowMid, 2 => Mid, 3 => Presence, _ => Air };
}

/// <summary>
/// One stream's sound of Flow Experimental (interleaved float samples): five bands by four high shelves in a row
/// (<see cref="Corners"/>), the stereo width, and a short room the song may leave in. The shelves are minimum phase: with
/// all bands alike they are no filter at all, so there is nothing to switch in or out and nothing left behind. Settings
/// move sample by sample from one call to the next. Flat, the block isn't touched, bit for bit.
/// </summary>
public sealed class FlowShaper
{
    public const int Bands = 5;
    private const int Shelves = Bands - 1;
    /// <summary>Between the bands (Hz).</summary>
    public static readonly double[] Corners = [150, 500, 2000, 6000];
    /// <summary>The least a band is turned down to (−36 dB): under that it isn't heard anyway.</summary>
    public const double Floor = 0.016;

    private readonly double _rate;
    private readonly int _channels;
    private readonly double[] _cos = new double[Shelves], _sin = new double[Shelves];
    // Per shelf b0 b1 b2 a1 a2: now, and the step per sample.
    private readonly double[] _now = new double[Shelves * 5], _to = new double[Shelves * 5], _step = new double[Shelves * 5];
    private readonly double[] _z;
    private readonly FlowRoom _room;
    private double _scale = 1;
    private float _width = 1, _body = 1, _send;
    private int _left;

    public FlowShaper(double sampleRate, int channels)
    {
        _rate = sampleRate > 0 ? sampleRate : 44100;
        _channels = Math.Max(1, channels);
        _z = new double[_channels * Shelves * 2];
        for (var s = 0; s < Shelves; s++)
        {
            var w = 2 * Math.PI * Math.Min(Corners[s], _rate * 0.45) / _rate;
            (_cos[s], _sin[s]) = (Math.Cos(w), Math.Sin(w));
        }
        _room = new FlowRoom(_rate);
        Rest();
    }

    /// <summary>Whether these settings leave the sound as it is.</summary>
    public static bool IsFlat(in FlowFX fx) => fx.Tone.IsFlat && fx.Width >= 0.9995f && fx.Room <= 0 && fx.Body >= 0.9995f;

    /// <summary>Still going back to the song as it is, or its room still rings.</summary>
    public bool IsRinging => _left > 0;

    /// <summary>Runs on <paramref name="samples"/> in place, from the last settings to these. False: left untouched.</summary>
    public bool Process(Span<float> samples, in FlowFX fx)
    {
        var flat = IsFlat(fx);
        if (flat && _left <= 0) return false;
        var frames = samples.Length / _channels;
        if (frames == 0) return true;
        if (!flat) _left = Math.Max(_left, (int)(_rate * (fx.Room > 0 ? FlowRoom.Length + 0.2 : 0.1)));

        Aim(fx.Tone, out var scaleTo);
        var per = 1.0 / frames;
        for (var i = 0; i < _step.Length; i++) _step[i] = (_to[i] - _now[i]) * per;
        double scale = _scale, scaleStep = (scaleTo - _scale) * per;
        float width = _width, widthStep = (float)((fx.Width - _width) * per);
        float body = _body, bodyStep = (float)((fx.Body - _body) * per);
        float send = _send, sendStep = (float)((fx.Room - _send) * per);
        var room = send > 0 || fx.Room > 0 || _room.Rings;
        var channels = _channels;
        double[] now = _now, step = _step, z = _z;
        for (var f = 0; f < frames; f++)
        {
            for (var i = 0; i < now.Length; i++) now[i] += step[i];
            scale += scaleStep;
            var at = f * channels;
            for (var c = 0; c < channels; c++)
            {
                var y = samples[at + c] * scale;
                for (var s = 0; s < Shelves; s++)
                {
                    int k = s * 5, m = (c * Shelves + s) * 2;
                    var x = y;
                    y = now[k] * x + z[m];
                    z[m] = now[k + 1] * x - now[k + 3] * y + z[m + 1];
                    z[m + 1] = now[k + 2] * x - now[k + 4] * y;
                }
                samples[at + c] = (float)y;
            }
            width += widthStep;
            body += bodyStep;
            send += sendStep;
            if (channels == 2 && width < 1)
            {
                float mid = (samples[at] + samples[at + 1]) * 0.5f, side = (samples[at] - samples[at + 1]) * 0.5f * width;
                (samples[at], samples[at + 1]) = (mid + side, mid - side);
            }
            if (!room) { for (var c = 0; c < channels; c++) samples[at + c] *= body; continue; }
            float left = samples[at], right = channels > 1 ? samples[at + 1] : left;
            var (wetL, wetR) = _room.Run(left * send, right * send);
            samples[at] = left * body + wetL;
            if (channels > 1) samples[at + 1] = right * body + wetR;
            for (var c = 2; c < channels; c++) samples[at + c] *= body;
        }
        Array.Copy(_to, _now, _now.Length);
        (_scale, _width, _body, _send) = (scaleTo, fx.Width, fx.Body, fx.Room);
        for (var i = 0; i < z.Length; i++)
            if (Math.Abs(z[i]) < 1e-20) z[i] = 0;
        if (room) _room.Flush();
        if (flat && (_left -= frames) <= 0) Rest();
        return true;
    }

    /// <summary>The shelves for these bands: each one lifts or lowers all above its corner by the difference of its two bands.</summary>
    private void Aim(in FlowTone tone, out double scale)
    {
        var below = Math.Clamp(tone[0], Floor, 1);
        scale = below;
        for (var s = 0; s < Shelves; s++)
        {
            var above = Math.Clamp(tone[s + 1], Floor, 1);
            // RBJ's high shelf, slope 1: a² is its gain.
            var a = Math.Sqrt(above / below);
            below = above;
            double cw = _cos[s], beta = Math.Sqrt(a) * _sin[s] * Math.Sqrt(2);
            var a0 = (a + 1) - (a - 1) * cw + beta;
            var k = s * 5;
            _to[k] = a * ((a + 1) + (a - 1) * cw + beta) / a0;
            _to[k + 1] = -2 * a * ((a - 1) + (a + 1) * cw) / a0;
            _to[k + 2] = a * ((a + 1) + (a - 1) * cw - beta) / a0;
            _to[k + 3] = 2 * ((a - 1) - (a + 1) * cw) / a0;
            _to[k + 4] = ((a + 1) - (a - 1) * cw - beta) / a0;
        }
    }

    /// <summary>What the bands let through at a frequency (power, 1: all of it).</summary>
    public static double Power(in FlowTone tone, double frequency, double sampleRate = 44100)
    {
        double below = Math.Clamp(tone[0], Floor, 1), power = below * below;
        var w = 2 * Math.PI * frequency / sampleRate;
        double c1 = Math.Cos(w), c2 = Math.Cos(2 * w);
        for (var s = 0; s < Shelves; s++)
        {
            var above = Math.Clamp(tone[s + 1], Floor, 1);
            var a = Math.Sqrt(above / below);
            below = above;
            var w0 = 2 * Math.PI * Corners[s] / sampleRate;
            double cw = Math.Cos(w0), beta = Math.Sqrt(a) * Math.Sin(w0) * Math.Sqrt(2);
            double b0 = a * ((a + 1) + (a - 1) * cw + beta), b1 = -2 * a * ((a - 1) + (a + 1) * cw), b2 = a * ((a + 1) + (a - 1) * cw - beta);
            double a0 = (a + 1) - (a - 1) * cw + beta, a1 = 2 * ((a - 1) - (a + 1) * cw), a2 = (a + 1) - (a - 1) * cw - beta;
            power *= (b0 * b0 + b1 * b1 + b2 * b2 + 2 * (b0 * b1 + b1 * b2) * c1 + 2 * b0 * b2 * c2)
                / (a0 * a0 + a1 * a1 + a2 * a2 + 2 * (a0 * a1 + a1 * a2) * c1 + 2 * a0 * a2 * c2);
        }
        return power;
    }

    private void Rest()
    {
        Aim(FlowTone.Flat, out _);
        Array.Copy(_to, _now, _now.Length);
        Array.Clear(_z);
        (_scale, _width, _body, _send, _left) = (1, 1, 1, 0, 0);
    }

    /// <summary>The next block begins with these settings (after <see cref="Reset"/>).</summary>
    public void StartAt(in FlowFX fx)
    {
        if (IsFlat(fx)) return;
        Aim(fx.Tone, out _scale);
        Array.Copy(_to, _now, _now.Length);
        (_width, _body, _send) = (fx.Width, fx.Body, fx.Room);
        _left = (int)(_rate * 0.1);
    }

    /// <summary>A seek, or another song: nothing of before is left.</summary>
    public void Reset()
    {
        Rest();
        _room.Reset();
    }
}

/// <summary>A short, dark room (four delay lines that feed each other): under a second, without bass. A song may fade
/// into it; it is never loud enough to be heard as an effect.</summary>
public sealed class FlowRoom
{
    /// <summary>Seconds until it has died away by 60 dB.</summary>
    public const double Length = 0.8;
    private static readonly double[] Times = [0.0297, 0.0371, 0.0411, 0.0437];

    private readonly float[][] _lines = new float[4][];
    private readonly int[] _at = new int[4];
    private readonly float[] _back = new float[4], _dull = new float[4];
    private readonly float[] _spread;
    private int _spreadAt;
    private readonly float _dampen, _thin;
    private float _lowL, _lowR;
    private float _loudest;

    public FlowRoom(double sampleRate)
    {
        for (var i = 0; i < 4; i++)
        {
            _lines[i] = new float[(int)(Times[i] * sampleRate)];
            // Half: the four lines' sum and differences are twice as loud.
            _back[i] = (float)(Math.Pow(10, -3 * Times[i] / Length) * 0.5);
        }
        _spread = new float[(int)(0.0051 * sampleRate)];
        _dampen = (float)(1 - Math.Exp(-2 * Math.PI * 4000 / sampleRate));
        _thin = (float)(1 - Math.Exp(-2 * Math.PI * 300 / sampleRate));
    }

    /// <summary>Something is still in it.</summary>
    public bool Rings => _loudest > 1e-5f;

    public (float Left, float Right) Run(float left, float right)
    {
        // Without its bass: that would only blur the next song's.
        _lowL += (left - _lowL) * _thin;
        _lowR += (right - _lowR) * _thin;
        (left, right) = (left - _lowL, right - _lowR);
        // One all-pass on the middle spreads the attacks.
        var mid = (left + right) * 0.5f;
        var old = _spread[_spreadAt];
        var into = mid + old * 0.6f;
        _spread[_spreadAt] = into;
        _spreadAt = _spreadAt + 1 == _spread.Length ? 0 : _spreadAt + 1;
        mid = old - into * 0.6f;
        var side = (left - right) * 0.5f;

        float a = Read(0), b = Read(1), c = Read(2), d = Read(3);
        float ab = a + b, cd = c + d, ba = a - b, dc = c - d;
        Write(0, (ab + cd) * _back[0] + mid + side);
        Write(1, (ba + dc) * _back[1] + mid - side);
        Write(2, (ab - cd) * _back[2] + mid + side);
        Write(3, (ba - dc) * _back[3] + mid - side);
        float outL = (a + c) * Level, outR = (b + d) * Level;
        _loudest = Math.Max(_loudest * 0.9998f, Math.Max(Math.Abs(outL), Math.Abs(outR)));
        return (outL, outR);
    }

    /// <summary>A steady sound sent in whole comes back about as loud as it went in.</summary>
    private const float Level = 0.34f;

    private float Read(int i)
    {
        var x = _lines[i][_at[i]];
        return _dull[i] += (x - _dull[i]) * _dampen;
    }

    private void Write(int i, float x)
    {
        _lines[i][_at[i]] = x;
        _at[i] = _at[i] + 1 == _lines[i].Length ? 0 : _at[i] + 1;
    }

    /// <summary>What is too quiet to hear is nothing (very small numbers are slow).</summary>
    public void Flush()
    {
        for (var i = 0; i < 4; i++)
            if (Math.Abs(_dull[i]) < 1e-15f) _dull[i] = 0;
        if (Math.Abs(_lowL) < 1e-15f) _lowL = 0;
        if (Math.Abs(_lowR) < 1e-15f) _lowR = 0;
        if (_loudest is > 0 and <= 1e-5f) Reset();
    }

    public void Reset()
    {
        foreach (var line in _lines) Array.Clear(line);
        Array.Clear(_spread);
        Array.Clear(_dull);
        (_lowL, _lowR, _loudest) = (0, 0, 0);
    }
}
