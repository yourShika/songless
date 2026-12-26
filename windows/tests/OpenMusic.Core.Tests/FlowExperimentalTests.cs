using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Tests;

/// <summary>Flow Experimental: its choices (<see cref="FlowComposer"/>, also the shared cases in Fixtures/flow-composer.json
/// that the iPhone is tested against), what its scores do moment by moment, and its sound on made-up signals.</summary>
public class FlowExperimentalTests
{
    private const int Rate = 44100;
    private static readonly FlowTaste Taste = new();

    private static FlowPlan? Plan(FlowInfo a, FlowInfo b, FlowTaste? taste = null, IReadOnlyList<FlowBlend>? recent = null, TransitionChoice? choice = null, bool effects = true) =>
        FlowPlanner.Plan(a, b, 180, choice ?? new TransitionChoice(), effects, taste: taste ?? Taste, recentBlends: recent);

    // MARK: Choosing

    [Fact]
    public void ClassicDoesNotNoticeIt()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(60))
        {
            var classic = FlowPlanner.Plan(a, b, 180, new TransitionChoice())!;
            Assert.Null(classic.Score);
            Assert.Empty(classic.Reasons);
            // A way kept for Flow Experimental means nothing to it.
            Assert.Equal(classic, FlowPlanner.Plan(a, b, 180, new TransitionChoice { Blend = FlowBlend.Harmonic }));
            for (var t = 0.0; t < classic.Length; t += classic.Beat / 2)
            {
                Assert.True(FlowShaper.IsFlat(classic.Fx(t).A));
                Assert.True(FlowShaper.IsFlat(classic.Fx(t).B));
            }
        }
    }

    [Fact]
    public void EveryPlanCanBePlayed()
    {
        var ways = new HashSet<FlowBlend>();
        foreach (var taste in new[] { Taste, Taste with { Character = FlowCharacter.Creative, Intensity = 100 }, Taste with { Intensity = 0 }, Taste with { Length = FlowLength.Short }, Taste with { Length = FlowLength.Long } })
            foreach (var (a, b) in FlowChooserTests.Pairs(50))
            {
                var plan = Plan(a, b, taste)!;
                ways.Add(plan.Score!.Blend);
                Assert.True(plan.OutEnd <= 180.001 && plan.OutStart > 60 && plan.Length is > 0.8 and < 21, $"{plan.Score.Blend} {plan.OutStart}…{plan.OutEnd}");
                Assert.True(plan.InStart >= 0);
                Assert.InRange(plan.Rate, 1 - FlowPlanner.MaxBend, 1 + FlowPlanner.MaxBend);
                if (plan.Style != TransitionStyle.Blend) Assert.Equal(1, plan.Rate);
            }
        Assert.True(ways.Count >= 9, string.Join(", ", ways));
    }

    [Fact]
    public void CalmIsWhatIsCalmWhereTheSongsMeet()
    {
        var calm = 0;
        void Check(FlowInfo a, FlowInfo b, FlowTaste taste)
        {
            foreach (var plan in FlowComposer.Ranked(a, b, 180, new TransitionChoice(), true, null, taste).Plans)
            {
                if (plan.Score!.Blend != FlowBlend.Ambient && !plan.Reasons.Contains(FlowReason.Calm)) continue;
                calm++;
                var outOf = Drums(a.Tail!, a.Intro, plan.OutStart, plan.OutEnd);
                var into = Drums(b.Intro!, b.Tail, plan.InStart, plan.InStart + plan.Length * plan.Rate);
                Assert.True(outOf <= 0.25 && into <= 0.25, $"{plan.Why}: drums in {outOf:P0} and {into:P0} of it");
            }
        }
        foreach (var (a, b) in FlowChooserTests.Pairs(400))
        {
            Check(a, b, Taste);
            Check(a, b, Taste with { Length = FlowLength.Long });
        }
        Assert.True(calm > 30, $"{calm}");
        // A loud song with a quiet tail: what plays under its loud part isn't calm music, however quiet the tail is.
        var (_, loud, quiet) = FlowCombinationTests.Pairs.Single(p => p.Name.StartsWith("A loud song"));
        Check(loud, quiet, Taste with { Length = FlowLength.Long });
        Check(loud, quiet, Taste);

        // How much of it has drums or a bass line.
        static double Drums(BeatGrid grid, BeatGrid? other, double from, double to)
        {
            var side = new FlowChooser.Side(grid, null, other);
            int first = (int)Math.Round((from - grid.FirstBeat) / grid.Period), last = (int)Math.Round((to - grid.FirstBeat) / grid.Period);
            return Enumerable.Range(first, Math.Max(1, last - first)).Count(side.HasDrums) / (double)Math.Max(1, last - first);
        }
    }

    [Fact]
    public void NoWayIsPickedForAHandoverThatIsOff()
    {
        // The bass moves with the rest: no Smooth Bass Transfer; no band has its own time: no Layered Blend either.
        var picked = new HashSet<FlowBlend>();
        foreach (var (a, b) in FlowChooserTests.Pairs(120))
        {
            IEnumerable<FlowBlend> Ways(FlowTaste taste) => FlowComposer.Ranked(a, b, 180, new TransitionChoice(), true, null, taste).Plans.Select(p => p.Score!.Blend);
            picked.UnionWith(Ways(Taste));
            Assert.DoesNotContain(FlowBlend.Bass, Ways(Taste with { BassHandover = false }));
            Assert.Empty(Ways(Taste with { Intensity = 0 }).Intersect([FlowBlend.Bass, FlowBlend.Layered]));
        }
        Assert.True(picked.Contains(FlowBlend.Bass) && picked.Contains(FlowBlend.Layered));
        // Kept by the listener it plays all the same, and doesn't say what isn't so.
        var (c, d) = FlowChooserTests.Pairs(1).First();
        var kept = Plan(c, d, Taste with { BassHandover = false }, choice: new TransitionChoice { Blend = FlowBlend.Bass })!;
        Assert.Equal(FlowBlend.Bass, kept.Score!.Blend);
        Assert.DoesNotContain(FlowReason.BothBass, kept.Reasons);
    }

    [Fact]
    public void AKeptWayIsAsLongWithItsHandoverOff()
    {
        var kept = 0;
        foreach (var (a, b) in FlowChooserTests.Pairs(120))
            foreach (var (way, off) in new[] { (FlowBlend.Bass, Taste with { BassHandover = false }), (FlowBlend.Bass, Taste with { Intensity = 0 }), (FlowBlend.Layered, Taste with { Intensity = 0 }) })
                foreach (var (length, least, most) in new[] { (FlowLength.Medium, 4, 10), (FlowLength.Long, 9, 24) })
                {
                    bool Fits(FlowTaste taste) => Plan(a, b, taste with { Length = length }, choice: new TransitionChoice { Blend = way })! is var plan
                        && plan.Score!.Blend == way && plan.Length > least - 1e-6 && plan.Length < most + 1e-6
                        // (off one beat Flow wouldn't have thought of it: any length)
                        && (way != FlowBlend.Layered || plan.Style == TransitionStyle.Blend);
                    if (!Fits(Taste)) continue;
                    kept++;
                    Assert.True(Fits(off), $"{way} {length}");
                }
        Assert.True(kept > 50, $"{kept}");
    }

    [Fact]
    public void TheReasonsAreTrue()
    {
        int bass = 0, alike = 0, not = 0;
        foreach (var taste in new[] { Taste, Taste with { BassHandover = false }, Taste with { Intensity = 19 }, Taste with { Intensity = 20 } })
            foreach (var (a, b) in FlowChooserTests.Pairs(80))
                foreach (var plan in FlowComposer.Ranked(a, b, 180, new TransitionChoice(), true, null, taste).Plans)
                {
                    var blend = plan.Score!.Blend;
                    if (plan.Reasons.Contains(FlowReason.BothBass))
                    {
                        bass++;
                        Assert.True(taste.BassHandover && taste.Intensity >= 20, plan.Why);
                        Assert.Contains(blend, new[] { FlowBlend.Bass, FlowBlend.Harmonic, FlowBlend.Layered, FlowBlend.Vocal, FlowBlend.Rhythm });
                        // What it says: hardly any time with both (a third of each is where two basses are heard).
                        var both = Enumerable.Range(0, 200).Count(i => Math.Min(plan.Score.LevelA(0, i / 200.0), plan.Score.LevelB(0, i / 200.0)) > 0.33) / 200.0;
                        Assert.True(both * plan.Beats <= 4, $"{plan.Why}: both for {both * plan.Beats:F1} beats");
                    }
                    if (blend is not (FlowBlend.Silk or FlowBlend.Invisible)) continue;
                    if (!plan.Reasons.Contains(FlowReason.Alike)) { not++; continue; }
                    alike++;
                    Assert.DoesNotContain(FlowReason.TemposApart, plan.Reasons);
                    Assert.DoesNotContain(FlowReason.KeysClash, plan.Reasons);
                    Assert.True(Apart(a, b, plan) < 3.5, $"{plan.Why}: {Apart(a, b, plan):F1} dB apart");
                }
        Assert.True(bass > 20 && alike > 20 && not > 20, $"{bass} {alike} {not}");

        // How far the loudness of the one before the transition and of the other after it are apart (dB).
        static double Apart(FlowInfo a, FlowInfo b, FlowPlan plan)
        {
            BeatGrid tail = a.Tail!, intro = b.Intro!;
            int start = (int)Math.Round((plan.OutStart - tail.FirstBeat) / tail.Period), into = (int)Math.Round((plan.InStart - intro.FirstBeat) / intro.Period);
            var end = into + (int)Math.Floor(plan.Beats * tail.Period * plan.Rate / intro.Period + 1e-6);
            FlowChooser.Side left = new(tail, a.Sung, a.Intro), came = new(intro, b.Sung, b.Tail);
            double before = 0, after = 0;
            for (var i = 0; i < 8; i++)
                for (var band = 0; band < 3; band++) (before, after) = (before + left.Tone(start - 8 + i, band), after + came.Tone(end + i, band, hold: true));
            return Math.Abs(10 * Math.Log10(before / after));
        }
    }

    [Fact]
    public void ItTakesAsLongAsTheSettingSays()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(400))
        {
            Assert.InRange(Plan(a, b, Taste with { Length = FlowLength.Short })!.Length, 0.5, 4.0000001);
            Assert.InRange(Plan(a, b, Taste with { Length = FlowLength.Medium })!.Length, 3.9999999, 10.0000001);
            Assert.InRange(Plan(a, b, Taste with { Length = FlowLength.Long })!.Length, 8.9999999, 21);
        }
    }

    [Fact]
    public void TheEditorDrawsWhatPlays()
    {
        foreach (var taste in new[] { Taste, Taste with { Character = FlowCharacter.Creative, Intensity = 100 } })
            foreach (var (a, b) in FlowChooserTests.Pairs(40))
            {
                var plan = Plan(a, b, taste)!;
                var score = plan.Score!;
                var levels = FlowLevels.Of(plan, 1.06, 100);
                Assert.Equal((new FlowLevels(1, 1, 1, 1), new FlowLevels(0, 0, 0, 0)), levels[0]);
                Assert.Equal((new FlowLevels(0, 0, 0, 0), new FlowLevels(1, 1, 1, 1)), Rounded(levels[^1]));
                for (var i = 1; i < 100; i++)
                {
                    var (p, (left, came)) = (i / 100.0, levels[i]);
                    // The bands' own levels, also of a song whose volume stays up for its room (until that closes).
                    if (score.Room == 0 || p < 0.94) Same(left, score.LevelA(0, p), score.LevelA(2, p), score.LevelA(4, p));
                    Same(came, score.LevelB(0, p), score.LevelB(2, p), score.LevelB(4, p));
                }
            }

        static void Same(FlowLevels levels, double bass, double middle, double highs)
        {
            Assert.InRange(levels.Bass - bass, -0.002, 0.002);
            Assert.InRange(levels.Middle - middle, -0.002, 0.002);
            Assert.InRange(levels.Highs - highs, -0.002, 0.002);
        }
        static (FlowLevels, FlowLevels) Rounded((FlowLevels A, FlowLevels B) at) => (Round(at.A), Round(at.B));
        static FlowLevels Round(FlowLevels l) => new(Math.Round(l.Volume, 6), Math.Round(l.Bass, 6), Math.Round(l.Middle, 6), Math.Round(l.Highs, 6));
    }

    [Fact]
    public void TheMiddleTheWidthAndTheRoomAreShown()
    {
        Assert.Equal(1, new FlowFX().Middle);
        Assert.Equal(0.25, new FlowFX { Tone = new FlowTone(0, 1, 0.25f, 1, 1) }.Middle);
        // Flow Classic's filters: one that only takes the bass leaves the middle, one closing over the middle takes it.
        Assert.Equal(1, new FlowFX { HighPass = 220, LowPass = 6000 }.Middle);
        Assert.Equal(0.5, new FlowFX { LowPass = 1000 }.Middle, 6);
        Assert.Equal(0, new FlowFX { LowPass = 300 }.Middle);

        static FlowScore Score(FlowBlend blend, int intensity = 60, bool effects = true) => FlowComposer.Make(blend, 16, 8, 0.5, 0, new FlowTaste { Intensity = intensity }, effects);
        FlowScore floating = Score(FlowBlend.Floating), harmonic = Score(FlowBlend.Harmonic), silk = Score(FlowBlend.Silk);
        Assert.True(floating.Narrows && floating.LeavesIntoRoom && harmonic.Narrows && !harmonic.LeavesIntoRoom && !silk.Narrows && !silk.LeavesIntoRoom);
        // Nothing is said of what isn't done: at 0 %, and where only the volumes can move.
        foreach (var plain in new[] { Score(FlowBlend.Floating, 0), Score(FlowBlend.Floating, effects: false) }) Assert.False(plain.Narrows || plain.LeavesIntoRoom);
        // Only what is said is heard.
        foreach (var blend in FlowBlends.All)
        {
            var score = Score(blend);
            var heard = Enumerable.Range(1, 99).Select(i => score.Fx(i / 100.0).A).ToList();
            Assert.Equal((score.Narrows, score.LeavesIntoRoom), (heard.Any(fx => fx.Width < 0.999), heard.Any(fx => fx.Room > 0.001)));
        }
    }

    [Fact]
    public void TheSameSongsGetTheSamePlan()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(20))
            Assert.Equal(Plan(a, b), Plan(a with { Length = 180 }, b));
    }

    [Fact]
    public void ANearlyAsGoodWayTakesItsTurnButNeverAWorseOne()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(80))
        {
            var (plans, points) = FlowComposer.Ranked(a, b, 180, new TransitionChoice(), true, null, Taste);
            var played = Plan(a, b, recent: [plans[0].Score!.Blend])!;
            var at = plans.ToList().FindIndex(p => p.Score!.Blend == played.Score!.Blend);
            Assert.True(points[at] >= points[0] - 2);
            if (points.Count > 1 && points[1] >= points[0] - 2) Assert.NotEqual(0, at);
        }
    }

    [Fact]
    public void AKeptWayIsPlayed()
    {
        var kept = 0;
        foreach (var (a, b) in FlowChooserTests.Pairs(20))
            foreach (var blend in FlowBlends.All)
            {
                var plan = Plan(a, b, choice: new TransitionChoice { Blend = blend })!;
                // One that isn't possible with these songs: Flow picks, and doesn't say it was kept.
                if (plan.Reasons.Contains(FlowReason.Kept)) Assert.Equal(blend, plan.Score!.Blend);
                if (plan.Reasons.Contains(FlowReason.Kept)) kept++;
                else Assert.Equal(Plan(a, b)!.Score!.Blend, plan.Score!.Blend);
            }
        Assert.True(kept > 200, $"{kept}");
    }

    [Fact]
    public void AVariantPlaysTheSameOnceItIsKept()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(30))
        {
            var variants = FlowTempo.Variants(a, b, 180, new TransitionChoice(), true, 1.05, 1, Taste);
            Assert.Equal(variants.Count, variants.Select(v => v.Score!.Blend).Distinct().Count());
            Assert.Equal(FlowTempo.Plan(a, b, 180, new TransitionChoice(), true, null, 1.05, 1, taste: Taste)!.OutStart, variants[0].OutStart);
            foreach (var variant in variants)
            {
                var kept = variant.Kept(new TransitionChoice());
                var again = FlowTempo.Plan(a, b, 180, kept, true, null, 1.05, 1, taste: new FlowSettings().TasteFor(kept))!;
                Assert.Equal((variant.Score, variant.OutStart, variant.OutEnd, variant.InStart, variant.Rate), (again.Score, again.OutStart, again.OutEnd, again.InStart, again.Rate));
            }
            Assert.Equal(new TransitionChoice { Version = FlowVersion.Classic }, FlowPlanner.Plan(a, b, 180, new TransitionChoice())!.Kept(new TransitionChoice { Blend = FlowBlend.Silk }));
        }
    }

    [Fact]
    public void WithoutEffectsOnlyTheVolumeMoves()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(40))
        {
            var plan = Plan(a, b, effects: false)!;
            for (var t = 0.0; t <= plan.Length; t += 0.1)
            {
                var (fa, fb) = plan.Fx(t);
                Assert.True(fa.Tone.IsFlat && fb.Tone.IsFlat && fa.Room == 0 && fa.Width == 1 && fa.Body == 1);
            }
        }
    }

    [Fact]
    public void UnmeasuredSongsGetAPlainPlan()
    {
        var plan = Plan(FlowPlanner.Unmeasured, FlowPlanner.Unmeasured)!;
        Assert.InRange(plan.Length, 1, 7);
        Assert.Equal(1, plan.Rate);
        Assert.Contains(FlowReason.NotMeasured, plan.Reasons);
    }

    // MARK: Repeat One

    [Fact]
    public void ARepeatedSongKeepsItsTransition()
    {
        var (a, b) = FlowChooserTests.Pairs(1).First();
        var info = a with { Intro = b.Intro };
        var repeats = new RepeatPlan();
        var basis = new RepeatPlan.Basis("s", new TransitionChoice(), Taste, true, 1, null, null);
        var made = 0;
        FlowPlan? Round(RepeatPlan.Basis of, double end = 180, bool first = true) => repeats.Plan(of, info, end, first, () => { made++; return Plan(info, info) is { } p ? p with { Why = $"{made}" } : null; });
        var once = Round(basis);
        Assert.Same(once, Round(basis));
        Assert.Same(once, Round(basis, 179.99));
        // A missed start is for that round only.
        Assert.NotSame(once, Round(basis, first: false));
        Assert.Same(once, Round(basis));
        Assert.Equal(2, made);
        // What it rests on changed.
        Assert.NotSame(once, Round(basis with { Taste = null }));
        Assert.NotSame(once, Round(basis));
        repeats.Clear();
        Round(basis);
        Assert.Equal(5, made);
        // Measured by a newer analyzer since: planned once more, and kept.
        info = info with { Analyzer = BeatAnalyzer.Version };
        Round(basis);
        Round(basis);
        Assert.Equal(6, made);
        // Not measured: nothing to keep.
        var empty = new RepeatPlan();
        Assert.NotSame(empty.Plan(basis, new FlowInfo(), 180, true, () => Plan(info, info)! with { Why = "a" }), empty.Plan(basis, new FlowInfo(), 180, true, () => Plan(info, info)! with { Why = "b" }));
    }

    [Fact]
    public void ARepeatIsNotVaried()
    {
        var variety = new FlowVariety();
        variety.Played(FlowBlend.Silk);
        variety.Played(FlowRecipe.Dive);
        Assert.Equal([FlowBlend.Silk], variety.BlendsFor(new TransitionChoice()));
        Assert.Null(variety.BlendsFor(new TransitionChoice(), repeating: true));
        Assert.Null(variety.For(new TransitionChoice(), repeating: true));
        Assert.Null(variety.BlendsFor(new TransitionChoice { Blend = FlowBlend.Bass }));
    }

    // MARK: Settings

    [Fact]
    public void EachVersionKeepsItsSettings()
    {
        var picked = new TransitionChoice { Style = TransitionStyle.Filter };
        var settings = new FlowSettings { Flow = true, FlowDefault = picked };
        Assert.Null(settings.TasteFor(picked));
        // Kept with the other Flow in the editor: these songs play as they were heard there.
        Assert.Equal(settings.Taste, settings.TasteFor(new TransitionChoice { Version = FlowVersion.Experimental }));
        Assert.Equal(picked, settings.ResolvedTransition("a", "b", null));
        settings.Version = FlowVersion.Experimental;
        Assert.Equal(new TransitionChoice(), settings.ResolvedTransition("a", "b", null));
        Assert.Equal(picked, settings.FlowDefault);
        Assert.NotNull(settings.TasteFor(new TransitionChoice()));
        Assert.Null(settings.TasteFor(new TransitionChoice { Version = FlowVersion.Classic }));
        settings.SetTransition(picked, "a", "b");
        Assert.Equal(picked, settings.ResolvedTransition("a", "b", null));
        var read = JsonSerializer.Deserialize("""{"flowVersion":"later","flowTaste":{"character":"wild","intensity":400}}""", FlowJsonContext.Default.FlowSettings)!.Normalize();
        Assert.Equal((FlowVersion.Classic, FlowCharacter.Natural, 100, true), (read.Version, read.Taste.Character, read.Taste.Intensity, read.Taste.BassHandover));
        var written = JsonSerializer.Serialize(new FlowSettings { Taste = Taste with { BassHandover = false, Intensity = 7 } }, FlowJsonContext.Default.FlowSettings);
        Assert.Equal(Taste with { BassHandover = false, Intensity = 7 }, JsonSerializer.Deserialize(written, FlowJsonContext.Default.FlowSettings)!.Taste);
        Assert.DoesNotContain("blend", JsonSerializer.Serialize(new TransitionChoice(), FlowJsonContext.Default.TransitionChoice));
        var kept = JsonSerializer.Deserialize("""{"style":"auto","blend":"silk"}""", FlowJsonContext.Default.TransitionChoice)!;
        Assert.Equal(FlowBlend.Silk, kept.Blend);
        Assert.Null(JsonSerializer.Deserialize("""{"style":"auto","blend":"newer"}""", FlowJsonContext.Default.TransitionChoice)!.Blend);
        // A Flow of a newer version isn't Flow Classic picked for these songs: the one in Settings counts.
        Assert.Null(JsonSerializer.Deserialize("""{"style":"auto","flow":"newer"}""", FlowJsonContext.Default.TransitionChoice)!.Version);
        Assert.Null(JsonSerializer.Deserialize("""{"style":"auto","flow":{"a":1}}""", FlowJsonContext.Default.TransitionChoice)!.Version);
        Assert.Equal("""{"style":"auto","beats":0,"flow":"experimental"}""",
                     JsonSerializer.Serialize(new TransitionChoice { Version = FlowVersion.Experimental }, FlowJsonContext.Default.TransitionChoice));
    }

    // MARK: The score, moment by moment

    private static IEnumerable<FlowScore> Scores()
    {
        foreach (var blend in FlowBlends.All)
            foreach (var strength in new[] { 0, 40, 100 })
                foreach (var beats in new[] { 4, 16 })
                    yield return FlowComposer.Make(blend, beats, beats * 0.5, 0.5, 6, Taste with { Intensity = strength }, true);
    }

    [Fact]
    public void AScoreBeginsAndEndsWithTheSongsAsTheyAre()
    {
        foreach (var score in Scores())
        {
            Assert.Equal((FlowFX.Neutral, 0f), (score.Fx(0).A, score.Fx(0).B.Gain));
            Assert.Equal((0f, FlowFX.Neutral), (score.Fx(1).A.Gain, score.Fx(1).B));
            // And comes there without a step.
            var (a0, b0) = score.Fx(0.0005);
            var (a1, b1) = score.Fx(0.9995);
            Assert.True(a0.Gain * a0.Body > 0.985 && a0.Tone.IsFlat || Loudest(a0) > 0.98, $"{score.Blend} A begins at {a0}");
            Assert.True(b0.Gain < 0.06, $"{score.Blend} B begins at {b0.Gain}");
            Assert.True(a1.Gain < 0.06, $"{score.Blend} A ends at {a1.Gain}");
            Assert.True(b1.Gain > 0.985 && Loudest(b1) > 0.98, $"{score.Blend} B ends at {b1}");
        }
        static double Loudest(FlowFX fx) => Enumerable.Range(0, 5).Min(i => (double)fx.Tone[i]) * fx.Gain * fx.Body;
    }

    [Fact]
    public void NothingJumpsAndNoBandIsLouderThanItsSongs()
    {
        foreach (var score in Scores())
        {
            const int steps = 400;
            for (var i = 0; i <= steps; i++)
                for (var band = 0; band < 5; band++)
                {
                    double p = i / (double)steps, a = score.LevelA(band, p), b = score.LevelB(band, p);
                    // Together they are as loud as one; where A leaves later than B comes, a little louder.
                    Assert.InRange(a * a + b * b, 0, score.Gap > 0.1 ? 1.8 : 1.3);
                    if (i == 0) continue;
                    // The quickest there is: a bass within a beat.
                    var q = (i - 1) / (double)steps;
                    Assert.True(Math.Abs(a - score.LevelA(band, q)) < 0.12 && Math.Abs(b - score.LevelB(band, q)) < 0.12, $"{score.Blend} band {band} at {p}");
                }
        }
    }

    [Fact]
    public void OnlyOneBassAtATime()
    {
        foreach (var blend in new[] { FlowBlend.Bass, FlowBlend.Harmonic, FlowBlend.Rhythm, FlowBlend.Layered })
        {
            var score = FlowComposer.Make(blend, 16, 8, 0.5, 0, Taste, true);
            var both = Enumerable.Range(0, 100).Count(i => Math.Min(score.LevelA(0, i / 100.0), score.LevelB(0, i / 100.0)) > 0.3);
            Assert.True(both <= 20, $"{blend}: {both} %");
            Assert.True(Enumerable.Range(0, 200).Max(i => Math.Pow(score.LevelA(0, i / 200.0), 2) + Math.Pow(score.LevelB(0, i / 200.0), 2)) < 1.7, $"{blend}");
            // On a bar.
            Assert.Equal(0, score.Bass.At * 16 % 4, 6);
        }
    }

    // MARK: Where the songs have their bass

    /// <summary>120 beats a minute from <paramref name="first"/> on, with bass where <paramref name="bass"/> says so.</summary>
    private static BeatGrid WithBass(double first, int beats, Func<int, bool> bass, double level = 0.3) => new()
    {
        Bpm = 120, FirstBeat = first, Confidence = 0.95, BarSure = 0.9, Energy = [.. Enumerable.Range(0, beats).Select(i => bass(i) ? 0.4f : 0.27f)],
        Bands = [.. Enumerable.Range(0, beats).SelectMany(i => new[] { BeatAnalyzer.Level(bass(i) ? level : 0.004), BeatAnalyzer.Level(0.25), BeatAnalyzer.Level(0.1) })],
    };

    /// <summary>In how many beats of the transition a song has bass and less than a quarter of it is heard.</summary>
    private static int WithoutBass(FlowPlan plan, Func<int, bool> bassA, Func<int, bool> bassB)
    {
        int start = (int)Math.Round((plan.OutStart - 120) * 2), into = (int)Math.Round(plan.InStart * 2), lost = 0;
        for (var i = 0; i < plan.Beats; i++)
        {
            double p = (i + 0.5) / plan.Beats, a = plan.Score!.LevelA(0, p), b = plan.Score.LevelB(0, p);
            var heard = (bassA(start + i) ? a * a : 0) + (bassB(into + i) ? b * b : 0);
            if ((bassA(start + i) || bassB(into + i)) && heard < 0.25) lost++;
        }
        return lost;
    }

    [Fact]
    public void TheBassIsHandedOverWhereTheSongsHaveIt()
    {
        var ways = new HashSet<FlowBlend>();
        // This song loses its bass so many beats before its end, the next one has none for so many.
        foreach (var early in new[] { 0, 4, 8, 16, 32 })
            foreach (var late in new[] { 0, 4, 8, 16, 32 })
            {
                bool BassA(int i) => i < 120 - early;
                bool BassB(int i) => i >= late;
                FlowInfo a = new() { Tail = WithBass(120, 120, BassA), Length = 180 }, b = new() { Intro = WithBass(0, 90, BassB), Length = 200 };
                foreach (var plan in FlowComposer.Ranked(a, b, 180, new TransitionChoice(), true, null, Taste).Plans)
                {
                    // (one that leaves before the next one comes breathes, and a bridge turns the louder one down)
                    if (plan.Score!.Blend is FlowBlend.Separation or FlowBlend.Bridge) continue;
                    ways.Add(plan.Score.Blend);
                    // (a song with a room is gone a little before the end)
                    Assert.True(WithoutBass(plan, BassA, BassB) <= (plan.Score.Room > 0 ? 3 : 1), $"{early} {late}: {WithoutBass(plan, BassA, BassB)} beats without bass, {plan.Why}, {plan.Score.Bass}");
                    // Never both: as quickly as the way does it, or quicker.
                    var own = FlowComposer.Make(plan.Score.Blend, plan.Beats, plan.Length, 0.5, 0, Taste, true).Bass;
                    Assert.True(plan.Score.Bass.Width <= own.Width + 1e-9, $"{plan.Score.Blend}");
                    // Both have it all the time: the way's own place.
                    if (early == 0 && late == 0 && plan.Score.Blend != FlowBlend.Vocal) Assert.Equal(own, plan.Score.Bass);
                }
            }
        Assert.True(ways.Count >= 6, string.Join(", ", ways));
    }

    [Fact]
    public void AQuieterBassIsABassToo()
    {
        // Both have theirs all the time, one of them so many dB louder: the way's own place, as with two alike.
        foreach (var apart in new[] { -12, -6, -3, 0, 3, 6, 12 })
            foreach (var beats in new[] { 8, 16, 32 })
            {
                double levelA = 0.3 * Math.Pow(10, Math.Min(0, -apart) / 20.0), levelB = 0.3 * Math.Pow(10, Math.Min(0, apart) / 20.0);
                FlowInfo a = new() { Tail = WithBass(120, 120, _ => true, levelA), Length = 180 }, b = new() { Intro = WithBass(0, 90, _ => true, levelB), Length = 200 };
                foreach (var blend in new[] { FlowBlend.Bass, FlowBlend.Silk, FlowBlend.Floating })
                    Assert.Equal(FlowComposer.Make(blend, beats, beats / 2.0, 0.5, 0, Taste, true).Bass, Plan(a, b, choice: new TransitionChoice { Blend = blend, Beats = beats })!.Score!.Bass);
            }
    }

    [Fact]
    public void ABassThatRestsAgainIsNotCarriedYet()
    {
        // The next song's bass is loud for six beats, then rests for four; this one's goes on, quieter.
        static bool BassB(int i) => i is < 6 or >= 10;
        FlowInfo a = new() { Tail = WithBass(120, 120, _ => true, 0.12), Length = 180 }, b = new() { Intro = WithBass(0, 90, BassB, 0.4), Length = 200 };
        foreach (var blend in new[] { FlowBlend.Bass, FlowBlend.Silk })
        {
            var plan = Plan(a, b, choice: new TransitionChoice { Blend = blend, Beats = 16 })!;
            var own = FlowComposer.Make(blend, 16, 8, 0.5, 0, Taste, true).Bass;
            Assert.True(plan.Score!.Bass.At >= own.At, $"{blend}: {plan.Score.Bass}");
            Assert.True(WithoutBass(plan, _ => true, BassB) <= 1, $"{blend}: {plan.Score.Bass}");
        }
    }

    [Fact]
    public void WhereSomeonePutTheSongsTheBassStays()
    {
        FlowInfo a = new() { Tail = WithBass(120, 120, _ => true), Length = 180 }, b = new() { Intro = WithBass(0, 90, i => i >= 12), Length = 200 };
        var bass = new TransitionChoice { Blend = FlowBlend.Bass, Beats = 16 };
        var own = FlowComposer.Make(FlowBlend.Bass, 16, 8, 0.5, 0, Taste, true).Bass;
        Assert.True(Plan(a, b, choice: bass)!.Score!.Bass.At > own.At);
        Assert.Equal(own, Plan(a, b, choice: bass with { OutShift = -4 })!.Score!.Bass);
        Assert.Equal(own, Plan(a, b, choice: bass with { InShift = 4 })!.Score!.Bass);
        // Nor where the listener wants the bass with the rest.
        var off = Plan(a, b, Taste with { BassHandover = false }, choice: bass)!.Score!;
        Assert.Equal(off.Mid.At, off.Bass.At, 9);
    }

    // MARK: The sound

    private static float[] Tone(double hz, double seconds, float level = 0.5f)
    {
        var x = new float[(int)(seconds * Rate) * 2];
        for (var f = 0; f < x.Length / 2; f++) x[f * 2] = x[f * 2 + 1] = level * (float)Math.Sin(2 * Math.PI * hz * f / Rate);
        return x;
    }

    private static double Rms(ReadOnlySpan<float> x)
    {
        double s = 0;
        foreach (var v in x) s += (double)v * v;
        return Math.Sqrt(s / Math.Max(1, x.Length));
    }

    private static float[] Shaped(float[] x, FlowFX fx, int block = 1024)
    {
        var shaper = new FlowShaper(Rate, 2);
        var y = (float[])x.Clone();
        for (var f = 0; f < y.Length / 2; f += block) shaper.Process(y.AsSpan(f * 2, Math.Min(block, y.Length / 2 - f) * 2), fx);
        return y;
    }

    [Fact]
    public void FlatIsTheSongBitForBit()
    {
        var x = Tone(440, 1);
        Assert.Equal(x, Shaped(x, FlowFX.Neutral));
        // And again after it was used.
        var shaper = new FlowShaper(Rate, 2);
        var y = (float[])x.Clone();
        shaper.Process(y.AsSpan(0, 8192), new FlowFX { Tone = new FlowTone(0.1f, 0.5f, 1, 1, 0.3f), Room = 0.4f, Width = 0.5f });
        for (var n = 0; n < 200 && shaper.IsRinging; n++) shaper.Process((float[])Tone(440, 0.05), FlowFX.Neutral);
        Assert.False(shaper.IsRinging);
        y = (float[])x.Clone();
        Assert.False(shaper.Process(y, FlowFX.Neutral));
        Assert.Equal(x, y);
    }

    [Theory]
    [InlineData(50, 0)]
    [InlineData(270, 1)]
    [InlineData(1000, 2)]
    [InlineData(3500, 3)]
    [InlineData(13000, 4)]
    public void EachBandIsTurnedDownOnItsOwn(double hz, int band)
    {
        float[] levels = [1, 1, 1, 1, 1];
        levels[band] = 0.1f;
        var tone = new FlowTone(levels[0], levels[1], levels[2], levels[3], levels[4]);
        var x = Tone(hz, 1);
        var got = 20 * Math.Log10(Rms(Shaped(x, new FlowFX { Tone = tone }).AsSpan(Rate)) / Rms(x.AsSpan(Rate)));
        Assert.InRange(got, -21, -7);
        // As the formula the planner counts with says.
        Assert.Equal(10 * Math.Log10(FlowShaper.Power(tone, hz)), got, 0.3);
        foreach (var (other, at) in new[] { (50.0, 0), (1000.0, 2), (13000.0, 4) })
            if (Math.Abs(at - band) > 1)
                Assert.InRange(10 * Math.Log10(FlowShaper.Power(tone, other)), -1.5, 0.5);
    }

    [Fact]
    public void TheBlockSizeDoesNotMatter()
    {
        var x = Tone(200, 1);
        var fx = new FlowFX { Tone = new FlowTone(0.3f, 0.6f, 1, 0.8f, 0.5f), Width = 0.6f, Room = 0.3f, Body = 0.8f };
        var one = Shaped(x, fx, 4096);
        foreach (var block in new[] { 64, 441, 1024 })
        {
            var other = Shaped(x, fx, block);
            // The settings glide in over the first block; from then on it is the same sound.
            for (var i = Rate; i < one.Length; i++) Assert.Equal(one[i], other[i], 0.004f);
        }
    }

    [Fact]
    public void TheRoomIsShortAndNeverLoud()
    {
        var room = new FlowRoom(Rate);
        var rng = new Random(5);
        double loudest = 0, input = 0, output = 0;
        for (var i = 0; i < Rate; i++)
        {
            float x = (float)(rng.NextDouble() - 0.5);
            var (l, r) = room.Run(x, x);
            if (i < Rate / 2) continue;
            (input, output) = (input + x * x, output + (l * l + r * r) / 2);
        }
        Assert.InRange(Math.Sqrt(output / input), 0.1, 1.1);
        for (var i = 0; i < Rate * FlowRoom.Length * 1.2; i++)
        {
            var (l, r) = room.Run(0, 0);
            if (i > Rate * FlowRoom.Length) loudest = Math.Max(loudest, Math.Max(Math.Abs(l), Math.Abs(r)));
        }
        Assert.True(loudest < 0.002, $"{loudest}");
        room.Flush();
        for (var i = 0; i < Rate * 2; i++) room.Run(0, 0);
        room.Flush();
        Assert.False(room.Rings);
    }

    /// <summary>Both songs of a plan through their effects, as the players run them.</summary>
    private static (float[] A, float[] B) Mixed(FlowPlan plan, float[] a, float[] b, int block)
    {
        double from = plan.OutStart - 1, bFrom = plan.InStart - plan.Rate;
        foreach (var (x, isA) in new[] { (a, true), (b, false) })
        {
            var fp = new FlowProcessor(Rate, 2);
            for (var f = 0; f < x.Length / 2; f += block)
            {
                var span = x.AsSpan(f * 2, Math.Min(block, x.Length / 2 - f) * 2);
                if (isA) fp.Process(span, from + (double)f / Rate, plan.AtA);
                else fp.Process(span, bFrom + (double)f / Rate * plan.Rate, s => plan.AtB(s));
            }
        }
        return (a, b);
    }

    [Fact]
    public void ATransitionHasNoHoleNoClickAndLeavesTheNextSongAsItIs()
    {
        var seen = new HashSet<FlowBlend>();
        foreach (var (a, b) in FlowChooserTests.Pairs(120))
        {
            var plan = Plan(a, b, Taste with { Intensity = 100 })!;
            if (!seen.Add(plan.Score!.Blend)) continue;
            // Two steady chords that have nothing to do with each other, as loud as each other.
            var seconds = plan.Length + 3;
            float[] Chord(params double[] notes)
            {
                var sum = new float[(int)(seconds * Rate) * 2];
                foreach (var hz in notes)
                {
                    var part = Tone(hz, seconds, 0.12f);
                    for (var i = 0; i < sum.Length; i++) sum[i] += part[i];
                }
                return sum;
            }
            float[] rawA = Chord(55, 220, 330, 1100, 3300, 8000), rawB = Chord(65.4, 261, 392, 1300, 3900, 9100);
            var (outA, outB) = Mixed(plan, (float[])rawA.Clone(), (float[])rawB.Clone(), 1024);
            var whole = Rms(rawA);
            double least = 9, most = 0, step = 0, usual = 0, peak = 0;
            var window = Rate / 5 * 2;
            var mix = outA.Zip(outB, (x, y) => x + y).ToArray();
            // From where B's run-up sounds (silent) on.
            for (var i = 0; i + window <= mix.Length; i += window / 2) (least, most) = (Math.Min(least, Rms(mix.AsSpan(i, window))), Math.Max(most, Rms(mix.AsSpan(i, window))));
            for (var i = 4; i < mix.Length; i++)
            {
                step = Math.Max(step, Math.Abs(mix[i] - 2 * mix[i - 2] + mix[i - 4]));
                usual = Math.Max(usual, Math.Abs(rawA[i] - 2 * rawA[i - 2] + rawA[i - 4]) + Math.Abs(rawB[i] - 2 * rawB[i - 2] + rawB[i - 4]));
                peak = Math.Max(peak, Math.Abs(mix[i]));
            }
            var name = $"{plan.Score.Blend} {plan.Beats}";
            // (a bridge meets the other song's level first, a separation may breathe)
            var floor = plan.Score.Blend is FlowBlend.Bridge ? 0.35 : 0.5;
            Assert.True(least > whole * floor, $"{name}: a hole of {20 * Math.Log10(least / whole):F1} dB");
            // (an ending that dies away has the next song under it: these chords don't die away)
            Assert.True(most < whole * (plan.Score.Blend is FlowBlend.Outro ? 1.42 : 1.3), $"{name}: {20 * Math.Log10(most / whole):F1} dB too loud");
            Assert.True(step <= usual * 1.02, $"{name}: a click of {step} (songs {usual})");
            Assert.True(peak < 1.45, $"{name}: peak {peak}");
            // After it, B is itself, sample for sample.
            var after = (int)((1 + plan.Length + 1.6) * Rate) * 2;
            Assert.Equal(rawB[after..], outB[after..]);
            // And A is gone.
            var gone = (int)((1 + plan.Length + 0.1) * Rate) * 2;
            Assert.True(Rms(outA.AsSpan(gone)) < 1e-6, name);
        }
        Assert.True(seen.Count >= 7, string.Join(", ", seen));
    }

    [Fact]
    public void ItIsFarFasterThanTheMusic()
    {
        // Everything on at once takes about 2 ms for a second of music (release build, 2026-12-23). This only sees it
        // getting hundreds of times slower, so a debug build on a busy machine passes.
        var shaper = new FlowShaper(Rate, 2);
        var block = Tone(300, 0.02);
        var fx = new FlowFX { Tone = new FlowTone(0.3f, 0.6f, 1, 0.8f, 0.5f), Width = 0.6f, Room = 0.3f, Body = 0.8f };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 150; i++) shaper.Process(block, fx);
        Assert.True(clock.Elapsed.TotalSeconds < 3, $"3 s of music in {clock.Elapsed.TotalSeconds:F2} s");
    }

    [Fact]
    public void NothingIsAllocatedWhileItPlays()
    {
        var plan = FlowChooserTests.Pairs(30).Select(p => Plan(p.A, p.B, Taste with { Intensity = 100 })!).First(p => p.Score!.Room > 0);
        var fp = new FlowProcessor(Rate, 2);
        var block = Tone(300, 0.02);
        Func<double, FlowFX> at = plan.AtA;
        void Run()
        {
            for (var t = plan.OutStart - 0.5; t < plan.OutEnd + 0.5; t += 0.02) fp.Process(block, t, at);
        }
        Run();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Run();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // MARK: The cases both apps run

    private static JsonArray Lines(IReadOnlyList<SungLine>? sung) => [.. (sung ?? []).Select(l => (JsonNode)new JsonArray(l.Start, l.End))];
    private static IReadOnlyList<SungLine>? Sung(JsonNode? json) => json is JsonArray { Count: > 0 } lines ? [.. lines.Select(l => new SungLine((double)l![0]!, (double)l[1]!))] : null;

    private static JsonArray Sounds(FlowPlan plan)
    {
        var all = new JsonArray();
        foreach (var part in new[] { 0, 0.1, 0.3, 0.5, 0.7, 0.93, 1 })
        {
            var (a, b) = plan.Fx(part * plan.Length);
            all.Add(new JsonArray([part, .. new[] { a.Gain, a.Tone.Bass, a.Tone.LowMid, a.Tone.Mid, a.Tone.Presence, a.Tone.Air, a.Width, a.Room, a.Body, b.Gain, b.Tone.Bass, b.Tone.LowMid, b.Tone.Mid, b.Tone.Presence, b.Tone.Air }.Select(v => (JsonNode)Math.Round(v, 3))]));
        }
        return all;
    }

    private static JsonNode? Expected(FlowPlan? plan) => plan is null ? null : new JsonObject
    {
        ["blend"] = plan.Score!.Blend.RawValue(), ["style"] = plan.Style.RawValue(), ["beats"] = plan.Beats,
        ["outStart"] = Math.Round(plan.OutStart, 6), ["outEnd"] = Math.Round(plan.OutEnd, 6), ["inStart"] = Math.Round(plan.InStart, 6), ["rate"] = Math.Round(plan.Rate, 9),
        ["reasons"] = new JsonArray([.. plan.Reasons.Select(r => JsonSerializer.SerializeToNode(r))]), ["sounds"] = Sounds(plan),
    };

    private static FlowPlan? Plan(JsonNode c) => FlowTempo.Plan(
        c["a"]!.Deserialize(FlowJsonContext.Default.FlowInfo)! with { Sung = Sung(c["sungA"]) }, c["b"]!.Deserialize(FlowJsonContext.Default.FlowInfo)! with { Sung = Sung(c["sungB"]) },
        180, c["choice"]!.Deserialize(FlowJsonContext.Default.TransitionChoice)!, (bool)c["effects"]!, (double?)c["earliest"], (double)c["rateA"]!, 1,
        taste: c["taste"]!.Deserialize(FlowJsonContext.Default.FlowTaste)!, recentBlends: c["recent"] is JsonArray recent ? [.. recent.Select(r => FlowBlends.Parse((string)r!)!.Value)] : null);

    [Fact]
    public void TheSharedCases()
    {
        // SONGLESS_WRITE_FIXTURES=<folder>: written again (the cases, and what this planner makes of them).
        if (Environment.GetEnvironmentVariable("SONGLESS_WRITE_FIXTURES") is { Length: > 0 } folder) Write(Path.Combine(folder, "flow-composer.json"));
        var cases = JsonNode.Parse(T.Fixture("flow-composer"))!["cases"]!.AsArray();
        Assert.True(cases.Count >= 40);
        foreach (var c in cases)
            Assert.Equal(c!["expect"]?.ToJsonString() ?? "none", Expected(Plan(c))?.ToJsonString() ?? "none");
        Assert.Equal(FlowCombinationTests.Pairs.Select(p => p.Name), cases.Select(c => (string?)c!["name"]).OfType<string>());
        Assert.Equal(FlowBlends.All.Length, cases.Select(c => (string?)c!["expect"]?["blend"]).Distinct().Count());
        // "Only one plays the bass" isn't said of a way that only mixes the volumes.
        Assert.DoesNotContain(cases, c => c!["expect"] is { } e && ((string?)e["blend"] == "invisible" || !(bool)c["effects"]!) && e["reasons"]!.AsArray().Any(r => (string?)r == "bothBass"));
    }

    private static void Write(string path)
    {
        var cases = new JsonArray();
        var seen = new Dictionary<string, int>();
        var played = new List<string>();
        var i = 0;
        foreach (var (pa, pb) in FlowChooserTests.Pairs(1200))
        {
            var (a, b) = (pa, pb);
            i++;
            var choice = i % 9 == 0 ? new TransitionChoice { Beats = 8 } : i % 11 == 0 ? new TransitionChoice { OutShift = -4, InShift = 4 }
                : i % 10 == 0 ? new TransitionChoice { Blend = FlowBlends.All[i / 10 % FlowBlends.All.Length] } : new TransitionChoice();
            var taste = new FlowTaste
            {
                Character = (FlowCharacter)(i % 3), Length = i % 5 == 4 ? (FlowLength)(i / 5 % 4) : FlowLength.Automatic, Intensity = i % 4 == 3 ? i % 101 : FlowTaste.DefaultIntensity,
                BassHandover = i % 23 != 0, ProtectVocals = i % 29 != 0, Harmony = i % 31 != 0, EvenLoudness = i % 21 != 0, NaturalOutros = i % 25 != 0,
            };
            if (i % 7 == 3) b = b with { Intro = b.Intro! with { Confidence = 0.12 } };
            var c = new JsonObject
            {
                ["a"] = JsonSerializer.SerializeToNode(i % 41 == 0 ? FlowPlanner.Unmeasured : a, FlowJsonContext.Default.FlowInfo),
                ["b"] = JsonSerializer.SerializeToNode(i % 37 == 0 ? FlowPlanner.Unmeasured : b, FlowJsonContext.Default.FlowInfo),
                ["sungA"] = Lines(a.Sung), ["sungB"] = Lines(b.Sung), ["choice"] = JsonSerializer.SerializeToNode(choice, FlowJsonContext.Default.TransitionChoice),
                ["taste"] = JsonSerializer.SerializeToNode(taste, FlowJsonContext.Default.FlowTaste),
                ["effects"] = i % 13 != 0, ["earliest"] = i % 17 == 0 ? 168.0 : null, ["rateA"] = i % 19 == 0 ? 1.1 : 1.0,
            };
            if (i % 4 == 2 && played.Count >= 6) c["recent"] = new JsonArray([.. played.TakeLast(6).Select(w => (JsonNode)w)]);
            c = JsonNode.Parse(c.ToJsonString())!.AsObject();
            var expect = Expected(Plan(c));
            var way = (string?)expect?["blend"] ?? "none";
            if (expect is not null) played.Add(way);
            if (seen.GetValueOrDefault(way) >= 5) continue;
            seen[way] = seen.GetValueOrDefault(way) + 1;
            c["expect"] = expect;
            cases.Add((JsonNode)c);
        }
        // The songs that come one after another, by name (FlowCombinationTests).
        foreach (var (name, a, b) in FlowCombinationTests.Pairs)
        {
            var c = new JsonObject
            {
                ["name"] = name,
                ["a"] = JsonSerializer.SerializeToNode(a, FlowJsonContext.Default.FlowInfo), ["b"] = JsonSerializer.SerializeToNode(b, FlowJsonContext.Default.FlowInfo),
                ["sungA"] = Lines(a.Sung), ["sungB"] = Lines(b.Sung), ["choice"] = JsonSerializer.SerializeToNode(new TransitionChoice(), FlowJsonContext.Default.TransitionChoice),
                ["taste"] = JsonSerializer.SerializeToNode(new FlowTaste(), FlowJsonContext.Default.FlowTaste), ["effects"] = true, ["earliest"] = null, ["rateA"] = 1.0,
            };
            c = JsonNode.Parse(c.ToJsonString())!.AsObject();
            c["expect"] = Expected(Plan(c));
            cases.Add((JsonNode)c);
        }
        File.WriteAllText(path, new JsonObject
        {
            ["about"] = "What Flow Experimental does with two songs (FlowComposer.cs, FlowComposer.swift). Made-up measurements; written by FlowExperimentalTests.cs (SONGLESS_WRITE_FIXTURES).",
            ["cases"] = cases,
        }.ToJsonString() + "\n");
    }
}
