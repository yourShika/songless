using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Tests;

/// <summary>What Automatic does with two songs (<see cref="FlowChooser"/>): the shared cases in Fixtures/flow-chooser.json,
/// which the iPhone's planner is tested against too (Tests/SonglessLogicTests/FlowChooserTests.swift), and what it must
/// never do, over many made-up pairs.</summary>
public class FlowChooserTests
{
    /// <summary>A song made of parts: how long each is (beats) and how loud its bass, middle and top are.</summary>
    private static BeatGrid Song(double bpm, double first, params (int Beats, double Bass, double Middle, double Top)[] parts)
    {
        var energy = new List<float>();
        var bands = new List<byte>();
        foreach (var (beats, bass, middle, top) in parts)
            for (var i = 0; i < beats; i++)
            {
                energy.Add((float)Math.Round(Math.Sqrt(bass * bass + middle * middle + top * top), 3));
                bands.AddRange([BeatAnalyzer.Level(bass), BeatAnalyzer.Level(middle), BeatAnalyzer.Level(top)]);
            }
        return new BeatGrid { Bpm = bpm, FirstBeat = first, BarPhase = 0, Confidence = 0.95, BarSure = 0.9, Energy = [.. energy], Bands = [.. bands] };
    }

    private static (int, double, double, double) Full(int beats) => (beats, 0.3, 0.25, 0.1);
    private static (int, double, double, double) Quiet(int beats) => (beats, 0.01, 0.05, 0.02);

    // C major and what a scale there looks like, and F sharp major.
    private static readonly byte[] C = [255, 20, 160, 20, 220, 150, 20, 240, 20, 160, 20, 120];
    private static byte[] Moved(int semitones) => [.. Enumerable.Range(0, 12).Select(i => C[(i - semitones + 12) % 12])];

    private static FlowInfo Ending(BeatGrid tail, byte[]? chroma = null) => new() { Tail = tail with { Chroma = chroma ?? C }, Length = 180 };
    private static FlowInfo Starting(BeatGrid intro, byte[]? chroma = null) => new() { Intro = intro with { Chroma = chroma ?? C }, Lead = intro.FirstBeat, Length = 200 };

    private static FlowPlan Auto(FlowInfo a, FlowInfo b) => FlowPlanner.Plan(a, b, 180, new TransitionChoice())!;

    [Fact]
    public void ABuildUpEndsInTheDrop()
    {
        var b = Song(124, 0.1, Quiet(32), Full(60));
        var plan = Auto(Ending(Song(122, 120, Full(120))), Starting(b));
        Assert.Equal(FlowRecipe.Drop, plan.Recipe);
        // The drop (beat 32) falls on the end.
        Assert.Equal(b.TimeOfBeat(32), plan.InStart + plan.Length * plan.Rate, 2);
        Assert.Equal(MixEQ.SwapEnd, plan.Parts.EQ);
    }

    [Fact]
    public void TemposFarApartNeverRunSideBySide()
    {
        foreach (var bpm in new[] { 91, 95, 100, 141, 150 })
        {
            var plan = Auto(Ending(Song(120, 120, Full(120))), Starting(Song(bpm, 0.1, Full(90))));
            Assert.False(plan.Recipe!.Value.IsMatched());
            Assert.Equal(1, plan.Rate);
            Assert.True(plan.Beats <= 4, $"{plan.Recipe} {plan.Beats} at {bpm}");
        }
    }

    [Fact]
    public void ClashingNotesAreNotHeldTogether()
    {
        var a = Ending(Song(120, 120, Full(120)));
        Assert.Equal(1, FlowChooser.Harmony(C, Moved(7)));
        Assert.Equal(1, FlowChooser.Harmony(C, C));
        Assert.Equal(-1, FlowChooser.Harmony(C, Moved(6)));
        Assert.Equal(0, FlowChooser.Harmony(C, null));
        var clash = Auto(a, Starting(Song(121, 0.1, Quiet(8), Full(80)), Moved(6)));
        Assert.DoesNotContain(clash.Recipe, new FlowRecipe?[] { FlowRecipe.Blend, FlowRecipe.Handover });
    }

    [Fact]
    public void NoHoleBeforeAnEndingThatFadesAway()
    {
        // The last 24 s fade to nothing; the next song starts at once.
        var a = Ending(Song(120, 120, Full(72), Quiet(48)));
        var plan = Auto(a, Starting(Song(150, 0.1, Full(90))));
        Assert.InRange(plan.OutStart, 140, 156.5);
    }

    [Fact]
    public void ALineIsNotCutOffAndTwoVoicesDontMeet()
    {
        var a = Ending(Song(120, 120, Full(120)));
        var b = Starting(Song(121, 0.1, Full(90)));
        // A sings until 176 s, B from its start on.
        var sung = a with { Sung = [new(120, 176)] };
        var both = b with { Sung = [new(0.5, 60)] };
        var plan = Auto(sung, both);
        var together = Math.Min(176, plan.OutEnd) - plan.OutStart;
        Assert.True(together <= 2.1, $"{plan.Recipe} {plan.Beats} at {plan.OutStart}: {together} s of two voices");
        // B's first line comes after a quiet start: it isn't skipped.
        var late = Starting(Song(150, 0.1, Quiet(48), Full(40))) with { Sung = [new(4, 8)] };
        Assert.True(Auto(a, late).InStart < 4);
        // Nobody sings there: the quiet start may be skipped, or lie under the last song.
        Assert.NotNull(Auto(a, late with { Sung = [new(25, 30)] }));
    }

    [Fact]
    public void TheFilterBeginsBeforeTheNextSong()
    {
        var plan = new FlowPlan(TransitionStyle.Filter, 100, 102, 0, 1, 0.5, 4, FlowRecipe.Lift.Mix()) { Recipe = FlowRecipe.Lift, LeadBeats = 8 };
        Assert.Equal(96, plan.LeadStart);
        Assert.Equal(FlowFX.Neutral, plan.Before(-4.5));
        Assert.Equal(1, plan.Before(-2).Gain);
        Assert.InRange(plan.Before(-2).HighPass, 60, 120);
        Assert.True(plan.Before(-0.01).HighPass > plan.Before(-2).HighPass);
        // Without a step where the next song comes in.
        Assert.Equal(plan.Before(-0.001).HighPass, plan.Fx(0).A.HighPass, 1f);
        Assert.Equal(0, plan.Fx(0).B.Gain);
        Assert.Equal(FlowFX.Neutral, plan.Before(0.1));
        // The trail: the last beat goes into the echo, then this song is gone and only the echo is left.
        var trail = new FlowPlan(TransitionStyle.Echo, 100, 102, 0, 1, 0.5, 4, FlowRecipe.Trail.Mix()) { Recipe = FlowRecipe.Trail, LeadBeats = 1 };
        Assert.True(trail.Before(-0.2).EchoSend > 0);
        Assert.Equal(1, trail.Before(-0.2).Dry);
        Assert.Equal(0, trail.Fx(0.2).A.Dry);
        Assert.Equal(0, trail.Fx(0.2).A.EchoSend);
        Assert.True(trail.Fx(0.2).A.EchoFeedback > 0.3);
    }

    [Fact]
    public void AQuietStartIsHeardWithoutASureBeatToo()
    {
        // BUG-01: B's beat isn't sure, its first 32 beats are quiet. Its loudness was taken for full then: a hard way in
        // went into the quiet start, a hole of 15 dB and more. Now it comes in where it gets going, or under a longer mix.
        var intro = Song(124, 0.1, Quiet(32), Full(60)) with { Confidence = 0.1 };
        var plan = Auto(Ending(Song(122, 120, Full(120))), Starting(intro));
        Assert.True(plan.Recipe is not (FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Trail or FlowRecipe.Cut) || plan.InStart >= intro.TimeOfBeat(28),
            $"{plan.Recipe} in at {plan.InStart:F1} s");
        // Without any beat in it at all, as before: from its start.
        Assert.Equal(0.1, Auto(Ending(Song(122, 120, Full(120))), new FlowInfo { Lead = 0.1, Length = 200 }).InStart, 3);
    }

    [Fact]
    public void AStartWithMusicInItIsHeard()
    {
        // FRAGE-01: B's first eight bars are music, only quieter than what follows: it starts from its start (by any way,
        // the drop too), not 30 s in.
        var intro = Song(124, 0.1, (32, 0.12, 0.12, 0.05), Full(60));
        var plan = Auto(Ending(Song(122, 120, Full(120))), Starting(intro));
        Assert.True(plan.InStart < intro.TimeOfBeat(8), $"{plan.Recipe} in at {plan.InStart:F1} s");
        // Its first eight bars all but empty: come into it where it begins, or end in its drop (ABuildUpEndsInTheDrop).
        var empty = Song(124, 0.1, Quiet(32), Full(60));
        var into = Auto(Ending(Song(122, 120, Full(120))), Starting(empty));
        Assert.True(into.Recipe == FlowRecipe.Drop || into.InStart >= empty.TimeOfBeat(24), $"{into.Recipe} in at {into.InStart:F1} s");
    }

    [Fact]
    public void KeysNearOnTheCircleOfFifthsGoTogether()
    {
        Assert.Equal((0, false), FlowChooser.Key(C));
        Assert.Equal((7, false), FlowChooser.Key(Moved(7)));
        Assert.Null(FlowChooser.Key(null));
        Assert.Null(FlowChooser.Key(new byte[12]));
        Assert.Equal(0, FlowChooser.Camelot((0, false), (9, true)));
        Assert.Equal(1, FlowChooser.Camelot((0, false), (7, false)));
        Assert.Equal(1, FlowChooser.Camelot((0, false), (4, true)));
        Assert.Equal(6, FlowChooser.Camelot((0, false), (6, false)));
        // A minor, the relative of C: the notes alike, the keys too.
        byte[] minor = [200, 20, 120, 20, 150, 120, 20, 160, 20, 255, 20, 140];
        Assert.Equal((9, true), FlowChooser.Key(minor));
        Assert.Equal(1, FlowChooser.Harmony(C, minor));
    }

    [Fact]
    public void AFilterClosesLessWhereTheSongWouldBeGone()
    {
        // Depth: how far the filters close. All the way: the corner of the sweep as before.
        var lift = new FlowPlan(TransitionStyle.Filter, 100, 102, 0, 1, 0.5, 4, FlowRecipe.Lift.Mix()) { Recipe = FlowRecipe.Lift, LeadBeats = 8 };
        var half = lift with { Depth = 0.45 };
        Assert.Equal(1800, lift.Fx(1.99).A.HighPass, 60f);
        Assert.True(half.Fx(1.99).A.HighPass < 200, $"{half.Fx(1.99).A.HighPass}");
        // Without a step where the next song comes in, at any depth.
        Assert.Equal(half.Before(-0.001).HighPass, half.Fx(0).A.HighPass, 1f);
        // What passes it: the bass is gone through a high-pass at 1.8 kHz, the top stays.
        Assert.True(FlowChooser.Pass(lift.Fx(1.99).A, 0) < 0.001);
        Assert.True(FlowChooser.Pass(lift.Fx(1.99).A, 2) > 0.6);
        Assert.Equal(1, FlowChooser.Pass(FlowFX.Neutral, 1));
    }

    [Fact]
    public void DifferentPairsGoDifferentWays()
    {
        var recipes = new Dictionary<FlowRecipe, int>();
        foreach (var (a, b) in Pairs(600))
        {
            var plan = FlowPlanner.Plan(a, b, 180, new TransitionChoice())!;
            recipes[plan.Recipe!.Value] = recipes.GetValueOrDefault(plan.Recipe.Value) + 1;
            Assert.InRange(plan.OutStart - plan.LeadBeats * plan.Beat, 120, 180);
            Assert.InRange(plan.OutEnd, plan.OutStart, 180);
            Assert.True(plan.InStart >= 0);
            Assert.InRange(plan.Rate, 1 - FlowPlanner.MaxBend, 1 + FlowPlanner.MaxBend);
            // The same again.
            Assert.Equal(plan, FlowPlanner.Plan(a, b, 180, new TransitionChoice()));
        }
        Assert.True(recipes.Count >= 9, string.Join(", ", recipes));
        Assert.True(recipes.Values.Max() < 600 * 0.4, string.Join(", ", recipes));
    }

    [Fact]
    public void OneAfterAnotherTheWaysVary()
    {
        // UX-03: pairs played one after another, Automatic remembering its last ways.
        var recent = new List<FlowRecipe>();
        var count = new Dictionary<FlowRecipe, int>();
        foreach (var (a, b) in Pairs(300))
        {
            var plan = FlowPlanner.Plan(a, b, 180, new TransitionChoice(), recent: recent)!;
            var way = plan.Recipe!.Value;
            Assert.False(recent.Count >= 2 && recent[^1] == way && recent[^2] == way, $"three times {way}");
            count[way] = count.GetValueOrDefault(way) + 1;
            recent.Add(way);
            if (recent.Count > FlowVariety.Remembered) recent.RemoveAt(0);
            // What its points were made of, for the log.
            Assert.Contains(way.RawValue(), plan.Why);
        }
        Assert.True(count.Values.Max() <= 300 * 0.35, string.Join(", ", count));
        // Only where nothing else goes: three times the same (without effects and a beat only a few ways are left).
        Assert.Equal(-1000, FlowChooser.Variety(FlowRecipe.Dive, [FlowRecipe.Dive, FlowRecipe.Dive]));
        Assert.Equal(0, FlowChooser.Variety(FlowRecipe.Dive, null));
        Assert.True(FlowChooser.Variety(FlowRecipe.Lift, [.. Enumerable.Repeat(FlowRecipe.Lift, 6), FlowRecipe.Cut]) < FlowChooser.Variety(FlowRecipe.Lift, [FlowRecipe.Lift, FlowRecipe.Cut]));
    }

    [Fact]
    public void ASavedOrPickedTransitionIsNotVaried()
    {
        var (a, b) = Pairs(1).First();
        var picked = new TransitionChoice { Style = TransitionStyle.Filter };
        var once = FlowPlanner.Plan(a, b, 180, picked)!;
        Assert.Equal(once, FlowPlanner.Plan(a, b, 180, picked, recent: [.. Enumerable.Repeat(FlowRecipe.Lift, 20)]));
        var auto = FlowPlanner.Plan(a, b, 180, new TransitionChoice())!;
        Assert.NotEqual(auto.Recipe, FlowPlanner.Plan(a, b, 180, new TransitionChoice(), recent: [auto.Recipe!.Value, auto.Recipe.Value])!.Recipe);
        // The players vary only Automatic as it is: one moved, given a length or picked plays as the editor showed it.
        var variety = new FlowVariety();
        variety.Played(FlowRecipe.Dive);
        Assert.Equal([FlowRecipe.Dive], variety.For(new TransitionChoice()));
        Assert.Null(variety.For(new TransitionChoice { OutShift = 2 }));
        Assert.Null(variety.For(new TransitionChoice { InShift = -1 }));
        Assert.Null(variety.For(new TransitionChoice { Beats = 16 }));
        Assert.Null(variety.For(picked));
    }

    /// <summary>Made-up pairs of songs: tempos, keys, starts and endings of every kind.</summary>
    internal static IEnumerable<(FlowInfo A, FlowInfo B)> Pairs(int count)
    {
        var rng = new Random(20261214);
        double[] tempos = [84, 92, 100, 108, 118, 120, 124, 126, 128, 140, 150, 174];
        (int, double, double, double) Part(int beats) => rng.Next(4) switch
        {
            0 => Quiet(beats),
            1 => (beats, 0.02, 0.2, 0.08),
            2 => (beats, 0.25, 0.1, 0.05),
            _ => Full(beats),
        };
        for (var i = 0; i < count; i++)
        {
            double bpmA = tempos[rng.Next(tempos.Length)] + rng.Next(40) / 10.0, bpmB = tempos[rng.Next(tempos.Length)] + rng.Next(40) / 10.0;
            int beatsA = (int)(60 * bpmA / 60), beatsB = (int)(45 * bpmB / 60);
            var end = 8 * rng.Next(0, 6);
            var start = 16 * rng.Next(0, 4);
            var a = Ending(Song(bpmA, 120 + rng.Next(40) / 100.0, Full(beatsA - end - 16), Part(16), Part(end)) with { BarPhase = rng.Next(4), BarSure = rng.Next(30, 100) / 100.0 }, Moved(rng.Next(12)));
            var b = Starting(Song(bpmB, rng.Next(60) / 100.0, Part(start), Part(16), Full(Math.Max(8, beatsB - start - 16))) with { BarPhase = rng.Next(4), BarSure = rng.Next(30, 100) / 100.0 }, Moved(rng.Next(12)));
            if (rng.Next(2) == 0) a = a with { Sung = [new(130, 140), new(150, 160 + rng.Next(18))] };
            if (rng.Next(2) == 0) b = b with { Sung = [new(rng.Next(25), 40)] };
            yield return (a, b);
        }
    }

    // MARK: The cases both apps run

    private static JsonArray Lines(IReadOnlyList<SungLine>? sung) => [.. (sung ?? []).Select(l => (JsonNode)new JsonArray(l.Start, l.End))];
    private static IReadOnlyList<SungLine>? Sung(JsonNode? json) => json is JsonArray { Count: > 0 } lines ? [.. lines.Select(l => new SungLine((double)l![0]!, (double)l[1]!))] : null;

    private static JsonArray Sounds(FlowPlan plan)
    {
        var all = new JsonArray();
        foreach (var beat in new[] { -6, -0.5, 0, 0.4, 1.5, 3, 7.5 })
        {
            var t = beat * plan.Beat;
            var (a, b) = t < 0 ? (plan.Before(t), new FlowFX()) : plan.Fx(t);
            all.Add(new JsonArray([beat, .. new[] { a.Gain, a.Dry, a.HighPass, a.LowPass, a.EchoSend, a.EchoFeedback, a.EchoDelay, b.Gain, b.HighPass, b.LowPass }.Select(v => (JsonNode)Math.Round(v, 3))]));
        }
        return all;
    }

    private static JsonNode? Expected(FlowPlan? plan) => plan is null ? null : new JsonObject
    {
        ["recipe"] = plan.Recipe?.RawValue(), ["style"] = plan.Style.RawValue(), ["beats"] = plan.Beats, ["lead"] = plan.LeadBeats,
        ["outStart"] = Math.Round(plan.OutStart, 6), ["outEnd"] = Math.Round(plan.OutEnd, 6), ["inStart"] = Math.Round(plan.InStart, 6), ["rate"] = Math.Round(plan.Rate, 9),
        ["sounds"] = Sounds(plan),
    };

    private static FlowPlan? Plan(JsonNode c) => FlowTempo.Plan(
        c["a"]!.Deserialize(FlowJsonContext.Default.FlowInfo)! with { Sung = Sung(c["sungA"]) }, c["b"]!.Deserialize(FlowJsonContext.Default.FlowInfo)! with { Sung = Sung(c["sungB"]) },
        180, c["choice"]!.Deserialize(FlowJsonContext.Default.TransitionChoice)!, (bool)c["effects"]!, (double?)c["earliest"], (double)c["rateA"]!, 1,
        c["recent"] is JsonArray recent ? [.. recent.Select(r => FlowRecipes.All.First(w => w.RawValue() == (string)r!))] : null);

    [Fact]
    public void TheSharedCases()
    {
        // SONGLESS_WRITE_FIXTURES=<folder>: written again (the cases, and what this planner makes of them).
        if (Environment.GetEnvironmentVariable("SONGLESS_WRITE_FIXTURES") is { Length: > 0 } folder) Write(Path.Combine(folder, "flow-chooser.json"));
        var cases = JsonNode.Parse(T.Fixture("flow-chooser"))!["cases"]!.AsArray();
        Assert.True(cases.Count >= 40);
        foreach (var c in cases)
            Assert.Equal(c!["expect"]?.ToJsonString() ?? "none", Expected(Plan(c))?.ToJsonString() ?? "none");
        Assert.True(cases.Select(c => (string?)c!["expect"]?["recipe"]).Distinct().Count() >= 11);
    }

    private static void Write(string path)
    {
        var cases = new JsonArray();
        var seen = new Dictionary<string, int>();
        var played = new List<string>();
        var i = 0;
        foreach (var (pa, pb) in Pairs(900))
        {
            var (a, b) = (pa, pb);
            i++;
            var choice = i % 9 == 0 ? new TransitionChoice { Beats = 8 } : i % 11 == 0 ? new TransitionChoice { OutShift = -4, InShift = 4 } : new TransitionChoice();
            // Some with B's beat unsure (its loudness counts all the same), and some with the other end of each song
            // measured too (what is loud in a song is measured over both).
            if (i % 7 == 3) b = b with { Intro = b.Intro! with { Confidence = 0.12 } };
            if (i % 5 == 1)
            {
                a = a with { Intro = Song(a.Tail!.Bpm, 0.2, Quiet(16), Full(64)) };
                b = b with { Tail = Song(b.Intro!.Bpm, 150, Full(48), (16, 0.6, 0.5, 0.2)) };
            }
            var c = new JsonObject
            {
                ["a"] = JsonSerializer.SerializeToNode(a, FlowJsonContext.Default.FlowInfo), ["b"] = JsonSerializer.SerializeToNode(i % 37 == 0 ? FlowPlanner.Unmeasured : b, FlowJsonContext.Default.FlowInfo),
                ["sungA"] = Lines(a.Sung), ["sungB"] = Lines(b.Sung), ["choice"] = JsonSerializer.SerializeToNode(choice, FlowJsonContext.Default.TransitionChoice),
                ["effects"] = i % 13 != 0, ["earliest"] = i % 17 == 0 ? 168.0 : null, ["rateA"] = i % 19 == 0 ? 1.1 : 1.0,
            };
            // Some with the ways played before (the last one twice: never a third time).
            if (i % 4 == 2 && played.Count >= 6) c["recent"] = new JsonArray([.. played.TakeLast(i % 8 == 2 ? 6 : 2).Select(w => (JsonNode)w)]);
            if (i % 8 == 6 && played.Count >= 1) c["recent"] = new JsonArray(played[^1], played[^1]);
            // The numbers as they are read, so both apps begin with the same.
            c = JsonNode.Parse(c.ToJsonString())!.AsObject();
            var plan = Plan(c);
            var expect = Expected(plan);
            var way = (string?)expect?["recipe"] ?? "none";
            if (expect?["recipe"] is not null) played.Add(way);
            // The next song opening through its filter counted on its own.
            var kind = plan?.Parts.Filter == MixFilter.LowPassOutHighPassIn ? way + " opens" : way;
            if (seen.GetValueOrDefault(kind) >= 4) continue;
            seen[kind] = seen.GetValueOrDefault(kind) + 1;
            c["expect"] = expect;
            cases.Add((JsonNode)c);
        }
        File.WriteAllText(path, new JsonObject
        {
            ["about"] = "What Flow's Automatic does with two songs (FlowChooser.cs, FlowChooser.swift). Made-up measurements; written by FlowChooserTests.cs (SONGLESS_WRITE_FIXTURES).",
            ["cases"] = cases,
        }.ToJsonString() + "\n");
    }
}
