namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/RepeatPlan.swift.

/// <summary>
/// Repeat One: the transition a song goes into itself with is planned once, and played the same each time round. Planned
/// again when the listener changes something it rests on (the transition, Flow's version or settings, the tempo, where the
/// song starts or ends), and once when the song was only roughly measured the first time. One for each player; the next
/// song clears it.
/// </summary>
public sealed class RepeatPlan
{
    /// <summary>All a plan rests on that isn't measured.</summary>
    /// <param name="Rate">How fast the listener plays the song.</param>
    /// <param name="Start">Where the listener set the song to start (s), and to end.</param>
    public sealed record Basis(string Song, TransitionChoice Choice, FlowTaste? Taste, bool Effects, double Rate, double? Start, double? End);

    private Basis? _basis;
    private FlowPlan? _plan;
    private bool _isDetailed;
    private double _aEnd;

    /// <summary>The plan for this round: the kept one, else what <paramref name="make"/> plans, kept if it is a good one.</summary>
    /// <param name="info">What was measured of the song.</param>
    /// <param name="isFirstTry">Not after a missed start: a plan made in a hurry is for this round only.</param>
    public FlowPlan? Plan(Basis basis, FlowInfo info, double aEnd, bool isFirstTry, Func<FlowPlan?> make)
    {
        if (basis != _basis) (_basis, _plan) = (basis, null);
        if (!isFirstTry) return make();
        if (_plan is { } kept && Math.Abs(aEnd - _aEnd) < 0.5 && kept.OutEnd <= aEnd + 0.01 && (_isDetailed || !info.IsDetailed)) return kept;
        var plan = make();
        // Not measured yet: something else may be better in a moment.
        if (plan is not null && info.Tail is not null && info.Intro is not null) (_plan, _isDetailed, _aEnd) = (plan, info.IsDetailed, aEnd);
        return plan;
    }

    public void Clear() => (_basis, _plan) = (null, null);
}
