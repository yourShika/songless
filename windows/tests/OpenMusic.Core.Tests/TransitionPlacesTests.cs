using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>Places chosen in two songs and exact lengths (<see cref="TransitionPlaces"/>). The shared cases are in
/// Tests/SonglessLogicTests/Fixtures/transition-places.json, which the iPhone runs too (TransitionPlacesTests.swift): times
/// within half a millisecond, all else equal.</summary>
public class TransitionPlacesTests
{
    // MARK: Made-up songs

    internal static BeatGrid Song(double bpm, double first, params (int Beats, double Bass, double Middle, double Top)[] parts)
    {
        var energy = new List<float>();
        var bands = new List<byte>();
        foreach (var (beats, bass, middle, top) in parts)
            for (var i = 0; i < beats; i++)
            {
                energy.Add((float)Math.Round(Math.Sqrt(bass * bass + middle * middle + top * top), 3));
                bands.AddRange([BeatAnalyzer.Level(bass), BeatAnalyzer.Level(middle), BeatAnalyzer.Level(top)]);
            }
        return new BeatGrid { Bpm = bpm, FirstBeat = first, BarPhase = 0, Confidence = 0.95, BarSure = 0.9, Energy = [.. energy], Bands = [.. bands], Chroma = [255, 20, 160, 20, 220, 150, 20, 240, 20, 160, 20, 120] };
    }

    private static (int, double, double, double) Full(int beats) => (beats, 0.3, 0.25, 0.1);
    private static (int, double, double, double) Quiet(int beats) => (beats, 0.01, 0.05, 0.02);
    private static (int, double, double, double) Voice(int beats) => (beats, 0.02, 0.2, 0.08);

    /// <summary>The grids the cases name.</summary>
    private static readonly Dictionary<string, BeatGrid> Grids = new()
    {
        // The ending song: its last minute, the minute from 60 s, one with a break in it, and its start.
        ["tail"] = Song(120, 120.1, Full(100), Quiet(18)),
        ["a120"] = Song(120, 60.1, Full(119)),
        ["a120break"] = Song(120, 60.1, Full(48), Voice(16), Quiet(16), Full(39)),
        ["a120start"] = Song(120, 0.1, Quiet(16), Full(103)),
        ["a120end"] = Song(120, 120.1, Full(119)),
        ["a87"] = Song(87, 60.25, Full(86)),
        ["aLoose"] = Song(103, 60.2, Full(100)) with { Confidence = 0.1 },
        // The next one.
        ["intro"] = Song(122, 0.2, Quiet(16), Full(75)),
        ["b122"] = Song(122, 45.15, Full(121)),
        ["b122drop"] = Song(122, 45.15, Full(40), Quiet(24), Full(57)),
        ["b61"] = Song(61, 45.3, Full(60)),
        ["b240"] = Song(240, 45.05, Full(239)),
        ["b150"] = Song(150, 45.1, Full(149)),
        ["bLoose"] = Song(131, 45.1, Voice(130)) with { Confidence = 0.12 },
        ["bEnd"] = Song(122, 135.1, Full(121)),
    };

    private static readonly FlowEdges Whole = new(0, 180, 0, 200, false);

    private static TransitionChoice At(int? outAt, int? inAt, TransitionStyle style = TransitionStyle.Auto, int beats = 0) => new() { OutAt = outAt, InAt = inAt, Style = style, Beats = beats };

    // MARK: The shared cases

    private static JsonNode Node(TransitionChoice c) => JsonSerializer.SerializeToNode(c, FlowJsonContext.Default.TransitionChoice)!;
    private static TransitionChoice Choice(JsonNode? json) => json!.Deserialize(FlowJsonContext.Default.TransitionChoice)!;
    private static JsonArray Lines(IReadOnlyList<SungLine> sung) => [.. sung.Select(l => (JsonNode)new JsonArray(l.Start, l.End))];
    private static IReadOnlyList<SungLine>? Sung(JsonNode? json) => json is JsonArray { Count: > 0 } lines ? [.. lines.Select(l => new SungLine((double)l![0]!, (double)l[1]!))] : null;
    private static JsonObject Edges(FlowEdges e) => new() { ["startA"] = e.StartA, ["endA"] = e.EndA, ["startB"] = e.StartB, ["endB"] = e.EndB, ["repeats"] = e.Repeats };
    private static FlowEdges Edges(JsonNode? e) => new((double)e!["startA"]!, (double)e["endA"]!, (double)e["startB"]!, (double?)e["endB"], (bool)e["repeats"]!);

    private static JsonObject Read(TransitionChoice c) => new()
    {
        ["style"] = c.Style.RawValue(), ["beats"] = c.Beats, ["outShift"] = c.OutShift, ["inShift"] = c.InShift, ["outAt"] = c.OutAt, ["inAt"] = c.InAt,
        ["recipe"] = c.Recipe?.RawValue(), ["blend"] = c.Blend?.RawValue(),
    };

    private static JsonArray Sounds(FlowPlan plan)
    {
        var all = new JsonArray();
        if (plan.Score is not null)
            foreach (var part in new[] { 0, 0.1, 0.5, 0.93, 1 })
            {
                var (a, b) = plan.Fx(part * plan.Length);
                all.Add(new JsonArray([part, .. new[] { a.Gain, a.Tone.Bass, a.Tone.Mid, a.Tone.Air, a.Width, a.Room, b.Gain, b.Tone.Bass, b.Tone.Mid, b.Tone.Air }.Select(v => (JsonNode)Math.Round(v, 3))]));
            }
        else
            foreach (var beat in new[] { -6, -0.5, 0.4, 3, 7.5 })
            {
                var t = beat * plan.Beat;
                var (a, b) = t < 0 ? (plan.Before(t), new FlowFX()) : plan.Fx(t);
                all.Add(new JsonArray([beat, .. new[] { a.Gain, a.Dry, a.HighPass, a.LowPass, a.EchoSend, a.EchoFeedback, b.Gain, b.HighPass, b.LowPass }.Select(v => (JsonNode)Math.Round(v, 3))]));
            }
        return all;
    }

    private static JsonObject Expected(FlowPlan? plan) => new()
    {
        ["style"] = plan!.Style.RawValue(), ["recipe"] = plan.Recipe?.RawValue(), ["blend"] = plan.Score?.Blend.RawValue(), ["beats"] = plan.Beats, ["lead"] = plan.LeadBeats,
        ["outStart"] = Math.Round(plan.OutStart, 6), ["outEnd"] = Math.Round(plan.OutEnd, 6), ["inStart"] = Math.Round(plan.InStart, 6), ["rate"] = Math.Round(plan.Rate, 9), ["sounds"] = Sounds(plan),
    };

    private static FlowPlan? Plan(JsonNode c, JsonNode grids)
    {
        BeatGrid? Grid(string side, string key) => (string?)c[side]![key] is { } name ? grids[name].Deserialize(FlowJsonContext.Default.BeatGrid) : null;
        FlowInfo Info(string side) => new()
        {
            Intro = Grid(side, "intro"), Tail = Grid(side, "tail"), Place = Grid(side, "place"), Lead = (double)c[side]!["lead"]!, Length = (double?)c[side]!["length"], Sung = Sung(c[side]!["sung"]),
        };
        var edges = Edges(c["edges"]);
        return FlowTempo.Plan(Info("a"), Info("b"), edges.EndA, Choice(c["choice"]), (bool)c["effects"]!, null, (double)c["rateA"]!, (double)c["rateB"]!,
            taste: c["taste"]?.Deserialize(FlowJsonContext.Default.FlowTaste), edges: edges);
    }

    private static readonly string FixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "transition-places.json");
    private static JsonNode Shared => JsonNode.Parse(File.ReadAllText(FixturePath))!;

    [Fact]
    public void WhatIsReadAndWritten()
    {
        // SONGLESS_WRITE_FIXTURES=<folder>: written again (the cases, and what this planner makes of them).
        if (Environment.GetEnvironmentVariable("SONGLESS_WRITE_FIXTURES") is { Length: > 0 } folder) Write(Path.Combine(folder, "transition-places.json"));
        var cases = Shared["json"]!.AsArray();
        Assert.True(cases.Count > 100);
        foreach (var c in cases)
        {
            var text = (string)c!["text"]!;
            var choice = JsonSerializer.Deserialize(text, FlowJsonContext.Default.TransitionChoice)!;
            Assert.True(JsonNode.DeepEquals(c["read"], Read(choice)), text + " " + Read(choice).ToJsonString());
            Assert.True(JsonNode.DeepEquals(c["written"], Node(choice)), text + " " + Node(choice).ToJsonString());
            // There and back it is the same choice.
            Assert.Equal(choice, Choice(Node(choice)));
        }
    }

    [Fact]
    public void WhichPlacesCount()
    {
        var cases = Shared["fitted"]!.AsArray();
        Assert.True(cases.Count >= 25);
        foreach (var c in cases)
        {
            var choice = Choice(c!["choice"]);
            var fitted = choice.Fitted(Edges(c["edges"]), (double?)c["now"], (double)c["need"]!, (bool)c["passed"]!);
            Assert.True(((int?)c["outAt"], (int?)c["inAt"], (string?)c["recipe"]) == (fitted.OutAt, fitted.InAt, fitted.Recipe?.RawValue()), (string)c["name"]!);
            // Nothing else about it changes.
            Assert.Equal(choice.WithoutPlaces(), fitted.WithoutPlaces());
        }
    }

    /// <summary>The editors offer a length only where one is heard (<see cref="TransitionEdits.TakesLength"/>).</summary>
    [Fact]
    public void WhereALengthIsHeard()
    {
        var root = Shared;
        var cases = root["length"]!.AsArray();
        Assert.True(cases.Count >= 24);
        foreach (var c in cases)
        {
            var name = (string)c!["name"]!;
            BeatGrid? Grid(string side) => (string?)c[side] is { } grid ? root["grids"]![grid].Deserialize(FlowJsonContext.Default.BeatGrid) : null;
            var (choice, edges, effects, takes) = (Choice(c["choice"]), Edges(c["edges"]), (bool)c["effects"]!, (bool)c["takes"]!);
            var held = choice.Fitted(edges);
            Assert.True(takes == held.TakesLength(Grid("tail"), effects), name);
            // And that is so: as the editors plan it, at two lengths.
            FlowInfo a = new() { Tail = Grid("tail"), Place = Grid("place"), Length = 180 }, b = new() { Intro = Grid("intro"), Place = Grid("intro"), Lead = 0.2, Length = 200 };
            double Heard(int beats) => (FlowTempo.Plan(a, b, edges.EndA, held with { Beats = beats }, effects, null, 1, 1, edges: edges) ?? FlowTempo.FallbackFade(edges.EndA, 0, 0.2, 1, 1)!).Length;
            Assert.True(takes == Math.Abs(Heard(4) - Heard(8)) > 1, $"{name}: {Heard(4)} s and {Heard(8)} s");
        }
    }

    [Fact]
    public void WhichPieceIsMeasured()
    {
        foreach (var c in Shared["stretch"]!.AsArray())
        {
            double place = (double)c!["place"]!;
            Assert.Equal((double)c["start"]!, TransitionPlaces.StretchAt(place, (double?)c["length"]));
            var info = new FlowInfo { Intro = Song(120, 0.2, Full(80)), Tail = Song(120, (double)c["tail"]!, Full(110)) };
            Assert.Equal((bool)c["usesTail"]!, TransitionPlaces.KnownAt(info, place, leaving: true) is not null);
            Assert.Equal((bool)c["usesIntro"]!, TransitionPlaces.KnownAt(info, place, leaving: false) is not null);
        }
    }

    [Fact]
    public void ThePlansAtChosenPlaces()
    {
        var root = Shared;
        var cases = root["plan"]!.AsArray();
        Assert.True(cases.Count >= 60);
        foreach (var c in cases)
        {
            var plan = Plan(c!, root["grids"]!);
            Assert.True(plan is not null, (string)c!["name"]!);
            var made = Expected(plan);
            Assert.True(JsonNode.DeepEquals(c["expect"], JsonNode.Parse(made.ToJsonString())), (string)c["name"]! + "\n" + c["expect"]!.ToJsonString() + "\n" + made.ToJsonString());
        }
    }

    [Fact]
    public void TheStepsOfTheEditor()
    {
        var root = Shared;
        foreach (var c in root["steps"]!.AsArray())
        {
            var grid = (string?)c!["grid"] is { } name ? root["grids"]![name].Deserialize(FlowJsonContext.Default.BeatGrid) : null;
            var step = Enum.Parse<PlaceStep>((string)c["step"]!, ignoreCase: true);
            Assert.True((int)c["to"]! == TransitionPlaces.Moved((int)c["from"]!, grid, step, (int)c["count"]!, (double)c["rate"]!), c.ToJsonString());
        }
        foreach (var c in root["bars"]!.AsArray())
            Assert.True((int)c!["to"]! == TransitionPlaces.AtBar((int)c["from"]!, (string?)c["grid"] is { } name ? root["grids"]![name].Deserialize(FlowJsonContext.Default.BeatGrid) : null), c.ToJsonString());
        foreach (var c in root["range"]!.AsArray())
        {
            var range = Choice(c!["choice"]).Range(Edges(c["edges"]), (bool)c["leaving"]!);
            Assert.True(((int?)c["first"], (int?)c["last"]) == (range?.First, range?.Last), c.ToJsonString() + range);
        }
    }

    // MARK: Writing them

    private static void Write(string path)
    {
        var grids = new JsonObject();
        foreach (var (name, grid) in Grids) grids[name] = JsonSerializer.SerializeToNode(grid, FlowJsonContext.Default.BeatGrid);
        grids = JsonNode.Parse(grids.ToJsonString())!.AsObject();
        var root = new JsonObject
        {
            ["about"] = "Places chosen in two songs, and exact lengths (TransitionPlaces.cs, TransitionPlaces.swift, and what both planners make of them). Made-up measurements; written by TransitionPlacesTests.cs (SONGLESS_WRITE_FIXTURES).",
            ["json"] = JsonCases(), ["fitted"] = FittedCases(), ["stretch"] = StretchCases(), ["steps"] = StepCases(), ["bars"] = BarCases(), ["range"] = RangeCases(), ["length"] = LengthCases(), ["grids"] = grids, ["plan"] = PlanCases(grids),
        };
        File.WriteAllText(path, root.ToJsonString() + "\n");
    }

    private static JsonArray JsonCases()
    {
        var texts = new List<string>
        {
            // As they were before there were places.
            """{"style":"auto","beats":0}""", """{"style":"auto","beats":16}""", """{"style":"auto","beats":16,"fixedLength":true}""", """{"style":"echo","beats":4,"outShift":-2}""",
            """{"style":"blend","beats":32,"outShift":-8,"inShift":4}""", """{"style":"auto","beats":0,"flow":"experimental","blend":"silk"}""",
            // The old default's shape beside something new was picked.
            """{"style":"auto","beats":16,"exactBeats":14}""", """{"style":"auto","beats":16,"outAt":61250}""", """{"style":"auto","beats":16,"inAt":0}""", """{"style":"auto","beats":16,"recipe":"wash"}""",
            """{"style":"auto","beats":16,"outAt":"61250"}""", """{"style":"auto","beats":16,"recipe":"fromTheFuture"}""", """{"style":"auto","beats":16,"exactBeats":30}""",
            // One place, both, beside shifts, with a way.
            """{"style":"fade","beats":8,"outAt":61250}""", """{"style":"fade","beats":8,"inAt":45120}""", """{"style":"blend","beats":16,"outShift":-4,"inShift":2,"outAt":61250,"inAt":45120}""",
            """{"style":"auto","beats":8,"exactBeats":12,"outAt":61250,"inAt":45120,"recipe":"playOut"}""", """{"style":"auto","beats":0,"outAt":61250,"inAt":45120,"flow":"experimental","blend":"vocal"}""",
            """{"style":"cut","beats":4,"outAt":61250,"inAt":45120,"later":{"a":[1,2]}}""",
            // A length that says something else than the old field, or isn't one.
            """{"style":"blend","beats":16,"exactBeats":12}""", """{"style":"blend","beats":0,"exactBeats":14}""", """{"style":"blend","beats":32,"exactBeats":16}""", """{"style":"blend","beats":16,"exactBeats":16}""",
        };
        for (var n = 1; n <= TransitionChoice.MostBeats; n++) texts.Add($$"""{"style":"blend","beats":{{TransitionChoice.BeatOptions.MinBy(o => Math.Abs(o - n))}},"exactBeats":{{n}}}""");
        foreach (var bad in new[] { "0", "65", "-3", "12.5", "null", "\"12\"", "true", "[12]", "{}" }) texts.Add($$"""{"style":"blend","beats":8,"exactBeats":{{bad}}}""");
        texts.Add("""{"style":"blend","beats":8,"exactBeats":12.0}""");
        foreach (var field in new[] { "outAt", "inAt" })
            foreach (var value in new[] { "0", "86400000", "61250.5", "61250.49", "0.4", "61250.0", "-1", "-0.4", "86400001", "null", "\"61250\"", "true", "[1,[2]]", """{"at":1}""" })
                texts.Add($$"""{"style":"fade","beats":8,"{{field}}":{{value}}}""");
        foreach (var way in new[] { "null", "7", "\"\"", "\"wash\"", "[]", "\"Wash\"" }) texts.Add($$"""{"style":"auto","beats":4,"outAt":61250,"recipe":{{way}}}""");
        return [.. texts.Select(text =>
        {
            var choice = JsonSerializer.Deserialize(text, FlowJsonContext.Default.TransitionChoice)!;
            return (JsonNode)new JsonObject { ["text"] = text, ["read"] = Read(choice), ["written"] = Node(choice) };
        })];
    }

    /// <summary>What must come out is written here, not computed.</summary>
    private static JsonArray FittedCases()
    {
        var cases = new JsonArray();
        void Add(string name, int? outAt, int? inAt, bool keepsOut, bool keepsIn, FlowEdges? edges = null, double? now = null, double need = 0, bool passed = false)
        {
            var choice = At(outAt, inAt, beats: 14) with { Recipe = FlowRecipe.Wash };
            cases.Add((JsonNode)new JsonObject
            {
                ["name"] = name, ["choice"] = Node(choice), ["edges"] = Edges(edges ?? Whole), ["now"] = now, ["need"] = need, ["passed"] = passed,
                ["outAt"] = keepsOut ? outAt : null, ["inAt"] = keepsIn ? inAt : null, ["recipe"] = (keepsOut || keepsIn) ? "wash" : null,
            });
        }
        Add("both in the middle", 90000, 60000, true, true);
        Add("only out", 90000, null, true, false);
        Add("only in", null, 60000, false, true);
        Add("in at the start", 90000, 0, true, true);
        var trimmed = new FlowEdges(20, 170, 10, 190, false);
        Add("in 0.05 s before a trimmed start", 90000, 9950, true, true, trimmed);
        Add("in 0.051 s before it", 90000, 9949, true, false, trimmed);
        Add("in 5 s before the trimmed end", 90000, 185000, true, true, trimmed);
        Add("in 4.999 s before it", 90000, 185001, true, false, trimmed);
        Add("in where the end isn't known", 90000, 900000, true, true, Whole with { EndB = null });
        Add("out 5 s after a trimmed start", 25000, 60000, true, true, trimmed);
        Add("out 4.999 s after it", 24999, 60000, false, true, trimmed);
        Add("out 1 s before the trimmed end", 169000, 60000, true, true, trimmed);
        Add("out 0.999 s before it", 169001, 60000, false, true, trimmed);
        Add("neither holds", 3000, 199000, false, false);
        Add("out before a skipped silence", 176000, 60000, true, true, Whole with { EndA = 177.2 });
        Add("out in a skipped silence", 176500, 60000, false, true, Whole with { EndA = 177.2 });
        Add("in inside a quiet start", 90000, 300, true, true);
        var again = new FlowEdges(0, 180, 4, 180, true);
        Add("into itself, 10 s on", 70000, 60000, true, true, again);
        Add("into itself, 9.999 s on", 69999, 60000, false, true, again);
        Add("into itself, back to later", 60000, 70000, false, true, again);
        Add("into its start, 10 s on", 14000, null, true, false, again);
        Add("into its start, 9.999 s on", 13999, null, false, false, again);
        Add("into itself, the entry doesn't hold", 14000, 2000, true, false, again);
        Add("two songs may be left before the entry", 60000, 70000, true, true);
        Add("before it", 90000, 60000, true, true, now: 60, need: 0.4);
        Add("just in time", 90000, 60000, true, true, now: 89.5, need: 0.5);
        Add("too late", 90000, 60000, false, true, now: 89.75, need: 0.5);
        Add("after it", 90000, 60000, false, true, now: 120);
        Add("only out, after it", 90000, null, false, false, now: 120);
        Add("passed", 90000, 60000, false, true, now: 60, passed: true);
        return cases;
    }

    private static JsonArray StretchCases()
    {
        var cases = new JsonArray();
        void Add(double place, double? length, double tail, double start, bool usesTail, bool usesIntro) => cases.Add((JsonNode)new JsonObject
        {
            ["place"] = place, ["length"] = length, ["tail"] = tail, ["start"] = start, ["usesTail"] = usesTail, ["usesIntro"] = usesIntro,
        });
        Add(0, 200, 140.2, 0, false, true);
        Add(20, 200, 140.2, 0, false, true);
        Add(20.001, 200, 140.2, 0, false, false);
        Add(24.999, 200, 140.2, 0, false, false);
        Add(25, 200, 140.2, 15, false, false);
        Add(90, 200, 140.2, 75, false, false);
        Add(99.999, 200, 140.2, 75, false, false);
        Add(100, 200, 140.2, 90, false, false);
        Add(150.199, 200, 140.2, 135, false, false);
        Add(150.2, 200, 140.2, 135, true, false);
        Add(199, 200, 140.2, 135, true, false);
        Add(150.199, 194.9, 134.9, 120, true, false);
        Add(150, null, 160, 135, false, false);
        Add(600, null, 700, 585, false, false);
        Add(30, 60, 0.3, 0, true, false);
        Add(44, 48, 0.3, 0, true, false);
        Add(8, 48, 0.3, 0, false, true);
        Add(60, 74.9, 15.2, 0, true, false);
        Add(60, 75, 55, 15, false, false);
        return cases;
    }

    private static JsonArray StepCases()
    {
        var cases = new JsonArray();
        void Add(string? grid, PlaceStep step, int from, int count, int to, double rate = 1) => cases.Add((JsonNode)new JsonObject
        {
            ["grid"] = grid, ["step"] = JsonNamingPolicy.CamelCase.ConvertName(step.ToString()), ["from"] = from, ["count"] = count, ["rate"] = rate, ["to"] = to,
        });
        // 120: a beat every 500 ms, from 60.1 s.
        Add("a120", PlaceStep.Beat, 90100, 1, 90600);
        Add("a120", PlaceStep.Beat, 90100, -1, 89600);
        Add("a120", PlaceStep.Bar, 90100, 1, 92100);
        Add("a120", PlaceStep.Quarter, 90100, 1, 90225);
        Add("a120", PlaceStep.Quarter, 90100, 4, 90600);
        Add("a120", PlaceStep.Fine, 90100, 1, 90110);
        Add("a120", PlaceStep.Fine, 90100, -7, 90030);
        // What it is off the beat stays.
        Add("a120", PlaceStep.Beat, 90133, 1, 90633);
        Add("a120", PlaceStep.Bar, 90067, -2, 86067);
        // Beyond the song's piece that was measured, and before its start.
        Add("a120", PlaceStep.Bar, 60100, -10, 40100);
        Add("a120", PlaceStep.Bar, 3000, -10, 0);
        // 122: a beat is 491.803… ms, a quarter 122.95.
        Add("b122", PlaceStep.Beat, 45150, 1, 45642);
        Add("b122", PlaceStep.Beat, 45150, 2, 46134);
        Add("b122", PlaceStep.Beat, 45150, 3, 46625);
        Add("b122", PlaceStep.Beat, 45642, -1, 45150);
        Add("b122", PlaceStep.Quarter, 45150, 1, 45273);
        Add("b122", PlaceStep.Beat, 45660, 2, 46643);
        // By time: half a second as heard.
        Add(null, PlaceStep.Beat, 90000, 1, 90500);
        Add(null, PlaceStep.Beat, 90000, 1, 90625, rate: 1.25);
        Add(null, PlaceStep.Quarter, 90000, -1, 89900, rate: 0.8);
        Add("aLoose", PlaceStep.Bar, 90000, 1, 92000);
        // Forty there and forty back.
        foreach (var from in new[] { 60150, 60161, 60399 })
            foreach (var step in new[] { PlaceStep.Beat, PlaceStep.Bar, PlaceStep.Quarter, PlaceStep.Fine })
            {
                var at = from;
                for (var i = 0; i < 40; i++) at = TransitionPlaces.Moved(at, Grids["b122"], step, 1);
                Add("b122", step, from, 40, at);
                Add("b122", step, at, -40, from);
            }
        return cases;
    }

    private static JsonArray BarCases()
    {
        var cases = new JsonArray();
        void Add(string? grid, int from, int to) => cases.Add((JsonNode)new JsonObject { ["grid"] = grid, ["from"] = from, ["to"] = to });
        Add("a120", 90100, 90100);
        Add("a120", 91099, 90100);
        Add("a120", 91101, 92100);
        Add("b122", 47000, 47117);
        Add("aLoose", 90001, 90001);
        Add(null, 90001, 90001);
        return cases;
    }

    private static JsonArray RangeCases()
    {
        var cases = new JsonArray();
        void Add(int? outAt, int? inAt, FlowEdges edges, bool leaving, int? first, int? last) => cases.Add((JsonNode)new JsonObject
        {
            ["choice"] = Node(At(outAt, inAt)), ["edges"] = Edges(edges), ["leaving"] = leaving, ["first"] = first, ["last"] = last,
        });
        Add(90000, 60000, Whole, true, 5000, 179000);
        Add(90000, 60000, Whole, false, 0, 195000);
        Add(null, null, new FlowEdges(20, 170.5, 10.25, 190, false), true, 25000, 169500);
        Add(null, null, new FlowEdges(20, 170.5, 10.25, 190, false), false, 10250, 185000);
        Add(90000, 60000, new FlowEdges(0, 180, 4, 180, true), true, 70000, 179000);
        Add(90000, 60000, new FlowEdges(0, 180, 4, 180, true), false, 4000, 80000);
        Add(90000, null, Whole with { EndB = null }, false, 0, 86395000);
        Add(null, null, new FlowEdges(0, 5.5, 0, 4, false), true, null, null);
        Add(null, null, new FlowEdges(0, 5.5, 0, 4, false), false, null, null);
        return cases;
    }

    /// <summary>What must come out is written here, not computed.</summary>
    private static JsonArray LengthCases()
    {
        var cases = new JsonArray();
        void Add(string name, TransitionChoice choice, bool takes, string? tail = "tail", string? place = null, bool effects = true, FlowEdges? edges = null) => cases.Add((JsonNode)new JsonObject
        {
            ["name"] = name, ["choice"] = Node(choice), ["tail"] = tail, ["place"] = place, ["intro"] = "intro", ["edges"] = Edges(edges ?? Whole), ["effects"] = effects, ["takes"] = takes,
        });
        foreach (var style in TransitionStyles.All)
        {
            var choice = new TransitionChoice { Style = style };
            var way = style.RawValue();
            Add(way, choice, style != TransitionStyle.Cut);
            Add($"{way}, no beat at the end", choice, style is not (TransitionStyle.Cut or TransitionStyle.Echo), tail: "aLoose");
            Add($"{way}, no beat at the place", choice with { OutAt = 90100 }, style != TransitionStyle.Cut, place: "aLoose");
        }
        var echo = new TransitionChoice { Style = TransitionStyle.Echo };
        Add("echo, nothing known", echo, false, tail: null);
        Add("echo, a place in the next song only", echo with { InAt = 60397 }, false, tail: "aLoose");
        Add("echo, a place that no longer holds", echo with { OutAt = 175000 }, false, tail: "aLoose", edges: new(0, 170, 0, 200, false));
        Add("echo, part by part", echo with { Mix = TransitionMix.Of(TransitionStyle.Fade) }, false, tail: "aLoose");
        Add("echo without effects", echo, true, tail: "aLoose", effects: false);
        Add("the effect alone is an echo", new TransitionChoice { Style = TransitionStyle.Fade, Mix = TransitionMix.Of(TransitionStyle.Echo) }, true, tail: "aLoose");
        Add("cut, part by part", new TransitionChoice { Style = TransitionStyle.Cut, Mix = TransitionMix.Of(TransitionStyle.Fade) }, false);
        Add("a cut kept for its place", new TransitionChoice { OutAt = 90100, InAt = 60397, Recipe = FlowRecipe.Cut }, false, place: "a120");
        Add("another way kept for its place", new TransitionChoice { OutAt = 90100, InAt = 60397, Recipe = FlowRecipe.Wash }, true, place: "a120");
        return cases;
    }

    private static JsonArray PlanCases(JsonObject grids)
    {
        var cases = new JsonArray();
        void Add(string name, TransitionChoice choice, string? a = "a120", string? b = "b122", bool experimental = false, FlowEdges? edges = null, bool effects = true, double rateA = 1, double rateB = 1,
            string? tail = "tail", string? intro = "intro", bool sungA = false, bool sungB = false, FlowTaste? taste = null)
        {
            var c = new JsonObject
            {
                ["name"] = name + (experimental ? ", experimental" : ""),
                ["a"] = new JsonObject { ["intro"] = null, ["tail"] = tail, ["place"] = a, ["lead"] = 0.1, ["length"] = 180, ["sung"] = sungA ? Lines([new(88, 92.5), new(93, 97)]) : null },
                ["b"] = new JsonObject { ["intro"] = intro, ["tail"] = null, ["place"] = b, ["lead"] = 0.2, ["length"] = 200, ["sung"] = sungB ? Lines([new(66, 70)]) : null },
                ["edges"] = Edges(edges ?? Whole), ["choice"] = Node(choice), ["effects"] = effects, ["rateA"] = rateA, ["rateB"] = rateB,
                ["taste"] = experimental ? JsonSerializer.SerializeToNode(taste ?? new FlowTaste(), FlowJsonContext.Default.FlowTaste) : null,
            };
            c = JsonNode.Parse(c.ToJsonString())!.AsObject();
            c["expect"] = Expected(Plan(c, grids));
            cases.Add((JsonNode)c);
        }
        foreach (var style in Enum.GetValues<TransitionStyle>())
            foreach (var beats in new[] { 0, 14 }) Add($"{style.RawValue()} {beats}", At(90100, 60397, style, beats));
        Add("auto", At(90100, 60397), experimental: true);
        Add("auto 14", At(90100, 60397, beats: 14), experimental: true);
        foreach (var beats in new[] { 1, 6, 20, 28, 40, 64 })
        {
            Add($"auto {beats}", At(90100, 60397, beats: beats));
            Add($"auto {beats}", At(90100, 60397, beats: beats), experimental: true);
            Add($"blend {beats}", At(90100, 60397, TransitionStyle.Blend, beats));
        }
        foreach (var off in new[] { 10, 125, -240 })
        {
            Add($"{off} ms off the beat", At(90100 + off, 60397, beats: 16));
            Add($"{off} ms off the beat", At(90100, 60397 + off, beats: 16), experimental: true);
        }
        Add("a hand-made mix", At(90100, 60397, beats: 20) with { Mix = new TransitionMix { Volume = MixVolume.Overlap, EQ = MixEQ.SwapMiddle } });
        foreach (var b in new[] { "b61", "b240", "b150", "bLoose", null })
        {
            Add($"into {b ?? "nothing known"}", At(90100, 60397, beats: 16), b: b);
            Add($"into {b ?? "nothing known"}", At(90100, 60397, beats: 16), b: b, experimental: true);
            Add($"blend into {b ?? "nothing known"}", At(90100, 60397, TransitionStyle.Blend), b: b);
        }
        foreach (var a in new[] { "aLoose", "a87", null })
        {
            Add($"out of {a ?? "nothing known"}", At(90137, 60397), a: a);
            Add($"out of {a ?? "nothing known"}", At(90137, 60397), a: a, experimental: true);
            Add($"filter out of {a ?? "nothing known"}", At(90137, 60397, TransitionStyle.Filter, 12), a: a);
            Add($"cut out of {a ?? "nothing known"}", At(90137, 60397, TransitionStyle.Cut, 4), a: a);
        }
        Add("no beat in either", At(90137, 60397, beats: 12), a: "aLoose", b: "bLoose");
        Add("no beat in either", At(90137, 60397, beats: 12), a: "aLoose", b: "bLoose", experimental: true);
        foreach (var experimental in new[] { false, true })
        {
            Add("3 beats left", At(178400, 60397, beats: 16), a: "a120end", experimental: experimental);
            Add("3 beats left, automatic", At(178400, 60397), a: "a120end", experimental: experimental);
            Add("the next one runs out", At(90100, 193000, beats: 32), b: "bEnd", experimental: experimental);
            Add("the next one runs out, automatic", At(90100, 193000), b: "bEnd", experimental: experimental);
            Add("into itself", At(90100, 74100, beats: 32), b: "a120", edges: new FlowEdges(0, 180, 0, 180, true), experimental: experimental);
            Add("5 s into it", At(5000, 60397), a: "a120start", experimental: experimental);
            Add("longer than what was measured", At(112100, 60397, beats: 64), experimental: experimental);
            Add("only out", At(90100, null, beats: 16) with { InShift = 2 }, b: null, experimental: experimental);
            Add("only in", At(null, 60397, beats: 16) with { OutShift = -4 }, a: null, experimental: experimental);
            Add("only in, automatic", At(null, 60397), a: null, experimental: experimental);
            Add("exact without a place", At(null, null, beats: 14), a: null, b: null, experimental: experimental);
            Add("64 without a place", At(null, null, beats: 64), a: null, b: null, experimental: experimental);
            Add("own tempos", At(90100, 60397, beats: 14), rateA: 0.8, rateB: 1.25, experimental: experimental);
            Add("own tempo of the next one", At(90100, 60397), rateB: 1.03, experimental: experimental);
            Add("without effects", At(90100, 60397, beats: 16), effects: false, experimental: experimental);
            Add("in a break", At(92100, 78100), a: "a120break", b: "b122drop", experimental: experimental);
        }
        Add("blend only in", At(null, 60397, TransitionStyle.Blend, 20), a: null);
        Add("blend without a place", At(null, null, TransitionStyle.Blend, 20), a: null, b: null);
        foreach (var recipe in FlowRecipes.All)
        {
            Add($"kept {recipe.RawValue()}", At(90100, 60397) with { Recipe = recipe });
            Add($"kept {recipe.RawValue()} 14", At(90100, 60397, beats: 14) with { Recipe = recipe });
        }
        Add("kept wash without effects", At(90100, 60397, beats: 8) with { Recipe = FlowRecipe.Wash }, effects: false);
        Add("kept blend without a common beat", At(90100, 60397, beats: 8) with { Recipe = FlowRecipe.Blend }, b: "b150");
        Add("kept trail without a beat", At(90137, 60397, beats: 8) with { Recipe = FlowRecipe.Trail }, a: null);
        Add("kept lift 5 s into it", At(5000, 60397, beats: 4) with { Recipe = FlowRecipe.Lift }, a: "a120start");
        Add("kept lift 5 s after a trimmed start", At(90100, 60397, beats: 4) with { Recipe = FlowRecipe.Lift }, a: "a87", edges: Whole with { StartA = 85.1 });
        Add("the drop on the end", At(90100, 68759, beats: 16), b: "b122drop");
        Add("sung", At(90100, 60397), sungA: true, sungB: true);
        foreach (var blend in FlowBlends.All) Add($"kept {blend.RawValue()}", At(90100, 60397, beats: 20) with { Blend = blend, Version = FlowVersion.Experimental }, experimental: true);
        Add("vocal with the lines", At(90100, 60397, beats: 20) with { Blend = FlowBlend.Vocal, Version = FlowVersion.Experimental }, sungA: true, sungB: true, experimental: true);
        return cases;
    }

    // MARK: What must hold at any place

    /// <summary>Two songs of the chooser's made-up ones, their measured pieces as if they lay around the places.</summary>
    private static IEnumerable<(FlowInfo A, FlowInfo B, int Out, int In, FlowEdges Edges, Random Rng)> Anywhere(int count)
    {
        var rng = new Random(20261223);
        foreach (var (pa, pb) in FlowChooserTests.Pairs(count))
        {
            var a = pa with { Place = pa.Tail, Tail = null };
            var b = pb with { Place = pb.Intro! with { FirstBeat = pb.Intro.FirstBeat + 60 }, Lead = 0.2 };
            if (rng.Next(10) == 0) a = a with { Place = rng.Next(2) == 0 ? null : a.Place! with { Confidence = 0.1 } };
            if (rng.Next(10) == 0) b = b with { Place = rng.Next(2) == 0 ? null : b.Place! with { Confidence = 0.1 } };
            // The ending song goes on for up to three minutes after what was measured, or is over soon.
            var edges = new FlowEdges(0, rng.Next(3) == 0 ? 178 : 360, 0, rng.Next(3) == 0 ? 112 : 300, false);
            yield return (a, b, rng.Next(125_000, (int)(Math.Min(edges.EndA, 180) * 1000) - 1000), rng.Next(61_000, 106_000), edges, rng);
        }
    }

    [Fact]
    public void EveryPlanStartsAtThePlacesToTheMillisecond()
    {
        var seen = 0;
        foreach (var (a, b, outAt, inAt, edges, rng) in Anywhere(1500))
        {
            var styles = Enum.GetValues<TransitionStyle>();
            var choice = At(outAt, inAt, rng.Next(2) == 0 ? TransitionStyle.Auto : styles[rng.Next(styles.Length)], rng.Next(3) == 0 ? 0 : rng.Next(1, 65));
            if (choice.Style == TransitionStyle.Auto && rng.Next(4) == 0) choice = choice with { Recipe = FlowRecipes.All.ElementAt(rng.Next(FlowRecipes.All.Count())) };
            var experimental = rng.Next(2) == 0;
            if (experimental && rng.Next(3) == 0) choice = choice with { Blend = FlowBlends.All[rng.Next(FlowBlends.All.Length)] };
            double rateA = rng.Next(4) == 0 ? 0.8 + rng.Next(50) / 100.0 : 1, rateB = rng.Next(4) == 0 ? 0.8 + rng.Next(50) / 100.0 : 1;
            var plan = FlowTempo.Plan(a, b, edges.EndA, choice, rng.Next(6) != 0, rng.Next(5) == 0 ? edges.EndA - 3 : null, rateA, rateB, taste: experimental ? new FlowTaste() : null, edges: edges);
            var what = $"{choice} {edges} {rateA} {rateB}: {plan?.Style} {plan?.Recipe} {plan?.Score?.Blend} {plan?.OutStart} {plan?.OutEnd} {plan?.InStart} {plan?.Rate} {plan?.Beats}";
            Assert.True(plan is not null, what);
            Assert.Equal((outAt / 1000.0, inAt / 1000.0), (plan!.OutStart, plan.InStart));
            Assert.True(plan.OutEnd > plan.OutStart && plan.OutEnd <= edges.EndA + 0.001 && plan.Beats >= 1, what);
            // The next song is still there after it, a second at least (the shortest transition is one beat).
            if (plan.Beats > 1) Assert.True(plan.InStart + (plan.OutEnd - plan.OutStart) / rateA * plan.Rate <= edges.EndB!.Value - 0.99, what);
            if (choice.Beats > 0 && plan.Style != TransitionStyle.Cut) Assert.True(plan.Beats <= choice.Beats, what);
            if (choice.Style is TransitionStyle.Cut) Assert.Equal(TransitionStyle.Cut, plan.Style);
            if (choice.Recipe is { } recipe && !experimental && choice.Style == TransitionStyle.Auto && a.Place is { IsTrusted: true } && !recipe.IsMatched() && plan.Recipe != recipe)
                Assert.True(recipe is FlowRecipe.Wash or FlowRecipe.Lift or FlowRecipe.Dive or FlowRecipe.Trail or FlowRecipe.Sink, what);
            seen++;
        }
        Assert.Equal(1500, seen);
    }

    /// <summary>The place in the ending song was passed, and it has no beat to its end: the next song comes in at its own place
    /// all the same, and something of it is left.</summary>
    [Theory]
    [InlineData(TransitionStyle.Auto)]
    [InlineData(TransitionStyle.Blend)]
    [InlineData(TransitionStyle.Filter)]
    [InlineData(TransitionStyle.Fade)]
    public void TheNextSongsPlaceCountsWithoutTheOther(TransitionStyle style)
    {
        FlowInfo a = new() { Length = 180 }, b = new() { Place = Grids["b122"], Intro = Grids["intro"], Lead = 0.4, Length = 200 };
        foreach (var rateB in new[] { 1, 1.25 })
        {
            FlowPlan Plan(int beats, int inAt) => FlowTempo.Plan(a, b, 180, At(null, inAt, style, beats), true, null, 1, rateB, edges: Whole)!;
            FlowPlan whole = Plan(0, 60397), late = Plan(32, 194000);
            Assert.Equal((60.397, 180.0), (whole.InStart, whole.OutEnd));
            Assert.Equal((194.0, rateB == 1 ? 10 : 8), (late.InStart, late.Beats));
        }
    }

    /// <summary>The length that was picked is the one that plays, where there is room for it.</summary>
    [Fact]
    public void EveryLengthPlaysAsPicked()
    {
        FlowInfo a = new() { Place = Grids["a120"], Tail = Grids["tail"], Length = 180 }, b = new() { Place = Grids["b122"], Intro = Grids["intro"], Length = 200 };
        for (var beats = 1; beats <= TransitionChoice.MostBeats; beats++)
            foreach (var style in new[] { TransitionStyle.Auto, TransitionStyle.Blend, TransitionStyle.Filter, TransitionStyle.Echo, TransitionStyle.Fade })
                foreach (var taste in new[] { null, new FlowTaste() })
                {
                    var plan = FlowTempo.Plan(a, b, 180, At(90100, 60397, style, beats), true, null, 1, 1, taste: taste, edges: Whole)!;
                    Assert.Equal((beats, 90.1, 90.1 + beats * 0.5), (plan.Beats, plan.OutStart, Math.Round(plan.OutEnd, 9)));
                    Assert.InRange(plan.Before(-0.01).Gain, 0, 1);
                    Assert.True(double.IsFinite(plan.Fx(plan.Length / 2).B.Gain));
                }
    }

    /// <summary>What Save keeps is the whole of it: planned again elsewhere (the lyrics not loaded, a place 10 ms or a bar
    /// further), it is the same way and the same length.</summary>
    [Fact]
    public void WhatIsKeptPlaysTheSameEverywhere()
    {
        var kept = 0;
        foreach (var (a, b, outAt, inAt, edges, rng) in Anywhere(500))
        {
            foreach (var taste in new[] { null, new FlowTaste() })
            {
                var choice = At(outAt, inAt);
                var shown = FlowTempo.Plan(a, b, edges.EndA, choice, true, null, 1, 1, taste: taste, edges: edges)!;
                var saved = Choice(JsonNode.Parse(Node(shown.Kept(choice)).ToJsonString()));
                Assert.Equal(shown.Kept(choice), saved);
                Assert.Equal((outAt, inAt), (saved.OutAt!.Value, saved.InAt!.Value));
                Assert.Equal(shown.Style == TransitionStyle.Cut, saved.IsAutomaticLength);
                var played = FlowTempo.Plan(a with { Sung = null }, b with { Sung = null }, edges.EndA, saved, true, null, 1, 1, taste: taste, edges: edges)!;
                Assert.Equal((shown.OutStart, shown.InStart, shown.Beats, shown.Style, shown.Recipe, shown.Score?.Blend), (played.OutStart, played.InStart, played.Beats, played.Style, played.Recipe, played.Score?.Blend));
                Assert.Equal(shown.OutEnd, played.OutEnd, 9);
                // Saved again, nothing changes.
                Assert.Equal(saved, played.Kept(saved));
                foreach (var further in new[] { 10, -10, 2000 })
                {
                    if (outAt + further + shown.Length * 1000 + 100 > edges.EndA * 1000) continue;
                    var moved = FlowTempo.Plan(a, b, edges.EndA, saved with { OutAt = outAt + further }, true, null, 1, 1, taste: taste, edges: edges)!;
                    Assert.Equal((shown.Beats, shown.Recipe, shown.Score?.Blend), (moved.Beats, moved.Recipe, moved.Score?.Blend));
                }
                kept++;
            }
        }
        Assert.Equal(1000, kept);
    }

    /// <summary>A pair nobody gave a place keeps what it keeps today.</summary>
    [Fact]
    public void KeepingWithoutAPlaceIsAsEver()
    {
        FlowInfo a = new() { Tail = Grids["tail"], Length = 180 }, b = new() { Intro = Grids["intro"], Lead = 0.2, Length = 200 };
        var plan = FlowPlanner.Plan(a, b, 180, new TransitionChoice { OutShift = -4 })!;
        Assert.Equal(new TransitionChoice { OutShift = -4, Version = FlowVersion.Classic }, plan.Kept(new TransitionChoice { OutShift = -4 }));
        Assert.Equal(new TransitionChoice(), plan.WithWay(new TransitionChoice()));
        // One picked by hand has no way to keep, only a length.
        var filter = At(90100, 60397, TransitionStyle.Filter);
        var kept = FlowTempo.Plan(a with { Place = Grids["a120"] }, b with { Place = Grids["b122"] }, 180, filter, true, null, 1, 1, edges: Whole)!.WithWay(filter);
        Assert.Null(kept.Recipe);
        Assert.True(kept.Beats > 0);
    }

    /// <summary>The first move keeps both songs where the deck showed them, whatever is picked next.</summary>
    [Fact]
    public void AMovedSongStaysWhereItIs()
    {
        FlowInfo a = new() { Tail = Grids["tail"], Place = Grids["tail"], Length = 180 }, b = new() { Intro = Grids["intro"], Place = Grids["intro"], Lead = 0.2, Length = 200 };
        var shifted = new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -8, InShift = 4 };
        var shown = FlowPlanner.Plan(a, b, 180, shifted)!;
        var pinned = shifted.Pinned(shown);
        Assert.Equal((0, 0, TransitionPlaces.Ms(shown.OutStart), TransitionPlaces.Ms(shown.InStart)), (pinned.OutShift, pinned.InShift, pinned.OutAt!.Value, pinned.InAt!.Value));
        foreach (var style in Enum.GetValues<TransitionStyle>())
            foreach (var beats in new[] { 0, 1, 4, 14, 32 })
                foreach (var taste in new[] { null, new FlowTaste() })
                {
                    var plan = FlowTempo.Plan(a, b, 180, pinned with { Style = style, Beats = beats }, true, null, 1, 1, taste: taste, edges: Whole)!;
                    Assert.Equal((pinned.OutAt / 1000.0, pinned.InAt / 1000.0), (plan.OutStart, plan.InStart));
                }
        // A place that is there already isn't touched by the plan.
        Assert.Equal(5000, (shifted with { OutAt = 5000 }).Pinned(shown).OutAt);
        var way = pinned with { Recipe = FlowRecipe.Wash, OutShift = 3 };
        Assert.Equal(shifted with { OutShift = 0, InShift = 0 }, way.Unpinned());
    }

    /// <summary>"Another Variant" goes through the same places, and what one of them was planned for isn't mixed up with the
    /// next (the last answers are kept).</summary>
    [Fact]
    public void VariantsStayAtThePlaces()
    {
        FlowInfo a = new() { Tail = Grids["tail"], Place = Grids["a120"], Length = 180 }, b = new() { Intro = Grids["intro"], Place = Grids["b122"], Lead = 0.2, Length = 200 };
        for (var i = 0; i < 3; i++)
            foreach (var at in new[] { 90100, 90110, 92100 })
            {
                var all = FlowTempo.Variants(a, b, 180, At(at, 60397), true, 1, 1, new FlowTaste(), Whole);
                Assert.True(all.Count >= 4);
                Assert.All(all, p => Assert.Equal((at / 1000.0, 60.397), (p.OutStart, p.InStart)));
            }
        var other = FlowTempo.Variants(a with { Place = Grids["a87"] }, b, 180, At(90100, 60397), true, 1, 1, new FlowTaste(), Whole);
        Assert.Equal(60 / 87.0, other[0].Beat, 9);
    }

    /// <summary>In a log line a choice is only itself (a record prints every property it has).</summary>
    [Fact]
    public void AChoiceCanBePrinted() => Assert.Contains("OutAt = 90100", At(90100, 60397).ToString());

    // MARK: Where it counts

    [Fact]
    public void OnlyAPairHasPlaces()
    {
        var placed = At(90100, 60397, beats: 14) with { Recipe = FlowRecipe.Wash };
        var s = new FlowSettings { Flow = true, FlowDefault = placed };
        Assert.Equal(new TransitionChoice { Beats = 14 }, s.ResolvedTransition("a", "b", null));
        s.Normalize();
        Assert.Equal(new TransitionChoice(), s.FlowDefault);
        s.SetTransition(placed, "a");
        Assert.Equal(new TransitionChoice { Beats = 14 }, s.ResolvedTransition("a", "b", null));
        s.SetTransition(placed, "a", "b");
        Assert.Equal(placed, s.ResolvedTransition("a", "b", null));
        // Touched is touched: nothing varies it, and it counts as moved.
        var variety = new FlowVariety();
        Assert.NotNull(variety.For(new TransitionChoice()));
        Assert.Null(variety.For(At(90100, null)));
        Assert.Null(variety.BlendsFor(At(null, 60397)));
        s.Version = FlowVersion.Experimental;
        Assert.NotNull(s.TasteFor(new TransitionChoice()));
        Assert.Null(s.TasteFor(At(90100, null)));
        Assert.NotNull(s.TasteFor(At(90100, null) with { Version = FlowVersion.Experimental }));
    }

    [Fact]
    public void TheyAreInTheBackupAndInTheFile()
    {
        var placed = At(90100, 60397, beats: 14) with { Recipe = FlowRecipe.PlayOut, Version = FlowVersion.Classic };
        var state = new BackupState();
        state.Flow.SetTransition(placed, "youtubeMusic:a", "youtubeMusic:b");
        var written = BackupSettings.Write(state);
        var back = new BackupState();
        Assert.Empty(BackupSettings.Read(written, back));
        Assert.Equal(placed, back.Flow.PairTransitions["youtubeMusic:a>youtubeMusic:b"]);
        // A default doesn't take one along.
        Assert.Empty(BackupSettings.Read(new Dictionary<string, object> { ["playback.flowDefault"] = Node(placed with { Beats = 8 }).ToJsonString() }, back));
        Assert.Equal((8, false, (FlowRecipe?)null), (back.Flow.FlowDefault.Beats, back.Flow.FlowDefault.HasPlace, back.Flow.FlowDefault.Recipe));

        var mix = new Mix { Id = Guid.NewGuid(), Title = "T", Tracks = [.. "abc".Select(c => new Track { ProviderID = c.ToString(), Provider = ProviderId.YouTubeMusic, Title = c.ToString() })] };
        // One picked for the first song alone is written for the pair, without a place it can't have.
        state.Flow.SetTransition(placed, "youtubeMusic:b");
        var file = SharedPlaylist.Read(SharedPlaylist.Of(mix, state.Flow).Encode(DateTimeOffset.UnixEpoch));
        Assert.Equal(placed, file.Transitions["youtubeMusic:a>youtubeMusic:b"]);
        Assert.Equal(placed.WithoutPlaces(), file.Transitions["youtubeMusic:b>youtubeMusic:c"]);
        // Damaged places cost only themselves; a length nobody can pick still costs the transition.
        SharedPlaylist Of(string choice) => SharedPlaylist.Read(System.Text.Encoding.UTF8.GetBytes(
            $$$"""{"songless":"playlist","title":"T","tracks":[{"providerID":"a","provider":"youtubeMusic","title":"a","artists":[],"isExplicit":false,"isPlayable":true,"extra":{}},{"providerID":"b","provider":"youtubeMusic","title":"b","artists":[],"isExplicit":false,"isPlayable":true,"extra":{}}],"transitions":{"youtubeMusic:a>youtubeMusic:b":{{{choice}}}}}"""));
        Assert.Equal(At(null, 60397, TransitionStyle.Fade, 8), Of("""{"style":"fade","beats":8,"exactBeats":99,"outAt":-5,"inAt":60397,"recipe":{}}""").Transitions.Values.Single());
        Assert.Empty(Of("""{"style":"fade","beats":12,"inAt":60397}""").Transitions);
    }

    /// <summary>What an app from before knows of a transition, and how it read it.</summary>
    private sealed record OldChoice([property: JsonPropertyName("style")] string Style, [property: JsonPropertyName("beats")] int Beats, [property: JsonPropertyName("outShift")] int OutShift,
        [property: JsonPropertyName("inShift")] int InShift, [property: JsonPropertyName("fixedLength")] bool FixedLength, [property: JsonPropertyName("mix")] JsonNode? Mix,
        [property: JsonPropertyName("blend")] string? Blend, [property: JsonPropertyName("flow")] string? Flow)
    {
        public int Plays => Style == "auto" && Beats == 16 && OutShift == 0 && InShift == 0 && Mix is null && Blend is null && Flow is null && !FixedLength ? 0 : Beats;
    }

    [Fact]
    public void AnOlderAppPlaysTheNearestLength()
    {
        foreach (var style in Enum.GetValues<TransitionStyle>())
            for (var beats = 0; beats <= TransitionChoice.MostBeats; beats++)
                foreach (var choice in new[] { At(90100, 60397, style, beats), At(null, null, style, beats), At(null, 60397, style, beats) with { Recipe = FlowRecipe.Wash }, At(1, null, style, beats) with { Version = FlowVersion.Classic } })
                {
                    var old = Node(choice).Deserialize<OldChoice>()!;
                    Assert.Equal(style.RawValue(), old.Style);
                    Assert.Equal(beats == 0 ? 0 : TransitionChoice.BeatOptions.MinBy(n => Math.Abs(n - beats)), old.Plays);
                }
    }

    // MARK: The hub

    [Fact]
    public void ARecordTakesThemAlong()
    {
        var placed = At(90100, 60397, beats: 14) with { Recipe = FlowRecipe.Wash, Version = FlowVersion.Classic };
        var record = SharedRecords.ForTransition("pair:youtubeMusic:a>youtubeMusic:b", 5, placed);
        Assert.Equal("""{"style":"auto","beats":16,"exactBeats":14,"outAt":90100,"inAt":60397,"recipe":"wash","flow":"classic","fixedLength":true}""", Sorted(record.Data!));
        Assert.Equal(placed, SharedRecords.TransitionFrom(record.Data));
        // As the iPhone may send numbers.
        Assert.Equal(placed, SharedRecords.TransitionFrom(JsonNode.Parse("""{"style":"auto","beats":16.0,"exactBeats":14.0,"outAt":90100.0,"inAt":60397.0,"recipe":"wash","flow":"classic"}""")));

        static string Sorted(JsonNode data)
        {
            string[] order = ["style", "beats", "exactBeats", "outAt", "inAt", "recipe", "flow", "fixedLength"];
            var all = data.AsObject();
            Assert.Subset(order.ToHashSet(), all.Select(p => p.Key).ToHashSet());
            return new JsonObject(order.Where(all.ContainsKey).Select(k => KeyValuePair.Create(k, all[k]?.DeepClone()))).ToJsonString();
        }
    }

    /// <summary>A hub's records, and the catch-up as HubService runs it.</summary>
    private sealed class HubSide
    {
        public readonly List<(long Revision, SharedRecord Record)> Records = [];
        public readonly List<long> Asked = [];
        /// <summary>Records in one answer.</summary>
        public int Page = 100;
        /// <summary>The connection is gone after so many answers.</summary>
        public int? FailsAfter;

        public void Put(string id, long at, TransitionChoice choice)
        {
            Records.RemoveAll(r => r.Record.Id == id);
            Records.Add((Records.Count == 0 ? 1 : Records.Max(r => r.Revision) + 1, JsonRound(SharedRecords.ForTransition(id, at, choice))));
        }

        private static SharedRecord JsonRound(SharedRecord r) => r with { Data = JsonNode.Parse(r.Data!.ToJsonString()) };

        public void CatchUp(LibrarySync library)
        {
            var since = library.Revision;
            var everything = false;
            while (true)
            {
                if (FailsAfter is 0) return;
                FailsAfter--;
                Asked.Add(since);
                var page = Records.Where(r => r.Revision > since).OrderBy(r => r.Revision).Take(Page).ToList();
                var revision = page.Count > 0 ? page[^1].Revision : Math.Max(since, Records.Max(r => r.Revision));
                var more = Records.Any(r => r.Revision > revision);
                Assert.False(library.Answered(since, revision, "library"));
                library.Apply(page.Select(r => r.Record));
                since = revision;
                if (!everything || !more) library.SetRevision(since);
                if (more) continue;
                if (!library.NeedsEverything || everything) break;
                everything = true;
                since = 0;
            }
            library.CaughtUp();
            library.GiveUpOnParts();
        }
    }

    private static readonly TransitionChoice Placed = new() { OutAt = 90100, InAt = 60397, Beats = 14, Version = FlowVersion.Classic, Recipe = FlowRecipe.Wash };
    /// <summary>What an app that doesn't know places kept of it.</summary>
    private static readonly TransitionChoice Reduced = new() { Beats = 16, Version = FlowVersion.Classic };

    private static void WithUpdatedApp(Action<Func<LibrarySync>, HubSide, FlowSettings, TransitionLedger, string> test)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"places-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var state = Path.Combine(folder, "hub.json");
            var flow = new FlowSettings();
            var ledger = new TransitionLedger(null, () => 1_773_518_400_000);
            ledger.Observe(flow);
            flow.Changed = () => ledger.Observe(flow);
            var hub = new HubSide();
            hub.Put("pair:youtubeMusic:a>youtubeMusic:b", 1000, Placed);
            hub.Put("pair:youtubeMusic:c>youtubeMusic:d", 1001, Placed);
            hub.Put("song:youtubeMusic:e", 1002, new TransitionChoice { Style = TransitionStyle.Echo, Beats = 4 });
            LibrarySync Open() => new(new MixStore(null), new PlayLog(null), state, transitions: ledger, flow: flow);
            // The old app took both without the places, and saw all there was.
            var before = Open();
            before.Apply([SharedRecords.ForTransition("pair:youtubeMusic:a>youtubeMusic:b", 1000, Reduced), SharedRecords.ForTransition("pair:youtubeMusic:c>youtubeMusic:d", 1001, Reduced)]);
            before.SetRevision(3);
            Assert.Equal(Reduced, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
            test(Open, hub, flow, ledger, state);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnUpdatedAppGetsThePlacesOnce() => WithUpdatedApp((open, hub, flow, ledger, state) =>
    {
        var library = open();
        Assert.True(library.NeedsEverything);
        // One was changed here meanwhile: newer, it stays.
        var mine = new TransitionChoice { Style = TransitionStyle.Fade, Beats = 8 };
        flow.SetTransition(mine, "youtubeMusic:c", "youtubeMusic:d");
        hub.CatchUp(library);
        Assert.Equal([3, 0], hub.Asked);
        Assert.Equal(Placed, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
        Assert.Equal(mine, flow.TransitionBetween("youtubeMusic:c", "youtubeMusic:d"));
        Assert.True((bool)JsonNode.Parse(File.ReadAllText(state))!["transitionPlaces"]!);
        // Only what is new from then on, in this run and in the next.
        hub.Asked.Clear();
        hub.CatchUp(library);
        hub.CatchUp(open());
        Assert.Equal([3, 3], hub.Asked);
    });

    [Fact]
    public void APassThatBrokeOffIsMadeAgain() => WithUpdatedApp((open, hub, flow, ledger, state) =>
    {
        hub.Page = 1;
        var library = open();
        hub.FailsAfter = 2;
        hub.CatchUp(library);
        Assert.Equal([3, 0], hub.Asked);
        Assert.Equal(3, library.Revision);
        Assert.Null(JsonNode.Parse(File.ReadAllText(state))!["transitionPlaces"]);
        hub.Asked.Clear();
        hub.FailsAfter = null;
        hub.CatchUp(library);
        Assert.Equal([3, 0, 1, 2], hub.Asked);
        Assert.Equal(Placed, flow.TransitionBetween("youtubeMusic:c", "youtubeMusic:d"));
        Assert.False(open().NeedsEverything);
    });

    /// <summary>The library was started again (or it is another hub), and an app that doesn't know places was there first: its
    /// copy has the same time.</summary>
    [Fact]
    public void AnOlderAppsCopyDoesntCostThePlaces()
    {
        const string id = "pair:youtubeMusic:a>youtubeMusic:b";
        var (flow, sent) = (new FlowSettings(), 0);
        var ledger = new TransitionLedger(null, () => 5000);
        ledger.Observe(flow);
        flow.Changed = () => ledger.Observe(flow);
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1000, Placed)]);
        ledger.LocalChanged += () => sent++;
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1000, Reduced)]);
        Assert.Equal(Placed, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
        // It goes out whole, just newer, and the others take it; once.
        var again = Assert.Single(ledger.Pending(new Dictionary<string, long> { [id] = 1000 }, flow));
        Assert.Equal((1001, 1), (again.UpdatedAt, sent));
        Assert.Equal(Placed, SharedRecords.TransitionFrom(again.Data));
        ledger.Apply(flow, [again]);
        Assert.Equal((1001, 1), (ledger.Changes[id], sent));
        // A change made there is one.
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1002, Reduced)]);
        Assert.Equal(Reduced, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
        // An exact length alone is kept too; another choice of the same moment is the hub's.
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1003, new TransitionChoice { Beats = 14 })]);
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1003, new TransitionChoice { Beats = 16 })]);
        Assert.Equal(14, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b")!.Beats);
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1004, new TransitionChoice { Beats = 8 })]);
        Assert.Equal(8, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b")!.Beats);
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1004, new TransitionChoice { Beats = 4 })]);
        Assert.Equal(4, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b")!.Beats);
    }

    /// <summary>An app from before was installed again for a while: it kept all transitions without their places, and the
    /// hub's state may not have been written by it.</summary>
    [Fact]
    public void AfterGoingBackAVersionThePlacesAreReadAgain() => WithUpdatedApp((open, hub, flow, ledger, state) =>
    {
        hub.CatchUp(open());
        Assert.True(ledger.State.HasPlaces);
        Assert.False(open().NeedsEverything);
        var kept = JsonSerializer.SerializeToNode(ledger.State)!.AsObject();
        Assert.True((bool)kept["places"]!);
        // Settings as that app writes them.
        kept.Remove("places");
        var old = new TransitionLedger(kept.Deserialize<TransitionSyncState>());
        var there = new FlowSettings();
        there.PairTransitions[FlowSettings.PairKey("youtubeMusic:a", "youtubeMusic:b")] = Reduced;
        there.PairTransitions[FlowSettings.PairKey("youtubeMusic:c", "youtubeMusic:d")] = Reduced;
        old.Observe(there);
        var library = new LibrarySync(new MixStore(null), new PlayLog(null), state, transitions: old, flow: there);
        Assert.True(library.NeedsEverything);
        hub.CatchUp(library);
        Assert.Equal(Placed, there.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
        Assert.Equal(Placed, there.TransitionBetween("youtubeMusic:c", "youtubeMusic:d"));
        Assert.False(library.NeedsEverything);
    });

    [Fact]
    public void ANewAppReadsAHubOnce()
    {
        var hub = new HubSide { Page = 1 };
        hub.Put("pair:youtubeMusic:a>youtubeMusic:b", 1000, Placed);
        hub.Put("pair:youtubeMusic:c>youtubeMusic:d", 1001, Placed);
        var flow = new FlowSettings();
        var ledger = new TransitionLedger(null, () => 5000);
        var library = new LibrarySync(new MixStore(null), new PlayLog(null), null, transitions: ledger, flow: flow);
        Assert.False(library.NeedsEverything);
        hub.CatchUp(library);
        hub.CatchUp(library);
        Assert.Equal([0, 1, 2], hub.Asked);
        Assert.Equal(Placed, flow.TransitionBetween("youtubeMusic:c", "youtubeMusic:d"));
        // Without transitions to share there is nothing to fetch for.
        var none = new LibrarySync(new MixStore(null), new PlayLog(null), null);
        none.SetRevision(7);
        Assert.False(none.NeedsEverything);
    }
}
