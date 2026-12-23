using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>
/// Two songs as playback plans the transition between them: what was measured of them, where the first one ends, each
/// song's own tempo, and the ways that played last. The editor plans and moves the songs with it, so that what it shows is
/// what will be heard (the Windows app's FlowPair). Nothing of the app in it: the core's tests run it.
/// </summary>
internal sealed class TransitionPair(FlowInfo a, FlowInfo b, double end, double rateA, double rateB, bool repeats)
{
    /// <summary>The ways that played last (<see cref="FlowVariety"/>), as they were when the editor opened: a transition that
    /// begins meanwhile doesn't change what it shows.</summary>
    public IReadOnlyList<FlowRecipe> Recent { get; init; } = [];
    public IReadOnlyList<FlowBlend> RecentBlends { get; init; } = [];

    /// <param name="taste">Flow Experimental's settings, null for Flow Classic.</param>
    /// <param name="varied">As the next one to play: with the ways that played last. Off to compare two plans.</param>
    public FlowPlan? Plan(TransitionChoice choice, FlowTaste? taste, bool varied = true)
    {
        // (which choices vary is FlowVariety's to say, as in playback: none that was kept, picked or moved)
        varied = varied && FlowVariety.Shared.For(choice, repeats) is not null;
        return FlowTempo.Plan(a, b, end, choice, true, null, rateA, rateB, varied ? Recent : null, taste, varied ? RecentBlends : null)
            // No beat to time it by: a plain fade over the last seconds, as in playback.
            ?? FlowTempo.FallbackFade(end, 0.5, b.Lead, rateA, rateB);
    }

    public IReadOnlyList<FlowPlan> Variants(TransitionChoice choice, FlowTaste taste) => FlowTempo.Variants(a, b, end, choice, true, rateA, rateB, taste);

    /// <summary>One step of a move, in each song's own time: what the planner counts its shifts in. Flow Experimental counts
    /// by the measured beat even where Flow Classic doesn't trust it (then half seconds).</summary>
    public double OutUnit(FlowPlan? plan, bool experimental) =>
        experimental ? plan?.Beat ?? 0.5 : a.Tail is { IsTrusted: true } tail ? tail.Period : 0.5 * rateA;

    public double InUnit(FlowPlan? plan, bool experimental) =>
        b.Intro is { } intro && (experimental ? intro.IsTrusted || intro.Energy.Length >= 8 : intro.IsTrusted && a.Tail is { IsTrusted: true })
            ? intro.Period : OutUnit(plan, experimental) / rateA * rateB;

    /// <summary>One step of a song being moved, in seconds of the ending song.</summary>
    public double Step(FlowPlan? plan, bool experimental, bool first) =>
        first ? OutUnit(plan, experimental) : InUnit(plan, experimental) / (plan?.Rate ?? 1) * rateA;

    /// <summary>The choice with a song moved by whole steps, as far as the songs allow. Null: it can't be planned.</summary>
    /// <param name="shown">The plan it is moved from: the songs still go together its way.</param>
    public TransitionChoice? Moved(TransitionChoice choice, FlowPlan? shown, FlowTaste? taste, bool first, int steps)
    {
        var wanted = first ? choice with { OutShift = choice.OutShift + steps } : choice with { InShift = choice.InShift + steps };
        if (taste is not null && shown?.Score is { } score) wanted = wanted with { Blend = score.Blend };
        if (Plan(wanted, taste, varied: false) is not { } plan || Plan(wanted with { OutShift = 0, InShift = 0 }, taste, varied: false) is not { } rest) return null;
        // Counted from where it lies unmoved, so a move past the song's end stops there.
        wanted = wanted with
        {
            OutShift = (int)Math.Round((plan.OutStart - rest.OutStart) / OutUnit(plan, taste is not null)),
            InShift = (int)Math.Round((plan.InStart - rest.InStart) / InUnit(plan, taste is not null)),
        };
        return (wanted.OutShift, wanted.InShift) == (choice.OutShift, choice.InShift) ? choice : wanted;
    }

    /// <summary>What Save keeps: the way the songs go together now, in the Flow it was made with. Where that found nothing
    /// but the plain fade, or they couldn't be measured, it looks again next time, still as that Flow.</summary>
    public static TransitionChoice Kept(TransitionChoice choice, FlowPlan? plan, FlowVersion version) => version == FlowVersion.Classic
        ? choice with { Version = version, Blend = null }
        : plan is { Score: not null } ? plan.Kept(choice) : choice with { Version = version, Blend = plan is null ? choice.Blend : null };

    /// <summary>How much the next song's tempo is bent to match: against the tempo it has of its own.</summary>
    public double Bend(FlowPlan plan) => plan.Rate / rateB;

    /// <summary>The tempos (as measured) can't be brought together, at the speeds the songs are played at.</summary>
    public static bool TemposTooFar(double? bpmA, double? bpmB, double rateA, double rateB) =>
        bpmA * rateA is { } x && bpmB * rateB is { } y && new[] { 0.5, 1, 2 }.All(m => Math.Abs(x / (y * m) - 1) > FlowPlanner.MaxBend);
}

/// <summary>How much of a song's bass, middle and top is heard at a moment of a transition, 0…1: what its filters let
/// through, at its volume. Asked of the plan itself, for the editor's lines.</summary>
internal static class FlowHeard
{
    /// <summary>Where the middle lies (Hz), as it is measured (<see cref="BeatGrid"/>).</summary>
    private const double Low = 150, High = 2000;

    private static double Volume(FlowFX fx) => fx.Gain * fx.Dry * fx.Body;

    public static double Bass(FlowFX fx) => Math.Clamp(FlowLayers.Level(new FlowFX { HighPass = fx.HighPass }) * fx.Tone.Bass * Volume(fx), 0, 1);

    public static double Highs(FlowFX fx) => Math.Clamp(FlowLayers.Level(new FlowFX { LowPass = fx.LowPass }) * fx.Tone.Air * Volume(fx), 0, 1);

    /// <summary>The lower middle and the middle together (as the planner weighs them), and what of it lies between Flow
    /// Classic's filters.</summary>
    public static double Middle(FlowFX fx)
    {
        double from = Math.Max(Low, fx.HighPass), to = fx.LowPass >= 20 ? Math.Min(High, fx.LowPass) : High;
        var open = Math.Clamp(Math.Log(Math.Max(to, 1) / from) / Math.Log(High / Low), 0, 1);
        return Math.Clamp(open * Math.Sqrt(0.45 * fx.Tone.LowMid * fx.Tone.LowMid + 0.55 * fx.Tone.Mid * fx.Tone.Mid) * Volume(fx), 0, 1);
    }

    /// <summary>What a plan does to the ending song besides its bands, as the texts say it.</summary>
    public static IEnumerable<string> Extras(FlowPlan plan)
    {
        if (plan.Score is not { } score) yield break;
        if (score.Narrow > 0) yield return "This song gets narrower as it leaves.";
        if (score.Room > 0) yield return "This song leaves into a short room.";
    }
}
