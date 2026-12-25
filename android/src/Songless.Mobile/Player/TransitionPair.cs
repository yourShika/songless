using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>
/// Two songs as playback plans the transition between them: what was measured of them, where they start and end, each
/// song's own tempo, and the ways that played last. The editor plans and moves the songs with it, so that what it shows is
/// what will be heard (the Windows app's FlowPair). Nothing of the app in it: the core's tests run it.
/// </summary>
internal sealed class TransitionPair(FlowInfo a, FlowInfo b, double end, double rateA, double rateB, bool repeats)
{
    /// <summary>Where the two songs start and end as they play: which chosen places count goes by it.</summary>
    public FlowEdges Edges { get; init; } = new(0, end, 0, b.Length, repeats);

    /// <summary>What is known around a place (s) in the ending (true) or the next song. Null: only the two pieces every song is
    /// measured by.</summary>
    public Func<double?, bool, FlowPlace>? Around { get; init; }

    /// <summary>The ways that played last (<see cref="FlowVariety"/>), as they were when the editor opened: a transition that
    /// begins meanwhile doesn't change what it shows.</summary>
    public IReadOnlyList<FlowRecipe> Recent { get; init; } = [];
    public IReadOnlyList<FlowBlend> RecentBlends { get; init; } = [];

    private FlowPlace At(double? place, bool first) => Around?.Invoke(place, first)
        ?? new((first ? a : b) with { Place = place is { } at ? TransitionPlaces.KnownAt(first ? a : b, at, first) : null }, null, true);

    /// <summary>What is known of a song around the place that counts in it.</summary>
    public FlowPlace At(TransitionChoice choice, bool first) => At((choice.Fitted(Edges) is var held && first ? held.OutAt : held.InAt) / 1000.0, first);

    private (FlowInfo A, FlowInfo B) Infos(TransitionChoice choice) => !choice.HasPlace ? (a, b)
        : (a with { Place = At(choice, true).Info.Place }, b with { Place = At(choice, false).Info.Place });

    /// <param name="taste">Flow Experimental's settings, null for Flow Classic.</param>
    /// <param name="varied">As the next one to play: with the ways that played last. Off to compare two plans.</param>
    public FlowPlan? Plan(TransitionChoice choice, FlowTaste? taste, bool varied = true)
    {
        // (which choices vary is FlowVariety's to say, as in playback: none that was kept, picked or moved)
        varied = varied && FlowVariety.Shared.For(choice, repeats) is not null;
        var held = choice.Fitted(Edges);
        var (from, to) = Infos(choice);
        return FlowTempo.Plan(from, to, end, held, true, null, rateA, rateB, varied ? Recent : null, taste, varied ? RecentBlends : null, Edges)
            // No beat to time it by: a plain fade over the last seconds, as in playback.
            ?? FlowTempo.FallbackFade(end, 0.5, held.InAt / 1000.0 ?? b.Lead, rateA, rateB, held, from, to);
    }

    public IReadOnlyList<FlowPlan> Variants(TransitionChoice choice, FlowTaste taste)
    {
        var (from, to) = Infos(choice);
        return FlowTempo.Variants(from, to, end, choice.Fitted(Edges), true, rateA, rateB, taste, Edges);
    }

    /// <summary>The most beats that fit at its places.</summary>
    public int Longest(TransitionChoice choice, FlowTaste? taste) =>
        Plan(choice with { Beats = TransitionChoice.MostBeats }, taste, varied: false)?.Beats ?? TransitionChoice.MostBeats;

    // MARK: Moving a song

    /// <summary>The beat a song is drawn and moved by: the one at its place, else the one Flow goes by at its end or
    /// start.</summary>
    public BeatGrid? Grid(TransitionChoice choice, bool first)
    {
        var held = choice.Fitted(Edges);
        return (first ? held.OutAt : held.InAt) is { } place ? GridAt(place, first) : first ? a.Tail : b.Intro;
    }

    private BeatGrid? GridAt(int place, bool first)
    {
        var known = At(place / 1000.0, first);
        if (known.IsReady || known.Info.Place is not null) return known.Info.Place;
        // The first small move out of what was measured: that beat still holds until the one there is known.
        return first ? a.Tail is { } tail && place / 1000.0 >= tail.FirstBeat ? tail : null
            : b.Intro is { } intro && place / 1000.0 <= intro.TimeOfBeat(intro.Energy.Length) ? intro : null;
    }

    /// <summary>One beat of a song, in seconds of the ending song: how far a step moves it in the picture.</summary>
    public double Step(TransitionChoice choice, FlowPlan? plan, bool first)
    {
        var beat = Grid(choice, first) is { IsTrusted: true } grid ? grid.Period : 0.5 * (first ? rateA : rateB);
        return first ? beat : beat / (plan?.Rate ?? 1) * rateA;
    }

    /// <summary>The choice with one song at another place, as far as the songs allow; the other one stays where it is, and
    /// neither goes anywhere by itself from then on. Null: the song is too short to choose one.</summary>
    /// <param name="shown">The plan it is moved from: the songs still go together its way, and for as long.</param>
    /// <param name="isKnown">It was made with every beat it needs. Else its way isn't one to keep.</param>
    /// <param name="to">From the place (ms) to the new one.</param>
    public TransitionChoice? Placed(TransitionChoice choice, FlowPlan shown, bool isKnown, bool first, Func<int, int> to)
    {
        // (a place that doesn't hold now, for a start or end set later, isn't where the song is seen)
        var pinned = choice.Fitted(Edges).Pinned(shown);
        if (pinned.Range(Edges, first) is not { } range) return null;
        var from = (first ? pinned.OutAt : pinned.InAt)!.Value;
        var place = Math.Clamp(to(from), range.First, range.Last);
        if (place == from) return choice;
        pinned = first ? pinned with { OutAt = place } : pinned with { InAt = place };
        return isKnown ? shown.WithWay(pinned) : pinned;
    }

    /// <summary><see cref="Placed"/> by whole steps of the song's own beat.</summary>
    public TransitionChoice? Moved(TransitionChoice choice, FlowPlan shown, bool isKnown, bool first, PlaceStep step, int count) =>
        Placed(choice, shown, isKnown, first, place => TransitionPlaces.Moved(place, GridAt(place, first), step, count, first ? rateA : rateB));

    /// <summary>The bar nearest to a place someone let go at, where the song's beat is known; inside the places allowed.</summary>
    public int AtBar(TransitionChoice choice, int place, bool first)
    {
        var grid = At(place / 1000.0, first).Info.Place;
        var bar = TransitionPlaces.AtBar(place, grid);
        if (choice.Range(Edges, first) is not { } range) return place;
        if (bar < range.First) bar = TransitionPlaces.Moved(bar, grid, PlaceStep.Bar, 1);
        if (bar > range.Last) bar = TransitionPlaces.Moved(bar, grid, PlaceStep.Bar, -1);
        return bar >= range.First && bar <= range.Last ? bar : place;
    }

    /// <summary>The way and the length stay, only the places are others: how a plan is shown while the beat there is
    /// measured, or while the finger is still down.</summary>
    public FlowPlan Slid(FlowPlan shown, TransitionChoice choice)
    {
        var held = choice.Fitted(Edges);
        var (outAt, inAt) = (held.OutAt / 1000.0 ?? shown.OutStart, held.InAt / 1000.0 ?? shown.InStart);
        return shown with { OutStart = outAt, OutEnd = Math.Min(outAt + shown.Length, Math.Max(outAt + 0.03, end)), InStart = inAt };
    }

    /// <summary>What one Flow goes on with when the other one is picked: its own picks (<paramref name="picks"/>), at the
    /// places, in the tempo and for the length that were chosen in <paramref name="from"/>.</summary>
    public static TransitionChoice Across(TransitionChoice picks, TransitionChoice from)
    {
        var beats = from.IsAutomaticLength || picks.Style == TransitionStyle.Cut ? picks.Beats : from.Beats;
        // Looked at and back again: as it was.
        if ((picks.OutAt, picks.InAt, picks.OutShift, picks.InShift, picks.Beats, picks.TempoMatch, picks.TempoRate) == (from.OutAt, from.InAt, 0, 0, beats, from.TempoMatch, from.TempoRate)) return picks;
        return picks with
        {
            OutAt = from.OutAt, InAt = from.InAt, OutShift = 0, InShift = 0, Recipe = null, Beats = beats,
            TempoMatch = from.TempoMatch, TempoRate = from.TempoRate,
        };
    }

    /// <summary>What Save keeps: the way the songs go together now, in the Flow it was made with, and at chosen places its
    /// length. Where that found nothing but the plain fade, or they couldn't be measured, it looks again next time, still as
    /// that Flow.</summary>
    /// <param name="isKnown">The plan was made with every beat it needs (<see cref="Placed"/>).</param>
    public static TransitionChoice Kept(TransitionChoice choice, FlowPlan? plan, FlowVersion version, bool isKnown = true)
    {
        if (version == FlowVersion.Classic)
        {
            var classic = choice with { Version = version, Blend = null };
            return plan is not null && isKnown ? plan.WithWay(classic) : classic;
        }
        if (plan is null || !isKnown) return choice with { Version = version };
        return plan.Score is not null ? plan.Kept(choice) : plan.WithWay(choice with { Version = version, Blend = null });
    }

    /// <summary>The next song's tempo as the editor's row has it. While the beat at a new place is measured it counts by the one
    /// known of the song: the number stays, and what is picked by it still meets the beat.</summary>
    public TempoRow Tempo(TransitionChoice choice, FlowPlan? plan)
    {
        var (from, to) = (At(choice, true), At(choice, false));
        return TempoRow.Of(choice.Fitted(Edges), plan, from.IsReady ? from.Info : from.Info with { Place = from.Info.Place ?? a.Tail },
            to.IsReady ? to.Info : to.Info with { Place = to.Info.Place ?? b.Intro }, rateA, rateB);
    }

    /// <summary>How much the next song's tempo is bent to match: against the tempo it has of its own.</summary>
    public double Bend(FlowPlan plan) => plan.Rate / rateB;

    /// <summary>The tempos (as measured) can't be brought together, at the speeds the songs are played at.</summary>
    public static bool TemposTooFar(double? bpmA, double? bpmB, double rateA, double rateB) =>
        bpmA * rateA is { } x && bpmB * rateB is { } y && new[] { 0.5, 1, 2 }.All(m => Math.Abs(x / (y * m) - 1) > FlowPlanner.MaxBend);
}
