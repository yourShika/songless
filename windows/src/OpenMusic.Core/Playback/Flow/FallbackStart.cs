namespace OpenMusic.Core;

/// <summary>Where the short fade begins that is left when a planned transition can't be made any more. Set once: worked out
/// anew at every look, half a second from now each time, it ran ahead of the song and never came (the player counted down
/// to 0:01 and stood there). A song that isn't open yet has no fade in the last seconds; it gets its start when it opens.
/// One instance per pair of songs: <see cref="Clear"/> for the next pair, a seek, and places that changed.</summary>
public sealed class FallbackStart
{
    /// <summary>So long before it begins (s) it is set.</summary>
    public const double Notice = 0.5;
    /// <summary>So long after its start (s) without having begun, there is none any more.</summary>
    public const double Late = 0.25;

    private (double End, double Rate, double Start)? _set;

    public void Clear() => _set = null;

    /// <param name="aEnd">Where the song it leaves ends.</param>
    /// <param name="now">Where that song is.</param>
    /// <param name="inStart">Where the next song comes in.</param>
    /// <param name="isOpen">The next song is open: it could start now.</param>
    /// <param name="choice">With <paramref name="a"/> and <paramref name="b"/>: whose tempo the next song comes in at
    /// (<see cref="FlowTempo.FallbackFade"/>).</param>
    public FlowPlan? Plan(double aEnd, double now, double inStart, double rateA, double rateB, bool isOpen,
        TransitionChoice? choice = null, FlowInfo? a = null, FlowInfo? b = null)
    {
        // Another end (its quiet ending was measured) or tempo: another start.
        if (_set is { } set && Math.Abs(set.End - aEnd) < 0.05 && Math.Abs(set.Rate - rateA) < 0.0005)
            return now > set.Start + Late ? null : FlowTempo.FallbackFade(aEnd, set.Start, inStart, rateA, rateB, choice, a, b);
        _set = null;
        if (FlowTempo.FallbackFade(aEnd, now + Notice, inStart, rateA, rateB, choice, a, b) is not { } plan) return null;
        // Still before its usual place, which doesn't move.
        if (!isOpen) return plan.OutStart > now + Notice + 0.001 ? plan : null;
        _set = (aEnd, rateA, plan.OutStart);
        return plan;
    }
}
