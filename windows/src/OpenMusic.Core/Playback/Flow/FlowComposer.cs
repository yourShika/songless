using System.Globalization;
using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/FlowComposer.swift: what Flow Experimental does. Both run
// Fixtures/flow-composer.json. All points are whole numbers so that both apps pick the same.

/// <summary>What spoke for a way, for the editor to say in words.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FlowReason>))]
public enum FlowReason
{
    /// <summary>Kept for these two songs.</summary>
    [JsonStringEnumMemberName("kept")] Kept,
    [JsonStringEnumMemberName("sameBeat")] SameBeat,
    [JsonStringEnumMemberName("temposApart")] TemposApart,
    [JsonStringEnumMemberName("noBeat")] NoBeat,
    [JsonStringEnumMemberName("keysFit")] KeysFit,
    [JsonStringEnumMemberName("keysClash")] KeysClash,
    [JsonStringEnumMemberName("bothBass")] BothBass,
    [JsonStringEnumMemberName("voices")] Voices,
    [JsonStringEnumMemberName("quietEnding")] QuietEnding,
    [JsonStringEnumMemberName("quietStart")] QuietStart,
    [JsonStringEnumMemberName("levelsApart")] LevelsApart,
    [JsonStringEnumMemberName("calm")] Calm,
    [JsonStringEnumMemberName("alike")] Alike,
    [JsonStringEnumMemberName("notMeasured")] NotMeasured,
}

/// <summary>
/// Flow Experimental: every way the two songs could go together (<see cref="FlowBlend"/>, a length, a place to begin and
/// one to come in) is played through on what was measured, band by band, and gets points: does the way suit the songs,
/// do two voices, two basses or two drum tracks meet, does the loudness run on, is a line cut off, how much of the songs
/// is lost, how sure is what was measured. The best one is played; of those about as good (<see cref="Margin"/>) the one
/// not heard lately. Never a worse one for the sake of variety.
/// </summary>
internal static class FlowComposer
{
    /// <summary>Steps a beat, and the beats followed before and after a transition.</summary>
    private const int Steps = 2, Before = 4, After = 8;
    /// <summary>Bars this song may be left earlier than its last one.</summary>
    private const int EarlierBars = 16;
    /// <summary>Music with drums or a bass line in fewer of its beats than this (percent) is calm.</summary>
    private const int CalmDrums = 25;
    private static readonly int[] Lengths = [2, 4, 8, 12, 16, 24, 32, 40, 48];

    internal readonly record struct Candidate(FlowBlend Blend, int Start, int Beats, int Entry, bool Matched, FlowScore Score, int Points, bool Alike, string Why);

    /// <summary>For looking into a choice: every way weighed.</summary>
    [ThreadStatic] internal static Action<Candidate>? Trace;

    /// <summary>How long a way may take (s), the furthest a tempo is bent for it (‰, 0: never on one beat).</summary>
    private static (double Least, double Most, int Bend) Range(FlowBlend blend) => blend switch
    {
        FlowBlend.Silk => (3.5, 11, 50),
        FlowBlend.Harmonic => (8, 20, 60),
        FlowBlend.Bass => (4, 12, 60),
        FlowBlend.Floating => (3.5, 12, 0),
        FlowBlend.Layered => (7, 16, 50),
        FlowBlend.Vocal => (3, 11, 50),
        FlowBlend.Outro => (4, 16, 0),
        FlowBlend.Invisible => (1.4, 5, 30),
        FlowBlend.Bridge => (4.5, 12, 50),
        FlowBlend.Rhythm => (3, 9, 60),
        FlowBlend.Separation => (0.9, 3.4, 0),
        _ => (9, 20, 0),
    };

    /// <summary>What a character makes of a way.</summary>
    private static int Liking(FlowCharacter character, FlowBlend blend) => (character, blend) switch
    {
        (FlowCharacter.Natural, FlowBlend.Silk or FlowBlend.Outro or FlowBlend.Invisible) => 2,
        (FlowCharacter.Natural, FlowBlend.Floating or FlowBlend.Vocal) => 1,
        (FlowCharacter.Natural, FlowBlend.Rhythm) => -1,
        (FlowCharacter.Natural, FlowBlend.Layered) => -2,
        (FlowCharacter.Creative, FlowBlend.Layered) => 3,
        (FlowCharacter.Creative, FlowBlend.Rhythm or FlowBlend.Harmonic) => 2,
        (FlowCharacter.Creative, FlowBlend.Bass) => 1,
        (FlowCharacter.Creative, FlowBlend.Silk) => -1,
        (FlowCharacter.Creative, FlowBlend.Invisible) => -3,
        _ => 0,
    };

    /// <summary>How many points a way may be behind the best one and still take its turn.</summary>
    private static int Margin(FlowCharacter character) => character switch { FlowCharacter.Natural => 2, FlowCharacter.Balanced => 3, _ => 5 };

    /// <summary>Only one song has the bass at a time: the way gives it over within a few beats, and the listener lets it.</summary>
    private static bool HandsBassOver(FlowBlend blend, FlowTaste taste) =>
        taste is { BassHandover: true, Intensity: >= 20 } && blend is FlowBlend.Bass or FlowBlend.Harmonic or FlowBlend.Layered or FlowBlend.Vocal or FlowBlend.Rhythm;

    // MARK: The plan

    internal static FlowPlan? Compose(FlowInfo a, FlowInfo b, double aEnd, TransitionChoice choice, bool effects, double? earliest, FlowTaste taste,
        IReadOnlyList<FlowBlend>? recent, FlowPin? pin = null)
    {
        var ranked = Ranked(a, b, aEnd, choice, effects, earliest, taste, pin);
        if (ranked.Plans.Count == 0) return null;
        return ranked.Plans[Pick(ranked.Points, ranked.Plans, Margin(taste.Character), choice.Blend is null ? recent : null)];
    }

    /// <summary>The best one, or of those within <paramref name="margin"/> points of it the one heard longest ago.</summary>
    private static int Pick(IReadOnlyList<int> points, IReadOnlyList<FlowPlan> plans, int margin, IReadOnlyList<FlowBlend>? recent)
    {
        if (recent is not { Count: > 0 }) return 0;
        int best = 0, longest = -1;
        for (var i = 0; i < plans.Count && points[i] >= points[0] - margin; i++)
        {
            var ago = 0;
            while (ago < recent.Count && recent[recent.Count - 1 - ago] != plans[i].Score!.Blend) ago++;
            // Four transitions later it is as good as new.
            if (Math.Min(ago, 4) > longest) (best, longest) = (i, Math.Min(ago, 4));
        }
        return best;
    }

    private sealed record Asked(BeatGrid? Tail, BeatGrid? Intro, BeatGrid? IntroA, BeatGrid? TailB, double Lead, double End, TransitionChoice Choice, bool Effects, int? Earliest, FlowTaste Taste,
        FlowPin? Pin, BeatGrid? PlaceA, BeatGrid? PlaceB);
    private sealed record Answer(Asked Asked, IReadOnlyList<SungLine>? SungA, IReadOnlyList<SungLine>? SungB, List<FlowPlan> Plans, List<int> Points);
    // The engines plan again on every tick until the start: the same question gets the same answer without the work.
    private static readonly List<Answer> Answers = [];

    /// <summary>The best plan of each way that is possible, the best way first.</summary>
    internal static (IReadOnlyList<FlowPlan> Plans, IReadOnlyList<int> Points) Ranked(FlowInfo a, FlowInfo b, double aEnd, TransitionChoice choice, bool effects,
        double? earliest, FlowTaste taste, FlowPin? pin = null)
    {
        // (the time that is left runs on with each tick: its beat is what counts)
        var asked = new Asked(a.Tail, b.Intro, a.Intro, b.Tail, b.Lead, aEnd, choice, effects, earliest is { } from ? Work.Count(a, aEnd, pin).BeatAtOrAfter(from) : null, taste, pin, a.Place, b.Place);
        static bool Same(IReadOnlyList<SungLine>? x, IReadOnlyList<SungLine>? y) => ReferenceEquals(x, y) || x is not null && y is not null && x.SequenceEqual(y);
        if (Trace is null)
            lock (Answers)
                foreach (var known in Answers)
                    if (known.Asked == asked && Same(known.SungA, a.Sung) && Same(known.SungB, b.Sung)) return (known.Plans, known.Points);
        var (plans, points) = new Work(a, b, aEnd, choice, effects, earliest, taste, pin).Run();
        lock (Answers)
        {
            if (Answers.Count >= 6) Answers.RemoveAt(0);
            Answers.Add(new Answer(asked, a.Sung, b.Sung, plans, points));
        }
        return (plans, points);
    }

    /// <summary>A way's score for a transition of <paramref name="n"/> beats, <paramref name="seconds"/> long.</summary>
    /// <param name="pivot">Where the middle changes hands (0…1), for the way that asks for it.</param>
    /// <param name="apart">How much louder this song is than the next (dB).</param>
    internal static FlowScore Make(FlowBlend blend, int n, double seconds, double pivot, double apart, FlowTaste taste, bool effects)
    {
        static FlowTurn T(double at, double width) => new(at, width);
        var s = blend switch
        {
            FlowBlend.Silk => new FlowScore(blend, T(0.55, 0.2), T(0.5, 0.32), T(0.5, 0.4), T(0.47, 0.42), T(0.44, 0.44)),
            FlowBlend.Harmonic => new(blend, T(0.5, 0.12), T(0.52, 0.34), T(0.5, 0.45), T(0.45, 0.42), T(0.4, 0.4)) { Under = 0.25, Narrow = 0.15 },
            FlowBlend.Bass => new(blend, T(0.55, 0.12), T(0.46, 0.3), T(0.42, 0.36), T(0.36, 0.34), T(0.3, 0.3)),
            FlowBlend.Floating => new(blend, T(0.6, 0.2), T(0.6, 0.28), T(0.55, 0.36), T(0.5, 0.4), T(0.45, 0.42)) { Gap = -0.06, Under = 0.2, Room = 0.5, Narrow = 0.3 },
            FlowBlend.Layered => new(blend, T(0.76, 0.06), T(0.62, 0.16), T(0.5, 0.18), T(0.34, 0.2), T(0.2, 0.2)),
            FlowBlend.Vocal => new(blend, T(pivot + 0.05, 0.1), T(pivot, 0.2), T(pivot, 0.14), T(pivot, 0.16), T(pivot - 0.12, 0.3)),
            FlowBlend.Outro => new(blend, T(0.55, 0.3), T(0.55, 0.32), T(0.55, 0.34), T(0.52, 0.34), T(0.5, 0.34)) { Gap = 0.24 },
            FlowBlend.Invisible => new(blend, T(0.5, 0.5), T(0.5, 0.5), T(0.5, 0.5), T(0.5, 0.5), T(0.5, 0.5)),
            FlowBlend.Bridge => new(blend, T(0.6, 0.16), T(0.58, 0.28), T(0.55, 0.34), T(0.52, 0.36), T(0.5, 0.38)),
            FlowBlend.Rhythm => new(blend, T(0.5, 0.05), T(0.5, 0.12), T(0.48, 0.24), T(0.34, 0.28), T(0.28, 0.28)),
            FlowBlend.Separation => new(blend, T(0.46, 0.24), T(0.48, 0.28), T(0.5, 0.3), T(0.5, 0.3), T(0.5, 0.3)) { Gap = -0.16, Room = 0.6 },
            _ => new(blend, T(0.52, 0.36), T(0.5, 0.42), T(0.5, 0.46), T(0.46, 0.44), T(0.42, 0.42)) { Room = 0.3, Narrow = 0.2 },
        };
        // The bass on a bar, and as quickly as the way wants it (beats each way).
        double beats = Math.Max(1, n), handover = blend switch { FlowBlend.Rhythm => 0.4, FlowBlend.Layered => 0.75, FlowBlend.Vocal => 1.5, FlowBlend.Bass or FlowBlend.Harmonic => 2, _ => 0 };
        if (n >= 8) s = s with { Bass = s.Bass with { At = Math.Round(s.Bass.At * n / 4, MidpointRounding.AwayFromZero) * 4 / beats } };
        if (handover > 0) s = s with { Bass = s.Bass with { Width = handover / beats } };

        // As far apart as the listener wants the bands.
        var strength = Math.Clamp(taste.Intensity, 0, 100) / 100.0;
        double apartness = Math.Min(1, strength * 1.6), bass = taste.BassHandover ? Math.Min(1, strength * 5) : 0;
        FlowTurn Of(FlowTurn turn, double part) => s.Mid.Toward(turn, part);
        s = s with
        {
            Bass = Of(s.Bass, bass), LowMid = Of(s.LowMid, apartness), Presence = Of(s.Presence, apartness), Air = Of(s.Air, apartness),
            Under = s.Under * apartness, Room = s.Room * strength, Narrow = s.Narrow * strength,
        };
        if (blend == FlowBlend.Bridge)
        {
            var part = Math.Pow(10, -Math.Min(10, Math.Abs(apart)) * 0.6 / 20);
            s = apart > 0 ? s with { Settle = part } : s with { Rise = part };
        }
        if (!effects) s = s.VolumeOnly;
        // The room dies away before the song is stopped.
        if (seconds < 1.5) s = s with { Room = 0 };
        var end = DiesAway(s.Room, seconds);
        return s with { Bass = s.Bass.Within(s.Gap, end), LowMid = s.LowMid.Within(s.Gap, end), Mid = s.Mid.Within(s.Gap, end), Presence = s.Presence.Within(s.Gap, end), Air = s.Air.Within(s.Gap, end) };
    }

    /// <summary>Until when all of this song is gone (0…1), so that its room has died away by the end.</summary>
    private static double DiesAway(double room, double seconds) => room > 0 ? 1 - Math.Min(0.4, 0.6 / seconds) : 1;

    /// <summary>One pair of songs being looked at.</summary>
    private sealed class Work
    {
        private readonly FlowInfo _a, _b;
        private readonly TransitionChoice _choice;
        private readonly FlowTaste _taste;
        private readonly bool _effects, _knownA, _barsA;
        private readonly double _aEnd;
        private readonly BeatGrid _gridA;
        private readonly BeatGrid? _gridB, _heardB;
        private readonly FlowChooser.Side _songA;
        private readonly FlowChooser.Side? _songB;
        private readonly int _last, _firstB, _harmony, _bent;
        private readonly int? _earliest;
        private readonly double? _rate;
        private readonly double _beatsOfB;
        private readonly FlowPace _pace;
        /// <summary>The one's end and the other's start are calm. Whether they are where the songs meet: <see cref="IsCalm"/>.</summary>
        private readonly bool _calm;
        private readonly FlowPin? _pin;
        /// <summary>This song's beat at the place chosen in it.</summary>
        private readonly int? _leave;
        /// <summary>The next song's place is chosen: <see cref="_firstB"/> is the beat there.</summary>
        private readonly bool _enters;
        private FlowBlend? _kept;

        public Work(FlowInfo a, FlowInfo b, double aEnd, TransitionChoice choice, bool effects, double? earliest, FlowTaste taste, FlowPin? pin)
        {
            _enters = pin?.In is not null;
            (_a, _b, _aEnd, _choice, _effects, _taste, _kept) = (a, b, aEnd, choice, effects, taste, choice.Blend);
            _knownA = IsMeasured(a, aEnd, pin);
            _gridA = Count(a, aEnd, pin);
            _leave = pin?.Out is { } outAt ? FlowPin.Nearest(_gridA, outAt) : null;
            _barsA = _knownA && _gridA.IsTrusted;
            var startB = _enters ? b.Place : b.Intro;
            _gridB = startB is { IsTrusted: true } sure ? sure : null;
            _heardB = _gridB ?? (startB is { Energy.Length: >= 8 } loose ? loose : null);
            _firstB = _enters ? _heardB is null ? 0 : FlowPin.Nearest(_heardB, pin!.In!.Value)
                : _gridB is not null ? _gridB.BarStartAtOrAfter(Math.Max(0, _gridB.BeatAtOrAfter(b.Lead - 0.02)))
                : _heardB is not null ? Math.Max(0, _heardB.BeatAtOrAfter(b.Lead - 0.02)) : 0;
            _songA = new FlowChooser.Side(_gridA, a.Sung, a.Intro, goesOn: _leave is not null);
            _songB = _heardB is null ? null : new FlowChooser.Side(_heardB, b.Sung, b.Tail, goesOn: _enters);
            _last = _gridA.BeatAtOrBefore(aEnd - 0.05);
            _earliest = earliest is { } from ? _gridA.BeatAtOrAfter(from) : null;
            _harmony = taste.Harmony ? FlowChooser.Harmony(_knownA ? _gridA.Chroma : null, _heardB?.Chroma) : 0;
            _pace = FlowPace.Of(choice, _barsA ? _gridA : null, _gridB);
            (_rate, _beatsOfB, _pin) = (_pace.Match, _pace.BeatsOfB, pin?.At(_pace));
            _bent = _rate is { } bend ? (int)Math.Round(Math.Abs(bend - 1) * 1000, MidpointRounding.AwayFromZero) : 0;
            _calm = _knownA && _songB is not null && DrumsA() < CalmDrums && Drums(_songB, _firstB, _firstB + 32) < CalmDrums;
        }

        private static bool IsMeasured(FlowInfo a, double aEnd, FlowPin? pin) => pin?.Out is not null ? a.Place is { Energy.Length: >= 16 }
            : a.Tail is { Energy.Length: >= 16 } grid && grid.TimeOfBeat(grid.Energy.Length) > aEnd - 12;

        /// <summary>What this song's beats are counted by, at its end or at the place chosen in it. Not measured: half seconds.</summary>
        internal static BeatGrid Count(FlowInfo a, double aEnd, FlowPin? pin) =>
            IsMeasured(a, aEnd, pin) ? (pin?.Out is null ? a.Tail : a.Place)!
            : pin?.Out is { } at ? FlowPin.HalfSeconds(at) : new BeatGrid { Bpm = 120, FirstBeat = Math.Max(0, aEnd - 60) };

        /// <summary>Drums where this song is left: in its last 32 beats, or the 32 from the place on.</summary>
        private int DrumsA() => _leave is { } from ? Drums(_songA, from, from + 32) : Drums(_songA, _last - 32, _last);

        /// <summary>The next song's beat <paramref name="i"/> beats of this one's after <paramref name="into"/>.</summary>
        private int InB(int into, double i, bool matched) => into + (int)Math.Floor(i * (matched ? _beatsOfB : _heardB is null ? 1 : _gridA.Period / _heardB.Period));

        /// <summary>Neither song has a beat to speak of while both play. A quiet ending alone doesn't make a song calm: a
        /// long transition begins before it, over its drums.</summary>
        private bool IsCalm(int start, int n, int into, bool matched) =>
            _calm && Drums(_songA, start, start + n) < CalmDrums && Drums(_songB!, into, InB(into, n, matched)) < CalmDrums;

        /// <summary>In how many of these beats there are drums or a bass line, in percent.</summary>
        private static int Drums(FlowChooser.Side side, int from, int to)
        {
            var count = 0;
            for (var i = from; i < to; i++) if (side.HasDrums(i)) count++;
            return count * 100 / Math.Max(1, to - from);
        }

        private double ToneA(int beat, int band) => _knownA ? _songA.Tone(beat, band) : beat <= _last ? FlowChooser.Side.Typical(band) : 0;
        private double ToneB(int beat, int band) => _songB is null ? beat < 0 ? 0 : FlowChooser.Side.Typical(band) : _songB.Tone(beat, band, hold: true);

        /// <summary>The mean loudness (power, 1 the loud part) of some beats.</summary>
        private static double Power(Func<int, int, double> tone, int from, int to)
        {
            double sum = 0;
            for (var i = from; i < to; i++) for (var band = 0; band < 3; band++) sum += tone(i, band);
            return sum / Math.Max(1, to - from);
        }

        /// <summary>How loud a song is around there when it plays on (dB): its louder stretches, not a break or its last bars.</summary>
        private static double Usual(Func<int, int, double> tone, int from, int to)
        {
            var levels = new List<double>();
            for (var i = Math.Max(0, from); i + 4 <= to; i += 4) levels.Add(Db(Power(tone, i, i + 4)));
            if (levels.Count == 0) return Db(Power(tone, from, to));
            levels.Sort();
            return levels[(int)(levels.Count * 0.7)];
        }

        private static double Db(double power) => 10 * Math.Log10(Math.Max(1e-5, power));

        public (List<FlowPlan>, List<int>) Run()
        {
            var best = new Dictionary<FlowBlend, Candidate>();
            // A length the listener asked for that no way can have here gives way.
            if (_kept is { } kept)
            {
                // As it was weighed among the others first, so that it plays as the editor showed it; then with any length,
                // then also where Flow wouldn't have thought of it.
                Weigh(kept, true, best);
                if (best.Count == 0) Weigh(kept, false, best);
                if (best.Count == 0) Weigh(kept, false, best, asked: true);
                if (best.Count == 0 && _leave is not null) Weigh(kept, false, best, asked: true, shorter: true);
                // Not possible with these songs (no line to change hands around, too little time left): Flow picks.
                if (best.Count == 0) _kept = null;
            }
            for (var round = 0; round < 2 && best.Count == 0; round++)
                foreach (var blend in FlowBlends.All) Weigh(blend, round == 0, best);
            // Too little is left from the place for any way as long as it wants to be: as much as there is.
            if (best.Count == 0 && _leave is not null)
                foreach (var blend in FlowBlends.All) Weigh(blend, false, best, shorter: true);
            var ranked = best.Values.OrderByDescending(c => c.Points).ThenBy(c => c.Blend).ToList();
            return ([.. ranked.Select(PlanOf)], [.. ranked.Select(c => c.Points)]);
        }

        private void Weigh(FlowBlend blend, bool strict, Dictionary<FlowBlend, Candidate> best, bool asked = false, bool shorter = false)
        {
            var (least, most, bend) = Range(blend);
            // On one beat because the listener wants it, any way is, as with two songs of one tempo.
            var matched = _rate is not null && _songB is not null && (_pace.IsAsked || _bent <= bend);
            if (!asked)
            {
                if (blend is FlowBlend.Harmonic && !(matched && _harmony > 0)) return;
                if (blend is FlowBlend.Rhythm && !(matched && DrumsA() >= 40 && Drums(_songB!, _firstB, _firstB + 32) >= 40)) return;
                if (blend is FlowBlend.Layered && !(matched || _calm)) return;
                if (blend is FlowBlend.Ambient && !_calm) return;
                if (blend is FlowBlend.Vocal && _a.Sung is null && _b.Sung is null) return;
                // Nothing to hand over apart from each other.
                if (!_effects && blend is FlowBlend.Bass or FlowBlend.Layered or FlowBlend.Vocal) return;
                // Nor when the listener wants the bands together, or the bass with them (a way they kept plays, as long as ever).
                if (_kept is null && (_taste.Intensity <= 0 && blend is FlowBlend.Bass or FlowBlend.Layered || !_taste.BassHandover && blend is FlowBlend.Bass)) return;
            }
            var (wantLeast, wantMost) = !strict ? (0, 60) : _taste.Length switch
            {
                FlowLength.Short => (0, 4), FlowLength.Medium => (4, 10), FlowLength.Long => (9, 24), _ => (0.0, 60.0),
            };
            var entries = Entries();
            foreach (var n in Counts(matched, shorter))
            {
                var seconds = n * _gridA.Period;
                if (_choice.IsAutomaticLength && !shorter && (seconds < least || seconds > most || seconds < wantLeast || seconds > wantMost)) continue;
                var shapes = new Dictionary<(int Pivot, int Apart), Shape>();
                var latest = _leave ?? (_barsA ? _gridA.BarStartAtOrBefore(_last - n) : _last - n);
                for (var bar = 0; bar <= (_leave is null ? EarlierBars : 0); bar++)
                {
                    var start = latest - bar * 4;
                    if (_leave is null && (start < Before || _earliest is { } from && start < from)) break;
                    var pivot = blend == FlowBlend.Vocal ? Pivot(start, n) : 0;
                    // Kept for songs with a place it goes the same way where the lyrics aren't loaded.
                    if (_pin is not null && _kept == FlowBlend.Vocal) pivot ??= n / 2;
                    if (pivot is not { } at) continue;
                    foreach (var (entry, early) in entries)
                    {
                        // An entry that is meant to arrive as this song leaves.
                        var into = early ? entry - (int)(n * (matched ? _beatsOfB : _heardB is null ? 1 : _gridA.Period / _heardB.Period)) : entry;
                        if (early && _gridB is not null) into = _gridB.BarStartAtOrAfter(into);
                        if (into < _firstB) continue;
                        // Coming in later, the next song would run out in the transition.
                        if (into > _firstB && _pin?.LastB is { } runsOut && _heardB!.TimeOfBeat(into) + seconds * (_pin.Pace ?? (matched ? _rate!.Value : 1)) > runsOut) continue;
                        if (!asked && (blend == FlowBlend.Ambient || blend == FlowBlend.Layered && !matched) && !IsCalm(start, n, into, matched)) continue;
                        var endB = InB(into, n, matched);
                        double levelA = Db(Power(ToneA, start - 8, start)), levelB = Db(Power(ToneB, endB, endB + 8));
                        var apart = levelA - levelB;
                        if (blend == FlowBlend.Bridge && Math.Abs(apart) < 4 && !asked) continue;
                        var key = (at, blend == FlowBlend.Bridge ? (int)Math.Round(Math.Clamp(apart, -10, 10), MidpointRounding.AwayFromZero) : 0);
                        if (!shapes.TryGetValue(key, out var shape)) shapes[key] = shape = new Shape(Make(blend, n, seconds, (double)at / n, key.Item2, _taste, _effects), n);
                        var (points, ease, alike, why) = Points(blend, start, n, into, matched, shape, i => InB(into, i, matched), levelA, levelB);
                        var candidate = new Candidate(blend, start, n, into, matched, ease > 0 ? shape.Score with { Ease = ease } : shape.Score, points, alike, why);
                        Trace?.Invoke(candidate);
                        // The later one when two are as good: more of the song.
                        if (!best.TryGetValue(blend, out var was) || points > was.Points) best[blend] = candidate;
                    }
                }
            }
        }

        /// <summary>The lengths to weigh: with a place, only what fits there.</summary>
        private IEnumerable<int> Counts(bool matched, bool all)
        {
            var room = _pin?.Room(_aEnd, _gridA.Period, matched ? _rate!.Value : 1, _heardB?.TimeOfBeat(_firstB) ?? _b.Lead) ?? int.MaxValue;
            if (all) return [Math.Min(room, _choice.IsAutomaticLength ? Lengths[^1] : _choice.Beats)];
            if (_choice.IsAutomaticLength) return Lengths.Where(n => n <= room);
            // At its end, one that isn't among the lengths of old takes what was measured.
            var most = _leave is not null || _choice.KnownBeats == _choice.Beats ? _choice.Beats : Math.Max(1, _last - Before - 4);
            return [Math.Min(Math.Min(_choice.Beats, most), room)];
        }

        /// <summary>Where the next song may come in: its start, and where it gets going after a quiet one, at once or as
        /// this song leaves.</summary>
        private List<(int Entry, bool Early)> Entries()
        {
            var entries = new List<(int, bool)> { (_firstB, false) };
            if (_songB is null || _enters) return entries;
            if (_songB.Wake(_firstB) is { } wake)
            {
                entries.Add((wake, true));
                entries.Add((wake, false));
            }
            if (_gridB is not null && FlowPlanner.DropStart(_gridB, _firstB) is { } drop && drop != _songB.Wake(_firstB)) entries.Add((drop, true));
            return entries;
        }

        /// <summary>The beat of the transition where the middle changes hands: after this song's last line in it, else
        /// before the next one's first. Null: nobody sings there.</summary>
        private int? Pivot(int start, int n)
        {
            for (var i = n - 1; i >= 0; i--)
                if (_songA.IsSung(start + i)) return Math.Clamp(i + 2, (int)(n * 0.25), (int)(n * 0.72));
            if (_songB is null) return null;
            for (var i = 0; i < n; i++)
                if (_songB.IsSung(_firstB + i)) return Math.Clamp(i - 1, (int)(n * 0.3), (int)(n * 0.72));
            return null;
        }

        /// <summary>How loud each band is through a score, step by step.</summary>
        private sealed class Shape
        {
            public readonly FlowScore Score;
            /// <summary>Power per step of bass, middle and top.</summary>
            public readonly double[] A, B;
            public readonly int Count;

            public Shape(FlowScore score, int n)
            {
                Score = score;
                Count = (Before + n + After) * Steps;
                (A, B) = (new double[Count * 3], new double[Count * 3]);
                for (var k = 0; k < Count; k++)
                {
                    var p = ((k + 0.5) / Steps - Before) / Math.Max(1, n);
                    for (var band = 0; band < 3; band++)
                    {
                        A[k * 3 + band] = p <= 0 ? 1 : p >= 1 ? 0 : Mean(band, i => score.LevelA(i, p));
                        B[k * 3 + band] = p <= 0 ? 0 : p >= 1 ? 1 : Mean(band, i => score.LevelB(i, p));
                    }
                }
            }

            /// <summary>The score's five bands as the three that are measured.</summary>
            private static double Mean(int band, Func<int, double> level)
            {
                static double Sq(double x) => x * x;
                return band switch { 0 => Sq(level(0)), 1 => 0.45 * Sq(level(1)) + 0.55 * Sq(level(2)), _ => 0.6 * Sq(level(3)) + 0.4 * Sq(level(4)) };
            }
        }

        private (int Points, double Ease, bool Alike, string Why) Points(FlowBlend blend, int start, int n, int entry, bool matched, Shape shape, Func<double, int> inB, double levelA, double levelB)
        {
            double period = _gridA.Period, seconds = n * period, step = period / Steps;
            var end = start + n;
            bool bassA = _knownA && Drums(_songA, start, end) >= 40, bassB = _songB is not null && Drums(_songB, entry, inB(n)) >= 40;
            var apart = Math.Abs(levelA - levelB);
            // This song before its last quarter of an hour of loudness: a quiet ending.
            bool quietA = _knownA && _songA.Level(start, end) < 50, quietB = _songB is not null && _songB.Level(entry, inB(n)) < 55;
            var bright = _songB is null || !_knownA ? 0 : Math.Abs(Brightness(ToneA, start - 8, start) - Brightness(ToneB, inB(n), inB(n) + 8));
            var alike = _knownA && _songB is not null && apart < 3.5 && bright < 0.12 && _harmony >= 0;

            // Does the way suit the two?
            var way = blend switch
            {
                FlowBlend.Silk => 6 + (alike ? 3 : 0) + (bassA && bassB && !matched ? -3 : 0),
                FlowBlend.Harmonic => 9 + (_songA.IsSteady(start, end) ? 2 : 0) + (quietA || quietB ? 1 : 0),
                FlowBlend.Bass => bassA && bassB ? 9 : bassA || bassB ? 5 : 0,
                FlowBlend.Floating => 5 + (quietB ? 3 : 0) + (quietA ? 2 : 0) + (matched ? -2 : 0),
                FlowBlend.Layered => 7 + (_harmony > 0 ? 2 : _harmony < 0 ? -3 : 0),
                FlowBlend.Vocal => 8,
                FlowBlend.Outro => (quietA ? 6 : -8) + (_taste.NaturalOutros ? 3 : 0),
                FlowBlend.Invisible => 5 + (alike ? 2 : 0) + (quietA || quietB ? 1 : 0),
                FlowBlend.Bridge => 6 + Math.Min(4, (int)(apart - 4)),
                FlowBlend.Rhythm => 9 + (_harmony < 0 ? 1 : 0),
                FlowBlend.Separation => 4 + (_harmony < 0 ? 2 : 0) + (bassA && bassB && _rate is null ? 3 : 0),
                _ => 10,
            } + Liking(_taste.Character, blend);

            // The two together, step by step.
            double bass = 0, middle = 0, drums = 0, voices = 0, swallowed = 0;
            var loud = new double[shape.Count];
            for (var k = 0; k < shape.Count; k++)
            {
                var beat = (k + 0.5) / Steps - Before;
                int i = start + (int)Math.Floor(beat), j = beat < 0 ? -1 : _enters ? Math.Max(0, inB(beat)) : inB(beat);
                double a0 = ToneA(i, 0) * shape.A[k * 3], a1 = ToneA(i, 1) * shape.A[k * 3 + 1], a2 = ToneA(i, 2) * shape.A[k * 3 + 2];
                double b0 = j < 0 ? 0 : ToneB(j, 0) * shape.B[k * 3], b1 = j < 0 ? 0 : ToneB(j, 1) * shape.B[k * 3 + 1], b2 = j < 0 ? 0 : ToneB(j, 2) * shape.B[k * 3 + 2];
                loud[k] = a0 + a1 + a2 + b0 + b1 + b2;
                if (beat < 0 || beat >= n) continue;
                bass += Clash(a0, b0, 0) * step;
                middle += Clash(a1, b1, 1) * step;
                if (!matched)
                {
                    var hitA = !_knownA ? 0.4 : _songA.HasDrums(i) ? 1 : 0;
                    var hitB = _songB is null ? 0.4 : _songB.HasDrums(j) ? 1 : 0;
                    drums += hitA * hitB * Math.Sqrt(Math.Min(0.6 * shape.A[k * 3] + 0.4 * shape.A[k * 3 + 2], 0.6 * shape.B[k * 3] + 0.4 * shape.B[k * 3 + 2])) * step;
                }
                double heardA = Math.Sqrt(shape.A[k * 3 + 1]), heardB = Math.Sqrt(shape.B[k * 3 + 1]);
                // Without lyrics nobody knows: a full middle may well be a voice.
                var singsA = _a.Sung is not null ? _songA.IsSung(i) ? 1 : 0 : a1 > 0.1 ? 0.35 : 0;
                var singsB = _b.Sung is not null && _songB is not null ? _songB.IsSung(j) ? 1 : 0 : b1 > 0.1 ? 0.35 : 0;
                voices += singsA * singsB * Math.Min(heardA, heardB) * step;
                if (singsA == 1 && heardA < 0.45) swallowed += step;
                if (singsB == 1 && heardB < 0.55) swallowed += 1.3 * step;
            }
            var protect = _taste.ProtectVocals ? 1.0 : 0.4;
            // Long side by side, unless they belong together.
            var together = -R(bass * (matched ? 1.0 : 1.5)) - R(middle * (_harmony > 0 ? 0.35 : _harmony == 0 ? 0.7 : 1.8)) - R(Math.Min(14, drums * 2.6));
            var singing = -R(voices * 3.2 * protect) - R(swallowed * 1.4 * protect);

            // The loudness runs from this song's to the next one's: no hole, no swell, no jump.
            double usualA = Math.Max(levelA, Usual(ToneA, start - 32, start)), usualB = Math.Max(levelB, Usual(ToneB, inB(n), inB(n) + 16));
            var (hole, swell, jump, low) = Course(loud, n, period, usualA, usualB);
            var ease = _taste.EvenLoudness && swell > 0.5 ? 1 - Math.Pow(10, -Math.Min(3, swell) / 20) : 0;
            if (ease > 0) swell = Math.Max(0, swell - 3);
            var loudness = -R(Math.Max(0, hole - 2) * 1.5) - R(Math.Max(0, swell - 1.5) * 2) - R(Math.Max(0, jump - 8) * 0.7) - R(Math.Clamp(Math.Min(usualA, usualB) - 5 - low, 0, 12) * 1.2)
                - R(Math.Clamp(levelA - levelB - 7, 0, 10) * 0.7);

            // As long as the songs carry it.
            var target = _taste.Length switch
            {
                FlowLength.Short => 3.0, FlowLength.Medium => 7.0, FlowLength.Long => 14.0,
                _ => blend switch
                {
                    FlowBlend.Separation => 2.2, FlowBlend.Invisible => 3.2, FlowBlend.Rhythm => 6.5, FlowBlend.Harmonic => 14, FlowBlend.Ambient => 14, FlowBlend.Layered => 11,
                    FlowBlend.Outro => 9, FlowBlend.Silk => alike ? 8 : 6, _ => 7,
                },
            };
            var length = -R(Math.Abs(Math.Log2(seconds / target)) * (_taste.Length == FlowLength.Automatic ? 2 : 4));

            // Where the songs are left and come in: on phrases, not in the middle of a line, little of them lost.
            var leaving = 0;
            if (_barsA && _gridA.BarSure is not { } sure || _gridA.BarSure >= 0.5)
            {
                var handed = start + (int)Math.Round(shape.Score.Bass.At * n, MidpointRounding.AwayFromZero);
                if (_songA.IsPhrase(end) || _songA.IsPhrase(handed)) leaving += 2;
                if (_songA.IsLongPhrase(end) || _songA.IsLongPhrase(handed)) leaving += 1;
            }
            if (_a.Sung is not null && _songA.IsSung(end - 1) && _songA.IsSung(end + 1)) leaving -= R(4 * protect);
            // The listener wants to leave it at the place: what is left of it isn't lost.
            if (_leave is not null) { }
            else if (_knownA) leaving -= R(_songA.Loud(end, _last) * period / 4) + R(Math.Max(0, (_last - end) * period) / (_taste.NaturalOutros ? 9 : 16));
            else leaving -= R((_last - end) * period / 3);
            var coming = 0;
            if (_songB is not null && entry > _firstB)
            {
                int skipped = entry - _firstB, heard = _songB.Level(_firstB, entry);
                coming -= 1 + skipped * heard / 160 + (heard > 25 ? skipped * (heard - 25) / 40 : 0);
            }
            if (_songB is not null && !_enters && _songB.IsSungBefore(entry)) coming -= 8;

            // How sure what this rests on is.
            var trust = 0;
            if (matched)
            {
                // One beat for both is what makes two songs one.
                trust += _bent <= 20 ? 4 : 3;
                trust -= R(_bent / 14.0);
                trust -= R(Math.Max(0, 0.6 - Math.Min(_gridA.Confidence, _gridB!.Confidence)) * 10);
                if (blend is FlowBlend.Rhythm or FlowBlend.Layered && Math.Min(_gridA.BarSure ?? 0.5, _gridB.BarSure ?? 0.5) < 0.5) trust -= 2;
            }
            if ((!_knownA || _songB is null) && seconds > 6) trust -= 3;

            var points = way + together + singing + loudness + length + leaving + coming + trust;
            return (points, ease, alike, Trace is null && _kept is null && points < -40 ? "" : string.Create(CultureInfo.InvariantCulture,
                $"{blend.RawValue()} {n} ({seconds:0.0} s){(matched ? $" on beat x{_rate:0.000}" : "")} at beat {start}, in at {entry}: way {way:+0;-0;0}, together {together:+0;-0;0}, voices {singing:+0;-0;0}, loudness {loudness:+0;-0;0}, length {length:+0;-0;0}, leaving {leaving:+0;-0;0}, entry {coming:+0;-0;0}, sure {trust:+0;-0;0} = {points}"));
        }

        /// <summary>The pieces of a beat <see cref="WithBass"/> looks at.</summary>
        private const int Parts = 4;

        /// <summary>The bass changes hands where the songs have it: a way's own place is kept unless one of them has none to give
        /// there. This song keeps its bass until the next one carries it, or gives it up sooner when it has run out of it.
        /// Moved by whole beats, and handed over quicker where the time is short; never by more than it is worth, nor to where a
        /// beat would lose more of it than at the way's own place. Where someone put the songs themself, it stays as they
        /// heard it.</summary>
        private FlowScore WithBass(Candidate c)
        {
            var (score, n) = (c.Score, c.Beats);
            if (!_effects || !_knownA || _songB is null || _taste is not { BassHandover: true, Intensity: >= 20 }) return score;
            if (_leave is not null || _enters || _choice.OutShift != 0 || _choice.InShift != 0) return score;
            // What a song usually has around there. The quieter bass of the two is all there needs to be (3 dB under it is as
            // good): between two basses the louder one isn't missed while the other plays.
            static double Has(Func<int, int, double> tone, int from, int to) => Usual((i, band) => band == 0 ? tone(i, 0) : 0, from, to);
            var usual = Math.Min(Has(ToneA, c.Start - 32, c.Start + n), Has(ToneB, c.Entry, InB(c.Entry, n, c.Matched) + 32));
            var full = Math.Max(FlowChooser.Side.Typical(0) * 0.1, Math.Pow(10, usual / 10)) / 2;
            // How much of that both have around each beat (three beats: a kick isn't on every one), 0…1.
            double[] a = new double[n], b = new double[n];
            for (var i = 0; i < n; i++)
            {
                for (var near = i - 1; near <= i + 1; near++)
                {
                    a[i] += ToneA(c.Start + near, 0) / 3;
                    b[i] += ToneB(Math.Max(c.Entry, InB(c.Entry, near + 0.5, c.Matched)), 0) / 3;
                }
                (a[i], b[i]) = (Math.Min(1, a[i] / full), Math.Min(1, b[i] / full));
            }
            // Both have it all along: nothing to go after.
            if (Enumerable.Range(0, n).All(i => Math.Min(a[i], b[i]) >= 0.5)) return score;
            // How loud the rest of both is meanwhile: a bass left alone loses some of itself to the shelf over it (FlowShaper).
            var even = score with { Ease = 0, Settle = 1, Rise = 1 };
            double[] restA = new double[n * Parts], restB = new double[n * Parts];
            for (var k = 0; k < n * Parts; k++) (restA[k], restB[k]) = (even.LevelA(1, (k + 0.5) / Parts / n), even.LevelB(1, (k + 0.5) / Parts / n));
            static double Heard(double bass, double rest)
            {
                double gain = Math.Max(bass, rest);
                float low = (float)(bass / Math.Max(1e-3, gain)), high = (float)(rest / Math.Max(1e-3, gain));
                return bass <= 0.01 ? 0 : gain * gain * FlowShaper.Power(new FlowTone(low, high, high, high, high), 80);
            }
            // How much of the bass that could be heard is missing (dB), past what an even handover costs: over all beats, and
            // in the worst of them.
            (double All, double Worst) Missing(FlowTurn turn)
            {
                double all = 0, worst = 0;
                var moved = even with { Bass = turn };
                for (var i = 0; i < n; i++)
                {
                    var had = Math.Max(a[i], b[i]);
                    if (had < 0.2) continue;
                    var sum = 0.0;
                    for (var k = i * Parts; k < (i + 1) * Parts; k++)
                    {
                        var p = (k + 0.5) / Parts / n;
                        sum += Math.Clamp(Db(had) - Db(a[i] * Heard(moved.LevelA(0, p), restA[k]) + b[i] * Heard(moved.LevelB(0, p), restB[k])) - 2, 0, 12) / Parts;
                    }
                    (all, worst) = (all + sum, Math.Max(worst, sum));
                }
                return (all, worst);
            }
            var (own, best) = (score.Bass, score.Bass);
            var (least, most) = Missing(own);
            least -= 2;
            var quick = Math.Min(own.Width, 1.0 / n);
            for (var hasty = 0; hasty < (quick < own.Width ? 2 : 1); hasty++)
                for (var beat = 1; beat < n; beat++)
                {
                    var turn = new FlowTurn((double)beat / n, hasty == 0 ? own.Width : quick).Within(score.Gap, DiesAway(score.Room, n * _gridA.Period));
                    var (missing, worst) = Missing(turn);
                    if (worst > most + 1) continue;
                    var cost = missing + Math.Abs(turn.At - own.At) * n * 0.5 + (n >= 8 && beat % 4 != 0 ? 1 : 0) + hasty * 0.5;
                    if (cost < least - 1e-6) (least, best) = (cost, turn);
                }
            return best == own ? score : score with { Bass = best };
        }

        private static int R(double x) => (int)Math.Round(x, MidpointRounding.AwayFromZero);

        /// <summary>How much two songs get in each other's way in a band, 0…1: both there, about as loud.</summary>
        private static double Clash(double a, double b, int band)
        {
            var usual = FlowChooser.Side.Typical(band);
            return 2 * Math.Min(a, b) / (a + b + 1e-9) * Math.Min(1, (a + b) / usual);
        }

        /// <summary>The top's share of the sound.</summary>
        private static double Brightness(Func<int, int, double> tone, int from, int to)
        {
            double top = 0, all = 0;
            for (var i = from; i < to; i++)
            {
                top += tone(i, 2);
                all += tone(i, 0) + tone(i, 1) + tone(i, 2);
            }
            return all > 0 ? top / all : 0;
        }

        /// <summary>Over a second each (dB): the deepest fall under and the highest rise over the line from this song's
        /// loudness to the next one's, the biggest step up, and the quietest there is.</summary>
        private static (double Hole, double Swell, double Jump, double Low) Course(double[] loud, int n, double period, double levelA, double levelB)
        {
            var window = Math.Max(1, (int)Math.Round(Steps / period, MidpointRounding.AwayFromZero));
            double hole = 0, swell = 0, jump = 0, low = 0, sum = 0;
            var levels = new double[loud.Length];
            for (var k = 0; k < loud.Length; k++)
            {
                sum += loud[k];
                if (k >= window) sum -= loud[k - window];
                levels[k] = Db(sum / Math.Min(k + 1, window));
                if (k < window - 1) continue;
                var p = Math.Clamp(((k + 1 - window / 2.0) / Steps - Before) / Math.Max(1, n), 0, 1);
                var line = levelA + (levelB - levelA) * p;
                if (p < 1) (hole, swell) = (Math.Max(hole, line - levels[k]), Math.Max(swell, levels[k] - Math.Max(line, Math.Max(levelA, levelB))));
                if (k >= 2 * window) jump = Math.Max(jump, levels[k] - levels[k - window]);
                low = Math.Min(low, levels[k]);
            }
            return (hole, swell, jump, low);
        }

        private FlowPlan PlanOf(Candidate c)
        {
            // Moved in the editor: as far as the song (and what was measured of it) allows.
            var start = _choice.OutShift == 0 ? c.Start : Math.Max(0, Math.Min(_last - c.Beats, c.Start + _choice.OutShift));
            var inStart = _pin?.In is { } inAt ? inAt : _heardB is null ? _b.Lead + _choice.InShift * _gridA.Period
                : c.Entry == _firstB && _gridB is null ? _b.Lead + _choice.InShift * _heardB.Period
                : _heardB.TimeOfBeat(Math.Max(0, c.Entry + _choice.InShift));
            double outStart = _pin?.Out ?? _gridA.TimeOfBeat(start), outEnd = Math.Min(_leave is null ? _gridA.TimeOfBeat(start + c.Beats) : outStart + c.Beats * _gridA.Period, _aEnd);
            return new FlowPlan(c.Matched ? TransitionStyle.Blend : TransitionStyle.Fade, outStart, outEnd, Math.Max(0, inStart), c.Matched ? _rate ?? 1 : 1, _gridA.Period, c.Beats)
            {
                Mix = Drawn, Score = WithBass(c), Why = c.Why.Length > 0 ? c.Why : null, Reasons = Reasons(c),
            }.At(_pace);
        }

        /// <summary>What the parts of the editor show for a way that isn't made of them.</summary>
        private static readonly TransitionMix Drawn = new() { Volume = MixVolume.Even };

        private List<FlowReason> Reasons(Candidate c)
        {
            var reasons = new List<FlowReason>();
            var calm = IsCalm(c.Start, c.Beats, c.Entry, c.Matched);
            if (_kept is not null) reasons.Add(FlowReason.Kept);
            if (!_knownA || _songB is null) reasons.Add(FlowReason.NotMeasured);
            if (calm) reasons.Add(FlowReason.Calm);
            if (_knownA && _songA.Level(c.Start, c.Start + c.Beats) < 50) reasons.Add(FlowReason.QuietEnding);
            if (c.Blend == FlowBlend.Vocal) reasons.Add(FlowReason.Voices);
            if (c.Blend == FlowBlend.Bridge) reasons.Add(FlowReason.LevelsApart);
            if (c.Matched) { if (!_pace.IsFree) reasons.Add(FlowReason.SameBeat); }
            else if (_barsA && _gridB is not null && !calm) { if (_rate is null) reasons.Add(FlowReason.TemposApart); }
            else if (_knownA && _songB is not null && !calm) reasons.Add(FlowReason.NoBeat);
            if (_harmony > 0) reasons.Add(FlowReason.KeysFit);
            if (_harmony < 0) reasons.Add(FlowReason.KeysClash);
            // Said only where the bass is handed over.
            if (_effects && HandsBassOver(c.Blend, _taste) && _knownA && _songB is not null && Drums(_songA, c.Start, c.Start + c.Beats) >= 40 && Drums(_songB, c.Entry, c.Entry + c.Beats) >= 40) reasons.Add(FlowReason.BothBass);
            if (_songB is not null && _songB.Level(c.Entry, c.Entry + 8) < 55) reasons.Add(FlowReason.QuietStart);
            if (c.Blend is FlowBlend.Silk or FlowBlend.Invisible && c.Alike && !reasons.Contains(FlowReason.TemposApart)) reasons.Add(FlowReason.Alike);
            return [.. reasons.Take(4)];
        }
    }
}
