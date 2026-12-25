namespace OpenMusic.Core;

/// <summary>Flow for songs with a tempo or a start and end of their own. Port of Sources/SonglessLogic/Flow/FlowTempo.swift.</summary>
public static class FlowTempo
{
    /// <summary>Windows: how far one player will be ahead of another at <paramref name="at"/>, when it gains
    /// <paramref name="drift"/> a second. The positions tremble by milliseconds: the middle of the
    /// <paramref name="readings"/> (when, and how far ahead then) counts.</summary>
    public static double LeadAt(double at, IReadOnlyList<(double At, double Ahead)> readings, double drift)
    {
        var leads = readings.Select(r => r.Ahead - drift * r.At).Order().ToArray();
        return leads[leads.Length / 2] + drift * at;
    }

    /// <summary>The beat as heard when the song plays at <paramref name="rate"/>.</summary>
    private static BeatGrid Heard(this BeatGrid grid, double rate) => grid with { Bpm = grid.Bpm * rate, FirstBeat = grid.FirstBeat / rate };

    /// <summary>The song as heard at <paramref name="rate"/>: everything in seconds of listening.</summary>
    private static FlowInfo Heard(this FlowInfo info, double rate) =>
        info with
        {
            Intro = info.Intro?.Heard(rate), Tail = info.Tail?.Heard(rate), Lead = info.Lead / rate, Length = info.Length / rate,
            IntroBefore = info.IntroBefore?.Heard(rate), TailBefore = info.TailBefore?.Heard(rate), Place = info.Place?.Heard(rate),
            Sung = info.Sung?.Select(line => new SungLine(line.Start / rate, line.End / rate)).ToList(),
        };

    /// <summary>The song that begins at its own <paramref name="start"/>: its sound counts from there. The beat measured at
    /// its beginning only holds as far as it was measured. Null: as it is.</summary>
    public static FlowInfo StartingAt(this FlowInfo info, double? start)
    {
        return start is { } from ? info with { Lead = from, Intro = Cut(info.Intro, from), IntroBefore = Cut(info.IntroBefore, from) } : info;

        static BeatGrid? Cut(BeatGrid? intro, double from)
        {
            if (intro is null || from > intro.TimeOfBeat(intro.Energy.Length - 8)) return null;
            // Only the first beats are passed on: the planner would skip ahead to where the music gets going otherwise.
            var count = Math.Min(intro.Energy.Length, Math.Max(0, intro.BeatAtOrAfter(from)) + 20);
            return intro with { Energy = intro.Energy[..count], Bands = intro.Bands is { } bands && bands.Length >= count * 3 ? bands[..(count * 3)] : null };
        }
    }

    /// <summary>The song that ends at its own <paramref name="end"/>: no beat is known there when it lies before the
    /// measured end. Null: as it is.</summary>
    public static FlowInfo EndingAt(this FlowInfo info, double? end) =>
        end is { } to && info.Tail is { } tail && to < tail.FirstBeat + 8 * tail.Period ? info with { Tail = null, TailBefore = null } : info;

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
        // Counted on the beats it was moved on, then put on the ones found since.
        if (choice.IsCounted && (a.TailBefore ?? b.IntroBefore) is not null)
            return Plan(a.AsBefore, b.AsBefore, aEnd, choice, effects, earliest, rateA, rateB, recent, taste, recentBlends, edges)?.OnBeatsOf(a, b, aEnd, earliest, rateA, edges);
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

    /// <summary>A plan counted on the songs' beats as they were first found, moved to where they are found now: by no more than half
    /// a beat, and only so far that the two songs' beats meet. The listener put these two songs together by ear, so what still
    /// fits stays: nothing moves where both beats lie elsewhere now, and only the song whose beat does where one of them does.
    /// Halfway between two beats it goes to the one that puts the bars together, else the next song a little later or this one a
    /// little sooner. Nor does anything move before both songs are measured as this version does, or where no beats run
    /// together (a fade by time, two tempos, also when the listener set them so).</summary>
    private static FlowPlan OnBeatsOf(this FlowPlan plan, FlowInfo a, FlowInfo b, double aEnd, double? earliest, double rateA, FlowEdges? edges)
    {
        if (!a.IsCurrent || !b.IsCurrent || a.Tail is not { IsTrusted: true } nowA || b.Intro is not { IsTrusted: true } nowB) return plan;
        BeatGrid wasA = a.TailBefore ?? nowA, wasB = b.IntroBefore ?? nowB;
        if (!wasA.IsTrusted || !wasB.IsTrusted || !Near(nowA.Bpm, wasA.Bpm) || !Near(nowB.Bpm, wasB.Bpm)) return plan;
        var ratio = wasB.Bpm * plan.Rate / (wasA.Bpm * rateA);
        var runs = !plan.RunsFree && (Near(ratio, 1) || Near(ratio, 2) || Near(ratio, 0.5));
        // A cut and an echo go from beat to beat, whatever the tempos.
        var isSudden = plan.Style is TransitionStyle.Cut or TransitionStyle.Echo;
        if (!runs && !isSudden) return plan;
        if (!isSudden)
        {
            // The tempo came out a hair apart as well when the song was measured again.
            double byA = wasA.Bpm / nowA.Bpm, by = wasB.Bpm / nowB.Bpm / byA;
            if (Math.Abs(byA - 1) > 1e-9 || Math.Abs(by - 1) > 1e-9)
                plan = plan with { Rate = plan.Rate * by, Beat = plan.Beat * byA, OutEnd = Math.Min(aEnd, plan.OutStart + plan.Length * byA) };
        }
        // As heard, on the quicker one's beats.
        double beatA = nowA.Period / rateA, beatB = nowB.Period / plan.Rate, beat = Math.Min(beatA, beatB);
        // Within the songs, or no further out than it was.
        double first = Math.Min(Math.Max(edges?.StartA ?? 0, earliest ?? 0), plan.OutStart), last = Math.Max(aEnd, plan.OutEnd), from = Math.Min(edges?.StartB ?? 0, plan.InStart);
        foreach (var outStart in (double[])[plan.OutStart, .. Beats(nowA, beatA, plan.OutStart, later: false, Near(ratio, 1) ? (nowB, plan.InStart) : null)])
        {
            var outEnd = plan.OutEnd + outStart - plan.OutStart;
            // (over when the song is, it may come out a rounding later)
            if (outStart < first || outEnd > last + 1e-6) continue;
            foreach (var inStart in (double[])[plan.InStart, .. Beats(nowB, beatB, plan.InStart, later: true, Near(ratio, 1) ? (nowA, outStart) : null)])
            {
                // How much sooner B's beat comes than A's.
                var apart = Until(nowA, outStart) * beatA - Until(nowB, inStart) * beatB;
                apart -= Math.Round(apart / beat, MidpointRounding.AwayFromZero) * beat;
                // (the half beat is found to a hair only)
                var into = Math.Abs(apart) < 1e-5 ? inStart : inStart - apart * plan.Rate;
                if (Math.Abs(apart) < beat / 8 && into >= from) return plan with { OutStart = outStart, OutEnd = Math.Min(outEnd, last), InStart = into };
            }
        }
        return plan;

        static bool Near(double x, double to) => Math.Abs(x - to) <= to * 0.005;

        // How much of a beat it is from a time to the next beat, 0 on one.
        static double Until(BeatGrid grid, double at) => Math.Ceiling((at - grid.FirstBeat) / grid.Period - 1e-6) - (at - grid.FirstBeat) / grid.Period;

        // The beats a time may go to, the better one first; none when it lies on one.
        double[] Beats(BeatGrid grid, double heard, double at, bool later, (BeatGrid Grid, double At)? other)
        {
            var x = (at - grid.FirstBeat) / grid.Period;
            var before = (int)Math.Floor(x);
            var past = x - before;
            var on = beat / heard / 8;
            if (past < on || past > 1 - on) return [];
            if (past is < 0.4 or > 0.6) return [grid.TimeOfBeat(past < 0.5 ? before : before + 1)];
            static int Bar(BeatGrid g, int beat) => ((beat - g.BarPhase) % 4 + 4) % 4;
            if (other is { } o && Bar(o.Grid, FlowPin.Nearest(o.Grid, o.At)) is var bar)
                later = Bar(grid, before) != bar && (Bar(grid, before + 1) == bar || later);
            double[] both = [grid.TimeOfBeat(before), grid.TimeOfBeat(before + 1)];
            return later ? [both[1], both[0]] : both;
        }
    }

    /// <summary>The places as they were chosen, not as they come back from another tempo.</summary>
    private static FlowPlan At(this FlowPlan plan, TransitionChoice choice) =>
        choice.HasPlace ? plan with { OutStart = choice.OutAt / 1000.0 ?? plan.OutStart, InStart = choice.InAt / 1000.0 ?? plan.InStart } : plan;

    /// <summary>For the editor: every way Flow Experimental could bring these songs together, the best first, each as it
    /// would play. What to keep for the songs is <see cref="FlowPlan.Kept"/>.</summary>
    public static IReadOnlyList<FlowPlan> Variants(FlowInfo a, FlowInfo b, double aEnd, TransitionChoice choice, bool effects, double rateA, double rateB, FlowTaste taste, FlowEdges? edges = null)
    {
        choice = choice with { Blend = null };
        if (choice is not { Style: TransitionStyle.Auto, Mix: null }) return [];
        if (choice.IsCounted && (a.TailBefore ?? b.IntroBefore) is not null)
            return [.. Variants(a.AsBefore, b.AsBefore, aEnd, choice, effects, rateA, rateB, taste, edges).Select(p => p.OnBeatsOf(a, b, aEnd, null, rateA, edges))];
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
    /// other one's beat, while every place says it is on it.
    /// <para>Further from ×1 than Flow bends unasked (a tempo picked for the transition, or a song's own) it is measured by the
    /// clicks of a song that comes in on another one's beat: 54 ms at ×0.714, 55 at ×0.8, 38 at ×1.2, 34 to 37 at ×1.4, each click
    /// up to 6 ms beside that, as the stretcher cuts the sound.</para></summary>
    public static double Behind(double rate) =>
        !(Math.Abs(rate - 1) > 0.000005) ? 0
        : TempoPatience.IsFar(rate, 1) ? 0.0245 + 0.0195 * rate
        : (rate > 1 ? 0.049 : 0.038) * rate;

    /// <summary><see cref="FlowPlanner.FallbackFade"/> for songs that play at a tempo of their own.</summary>
    /// <param name="choice">What is chosen for the two: the next song comes in at the tempo picked there. On the beat only where both
    /// are known (<paramref name="a"/>, <paramref name="b"/>: what is measured of the songs, with the pieces around their
    /// places).</param>
    public static FlowPlan? FallbackFade(double aEnd, double earliest, double inStart, double rateA, double rateB,
        TransitionChoice? choice = null, FlowInfo? a = null, FlowInfo? b = null)
    {
        var pace = choice is null ? default : FlowPace.Of(choice, a, b, rateA, rateB);
        return rateA == 1 && rateB == 1
            ? FlowPlanner.FallbackFade(aEnd, earliest, inStart)?.At(pace)
            : FlowPlanner.FallbackFade(aEnd / rateA, earliest / rateA, inStart / rateB)?.At(pace).SongTime(rateA, rateB);
    }
}
