namespace OpenMusic.Core;

/// <summary>
/// Moves the pitch of one stream (interleaved float samples) by a factor, its length unchanged. MediaPlayer keeps the pitch
/// at every playback rate, so for "pitch follows the tempo" (slowed, sped up) this moves it by the rate, ahead of
/// MediaPlayer's own stretching. The iPhone's player does both by itself (AVAudioTimePitchAlgorithm.varispeed).
/// <para>How: the sound is read out of a short memory faster or slower than it is written; when the reading comes too close
/// to the newest sample or falls too far behind, it moves to a place 18 to 42 ms away where the wave looks the same, over
/// a 10 ms crossfade. Factor 1 leaves the samples alone, bit for bit.</para>
/// </summary>
public sealed class PitchProcessor
{
    private readonly double _rate;
    private readonly int _channels;
    private readonly float[][] _ring;
    private readonly int _mask;
    private readonly int _fade, _jump, _search, _window, _stride;
    private readonly Biquad[] _lowPass;
    private double _tunedFor = 1;

    /// <summary>Frames written since the last reset (the next one goes to this index).</summary>
    private long _written;
    /// <summary>Where the sound is read, and while a move fades where it was read before.</summary>
    private double _at, _from;
    private int _fading;
    private bool _reading;
    /// <summary>How much of what comes out is the moved sound, 0…1 (it fades in and out when it is switched).</summary>
    private double _mix;

    public PitchProcessor(double sampleRate, int channels)
    {
        _rate = sampleRate > 0 ? sampleRate : 44100;
        _channels = Math.Max(1, channels);
        var size = 1024;
        while (size < _rate * 0.4) size *= 2;
        _mask = size - 1;
        _ring = new float[_channels][];
        for (var c = 0; c < _channels; c++) _ring[c] = new float[size];
        _fade = (int)(_rate * 0.010);
        _jump = (int)(_rate * 0.030);
        _search = (int)(_rate * 0.012);
        _window = (int)(_rate * 0.012);
        _stride = Math.Max(1, (int)(_rate / 11000));
        _lowPass = new Biquad[_channels * 2];
        Array.Fill(_lowPass, Biquad.Identity);
    }

    /// <summary>Whether a block would be changed at this factor (false: leave it alone, bit for bit).</summary>
    public bool WouldProcess(double factor) => factor != 1 || _mix > 0;

    /// <summary>Moves the pitch of <paramref name="samples"/> in place; false when it left them untouched.</summary>
    public bool Process(Span<float> samples, double factor)
    {
        if (!WouldProcess(factor)) return false;
        var on = factor != 1;
        factor = on ? Math.Clamp(factor, 0.5, 2) : _tunedFor;
        if (factor != _tunedFor)
        {
            // Moved up, the top of the sound would fold back over the highest frequency there is: taken off first.
            for (var i = 0; i < _lowPass.Length; i++)
            {
                if (factor > 1.05) _lowPass[i].Retune(PassKind.LowPass, Math.Min(0.45, 0.46 / factor) * _rate, _rate);
                else _lowPass[i] = Biquad.Identity;
            }
            _tunedFor = factor;
        }
        var filtered = factor > 1.05;
        var frames = samples.Length / _channels;
        for (var f = 0; f < frames; f++)
        {
            var slot = (int)(_written & _mask);
            for (var c = 0; c < _channels; c++)
            {
                double v = samples[f * _channels + c];
                if (filtered) v = _lowPass[2 * c + 1].Run(_lowPass[2 * c].Run(v));
                _ring[c][slot] = (float)v;
            }
            _written++;
            if (!_reading)
            {
                // Enough to read from and to look back over: from here the moved sound fades in.
                if (_written < _jump + _search + _window + 8) continue;
                _reading = true;
                _at = _written - 1 - _jump;
            }
            _mix = Math.Clamp(_mix + (on ? 1.0 : -1.0) / _fade, 0, 1);
            Move(factor);
            double old = _fading > 0 ? (double)_fading / _fade : 0;
            for (var c = 0; c < _channels; c++)
            {
                var wet = Read(_ring[c], _at);
                if (old > 0) wet += (Read(_ring[c], _from) - wet) * old;
                ref var sample = ref samples[f * _channels + c];
                sample = (float)(sample + (wet - sample) * _mix);
            }
            _at += factor;
            if (_fading > 0)
            {
                _from += factor;
                _fading--;
            }
            if (!on && _mix <= 0)
            {
                Reset();
                break;
            }
        }
        for (var i = 0; i < _lowPass.Length; i++) _lowPass[i].Flush();
        return true;
    }

    /// <summary>Keeps the reading between the newest sample and the memory's end.</summary>
    private void Move(double factor)
    {
        if (_fading > 0) return;
        var behind = _written - 1 - _at;
        if (factor > 1 && behind < (factor - 1) * _fade + 4) Jump(+1);
        else if (factor < 1 && behind > 2 * _jump + _search) Jump(-1);
    }

    /// <summary>Reads on from about <see cref="_jump"/> frames earlier (<paramref name="back"/> 1) or later (-1), where the last
    /// few milliseconds look most like the ones just heard.</summary>
    private void Jump(int back)
    {
        var here = (long)_at;
        int best = 0;
        var bestScore = double.NegativeInfinity;
        for (var s = -_search; s <= _search; s += _stride) Try(s, _stride);
        var around = best;
        for (var s = Math.Max(-_search, around - _stride + 1); s <= Math.Min(_search, around + _stride - 1); s++) Try(s, _stride);
        _from = _at;
        _at -= back * (_jump + best);
        _fading = _fade;

        void Try(int s, int stride)
        {
            var there = here - back * (_jump + s);
            double dot = 0, power = 1e-9;
            for (var i = 0; i < _window; i += stride)
            {
                var a = (int)((here - i) & _mask);
                var b = (int)((there - i) & _mask);
                double x = _ring[0][a], y = _ring[0][b];
                if (_channels > 1)
                {
                    x += _ring[1][a];
                    y += _ring[1][b];
                }
                dot += x * y;
                power += y * y;
            }
            var score = dot / Math.Sqrt(power);
            if (score > bestScore) (bestScore, best) = (score, s);
        }
    }

    /// <summary>Between samples along a smooth curve through the four around it.</summary>
    private double Read(float[] ring, double at)
    {
        var i = (long)Math.Floor(at);
        var t = at - i;
        double a = ring[(i - 1) & _mask], b = ring[i & _mask], c = ring[(i + 1) & _mask], d = ring[(i + 2) & _mask];
        return b + 0.5 * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
    }

    /// <summary>A seek: the next samples don't follow the last ones.</summary>
    public void Reset()
    {
        foreach (var ring in _ring) Array.Clear(ring);
        for (var i = 0; i < _lowPass.Length; i++) (_lowPass[i].Z1, _lowPass[i].Z2) = (0, 0);
        (_written, _fading, _reading, _mix) = (0, 0, false, 0);
    }
}
