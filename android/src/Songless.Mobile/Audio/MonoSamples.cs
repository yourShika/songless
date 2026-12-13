namespace Songless.Mobile.Audio;

/// <summary>Collects decoded sound as mono at a lower rate: each sample is the mean of what falls into it.</summary>
public sealed class MonoSamples(double rate, double? seconds)
{
    private readonly List<float> _samples = new((int)(rate * Math.Min(seconds ?? 240, 600)));
    private readonly int _most = seconds is { } s ? (int)(s * rate) : int.MaxValue;
    private double _sum, _filled;

    public bool IsFull => _samples.Count >= _most;
    public float[] ToArray() => [.. _samples];

    /// <param name="skip">Frames at the start to leave out.</param>
    public void Add(ReadOnlySpan<short> data, int channels, int from, int skip)
    {
        for (var i = skip * channels; i + channels <= data.Length && !IsFull; i += channels)
        {
            var sum = 0;
            for (var c = 0; c < channels; c++) sum += data[i + c];
            Take(sum / (32768.0 * channels), from);
        }
    }

    public void Add(ReadOnlySpan<float> data, int channels, int from, int skip)
    {
        for (var i = skip * channels; i + channels <= data.Length && !IsFull; i += channels)
        {
            var sum = 0.0;
            for (var c = 0; c < channels; c++) sum += data[i + c];
            Take(sum / channels, from);
        }
    }

    private void Take(double value, int from)
    {
        // One frame covers this much of a wanted sample; what reaches over its end belongs to the next one.
        var part = rate / from;
        while (part > 0)
        {
            var fits = Math.Min(part, 1 - _filled);
            _sum += value * fits;
            _filled += fits;
            part -= fits;
            if (_filled < 1 - 1e-9) return;
            _samples.Add((float)_sum);
            (_sum, _filled) = (0, 0);
            if (part < 1e-12) return;
        }
    }
}
