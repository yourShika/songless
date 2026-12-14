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
    internal readonly record struct Choice(FlowRecipe Recipe, int Start, int Beats, int Lead, int EntryB, int Points);

    private static readonly (FlowRecipe Recipe, int[] Lengths)[] Ways =
    [
        (FlowRecipe.Blend, [16, 32]), (FlowRecipe.Drop, [8, 16, 32]), (FlowRecipe.Quick, [4, 8]), (FlowRecipe.Handover, [16, 32]),
        (FlowRecipe.Wash, [8, 16]), (FlowRecipe.Lift, [4]), (FlowRecipe.Dive, [4]), (FlowRecipe.Trail, [4]), (FlowRecipe.Sink, [8]), (FlowRecipe.Cut, [0]), (FlowRecipe.PlayOut, [8, 16]),
    ];

    /// <summary>Bars A may be left earlier than its last one.</summary>
    private const int EarlierBars = 16;

    /// <param name="rate">How far B is bent to A's tempo; null: too far apart (or no beat in B).</param>
    /// <param name="beatsOfB">Beats of B that go by on one of A's when matched (half and double time).</param>
    /// <param name="beats">A length someone picked; 0: any.</param>
    /// <param name="effects">Filters can be played (otherwise only ways that need none).</param>
    /// <param name="earliest">A's beat before which nothing may begin.</param>
    /// <returns>Null: nothing fits (too little of A is left, or was measured).</returns>
    internal static Choice? Choose(FlowInfo a, FlowInfo b, BeatGrid gridA, BeatGrid? gridB, double aEnd, double? rate, double beatsOfB, int beats, bool effects, int? earliest)
    {
        var last = gridA.BeatAtOrBefore(aEnd - 0.05);
        var firstB = gridB is null ? 0 : gridB.BarStartAtOrAfter(Math.Max(0, gridB.BeatAtOrAfter(b.Lead - 0.02)));
        var songA = new Side(gridA, a.Sung);
        var songB = gridB is null ? null : new Side(gridB, b.Sung);
        var drop = gridB is null ? null : FlowPlanner.DropStart(gridB, firstB);
        // Where B gets going after a quiet start nobody sings in: it may come in there.
        var wake = songB?.Wake(firstB);
        var harmony = Harmony(gridA.Chroma, gridB?.Chroma);
        // The same for these two songs every time, different for the next pair.
        var turn = Turn(gridA, gridB, aEnd);
        var bent = rate is { } r ? (int)Math.Round(Math.Abs(r - 1) * 1000, MidpointRounding.AwayFromZero) : 0;
        Choice? best = null;
        foreach (var (recipe, lengths) in Ways)
        {
            if (recipe.IsMatched() && (rate is null || songB is null)) continue;
            if (recipe == FlowRecipe.Drop && drop is null) continue;
            if (!effects && recipe is FlowRecipe.Wash or FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Trail or FlowRecipe.Sink) continue;
            foreach (var n in beats > 0 && recipe != FlowRecipe.Cut ? [beats] : lengths)
            {
                if (beats > 0 && recipe is FlowRecipe.Cut or FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Trail or FlowRecipe.Quick && beats != 4) continue;
                var lead = recipe switch
                {
                    FlowRecipe.Lift or FlowRecipe.Dive => gridA.Period < 0.5 && (turn >> 24 & 1) == 1 ? 16 : 8,
                    FlowRecipe.Sink => 8,
                    FlowRecipe.Trail => 1,
                    _ => 0,
                };
                var before = recipe == FlowRecipe.Drop ? drop!.Value - (int)(n * beatsOfB) : firstB;
                if (before < firstB) continue;
                var gains = Gains(recipe, n);
                foreach (var entry in recipe != FlowRecipe.Drop && wake is { } later ? [before, later] : new[] { before })
                {
                    var latest = gridA.BarStartAtOrBefore(last - Math.Max(n, 1));
                    for (var bar = 0; bar <= EarlierBars; bar++)
                    {
                        var start = latest - bar * 4;
                        if (start - lead < 4 || earliest is { } from && start - lead < from) break;
                        var points = Points(recipe, start, n, entry, gains);
                        // The later one when two are as good: more of the song.
                        if (best is null || points > best.Value.Points) best = new Choice(recipe, start, n, lead, entry, points);
                    }
                }
            }
        }
        return best;

        int Points(FlowRecipe recipe, int start, int n, int entry, (double A, double B)[] gains)
        {
            var end = start + n;
            var matched = recipe.IsMatched();
            // B's beat while A is at beat i of the transition (side by side when they aren't matched).
            int InB(int i) => entry + (int)(i * (matched ? beatsOfB : gridB is null ? 1 : gridA.Period / gridB.Period));
            var points = 0;

            // The two together.
            int drums = 0, voices = 0;
            for (var i = 0; i < n; i++)
            {
                if (songB is null) break;
                var j = InB(i);
                if (songA.HasDrums(start + i) && songB.HasDrums(j)) drums++;
                if (songA.IsSung(start + i) && songB.IsSung(j)) voices++;
            }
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
            // Two drum tracks that aren't on one beat: a train wreck.
            if (!matched) points -= Math.Min(10, drums);
            points -= Math.Min(6, voices / 2);

            // The loudness from two bars before to two bars after, against what both songs usually have: no hole.
            double lowest = 100, power = 0;
            var around = new double[n + 16];
            for (var i = -8; i < n + 8; i++)
            {
                var (ga, gb) = i < 0 ? (1, 0) : i < n ? gains[i] : (0, 1);
                double la = Math.Min(100, songA.At(start + i)) * ga, lb = i < 0 ? 0 : (songB is null ? 100 : Math.Min(100, songB.At(InB(i)))) * gb;
                power += around[i + 8] = la * la + lb * lb;
                if (i >= -4) power -= around[i + 4];
                if (i >= -5) lowest = Math.Min(lowest, Math.Sqrt(Math.Max(0, power) / 4));
            }
            points -= Math.Max(0, 65 - (int)lowest) / 6;

            // Seconds: long ones tire, hurried ones stumble.
            var seconds = n * gridA.Period;
            if (seconds > 20) points -= 6;
            else if (seconds > 16) points -= 1;
            if (n >= 8 && seconds < 3) points -= 2;

            // Where A is left: at the end of a phrase, where its ending begins, not in the middle of a line, and not with
            // much of it still to come.
            if (songA.IsPhrase(recipe is FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Trail ? start : end)) points += 2;
            if (songA.Level(start - 8, start) - songA.Level(start, start + 8) >= 25) points += 2;
            if (songA.IsSung(end - 1) && songA.IsSung(end + 1)) points -= recipe is FlowRecipe.Cut or FlowRecipe.Lift or FlowRecipe.Dive ? 3 : 2;
            points -= (int)(songA.Loud(end, last) * gridA.Period / 5);
            // A line of B that would be skipped.
            if (songB is not null && songB.IsSungBefore(entry)) points -= 6;
            // Its quiet start skipped.
            if (recipe != FlowRecipe.Drop) points -= (entry - firstB + 8) / 16;

            return points * 2 + (turn >> ((int)recipe * 2) & 3);
        }
    }

    /// <summary>How loud both songs are on each beat of it.</summary>
    private static (double A, double B)[] Gains(FlowRecipe recipe, int n)
    {
        var (mix, gains) = (recipe.Mix(), new (double, double)[n]);
        for (var i = 0; i < n; i++)
        {
            var layers = mix.Layers(i + 0.5, n, 0.5);
            gains[i] = (layers.VolumeA, layers.VolumeB);
        }
        return gains;
    }

    /// <summary>How well the notes of two songs go together: 1 well, -1 not, 0 in between or not known.</summary>
    internal static int Harmony(byte[]? a, byte[]? b)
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
    private static int Turn(BeatGrid a, BeatGrid? b, double aEnd)
    {
        uint x = 2166136261;
        void Mix(double value)
        {
            x ^= (uint)(long)Math.Floor(value * 100 + 0.5);
            x *= 16777619;
        }
        Mix(a.Bpm);
        Mix(aEnd);
        Mix(b?.Bpm ?? 0);
        Mix(b?.FirstBeat ?? 0);
        x ^= x >> 15;
        x *= 2246822519;
        x ^= x >> 13;
        x *= 3266489917;
        x ^= x >> 16;
        return (int)(x & 0x7FFFFFFF);
    }

    /// <summary>One song's measured piece, as percentages of how loud it usually is.</summary>
    private sealed class Side
    {
        private readonly int[] _level, _bass;
        private readonly bool[] _sung;
        private readonly int? _phrase;
        private readonly int _firstSung;

        public Side(BeatGrid grid, IReadOnlyList<SungLine>? sung)
        {
            var count = grid.Energy.Length;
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

        private static int Mean(int[] x, int from, int to)
        {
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
            if (from < 0 || to > _level.Length) return false;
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
    }
}
