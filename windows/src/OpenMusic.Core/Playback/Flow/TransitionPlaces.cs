namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/TransitionPlaces.swift: the places someone chose in two songs (STELLE: "any place in
// either song"). Both run Fixtures/transition-places.json.

/// <summary>Where two songs start and end as they play now, each in its own time (s).</summary>
/// <param name="StartA">Where the listener set the ending song to start, else 0.</param>
/// <param name="EndA">Where it ends as it plays now: set by the listener, a looped upload's pass, Skip Silence.</param>
/// <param name="StartB">Where the listener set the next song to start, else 0. Not Skip Silence: a place may be in a quiet start.</param>
/// <param name="EndB">Where it ends, null when that isn't known.</param>
/// <param name="Repeats">Both are the same song.</param>
/// <param name="MovedFrom">The end that moves by beats are counted back from (<see cref="TransitionPlaces.MovedLength"/>), null:
/// <paramref name="EndA"/>.</param>
public readonly record struct FlowEdges(double StartA, double EndA, double StartB, double? EndB, bool Repeats, double? MovedFrom = null)
{
    /// <summary>The end a choice (with the places that hold now) is planned back from. A pair moved by beats has no place of its
    /// own: from another end it would lie on another bar than the one it was moved to.</summary>
    public double EndFor(TransitionChoice choice) => MovedFrom is { } end && choice.IsCounted ? end : EndA;
}

/// <summary>How far one step moves a song in the transition editor.</summary>
public enum PlaceStep
{
    Bar,
    Beat,
    Quarter,
    /// <summary>10 ms, to put two beats on each other by ear.</summary>
    Fine,
}

/// <summary>The rules for places chosen in two songs: which of them count, what has to be measured for them, and how the
/// editor moves them. Nothing here changes what is saved.</summary>
public static class TransitionPlaces
{
    /// <summary>What a place keeps from the songs' edges (s): the next song has to be opened and run up before this one is
    /// left, something has to be left of both, and a song into itself plays a while before it is left again.</summary>
    public const double AfterStart = 5, BeforeEnd = 1, NextBeforeEnd = 5, Round = 10;
    /// <summary>The least that plays of a song after it came into itself, before it is left again (s).</summary>
    internal const double RoundAfterTransition = 8;
    /// <summary>How long the piece measured around a place is, and how far apart such pieces begin (s): neighbouring places
    /// share one, and every app measures the same.</summary>
    public const double Stretch = 60, StretchStep = 15;
    /// <summary>What a piece has before the place at least (s).</summary>
    private const double BeforePlace = 10;
    // Places are whole ms: a limit isn't missed by the last digit of a difference.
    private const double Hair = 1e-6;

    /// <summary>The length a transition moved by beats was made with: until places were kept, the iPhone took a YouTube song to
    /// be as long as the service says, in whole seconds, where it streamed it directly or had kept that file (another device can't
    /// tell, the iPhone can: Swift's <c>movedLength(stated:reported:real:)</c>). Those transitions go on being counted from there on
    /// every device, or the ones that were right on the iPhone would lie a bar off. Null: the real length, as everything else
    /// (a service that says it to the ms is as good as the real one).</summary>
    /// <param name="stated">What the song's stream says, else the song.</param>
    /// <param name="real">How long it really is.</param>
    public static double? MovedLength(double? stated, double? real) =>
        stated is { } said && real is { } length && said > 0 && Math.Abs(said - Math.Round(said)) < 0.0005 && Math.Abs(said - length) is > 0.0005 and <= 2 ? said : null;

    /// <summary>A song time (s) as a place.</summary>
    public static int Ms(double seconds) => (int)Math.Clamp(Math.Round(seconds * 1000, MidpointRounding.AwayFromZero), 0, 86_400_000);

    // MARK: Which places count

    /// <summary><paramref name="choice"/> without the places that don't hold now. Without <see cref="TransitionChoice.OutAt"/>
    /// the transition is Flow's own at the end of the song, without <see cref="TransitionChoice.InAt"/> the next song comes in
    /// where Flow wants, also when moves by beats are still kept beside them (for apps that don't know places). What is saved
    /// stays: a place outside a start or end set later is back when that is taken away.</summary>
    /// <param name="now">Where the ending song is (its own s); null in the editor.</param>
    /// <param name="need">How much of it the start of the next one takes (s).</param>
    /// <param name="passed">Its place was passed (<see cref="PlaceWatch"/>).</param>
    public static TransitionChoice Fitted(this TransitionChoice choice, FlowEdges edges, double? now = null, double need = 0, bool passed = false)
    {
        if (!choice.HasPlace) return choice.Placeless;
        var (outAt, inAt) = (choice.OutAt / 1000.0, choice.InAt / 1000.0);
        if (inAt < edges.StartB - 0.05 - Hair || edges.EndB - inAt < NextBeforeEnd - Hair) inAt = null;
        if (outAt - edges.StartA < AfterStart - Hair || edges.EndA - outAt < BeforeEnd - Hair) outAt = null;
        if (edges.Repeats && outAt - (inAt ?? edges.StartB) < Round - Hair) outAt = null;
        if (passed || outAt < now + need) outAt = null;
        var fitted = choice with
        {
            OutAt = outAt is null ? null : choice.OutAt, InAt = inAt is null ? null : choice.InAt,
            OutShift = choice.OutAt is null ? choice.OutShift : 0, InShift = choice.InAt is null ? choice.InShift : 0,
        };
        return !fitted.HasPlace ? fitted.Placeless : fitted == choice ? choice : fitted;
    }

    // MARK: What is measured

    /// <summary>Where the piece to measure for a place begins (s).</summary>
    /// <param name="length">The song's length, null when it isn't known.</param>
    public static double StretchAt(double place, double? length)
    {
        var start = Math.Floor((place - BeforePlace) / StretchStep) * StretchStep;
        if (length is { } total) start = Math.Min(start, Math.Floor((total - Stretch) / StretchStep) * StretchStep);
        return Math.Max(0, start);
    }

    /// <summary>The beat that is known already around a place: the ending song's from its end, the next one's from its start.
    /// Null: <see cref="StretchAt"/> has to be measured.</summary>
    /// <param name="info">As measured, not cut to where the listener set the song to start or end.</param>
    public static BeatGrid? KnownAt(FlowInfo info, double place, bool leaving) =>
        leaving ? info.Tail is { } tail && place >= tail.FirstBeat + BeforePlace ? tail : null
        : place <= 20 ? info.Intro : null;

    // MARK: Moving them

    /// <summary>The first change of a place in the editor: both songs stay where the transition shown has them, in their own
    /// time, whatever length, style or version comes next. A place chosen before stays as it is.</summary>
    public static TransitionChoice Pinned(this TransitionChoice choice, FlowPlan shown) =>
        choice with { OutAt = choice.OutAt ?? Ms(shown.OutStart), InAt = choice.InAt ?? Ms(shown.InStart), OutShift = 0, InShift = 0 };

    /// <summary>Back to where Flow puts the songs, and to the tempo it gives the next one; length and style stay.</summary>
    public static TransitionChoice Unpinned(this TransitionChoice choice) => choice.WithoutPlaces() with { OutShift = 0, InShift = 0 };

    /// <summary>The place <paramref name="count"/> steps later (negative: earlier). A step by beats keeps what the place is
    /// off its beat; back by as many steps, it is on the same ms again.</summary>
    /// <param name="grid">The song's beat there, as measured. Null, or not trusted: a beat is half a second as heard.</param>
    /// <param name="rate">How fast the song plays.</param>
    public static int Moved(int place, BeatGrid? grid, PlaceStep step, int count, double rate = 1)
    {
        if (step == PlaceStep.Fine) return Within(place + 10L * count);
        var quarters = (long)count * step switch { PlaceStep.Bar => 16, PlaceStep.Beat => 4, _ => 1 };
        if (grid is not { IsTrusted: true, Bpm: > 0 }) return Within(place + (long)Math.Round(quarters * 125 * rate, MidpointRounding.AwayFromZero));
        // Counted on the grid, not from the place: a step rounded to whole ms each time would drift off the beat.
        long At(long quarter) => (long)Math.Round((grid.FirstBeat + quarter * grid.Period / 4) * 1000, MidpointRounding.AwayFromZero);
        var nearest = (long)Math.Floor((place / 1000.0 - grid.FirstBeat) / (grid.Period / 4) + 0.5);
        return Within(At(nearest + quarters) + place - At(nearest));
    }

    /// <summary>The first beat of the bar nearest to a place (letting go of the overview). Without a trusted beat: the place.</summary>
    public static int AtBar(int place, BeatGrid? grid)
    {
        if (grid is not { IsTrusted: true, Bpm: > 0 }) return place;
        var before = grid.BarStartAtOrBefore(grid.BeatAtOrBefore(place / 1000.0));
        double a = grid.TimeOfBeat(before), b = grid.TimeOfBeat(before + 4), at = place / 1000.0;
        return Ms(at - a <= b - at ? a : b);
    }

    private static int Within(long ms) => (int)Math.Clamp(ms, 0, 86_400_000);

    /// <summary>The first and the last place allowed for one song (ms) while the other one's stays. Null: the song is too
    /// short for any.</summary>
    /// <param name="leaving">In the ending song.</param>
    public static (int First, int Last)? Range(this TransitionChoice choice, FlowEdges edges, bool leaving)
    {
        double first, last;
        if (leaving)
        {
            (first, last) = (edges.StartA + AfterStart, edges.EndA - BeforeEnd);
            if (edges.Repeats) first = Math.Max(first, (choice.InAt / 1000.0 ?? edges.StartB) + Round);
        }
        else
        {
            (first, last) = (edges.StartB, (edges.EndB ?? 86_400) - NextBeforeEnd);
            if (edges.Repeats && choice.OutAt is { } outAt) last = Math.Min(last, outAt / 1000.0 - Round);
        }
        // To the whole ms inside.
        int from = (int)Math.Ceiling(Math.Max(0, first) * 1000 - 0.001), to = (int)Math.Floor(Math.Min(86_400, last) * 1000 + 0.001);
        return from <= to ? (from, to) : null;
    }
}

/// <summary>What the planner has to do with places: them and the songs' edges in seconds of listening.</summary>
/// <param name="Out">Where the ending song is left, null: Flow's choice.</param>
/// <param name="In">Where the next one comes in, null: Flow's choice.</param>
/// <param name="StartA">Where the ending song starts.</param>
/// <param name="LastB">Until when the next song may take in the transition, null: not known.</param>
/// <param name="Recipe">Flow Classic's way kept for them.</param>
/// <param name="Pace">What the next song runs at whatever way is taken (<see cref="FlowPace.Set"/>), null: as the way has it.</param>
internal sealed record FlowPin(double? Out, double? In, double StartA, double? LastB, FlowRecipe? Recipe, double? Pace = null)
{
    public FlowPin At(FlowPace pace) => pace.Set == Pace ? this : this with { Pace = pace.Set };

    public static FlowPin? Of(TransitionChoice choice, FlowEdges? edges, double? lengthB, double rateA, double rateB)
    {
        if (!choice.HasPlace) return null;
        var last = (edges is { } e ? e.EndB : lengthB) - TransitionPlaces.BeforeEnd;
        if (edges is { Repeats: true } && choice.OutAt / 1000.0 - TransitionPlaces.RoundAfterTransition is { } again) last = Math.Min(last ?? again, again);
        return new FlowPin(choice.OutAt / 1000.0 / rateA, choice.InAt / 1000.0 / rateB, (edges?.StartA ?? 0) / rateA, last / rateB,
            choice is { Style: TransitionStyle.Auto, Mix: null } ? choice.Recipe : null);
    }

    /// <summary>The whole beats that fit from here before the ending song's end and the next one's: one at least.</summary>
    /// <param name="rate">How fast the next song runs against this one, unless its tempo is set (<see cref="Pace"/>).</param>
    /// <param name="inAt">Where it comes in when that isn't chosen.</param>
    public int Room(double aEnd, double period, double rate, double inAt)
    {
        static int Whole(double beats) => (int)Math.Floor(Math.Clamp(beats, 1, 10_000) + 0.001);
        var room = Out is { } start ? Whole((aEnd - start) / period) : 10_000;
        return LastB is { } last ? Math.Min(room, Whole((last - (In ?? inAt)) / (period * (Pace ?? rate)))) : room;
    }

    /// <summary>The beat of a grid nearest to a time.</summary>
    public static int Nearest(BeatGrid grid, double at) => (int)Math.Floor((at - grid.FirstBeat) / grid.Period + 0.5);

    /// <summary>What a song without a steady beat is counted by: half seconds, the place on the 32nd.</summary>
    public static BeatGrid HalfSeconds(double at) => new() { Bpm = 120, FirstBeat = at - 16 };

    /// <summary>An automatic length out of the ones Flow weighs: the longest up to <paramref name="wanted"/> that fits, else
    /// all there is.</summary>
    public static int Longest(int wanted, int room) => TransitionChoice.BeatOptions.LastOrDefault(n => n <= wanted && n <= room, room);
}

/// <summary>
/// The chosen places as they count while a song plays (<see cref="TransitionPlaces.Fitted"/>, on every tick). One for each
/// player. It remembers one thing: where the song was when the place in it was passed, by a seek, a late start or a next
/// song that wasn't there in time. Flow's own transition at the end follows then, until the song is moved back before it.
/// (Without that it would flicker: how much a start needs changes from tick to tick.)
/// </summary>
public sealed class PlaceWatch
{
    private (string Pair, TransitionChoice Choice, FlowEdges Edges)? _basis;
    private (int? Out, int? In) _held;
    private double? _passedAt;

    /// <summary>The last <see cref="Held"/> gave other places than the one before, in either direction: what was put off or
    /// tried again for them doesn't count any more.</summary>
    public bool Changed { get; private set; }

    /// <summary>The place in the ending song was passed.</summary>
    public bool IsPassed => _passedAt is not null;

    /// <summary>Raised once when a place is passed.</summary>
    public Action? Passed { get; set; }

    /// <param name="pair">The two songs (<see cref="FlowSettings.PairKey"/>).</param>
    /// <param name="now">Where the ending song is (its own s).</param>
    /// <param name="need">How much of it a start takes (s).</param>
    /// <param name="pausing">Only to show the plan in a pause: nothing is remembered, Play looks anew.</param>
    public TransitionChoice Held(string pair, TransitionChoice choice, FlowEdges edges, double now, double need, bool pausing = false)
    {
        var passed = _passedAt is { } at && now >= at - 0.5 && _basis is { } basis && basis.Pair == pair && basis.Choice == choice && SameEdges(basis.Edges, edges);
        var fitted = choice.Fitted(edges, now, need, passed);
        if (pausing) return fitted;
        if (!passed)
        {
            _passedAt = null;
            _basis = (pair, choice, edges);
            // It would hold but for the time.
            if (fitted.OutAt is null && choice.OutAt is not null && choice.Fitted(edges).OutAt is not null)
            {
                _passedAt = now;
                Passed?.Invoke();
            }
        }
        Changed = _held != (fitted.OutAt, fitted.InAt);
        _held = (fitted.OutAt, fitted.InAt);
        return fitted;
    }

    /// <summary>A start at the place was called off, or the next song wasn't there: it counts as passed from
    /// <paramref name="now"/> on. False: none held, it was Flow's own transition.</summary>
    public bool Pass(double now)
    {
        if (_held.Out is null || _passedAt is not null) return false;
        _passedAt = now;
        Passed?.Invoke();
        return true;
    }

    /// <summary>The songs start where they did and this one ends where it did, but for the half second an end moves by when
    /// the length becomes known better. (The next one's end is known only once it is open.)</summary>
    private static bool SameEdges(FlowEdges a, FlowEdges b) =>
        a.StartA == b.StartA && a.StartB == b.StartB && a.Repeats == b.Repeats && Math.Abs(a.EndA - b.EndA) <= 0.5
        && !(a.EndB is { } x && b.EndB is { } y && Math.Abs(x - y) > 0.5);
}
