using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/FlowChooser.swift: what Automatic does. Both run Fixtures/flow-chooser.json. All
// points are whole numbers so that both apps pick the same.

/// <summary>The ways Automatic brings one song into the next, as a DJ would have them at hand.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FlowRecipe>))]
public enum FlowRecipe
{
    /// <summary>On one beat for a phrase or two, the bass changes hands in the middle.</summary>
    [JsonStringEnumMemberName("blend")] Blend,
    /// <summary>The next song builds up under this one, and its drop takes over.</summary>
    [JsonStringEnumMemberName("drop")] Drop,
    /// <summary>On one beat and short: two songs at full strength.</summary>
    [JsonStringEnumMemberName("quick")] Quick,
    /// <summary>On one beat, highs, middle and bass handed over one after another: two calm songs that sound well together.</summary>
    [JsonStringEnumMemberName("handover")] Handover,
    /// <summary>On one beat, this song sinks under the next one: voices or keys that don't go together.</summary>
    [JsonStringEnumMemberName("wash")] Wash,
    /// <summary>This song thins out to its top, then the next one comes in at full strength on its first beat: tempos too
    /// far apart.</summary>
    [JsonStringEnumMemberName("lift")] Lift,
    /// <summary>This song goes under (its top closes), then the next one comes in at full strength: as <see cref="Lift"/>,
    /// the other way round.</summary>
    [JsonStringEnumMemberName("dive")] Dive,
    /// <summary>This song stops on the next one's first beat, its last sound trails off behind it.</summary>
    [JsonStringEnumMemberName("trail")] Trail,
    /// <summary>This song sinks away while the quiet start of the next one comes up: tempos too far apart.</summary>
    [JsonStringEnumMemberName("sink")] Sink,
    /// <summary>Straight over, from the end of a phrase to the first beat.</summary>
    [JsonStringEnumMemberName("cut")] Cut,
    /// <summary>This song plays out, the next one comes up under its quiet ending.</summary>
    [JsonStringEnumMemberName("playOut")] PlayOut,
}

public static class FlowRecipes
{
    public static readonly FlowRecipe[] All = Enum.GetValues<FlowRecipe>();

    public static string RawValue(this FlowRecipe recipe) => recipe switch
    {
        FlowRecipe.Blend => "blend",
        FlowRecipe.Drop => "drop",
        FlowRecipe.Quick => "quick",
        FlowRecipe.Handover => "handover",
        FlowRecipe.Wash => "wash",
        FlowRecipe.Lift => "lift",
        FlowRecipe.Dive => "dive",
        FlowRecipe.Trail => "trail",
        FlowRecipe.Sink => "sink",
        FlowRecipe.Cut => "cut",
        _ => "playOut",
    };

    /// <summary>The style it belongs to (what the player and the editor know).</summary>
    public static TransitionStyle Style(this FlowRecipe recipe) => recipe switch
    {
        FlowRecipe.Wash or FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Sink => TransitionStyle.Filter,
        FlowRecipe.Trail => TransitionStyle.Echo,
        FlowRecipe.Cut => TransitionStyle.Cut,
        FlowRecipe.PlayOut => TransitionStyle.Fade,
        _ => TransitionStyle.Blend,
    };

    /// <summary>Both songs on one beat: the next one is bent to this one's tempo.</summary>
    public static bool IsMatched(this FlowRecipe recipe) =>
        recipe is FlowRecipe.Blend or FlowRecipe.Drop or FlowRecipe.Quick or FlowRecipe.Handover or FlowRecipe.Wash;

    public static TransitionMix Mix(this FlowRecipe recipe) => recipe switch
    {
        FlowRecipe.Drop => new() { Volume = MixVolume.HardOut, EQ = MixEQ.SwapEnd },
        FlowRecipe.Quick => new() { Volume = MixVolume.QuickIn, EQ = MixEQ.QuickCut, Filter = MixFilter.CloseLate },
        FlowRecipe.Handover => new() { Volume = MixVolume.Even, EQ = MixEQ.Gradual },
        FlowRecipe.Wash => new() { Volume = MixVolume.EarlyLate, EQ = MixEQ.SwapStart, Filter = MixFilter.LowPassOut },
        FlowRecipe.Lift => new() { Volume = MixVolume.HardIn, Filter = MixFilter.HighPassOut },
        FlowRecipe.Dive => new() { Volume = MixVolume.HardIn, Filter = MixFilter.LowPassOut },
        FlowRecipe.Trail => new() { Volume = MixVolume.Overlap, Effect = MixEffect.Trail },
        FlowRecipe.Sink => new() { Volume = MixVolume.Even, Filter = MixFilter.LowPassOut },
        FlowRecipe.Cut or FlowRecipe.PlayOut => new() { Volume = MixVolume.Even },
        _ => TransitionMix.Of(TransitionStyle.Blend),
    };
}

/// <summary>
/// Automatic: every way the two songs could go together (<see cref="FlowRecipe"/>, a length, a bar to begin on) gets points
/// for what it would do to them, and the best one is played. What counts: whether the tempos can be matched, two drum
/// tracks that would run side by side, a hole in the loudness (one song fading away before the other is there), keys that clash, two voices at once, a line cut off, the ends of phrases, quiet
/// endings and build-ups, how much of this song would be lost, and how sure the measured beat is. Ways that are about as
/// good take turns from pair to pair.
/// </summary>
internal static class FlowChooser
{
    /// <param name="Recipe">What to do.</param>
    /// <param name="Start">Beat of A it begins on (B comes in).</param>
    /// <param name="Beats">How long (0: a cut).</param>
    /// <param name="Lead">Beats before <paramref name="Start"/> on which A's filter begins.</param>
    /// <param name="EntryB">Beat of B it comes in on (0 without a beat in B).</param>
    /// <param name="Depth">How far its filters close (<see cref="FlowPlan.Depth"/>).</param>
    /// <param name="EntryAt">Where in B it comes in (s), when that isn't its start and B has no beat to count by.</param>
    /// <param name="Why">What its points are made of, for the log.</param>
    /// <param name="Opens">The next song comes in through a high-pass that opens (<see cref="Opening"/>).</param>
    internal readonly record struct Choice(FlowRecipe Recipe, int Start, int Beats, int Lead, int EntryB, int Points, double Depth = 1, double? EntryAt = null, string? Why = null,
        bool Opens = false);

    /// <summary>What a way's points are made of: the way itself for these songs, the two together (drums, voices), a hole
    /// in the loudness, its length, where this song is left and where the next one comes in.</summary>
    private record struct Parts(int Way, int Together, int Hole, int Length, int Leaving, int Entry, int Turn);

    /// <summary>For looking into a choice: every way weighed, with its points and the points off for a hole.</summary>
    [ThreadStatic] internal static Action<Choice, int>? Trace;
    [ThreadStatic] private static int _lastHole;

    /// <summary>How far the filters of a way may close: all the way, or less where the song would lose too much.</summary>
    private static readonly double[] Depths = [1, 0.7, 0.45];

    /// <summary>Ways whose filters take something away from this song before or while the next one comes.</summary>
    private static bool Filters(FlowRecipe recipe) => recipe is FlowRecipe.Wash or FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Sink;

    /// <summary>Ways the next song may come into through a high-pass that opens, while this one's low-pass closes: the
    /// two hand the bass over instead of running two bass lines side by side.</summary>
    private static bool Opening(FlowRecipe recipe) => recipe == FlowRecipe.Sink;

    /// <summary>The way's parts, the next song opening (<see cref="Choice.Opens"/>) or not.</summary>
    internal static TransitionMix Mix(FlowRecipe recipe, bool opens) =>
        opens && recipe.Mix() is { Filter: MixFilter.LowPassOut } mix ? mix with { Filter = MixFilter.LowPassOutHighPassIn } : recipe.Mix();

    private static readonly (FlowRecipe Recipe, int[] Lengths)[] Ways =
    [
        (FlowRecipe.Blend, [16, 32]), (FlowRecipe.Drop, [8, 16, 32]), (FlowRecipe.Quick, [4, 8]), (FlowRecipe.Handover, [16, 32]),
        (FlowRecipe.Wash, [8, 16]), (FlowRecipe.Lift, [4]), (FlowRecipe.Dive, [4]), (FlowRecipe.Trail, [4]), (FlowRecipe.Sink, [8]), (FlowRecipe.Cut, [0]), (FlowRecipe.PlayOut, [8, 16]),
    ];

    /// <summary>Bars A may be left earlier than its last one.</summary>
    private const int EarlierBars = 16;

    /// <param name="rate">How far B is bent to A's tempo; null: too far apart (or no beat in B). What the listener set instead is
    /// in <paramref name="pin"/> alone: it doesn't change the way.</param>
    /// <param name="onBeat">It is on A's beat whatever way is taken: the listener wants it so.</param>
    /// <param name="beatsOfB">Beats of B that go by on one of A's when matched (half and double time).</param>
    /// <param name="beats">A length someone picked; 0: any.</param>
    /// <param name="effects">Filters can be played (otherwise only ways that need none).</param>
    /// <param name="earliest">A's beat before which nothing may begin.</param>
    /// <returns>Null: nothing fits (too little of A is left, or was measured).</returns>
    /// <param name="recent">The ways Automatic played last, the latest last: one way doesn't come too often, and never three
    /// times in a row.</param>
    /// <param name="pin">Places chosen in the songs: the only beats weighed there, and how long the transition may be. The
    /// music lost by them isn't held against a way; the listener wants it so.</param>
    /// <param name="onlyKept">Nothing but the way kept for them.</param>
    internal static Choice? Choose(FlowInfo a, FlowInfo b, BeatGrid gridA, BeatGrid? gridB, double aEnd, double? rate, double beatsOfB, int beats, bool effects, int? earliest,
        IReadOnlyList<FlowRecipe>? recent = null, FlowPin? pin = null, bool onlyKept = false, bool onBeat = false)
    {
        int? leave = pin?.Out is { } outAt ? FlowPin.Nearest(gridA, outAt) : null;
        var enters = pin?.In is not null;
        var kept = pin?.Recipe;
        var last = gridA.BeatAtOrBefore(aEnd - 0.05);
        // B's start as measured, also where its beat isn't sure: how loud it comes in counts all the same (its beats are
        // then only a measure of time).
        var heardB = gridB ?? ((enters ? b.Place : b.Intro) is { Energy.Length: >= 8 } loose ? loose : null);
        var firstB = enters ? heardB is not null ? FlowPin.Nearest(heardB, pin!.In!.Value) : 0
            : gridB is not null ? gridB.BarStartAtOrAfter(Math.Max(0, gridB.BeatAtOrAfter(b.Lead - 0.02)))
            : heardB is not null ? Math.Max(0, heardB.BeatAtOrAfter(b.Lead - 0.02)) : 0;
        var songA = new Side(gridA, a.Sung, a.Intro, goesOn: leave is not null);
        var songB = heardB is null ? null : new Side(heardB, b.Sung, b.Tail, goesOn: enters);
        var drop = gridB is null ? null : FlowPlanner.DropStart(gridB, Math.Max(0, firstB));
        // Where B gets going after a quiet start nobody sings in: it may come in there.
        var wake = enters ? null : songB?.Wake(firstB);
        var harmony = Harmony(gridA.Chroma, gridB?.Chroma);
        // The same for these two songs every time, different for the next pair.
        var turn = Turn(gridA, gridB, aEnd, pin);
        var bent = rate is { } r ? (int)Math.Round(Math.Abs(r - 1) * 1000, MidpointRounding.AwayFromZero) : 0;
        var shapes = new Dictionary<(FlowRecipe, int, int, double, bool), Shape>();
        var mixed = new double[(16 + 1 + Math.Max(32, beats) + 8) * Steps];
        var parts = default(Parts);
        Choice? best = null;
        foreach (var (recipe, lengths) in Ways)
        {
            if (kept is not null && recipe != kept) continue;
            if (recipe.IsMatched() && (rate is null || songB is null)) continue;
            // The listener wants to hear the two on one beat: not a cut, unless that is the way kept.
            if (recipe == FlowRecipe.Cut && onBeat && kept is null) continue;
            if (recipe == FlowRecipe.Drop && drop is null && kept is null) continue;
            if (!effects && recipe is FlowRecipe.Wash or FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Trail or FlowRecipe.Sink) continue;
            var counts = beats > 0 && recipe != FlowRecipe.Cut ? [beats] : lengths;
            if (pin is not null && recipe != FlowRecipe.Cut)
            {
                var room = pin.Room(aEnd, gridA.Period, recipe.IsMatched() ? rate!.Value : 1, heardB?.TimeOfBeat(firstB) ?? b.Lead);
                counts = beats > 0 ? [Math.Min(beats, room)] : lengths[0] <= room ? [.. lengths.Where(n => n <= room)] : [room];
            }
            foreach (var n in counts)
            {
                if (kept is null && beats > 0 && recipe is FlowRecipe.Cut or FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Trail or FlowRecipe.Quick && beats != 4) continue;
                var lead = recipe switch
                {
                    FlowRecipe.Lift or FlowRecipe.Dive => gridA.Period < 0.5 && (turn >> 24 & 1) == 1 ? 16 : 8,
                    FlowRecipe.Sink => 8,
                    FlowRecipe.Trail => 1,
                    _ => 0,
                };
                // Not from before A's start.
                if (leave is not null) lead = Math.Min(lead, Math.Max(0, (int)Math.Floor((pin!.Out!.Value - pin.StartA) / gridA.Period + 0.001)));
                var before = recipe == FlowRecipe.Drop && drop is { } falls ? falls - (int)(n * beatsOfB) : firstB;
                if (enters)
                {
                    // The drop has to fall on the end from where B comes in.
                    if (recipe == FlowRecipe.Drop && kept is null && Math.Abs(before - firstB) > 1) continue;
                    before = firstB;
                }
                if (before < firstB)
                {
                    if (kept is null) continue;
                    before = firstB;
                }
                foreach (var depth in effects && Filters(recipe) ? Depths : [1.0])
                // Opening the next song only where it keeps two kicks apart (it takes away from its start): as good, it
                // stays closed (weighed first).
                foreach (var opens in effects && Opening(recipe) && songB is not null ? [false, true] : new[] { false })
                {
                    if (!shapes.TryGetValue((recipe, n, lead, depth, opens), out var shape))
                        shapes[(recipe, n, lead, depth, opens)] = shape = Shape.Of(recipe, n, lead, depth, effects, opens);
                    foreach (var entry in recipe != FlowRecipe.Drop && wake is { } later ? [before, later] : new[] { before })
                    {
                        // Coming in later, the next song would run out in the transition.
                        if (pin?.LastB is { } runsOut && entry > firstB && heardB!.TimeOfBeat(entry) + n * gridA.Period * (pin.Pace ?? (recipe.IsMatched() ? rate!.Value : 1)) > runsOut) continue;
                        var latest = leave ?? gridA.BarStartAtOrBefore(last - Math.Max(n, 1));
                        for (var bar = 0; bar <= (leave is null ? EarlierBars : 0); bar++)
                        {
                            var start = latest - bar * 4;
                            if (leave is null && (start - lead < 4 || earliest is { } from && start - lead < from)) break;
                            // A filter closed all the way sounds as it is meant; less only where that loses too much.
                            var variety = Variety(recipe, recent);
                            var points = Points(recipe, start, n, entry, shape, opens) + (depth == 1 ? 1 : 0) + variety;
                            Trace?.Invoke(new Choice(recipe, start, n, lead, entry, points, depth, Opens: opens), _lastHole);
                            // The later one when two are as good: more of the song.
                            if (best is null || points > best.Value.Points)
                                best = new Choice(recipe, start, n, lead, entry, points, depth, gridB is null && entry > firstB ? heardB!.TimeOfBeat(entry) : null,
                                    Explain(recipe, n, depth, opens, start, entry, parts, variety, points), opens);
                        }
                    }
                }
            }
        }
        // The way kept can't be made here (no common beat, no filters): Flow picks another.
        return best is null && kept is not null && !onlyKept ? Choose(a, b, gridA, gridB, aEnd, rate, beatsOfB, beats, effects, earliest, recent, pin! with { Recipe = null }, onBeat: onBeat) : best;

        int Points(FlowRecipe recipe, int start, int n, int entry, Shape shape, bool opens)
        {
            var end = start + n;
            var matched = recipe.IsMatched() || onBeat && songB is not null && recipe != FlowRecipe.Cut;
            // B's beat while A is at beat i of the transition (side by side when they aren't matched).
            int InB(int i) => entry + (int)(i * (matched ? beatsOfB : heardB is null ? 1 : gridA.Period / heardB.Period));
            var points = 0;

            // The two together.
            int drums = 0, voices = 0;
            for (var i = 0; i < n; i++)
            {
                if (songB is null) break;
                var j = InB(i);
                // The next song opening: its kick is held back over the first half.
                if (songA.HasDrums(start + i) && songB.HasDrums(j)) drums += opens && i * 2 < n ? 1 : 2;
                if (songA.IsSung(start + i) && songB.IsSung(j)) voices++;
            }
            drums /= 2;
            var quietA = songA.Level(start, end) < 50;
            var quietB = songB is not null && songB.Level(entry, entry + 8) < 60;
            var strongB = songB is null || songB.Level(entry, entry + 4) >= 65;
            var full = songA.Level(end - 8, end) >= 80 && songB is not null && songB.Level(entry, entry + 8) >= 80;

            switch (recipe)
            {
                case FlowRecipe.Blend:
                    points += 5 + (n == 32 ? -1 : 0) + harmony * (n == 32 ? 2 : 1);
                    if (full) points -= n == 32 ? 4 : 2;
                    if (quietA || quietB) points += 2;
                    if (n == 32 && songB is not null && songA.IsSteady(start, end) && songB.IsSteady(entry, InB(n))) points += 3;
                    if (bent > 50) points -= n == 32 ? 4 : 1;
                    else if (bent > 20 && n == 32) points -= 2;
                    break;
                case FlowRecipe.Drop:
                    points += 9 + (n == 8 ? -2 : 0) + harmony;
                    if (bent > 50 && n == 32) points -= 3;
                    break;
                case FlowRecipe.Quick:
                    points += 4 + (full ? 4 : 0) + (n == 8 ? 2 : 0) + Math.Min(0, harmony);
                    break;
                case FlowRecipe.Handover:
                    points += 3 + harmony * 2 + (n == 32 ? -1 : 0);
                    if (drums * 2 < n) points += 3;
                    if (full) points -= 3;
                    if (bent > 50 && n == 32) points -= 3;
                    break;
                case FlowRecipe.Wash:
                    points += 4 + (harmony < 0 ? 4 : 0) + (voices > 2 ? 2 : 0) + (n == 16 ? -1 : 0);
                    voices /= 2;
                    break;
                case FlowRecipe.Lift:
                    points += 5 + (strongB ? 4 : -4) + (rate is null ? 0 : -5);
                    if (quietA) points -= 3;
                    if (songA.HasDrums(start - 2)) points += 1;
                    // Its filter has nearly taken the drums out.
                    drums = 0;
                    break;
                case FlowRecipe.Dive:
                    points += 5 + (strongB ? 4 : -4) + (rate is null ? 0 : -5);
                    if (quietA) points -= 3;
                    // Out of the deep into a bass.
                    if (songB is not null && songB.HasDrums(entry + 1)) points += 1;
                    drums = 0;
                    break;
                case FlowRecipe.Trail:
                    points += 5 + (strongB ? 4 : -4) + (rate is null ? 0 : -5);
                    // The last word, or the last hit, is what trails off.
                    if (songA.IsSung(start - 1) || songA.IsPhrase(start)) points += 1;
                    drums = 0;
                    break;
                case FlowRecipe.Sink:
                    points += 5 + (quietB ? 3 : strongB ? -2 : 0) + (rate is null ? 0 : -5);
                    break;
                case FlowRecipe.Cut:
                    // Only where it is meant: both at full strength, and bars Flow is sure of.
                    points += full && gridA.BarSure >= 0.7 && gridB?.BarSure >= 0.7 ? 7 : -6;
                    if (rate is not null && harmony < 0) points += 2;
                    if (songA.Section(end) >= 30) points += 2;
                    break;
                case FlowRecipe.PlayOut:
                    points += 2 + (quietA ? 5 : -2) + (n == 16 && !quietB ? -1 : 0);
                    break;
            }
            var way = points;
            // Two drum tracks that aren't on one beat: a train wreck.
            if (!matched) points -= Math.Min(10, drums);
            points -= Math.Min(6, voices / 2);
            var together = points - way;

            // The loudness, as the two would sound together through their filters, against how loud A is before it
            // begins: no hole (one song gone, or filtered away, before the other is there).
            var hole = Hole(Mixed(shape, start, songA, songB, InB, mixed), shape, songA, start, gridA.Period);
            if (Trace is not null) _lastHole = hole;
            points -= hole;
            var length = points;

            // Seconds: long ones tire, hurried ones stumble.
            var seconds = n * gridA.Period;
            if (seconds > 20) points -= 6;
            else if (seconds > 16) points -= 1;
            if (n >= 8 && seconds < 3) points -= 2;
            length = points - length;
            var leaving = points;

            // Where A is left: at the end of a phrase, where its ending begins, not in the middle of a line, and not with
            // much of it still to come.
            var leaves = recipe is FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Trail ? start : end;
            if (songA.IsPhrase(leaves)) points += 2;
            // And the end of a phrase of eight bars, where one was heard.
            if (songA.IsLongPhrase(leaves)) points += 1;
            if (songA.Level(start - 8, start) - songA.Level(start, start + 8) >= 25) points += 2;
            if (songA.IsSung(end - 1) && songA.IsSung(end + 1)) points -= recipe is FlowRecipe.Cut or FlowRecipe.Lift or FlowRecipe.Dive ? 3 : 2;
            if (leave is null) points -= (int)(songA.Loud(end, last) * gridA.Period / 5);
            leaving = points - leaving;
            var entering = points;
            // A line of B that would be skipped.
            if (songB is not null && !enters && songB.IsSungBefore(entry)) points -= 6;
            // Its start skipped (FRAGE-01): by how much of it would be heard. An empty start (silence, a sound or two) costs
            // little, one with music in it a lot: only a song that really begins later is come into later.
            if (songB is not null && entry > firstB)
            {
                int skipped = entry - firstB, heard = songB.Level(firstB, entry);
                points -= 1 + skipped * heard / 200 + (heard > Empty ? skipped * (heard - Empty) / 40 : 0);
            }
            entering = points - entering;

            var turned = turn >> ((int)recipe * 2) & 3;
            parts = new Parts(way, together, hole, length, leaving, entering, turned);
            return points * 2 + turned;
        }
    }

    /// <summary>How loud a start may be (percent of the song's loud part) and still count as empty.</summary>
    private const int Empty = 25;

    /// <summary>Points off for a way heard lately: the last one again, and a way that would have more than a third of the
    /// last ones. Three times in a row only when there is nothing else.</summary>
    internal static int Variety(FlowRecipe recipe, IReadOnlyList<FlowRecipe>? recent)
    {
        if (recent is not { Count: > 0 }) return 0;
        var n = Math.Min(recent.Count, FlowVariety.Remembered);
        if (n >= 2 && recent[^1] == recipe && recent[^2] == recipe) return -1000;
        var points = recent[^1] == recipe ? -6 : 0;
        if (n >= 5)
        {
            var count = 0;
            for (var i = recent.Count - n; i < recent.Count; i++)
                if (recent[i] == recipe) count++;
            var share = (count + 1) * 100 / (n + 1);
            if (share > 30) points -= (share - 30) / 2;
        }
        return points;
    }

    /// <summary>For the log: the way, and what its points are made of.</summary>
    private static string Explain(FlowRecipe recipe, int n, double depth, bool opens, int start, int entry, Parts p, int variety, int points) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{recipe.RawValue()} {n}{(depth < 1 ? $" (filter {depth:0.##})" : "")}{(opens ? " (next opens)" : "")} at beat {start}, in at {entry}: way {p.Way:+0;-0;0}, together {p.Together:+0;-0;0}, hole {-p.Hole:+0;-0;0}, length {p.Length:+0;-0;0}, leaving {p.Leaving:+0;-0;0}, entry {p.Entry:+0;-0;0} (×2), turn {p.Turn}, variety {variety:+0;-0;0} = {points}");

    // MARK: Listening ahead: how the two would sound together

    /// <summary>Steps per beat the sound of a transition is followed by.</summary>
    private const int Steps = 2;

    /// <summary>How much the ear makes of the power of bass, middle and top: fitted to how loud (K weighted, as loudness
    /// is measured) real songs are through Flow's filters.</summary>
    internal static readonly double[] Ear = [0.55, 1, 3.1];

    /// <summary>What a way does to the two songs, step by step from <see cref="From"/> beats before it begins to some
    /// beats after it: their volumes, how much of their bass, middle and top passes their filters, and A's echo.</summary>
    internal sealed class Shape
    {
        public int From;
        public int Count;
        public float[] GainA = [], GainB = [], DryA = [], SendA = [], FeedbackA = [], DelayA = [];
        /// <summary>Per step three values: bass, middle, top.</summary>
        public float[] PassA = [], PassB = [];

        public static Shape Of(FlowRecipe recipe, int n, int lead, double depth, bool effects, bool opens = false)
        {
            var mix = effects ? Mix(recipe, opens) : recipe.Mix().VolumeOnly;
            int from = lead + 1, count = (from + Math.Max(n, 0) + 8) * Steps;
            var shape = new Shape
            {
                From = from, Count = count, GainA = new float[count], GainB = new float[count], DryA = new float[count], SendA = new float[count],
                FeedbackA = new float[count], DelayA = new float[count], PassA = new float[count * 3], PassB = new float[count * 3],
            };
            for (var k = 0; k < count; k++)
            {
                var sp = (k + 0.5) / Steps - from;
                FlowFX a, b;
                if (sp < 0)
                {
                    a = lead > 0 && sp > -lead ? mix.Layers(sp, Math.Max(1, n), 0.5, lead, depth).Fx.A with { Gain = 1 } : FlowFX.Neutral;
                    b = new FlowFX { Gain = 0 };
                }
                else if (sp < n && recipe != FlowRecipe.Cut) (a, b) = mix.Layers(sp, n, 0.5, lead, depth).Fx;
                else (a, b) = (new FlowFX { Gain = 0 }, FlowFX.Neutral);
                (shape.GainA[k], shape.GainB[k], shape.DryA[k]) = (a.Gain, b.Gain, a.Dry);
                (shape.SendA[k], shape.FeedbackA[k], shape.DelayA[k]) = (a.EchoSend, Math.Min(0.85f, a.EchoFeedback), a.EchoDelay / 0.5f);
                for (var band = 0; band < 3; band++)
                {
                    shape.PassA[k * 3 + band] = (float)Pass(a, band);
                    shape.PassB[k * 3 + band] = (float)Pass(b, band);
                }
            }
            return shape;
        }
    }

    /// <summary>How much of a band's power (bass to 150 Hz, middle to 2 kHz, top) passes a song's filters (two stages each,
    /// as <see cref="FlowProcessor"/> runs them).</summary>
    internal static double Pass(FlowFX fx, int band)
    {
        var (low, high) = band switch { 0 => (40.0, 150.0), 1 => (150.0, 2000.0), _ => (2000.0, 12000.0) };
        bool hp = fx.HighPass >= 20, lp = fx.LowPass >= 20 && fx.LowPass <= 19000;
        if (!hp && !lp) return 1;
        double sum = 0;
        const int points = 6;
        for (var i = 0; i < points; i++)
        {
            var f = low * Math.Pow(high / low, (i + 0.5) / points);
            var t = 1.0;
            if (hp) t /= Square(1 + Math.Pow(fx.HighPass / f, 4));
            if (lp) t /= Square(1 + Math.Pow(f / fx.LowPass, 4));
            sum += t;
        }
        return sum / points;

        static double Square(double x) => x * x;
    }

    /// <summary>How loud the two are together at each step of <paramref name="shape"/> (power, 1 = the loud part of a
    /// song), beginning on A's beat <paramref name="start"/>; B's beat at A's beat i of it is <paramref name="inB"/>(i).</summary>
    private static double[] Mixed(Shape shape, int start, Side a, Side? b, Func<int, int> inB, double[] into)
    {
        double echo = 0;
        for (var k = 0; k < shape.Count; k++)
        {
            var beat = (double)k / Steps - shape.From;
            var i = (int)Math.Floor(beat);
            double wetA = 0, heardB = 0;
            for (var band = 0; band < 3; band++)
            {
                wetA += a.Tone(start + i, band) * shape.PassA[k * 3 + band];
                heardB += (b is null ? Side.Typical(band) : b.Tone(i < 0 ? -1 : inB(i), band, hold: true)) * shape.PassB[k * 3 + band];
            }
            // The echo: what goes in, and what of it comes back each repeat (a step against the repeat time).
            if (shape.SendA[k] > 0 || echo > 1e-6)
            {
                var f = shape.FeedbackA[k];
                var keep = shape.DelayA[k] > 0 ? Math.Pow(f * f, 1.0 / Steps / shape.DelayA[k]) : 0;
                echo = echo * keep + shape.SendA[k] * shape.SendA[k] * wetA * (1 - keep) / Math.Max(0.05, 1 - f * f);
            }
            double ga = shape.GainA[k], gb = shape.GainB[k], dry = shape.DryA[k];
            into[k] = ga * ga * (dry * dry * wetA + echo) + gb * gb * heardB;
        }
        return into;
    }

    /// <summary>Points off for a hole: how far the two together fall below how loud A was before it began (dB, as heard
    /// over a second). Up to 3 dB is the music; from 10 on it is a hole.</summary>
    private static int Hole(double[] mixed, Shape shape, Side a, int start, double period)
    {
        // A as it was: the loudness of its beats over the 12 s before (the louder of each two thirds).
        int span = (int)Math.Ceiling(12 / period), count = 0;
        Span<double> levels = stackalloc double[Math.Min(span + 1, 96)];
        for (var i = start - shape.From - span; i <= start - shape.From && count < levels.Length; i++)
        {
            if (i < 0 && !a.GoesOn) continue;
            double power = 0;
            for (var band = 0; band < 3; band++) power += a.Tone(i, band);
            levels[count++] = power;
        }
        if (count < 4) return 0;
        levels[..count].Sort();
        var was = levels[count * 6 / 10];
        if (!(was > 1e-6)) return 0;
        // The quietest second from just before A's filter begins to two seconds after it is over.
        var window = Math.Max(1, (int)Math.Round(Steps / period, MidpointRounding.AwayFromZero));
        double sum = 0, lowest = double.MaxValue;
        var last = Math.Min(shape.Count, shape.Count - (8 - (int)Math.Ceiling(2 / period)) * Steps);
        for (var k = 0; k < last; k++)
        {
            sum += mixed[k];
            if (k >= window) sum -= mixed[k - window];
            if (k >= window - 1) lowest = Math.Min(lowest, sum / window);
        }
        var dip = -10 * Math.Log10(Math.Max(1e-6, lowest) / was);
        if (dip <= 3) return 0;
        return (int)((dip - 3) * 1.2) + (dip > 10 ? 8 : 0) + (dip > 16 ? 12 : 0);
    }

    /// <summary>How well the notes of two songs go together: 1 well, -1 not, 0 in between or not known. The notes alike,
    /// and their keys near on the circle of fifths (<see cref="Camelot"/>): where the notes don't say, the keys do; notes
    /// alike in keys far apart aren't taken for well.</summary>
    internal static int Harmony(byte[]? a, byte[]? b)
    {
        var alike = Alike(a, b);
        if (Key(a) is not { } ka || Key(b) is not { } kb) return alike;
        var steps = Camelot(ka, kb);
        if (alike == 0) return steps <= 1 ? 1 : steps >= 4 ? -1 : 0;
        return alike == 1 && steps >= 3 ? 0 : alike;
    }

    // Krumhansl's key profiles: how much each note belongs to a major and a minor key on C.
    private static readonly double[] MajorKey = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
    private static readonly double[] MinorKey = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];

    /// <summary>The key the notes are most like: its root (0 = C) and whether it is minor; null without notes.</summary>
    internal static (int Root, bool Minor)? Key(byte[]? chroma)
    {
        if (chroma is not { Length: 12 }) return null;
        double mean = 0, spread = 0;
        for (var i = 0; i < 12; i++) mean += chroma[i];
        mean /= 12;
        for (var i = 0; i < 12; i++) spread += (chroma[i] - mean) * (chroma[i] - mean);
        if (!(spread > 0)) return null;
        (int, bool)? key = null;
        var best = double.NegativeInfinity;
        foreach (var minor in new[] { false, true })
        {
            var profile = minor ? MinorKey : MajorKey;
            double pm = 0, pp = 0;
            for (var i = 0; i < 12; i++) pm += profile[i];
            pm /= 12;
            for (var i = 0; i < 12; i++) pp += (profile[i] - pm) * (profile[i] - pm);
            for (var root = 0; root < 12; root++)
            {
                double cov = 0;
                for (var i = 0; i < 12; i++) cov += (profile[(i - root + 12) % 12] - pm) * (chroma[i] - mean);
                var r = cov / Math.Sqrt(pp * spread);
                if (r > best) (best, key) = (r, (root, minor));
            }
        }
        return key;
    }

    /// <summary>How far two keys are on the circle of fifths (a minor key where its relative major is): 0 the same, 1 a
    /// neighbour (they go together), up to 6.</summary>
    internal static int Camelot((int Root, bool Minor) a, (int Root, bool Minor) b)
    {
        static int Place((int Root, bool Minor) k) => (k.Minor ? (k.Root + 3) % 12 : k.Root) * 7 % 12;
        var d = Math.Abs(Place(a) - Place(b));
        return Math.Min(d, 12 - d);
    }

    /// <summary>How alike the notes of two songs are: 1, -1, 0 in between or not known.</summary>
    private static int Alike(byte[]? a, byte[]? b)
    {
        if (a is not { Length: 12 } || b is not { Length: 12 }) return 0;
        long sa = 0, sb = 0, aa = 0, bb = 0, ab = 0;
        for (var i = 0; i < 12; i++)
        {
            sa += a[i];
            sb += b[i];
            aa += a[i] * a[i];
            bb += b[i] * b[i];
            ab += a[i] * b[i];
        }
        double spread = Math.Sqrt((12 * aa - sa * sa) * (double)(12 * bb - sb * sb));
        if (!(spread > 0)) return 0;
        var alike = (12 * ab - sa * sb) / spread;
        return alike >= 0.45 ? 1 : alike <= -0.1 ? -1 : 0;
    }

    /// <summary>A number from the two songs' measurements, for ways that are about as good to take turns.</summary>
    /// <param name="pin">Moved by a hair, or a little longer, two songs with a place still go the same way: neither where A
    /// ends nor where B's beats begin counts then.</param>
    private static int Turn(BeatGrid a, BeatGrid? b, double aEnd, FlowPin? pin)
    {
        uint x = 2166136261;
        void Mix(double value)
        {
            x ^= (uint)(long)Math.Floor(value * 100 + 0.5);
            x *= 16777619;
        }
        Mix(a.Bpm);
        Mix(pin?.Out is null ? aEnd : 0);
        Mix(b?.Bpm ?? 0);
        Mix(pin is null ? b?.FirstBeat ?? 0 : 0);
        x ^= x >> 15;
        x *= 2246822519;
        x ^= x >> 13;
        x *= 3266489917;
        x ^= x >> 16;
        return (int)(x & 0x7FFFFFFF);
    }

    /// <summary>One song's measured piece, as percentages of how loud it usually is.</summary>
    internal sealed class Side
    {
        private readonly int[] _level, _bass;
        private readonly bool[] _sung;
        private readonly int? _phrase, _longPhrase;
        private readonly int _firstSung;

        /// <summary>Per beat the power of its bass, middle and top as the ear weighs them, against the loud part of the
        /// song (where both of its measured pieces count: a quiet start is quiet, not the measure).</summary>
        private readonly float[] _tone;

        /// <summary>The song goes on before and after what was measured, around a place chosen in its middle: as its first beat,
        /// and as its last bars. Else there is nothing.</summary>
        public bool GoesOn { get; }

        public Side(BeatGrid grid, IReadOnlyList<SungLine>? sung, BeatGrid? other, bool goesOn = false)
        {
            GoesOn = goesOn;
            var count = grid.Energy.Length;
            _tone = Tones(grid, other);
            _level = Percent(i => grid.Energy[i], count);
            // Without bands (an older measurement) the loudness has to do.
            _bass = grid.Bands is { } bands && bands.Length >= count * 3 ? Percent(i => bands[i * 3] / 255f * (bands[i * 3] / 255f), count) : _level;
            _sung = new bool[count];
            _firstSung = int.MaxValue;
            foreach (var line in sung ?? [])
            {
                int from = Math.Max(0, grid.BeatAtOrBefore(line.Start)), to = Math.Min(count - 1, grid.BeatAtOrBefore(line.End));
                if (to >= 0 && from < count) _firstSung = Math.Min(_firstSung, from);
                for (var i = from; i <= to; i++) _sung[i] = true;
            }
            _phrase = Phrase(grid, count);
            _longPhrase = LongPhrase(count);
        }

        /// <summary>Bass, middle and top of a song nothing is known of (power, weighed by the ear).</summary>
        public static double Typical(int band) => band switch { 0 => 0.75 * Ear[0], 1 => 0.2 * Ear[1], _ => 0.05 * Ear[2] } / 0.7675;

        private static float[] Tones(BeatGrid grid, BeatGrid? other)
        {
            static bool Banded(BeatGrid g) => g.Bands is { } b && b.Length >= g.Energy.Length * 3;
            static void Fill(BeatGrid g, bool banded, float[] into)
            {
                for (var i = 0; i < g.Energy.Length; i++)
                {
                    if (banded)
                        for (var band = 0; band < 3; band++)
                        {
                            var rms = g.Bands![i * 3 + band] / 255.0 * (g.Bands[i * 3 + band] / 255.0);
                            into[i * 3 + band] = (float)(rms * rms * Ear[band]);
                        }
                    else
                    {
                        var power = (double)g.Energy[i] * g.Energy[i];
                        for (var band = 0; band < 3; band++) into[i * 3 + band] = (float)(power * Typical(band));
                    }
                }
            }
            var banded = Banded(grid);
            var tone = new float[grid.Energy.Length * 3];
            Fill(grid, banded, tone);
            var all = new List<float>(grid.Energy.Length * 2);
            for (var i = 0; i < grid.Energy.Length; i++) all.Add(tone[i * 3] + tone[i * 3 + 1] + tone[i * 3 + 2]);
            if (other is not null && Banded(other) == banded && other.Energy.Length > 0)
            {
                var more = new float[other.Energy.Length * 3];
                Fill(other, banded, more);
                for (var i = 0; i < other.Energy.Length; i++) all.Add(more[i * 3] + more[i * 3 + 1] + more[i * 3 + 2]);
            }
            all.Sort();
            var loud = all.Count == 0 ? 0 : all[all.Count * 3 / 4];
            for (var i = 0; i < tone.Length; i++) tone[i] = loud > 0 ? Math.Min(4, tone[i] / loud) : 0;
            return tone;
        }

        /// <summary>One band of a beat (power against the loud part of the song): 0 outside what was measured, or with
        /// <paramref name="hold"/> after it, as the last bars were.</summary>
        public double Tone(int beat, int band, bool hold = false)
        {
            var count = _tone.Length / 3;
            if (GoesOn) (beat, hold) = (Math.Max(0, beat), true);
            if (beat < 0 || count == 0) return 0;
            if (beat < count) return _tone[beat * 3 + band];
            if (!hold) return 0;
            double sum = 0;
            var from = Math.Max(0, count - 8);
            for (var i = from; i < count; i++) sum += _tone[i * 3 + band];
            return sum / (count - from);
        }

        /// <summary>Each beat against the loud part of the song (the beat louder than three quarters of them).</summary>
        private static int[] Percent(Func<int, float> of, int count)
        {
            if (count == 0) return [];
            var sorted = new float[count];
            for (var i = 0; i < count; i++) sorted[i] = of(i);
            var values = sorted.ToArray();
            Array.Sort(sorted);
            var loud = sorted[count * 3 / 4];
            return [.. values.Select(v => loud > 0 ? (int)Math.Min(200, v / loud * 100) : 0)];
        }

        private int Mean(int[] x, int from, int to)
        {
            if (GoesOn && x.Length > 0 && to > from && (from < 0 || to > x.Length))
            {
                var all = 0;
                for (var i = from; i < to; i++) all += i < 0 ? x[0] : i < x.Length ? x[i] : Mean(x, Math.Max(0, x.Length - 8), x.Length);
                return all / (to - from);
            }
            (from, to) = (Math.Max(0, from), Math.Min(x.Length, to));
            if (to <= from) return 0;
            var sum = 0;
            for (var i = from; i < to; i++) sum += x[i];
            return sum / (to - from);
        }

        public int Level(int from, int to) => Mean(_level, from, to);

        /// <summary>Drums (or a bass line): the bass of this bar is at least half as loud as usual.</summary>
        public bool HasDrums(int beat) => Mean(_bass, beat - 1, beat + 3) >= 45 && Mean(_level, beat - 1, beat + 3) >= 35;

        public int At(int beat) => beat < 0 || beat >= _level.Length ? 0 : _level[beat];


        /// <summary>The first bar at full strength after a start that is quieter by half, at most 16 bars in; null when it
        /// starts strong, or someone sings before.</summary>
        public int? Wake(int first)
        {
            for (var beat = first + 4; beat <= first + 64 && beat + 8 <= _level.Length; beat += 4)
            {
                if (Level(beat, beat + 4) < 75 || Level(beat, beat + 8) < 75) continue;
                // Offered only: what is skipped costs points by how much of it would be heard, a hole where it is kept
                // costs more. So a start that is really quiet is skipped where it would be a hole, and heard elsewhere.
                return Level(first, beat) < 55 && !IsSungBefore(beat) ? beat : null;
            }
            return null;
        }

        public bool IsSung(int beat) => beat >= 0 && beat < _sung.Length && _sung[beat];

        public bool IsSungBefore(int beat) => _firstSung < beat;

        /// <summary>Beats from one to another that are still the song at its usual loudness, not its ending.</summary>
        public int Loud(int from, int to)
        {
            var count = 0;
            for (var i = Math.Max(0, from); i < Math.Min(_level.Length, to); i++)
                if (_level[i] >= 40) count++;
            return count;
        }

        public bool IsSteady(int from, int to)
        {
            if (!GoesOn && (from < 0 || to > _level.Length)) return false;
            int low = int.MaxValue, high = 0;
            for (var i = from; i + 4 <= to; i += 4)
            {
                var bar = Mean(_level, i, i + 4);
                (low, high) = (Math.Min(low, bar), Math.Max(high, bar));
            }
            return high > 0 && low * 10 >= high * 7;
        }

        /// <summary>How much the music changes at this beat, in percent: the two bars after against the two before.</summary>
        public int Section(int beat)
        {
            if (beat < 8 || beat + 8 > _level.Length) return 0;
            int Change(int[] x)
            {
                int before = Mean(x, beat - 8, beat), after = Mean(x, beat, beat + 8), most = Math.Max(before, after);
                return most < 20 ? 0 : Math.Abs(after - before) * 100 / most;
            }
            return Math.Max(Change(_level), Change(_bass));
        }

        /// <summary>The beat a phrase of four bars starts on (0…15), where most of the changes fall; null when they fall
        /// anywhere.</summary>
        private int? Phrase(BeatGrid grid, int count)
        {
            var sums = new int[4];
            for (var i = grid.BarPhase; i < count; i += 4) sums[(i - grid.BarPhase) / 4 % 4] += Section(i);
            var best = 0;
            for (var i = 1; i < 4; i++)
                if (sums[i] > sums[best]) best = i;
            var all = sums[0] + sums[1] + sums[2] + sums[3];
            return sums[best] * 10 >= all * 4 && all > 0 ? grid.BarPhase + best * 4 : null;
        }

        public bool IsPhrase(int beat) => _phrase is { } phrase && ((beat - phrase) % 16 + 16) % 16 == 0;

        /// <summary>The beat a phrase of eight bars starts on (0…31): of every second phrase of four bars, the half where
        /// the music changes more, by a quarter at least; null when it isn't heard.</summary>
        private int? LongPhrase(int count)
        {
            if (_phrase is not { } phrase) return null;
            int even = 0, odd = 0;
            for (var i = phrase % 16; i < count; i += 16)
                if ((i - phrase % 16) / 16 % 2 == 0) even += Section(i);
                else odd += Section(i);
            if (even > 0 && even * 4 >= odd * 5) return phrase % 16;
            if (odd > 0 && odd * 4 >= even * 5) return phrase % 16 + 16;
            return null;
        }

        public bool IsLongPhrase(int beat) => _longPhrase is { } phrase && ((beat - phrase) % 32 + 32) % 32 == 0;
    }
}
