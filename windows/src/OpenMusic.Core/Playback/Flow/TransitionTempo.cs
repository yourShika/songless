namespace OpenMusic.Core;

// How fast the next song plays in a transition, and the editor's row for
// it. The same in Swift (Sources/SonglessLogic/Flow); both run Fixtures/transition-tempo.json.

/// <summary>How the next song's tempo goes with this one's, for the planner: what the two beats say, and what the listener picked.
/// All of it against the tempo the next song plays at otherwise.</summary>
/// <param name="Match">What brings it on this one's beat; null: too far apart, or no beat in one of them. By this the way, the length
/// and the places are weighed.</param>
/// <param name="BeatsOfB">Its beats that go by on one of this one's then (half and double time).</param>
/// <param name="Set">What it runs at whatever way is taken. Null: nothing was picked, the way decides. (A cut has no overlap, so there
/// is nothing to set: at most it goes as with nothing picked.)</param>
/// <param name="IsAsked">The listener wants it on the beat, however far apart.</param>
internal readonly record struct FlowPace(double? Match, double BeatsOfB, double? Set, bool IsAsked)
{
    /// <summary>A tempo set so near the matching one counts as that: nobody hears the difference, and the beats meet.</summary>
    private const double Near = 0.001;

    /// <summary>The next song runs at another tempo than this one's beat, as the listener set it.</summary>
    public bool IsFree => Set is not null && !IsAsked;

    /// <param name="a">The beat it is brought on, null without a trusted one.</param>
    public static FlowPace Of(TransitionChoice choice, BeatGrid? a, BeatGrid? b)
    {
        double? picked = choice.TempoMatch ? null : choice.TempoRate;
        if (Ratio(a, b) is not var (ratio, beats)) return new(null, 1, picked, false);
        if (choice.TempoMatch || picked is { } rate && Counts(rate, ratio)) return new(ratio, beats, ratio, true);
        return new(Math.Abs(ratio - 1) <= FlowPlanner.MaxBend ? ratio : null, beats, picked, false);
    }

    /// <summary>By the beats the Tempo row counts with (at a chosen place the one there), for songs that play at a tempo of their own.</summary>
    public static FlowPace Of(TransitionChoice choice, FlowInfo? a, FlowInfo? b, double rateA, double rateB)
    {
        var (left, entered) = (choice.OutAt is null ? a?.Tail : a?.Place, choice.InAt is null ? b?.Intro : b?.Place);
        return Of(choice, left is null ? null : left with { Bpm = left.Bpm * rateA }, entered is null ? null : entered with { Bpm = entered.Bpm * rateB });
    }

    /// <summary>What brings <paramref name="b"/> on the beat of <paramref name="a"/>, counted in halves or doubles when that is
    /// closer. Null without a beat in both, and for two so far apart that not even that brings them within what a song is bent.</summary>
    public static (double Rate, double BeatsOfB)? Ratio(BeatGrid? a, BeatGrid? b)
    {
        if (a is not { IsTrusted: true, Bpm: > 0 } || b is not { IsTrusted: true, Bpm: > 0 }) return null;
        double best = double.NaN, beats = 1;
        foreach (var m in new[] { 0.5, 1, 2 })
        {
            var r = a.Bpm / (b.Bpm * m);
            if (double.IsNaN(best) || Math.Abs(Math.Log(r)) < Math.Abs(Math.Log(best))) (best, beats) = (r, 1 / m);
        }
        return best is >= TransitionChoice.LeastRate and <= TransitionChoice.MostRate ? (best, beats) : null;
    }

    /// <summary>Whether a rate is as good as the matching one.</summary>
    public static bool Counts(double rate, double match) => Math.Abs(rate / match - 1) <= Near;
}

internal static class FlowPaces
{
    /// <summary>A plan at the tempo the listener set.</summary>
    public static FlowPlan At(this FlowPlan plan, FlowPace pace)
    {
        if (pace.Set is not { } rate) return plan;
        if (plan.Style != TransitionStyle.Cut) return plan with { Rate = rate, RunsFree = pace.IsFree };
        // Matched it goes as Flow has it, which bends it no further than unasked.
        return pace.IsAsked && Math.Abs(plan.Rate - 1) <= FlowPlanner.MaxBend ? plan : plan with { Rate = 1 };
    }
}

/// <summary>What the Tempo row picks: <see cref="TransitionChoice.TempoMatch"/> and <see cref="TransitionChoice.TempoRate"/>.</summary>
public readonly record struct TempoPick(bool Match, double? Rate)
{
    /// <summary>Flow bends the next song where the two are near enough.</summary>
    public static TempoPick Automatic => new(false, null);
    /// <summary>Match the Beat.</summary>
    public static TempoPick OnBeat => new(true, null);
    /// <summary>Own Tempo: not bent.</summary>
    public static TempoPick Own => new(false, 1);
}

/// <summary>Which line of the row's menu is checked.</summary>
public enum TempoMode
{
    Automatic,
    Match,
    Own,
    /// <summary>A tempo set by the listener: none of the three.</summary>
    Set,
}

/// <summary>
/// The Tempo row of the transition editor: what it shows, and what - and + make of it. It counts in BPM as heard, or in percent
/// where the next song has no beat to count. On the way it stops at the tempo that meets this song's beat, which is kept as Match
/// the Beat, and at the next song's own.
/// </summary>
/// <param name="Rate">How fast the next song plays in the transition, of its own tempo.</param>
/// <param name="Own">Its own tempo as heard (BPM); null: no beat is known.</param>
/// <param name="Match">The rate that meets this song's beat; null: there is none, and Match the Beat is off.</param>
/// <param name="CanChange">Not for a cut, which has no overlap.</param>
public sealed record TempoRow(double Rate, double? Own, double? Match, TempoMode Mode, bool CanChange)
{
    /// <summary>A bend up to here nobody hears (<see cref="FlowTempo.Playable"/>).</summary>
    private const double Hair = 0.0005;

    /// <param name="shown">The plan shown; null: none yet.</param>
    /// <param name="a">What is measured of the songs, with the pieces around their places.</param>
    /// <param name="rateA">The tempos the listener plays the songs at.</param>
    public static TempoRow Of(TransitionChoice choice, FlowPlan? shown, FlowInfo a, FlowInfo b, double rateA = 1, double rateB = 1) =>
        Of(choice, shown, choice.OutAt is null ? a.Tail : a.Place, choice.InAt is null ? b.Intro : b.Place, rateA, rateB);

    /// <param name="a">This song's beat where it is left, and the next one's where it comes in, as measured.</param>
    internal static TempoRow Of(TransitionChoice choice, FlowPlan? shown, BeatGrid? a, BeatGrid? b, double rateA, double rateB)
    {
        var match = FlowPace.Ratio(a is null ? null : a with { Bpm = a.Bpm * rateA }, b is null ? null : b with { Bpm = b.Bpm * rateB })?.Rate;
        double? own = b is { IsTrusted: true, Bpm: > 0 } ? b.Bpm * rateB : null;
        var isCut = shown is { Style: TransitionStyle.Cut };
        var bent = shown is null ? 1 : shown.Rate / rateB;
        // Without a beat in both, Match the Beat is as automatic.
        var (rate, mode) = choice.TempoMatch ? match is { } on ? (on, TempoMode.Match) : (bent, TempoMode.Automatic)
            : choice.TempoRate is not { } picked ? (bent, TempoMode.Automatic)
            : picked == 1 ? (1, TempoMode.Own)
            : match is { } near && FlowPace.Counts(picked, near) ? (near, TempoMode.Match)
            : (picked, TempoMode.Set);
        return new(isCut ? bent : rate, own, match, mode, !isCut);
    }

    /// <summary>The number to show: BPM, or by how many percent it is bent; one decimal, and that only where it isn't whole.</summary>
    public double Value => Tenths(Rate) / 10;

    /// <summary>Counted in percent, with its sign.</summary>
    public bool IsPercent => Own is null;

    /// <summary>The next song's own tempo to show before the arrow ("90 → 126 BPM"). Null: it isn't bent, or has no beat.</summary>
    public double? From => Own is not null && Math.Abs(Rate - 1) > Hair && Tenths(1) != Tenths(Rate) ? Tenths(1) / 10 : null;

    /// <summary>- and + have somewhere to go.</summary>
    public bool CanLower => CanChange && Rate > TransitionChoice.LeastRate + 1e-9;
    public bool CanRaise => CanChange && Rate < TransitionChoice.MostRate - 1e-9;

    /// <summary>- (<paramref name="up"/> false) or +: one BPM or percent on, to a whole one, or to the matching tempo or the song's
    /// own where that comes first.</summary>
    /// <param name="fine">By a tenth.</param>
    public TempoPick Step(bool up, bool fine = false)
    {
        if (up ? !CanRaise : !CanLower) return Picked;
        var d = up ? 1 : -1;
        // (counted on from the number that is seen; a tenth may still be as good as the matching tempo it leaves: further then)
        var to = fine ? Tenths(Rate) + d : Math.Round(Value + d, MidpointRounding.AwayFromZero) * 10;
        while (OnBeat(Rate) && OnBeat(RateOf(to))) to += fine ? d : 10 * d;
        double? stop = null;
        foreach (var at in new[] { Match, 1 })
        {
            // One it stands on isn't on the way, nor one like the matching tempo beside that.
            if (at is not { } there || Tenths(there) == Tenths(Rate) || (there - Rate) * d <= 0 || OnBeat(there) && (OnBeat(Rate) || there != Match)) continue;
            if ((RateOf(to) - there) * d < 0 && Tenths(there) != to && !(there == Match && OnBeat(RateOf(to)))) continue;
            if (stop is null || (there - stop.Value) * d < 0) stop = there;
        }
        return Kept(stop ?? RateOf(to));
    }

    /// <summary>A number typed in: BPM, or percent. As near as it can be had; null: not a number.</summary>
    public TempoPick? Typed(double value)
    {
        if (!double.IsFinite(value)) return null;
        if (!CanChange) return Picked;
        var to = Math.Round(value * 10, MidpointRounding.AwayFromZero);
        // (what shows the same as a tempo to stop at is that one)
        return Kept(Match is { } match && Tenths(match) == to ? match : Tenths(1) == to ? 1 : RateOf(to));
    }

    /// <summary>What is picked now.</summary>
    private TempoPick Picked => Mode switch
    {
        TempoMode.Automatic => TempoPick.Automatic, TempoMode.Match => TempoPick.OnBeat, _ => new(false, Rate),
    };

    private bool OnBeat(double rate) => Match is { } match && FlowPace.Counts(rate, match);

    private TempoPick Kept(double rate)
    {
        rate = TransitionChoice.Allowed(Math.Clamp(rate, TransitionChoice.LeastRate, TransitionChoice.MostRate))!.Value;
        return OnBeat(rate) ? TempoPick.OnBeat : new(false, rate);
    }

    /// <summary>A rate in tenths of what the row counts, and back.</summary>
    private double Tenths(double rate) => Math.Round((Own is { } bpm ? bpm * rate : (rate - 1) * 100) * 10, MidpointRounding.AwayFromZero) + 0.0;
    private double RateOf(double tenths) => Own is { } bpm ? tenths / 10 / bpm : 1 + tenths / 1000;
}
