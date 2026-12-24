namespace OpenMusic.Core;

/// <summary>Flow for songs with a tempo or a start and end of their own. Port of Sources/SonglessLogic/Flow/FlowTempo.swift.</summary>
public static class FlowTempo
{
    /// <summary>The beat as heard when the song plays at <paramref name="rate"/>.</summary>
    private static BeatGrid Heard(this BeatGrid grid, double rate) => grid with { Bpm = grid.Bpm * rate, FirstBeat = grid.FirstBeat / rate };

    /// <summary>The song as heard at <paramref name="rate"/>: everything in seconds of listening.</summary>
    private static FlowInfo Heard(this FlowInfo info, double rate) =>
        info with
        {
            Intro = info.Intro?.Heard(rate), Tail = info.Tail?.Heard(rate), Lead = info.Lead / rate, Length = info.Length / rate,
            Place = info.Place?.Heard(rate),
            Sung = info.Sung?.Select(line => new SungLine(line.Start / rate, line.End / rate)).ToList(),
        };

    /// <summary>The song that begins at its own <paramref name="start"/>: its sound counts from there. The beat measured at
    /// its beginning only holds as far as it was measured. Null: as it is.</summary>
    public static FlowInfo StartingAt(this FlowInfo info, double? start)
    {
        if (start is not { } from) return info;
        var intro = info.Intro;
        if (intro is not null)
        {
            // Only the first beats are passed on: the planner would skip ahead to where the music gets going otherwise.
            var count = Math.Min(intro.Energy.Length, Math.Max(0, intro.BeatAtOrAfter(from)) + 20);
            intro = from > intro.TimeOfBeat(intro.Energy.Length - 8) ? null : intro with { Energy = intro.Energy[..count], Bands = intro.Bands is { } bands && bands.Length >= count * 3 ? bands[..(count * 3)] : null };
        }
        return info with { Lead = from, Intro = intro };
    }

    /// <summary>The song that ends at its own <paramref name="end"/>: no beat is known there when it lies before the
    /// measured end. Null: as it is.</summary>
    public static FlowInfo EndingAt(this FlowInfo info, double? end) =>
        end is { } to && info.Tail is { } tail && to < tail.FirstBeat + 8 * tail.Period ? info with { Tail = null } : info;

    /// <summary>A plan made in seconds of listening, in the songs' own seconds again: A's times at A's tempo, B's at B's,
    /// and the rate the speed B's player runs at.</summary>
    private static FlowPlan SongTime(this FlowPlan plan, double rateA, double rateB) => plan with
    {
        OutStart = plan.OutStart * rateA, OutEnd = plan.OutEnd * rateA, Beat = plan.Beat * rateA,
        InStart = plan.InStart * rateB, Rate = plan.Rate * rateB,
    };

    /// <summary><see cref="FlowPlanner.Plan"/> for songs that play at a tempo of their own: beats are matched as they are
    /// heard, <paramref name="aEnd"/> and <paramref name="earliest"/> are in A's own time as ever, and so is the plan (B's
    /// rate is its player's, its own tempo included). At 1x on both sides it is the plain plan.</summary>
    /// <param name="choice">With the places that hold now (<see cref="TransitionPlaces.Fitted"/>): they are met to the ms.</param>
    /// <param name="edges">Where the songs start and end: how long a transition may be at a place, and which end one moved by
    /// beats is counted back from.</param>
    public static FlowPlan? Plan(FlowInfo a, FlowInfo b, double aEnd, TransitionChoice choice, bool effects, double? earliest, double rateA, double rateB,
        IReadOnlyList<FlowRecipe>? recent = null, FlowTaste? taste = null, IReadOnlyList<FlowBlend>? recentBlends = null, FlowEdges? edges = null)
    {
        var pin = FlowPin.Of(choice, edges, b.Length, rateA, rateB);
        var from = edges?.EndFor(choice) ?? aEnd;
        return from != aEnd ? BackFrom(from)?.EndingBy(aEnd) ?? BackFrom(aEnd) : BackFrom(aEnd);

        FlowPlan? BackFrom(double end) => rateA == 1 && rateB == 1
            ? FlowPlanner.Plan(a, b, end, choice, effects, earliest, recent, taste, recentBlends, pin)
            : FlowPlanner.Plan(a.Heard(rateA), b.Heard(rateB), end / rateA, choice, effects, earliest / rateA, recent, taste, recentBlends, pin)?.SongTime(rateA, rateB).At(choice);
    }

    /// <summary>A plan counted back from another end than the song's own (<see cref="FlowEdges.EndFor"/>), over when the song is.
    /// Null: it would begin with the song's last second or later, and not be over by its end (a cut there plays whole, as it always
    /// did).</summary>
    private static FlowPlan? EndingBy(this FlowPlan plan, double aEnd) =>
        plan.OutEnd <= aEnd ? plan : plan.OutStart > aEnd - TransitionPlaces.BeforeEnd ? null : plan with { OutEnd = aEnd };

    /// <summary>The places as they were chosen, not as they come back from another tempo.</summary>
    private static FlowPlan At(this FlowPlan plan, TransitionChoice choice) =>
        choice.HasPlace ? plan with { OutStart = choice.OutAt / 1000.0 ?? plan.OutStart, InStart = choice.InAt / 1000.0 ?? plan.InStart } : plan;

    /// <summary>For the editor: every way Flow Experimental could bring these songs together, the best first, each as it
    /// would play. What to keep for the songs is <see cref="FlowPlan.Kept"/>.</summary>
    public static IReadOnlyList<FlowPlan> Variants(FlowInfo a, FlowInfo b, double aEnd, TransitionChoice choice, bool effects, double rateA, double rateB, FlowTaste taste, FlowEdges? edges = null)
    {
        choice = choice with { Blend = null };
        if (choice is not { Style: TransitionStyle.Auto, Mix: null }) return [];
        var pin = FlowPin.Of(choice, edges, b.Length, rateA, rateB);
        if (edges?.EndFor(choice) is { } from && from != aEnd && BackFrom(from).Select(p => p.EndingBy(aEnd)).OfType<FlowPlan>().ToList() is { Count: > 0 } moved) return moved;
        return BackFrom(aEnd);

        IReadOnlyList<FlowPlan> BackFrom(double end) => rateA == 1 && rateB == 1
            ? FlowComposer.Ranked(a, b, end, choice, effects, null, taste, pin).Plans
            : [.. FlowComposer.Ranked(a.Heard(rateA), b.Heard(rateB), end / rateA, choice, effects, null, taste, pin).Plans.Select(p => p.SongTime(rateA, rateB).At(choice))];
    }

    /// <summary>The rate a player is given for <paramref name="rate"/>: one that bends nobody could hear (0.05 %, 8 ms over a
    /// transition of 16 s) is left out, since any bend at all puts MediaPlayer's sound behind its place
    /// (<see cref="Behind"/>).</summary>
    public static double Playable(double rate) => Math.Abs(rate - 1) <= 0.0005 ? 1 : rate;

    /// <summary>How far (in the song's seconds) what is heard lies behind the place MediaPlayer gives, at
    /// <paramref name="rate"/>. At its own tempo not at all; bent, the sound goes through a time stretcher whose delay the
    /// place leaves out. Measured at what the players hand to Windows, against a player at ×1 (seven rates from ×0.93 to
    /// ×1.04): 48 to 50 ms above ×1, 36 to 40 below. Not allowed for, a song that comes in bent plays that much after the
    /// other one's beat, while every place says it is on it.</summary>
    public static double Behind(double rate) => !(Math.Abs(rate - 1) > 0.000005) ? 0 : (rate > 1 ? 0.049 : 0.038) * rate;

    /// <summary><see cref="FlowPlanner.FallbackFade"/> for songs that play at a tempo of their own.</summary>
    public static FlowPlan? FallbackFade(double aEnd, double earliest, double inStart, double rateA, double rateB) =>
        rateA == 1 && rateB == 1
            ? FlowPlanner.FallbackFade(aEnd, earliest, inStart)
            : FlowPlanner.FallbackFade(aEnd / rateA, earliest / rateA, inStart / rateB)?.SongTime(rateA, rateB);
}
