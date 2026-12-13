namespace Songless.Hub.Client.Sync;

public enum SyncCorrectionKind
{
    None,
    /// <summary>Play at <see cref="SyncCorrection.Rate"/> until it fits.</summary>
    Bend,
    /// <summary>It fits: back to the normal speed.</summary>
    EndBend,
    /// <summary>A player whose sound stops at every change of speed: one tiny hop instead.</summary>
    Nudge,
    /// <summary>Too far off to catch up unheard: go there.</summary>
    Jump,
}

public readonly record struct SyncCorrection(SyncCorrectionKind Kind, double Rate = 1)
{
    public static readonly SyncCorrection None = new(SyncCorrectionKind.None);
}

/// <summary>From where on a device corrects itself, and how: Windows' player stops for 0.12 s whenever its speed changes
/// (measured), so it can't <paramref name="Bends"/>.</summary>
public sealed record SyncLimits(double ToleranceMs = 40, double JumpAboveMs = 800, bool Bends = true)
{
    /// <summary>A bend ends this close.</summary>
    public const double DoneMs = 8;
    /// <summary>2 %: nobody hears it.</summary>
    public const double MaxBend = 0.02;
    public const double MinBend = 0.005;
}

/// <summary>What to do about being early or late. The same as SyncCorrector.swift (shared cases: sync.json).</summary>
public static class SyncCorrector
{
    /// <param name="driftMs">Where the song should be minus where it is: above 0 it is late.</param>
    public static SyncCorrection Decide(double driftMs, double currentRate, SyncLimits limits)
    {
        var off = Math.Abs(driftMs);
        if (off > limits.JumpAboveMs) return new(SyncCorrectionKind.Jump);
        if (currentRate != 1)
            return off <= SyncLimits.DoneMs || driftMs > 0 != currentRate > 1 ? new(SyncCorrectionKind.EndBend) : SyncCorrection.None;
        if (off <= limits.ToleranceMs) return SyncCorrection.None;
        if (!limits.Bends) return new(SyncCorrectionKind.Nudge);
        var bend = Math.Clamp(off / 8000, SyncLimits.MinBend, SyncLimits.MaxBend);
        return new(SyncCorrectionKind.Bend, driftMs > 0 ? 1 + bend : 1 - bend);
    }
}
