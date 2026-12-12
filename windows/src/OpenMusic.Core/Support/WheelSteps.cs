namespace OpenMusic.Core.Support;

/// <summary>Mouse wheel deltas to whole notches: a wheel sends 120 a notch, a touchpad many small ones that add up.</summary>
public sealed class WheelSteps
{
    public const int Notch = 120;
    private int _rest;

    /// <summary>The notches this delta completes (negative: down). Turning around drops what was left over.</summary>
    public int Add(int delta)
    {
        if (Math.Sign(delta) != Math.Sign(_rest)) _rest = 0;
        _rest += delta;
        var steps = _rest / Notch;
        _rest -= steps * Notch;
        return steps;
    }
}
