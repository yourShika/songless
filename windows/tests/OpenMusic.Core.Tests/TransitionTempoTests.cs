using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>The next song's tempo in a transition (<see cref="TransitionChoice.TempoMatch"/>, <see cref="TransitionChoice.TempoRate"/>)
/// and the editor's row for it (<see cref="TempoRow"/>). The shared cases are in
/// Tests/SonglessLogicTests/Fixtures/transition-tempo.json, which the iPhone runs too: times within half a millisecond, rates
/// within a millionth, all else equal.</summary>
public class TransitionTempoTests
{
    // MARK: Made-up songs

    private static (int, double, double, double) Full(int beats) => (beats, 0.3, 0.25, 0.1);
    private static (int, double, double, double) Quiet(int beats) => (beats, 0.01, 0.05, 0.02);
    private static BeatGrid Song(double bpm, double first, params (int, double, double, double)[] parts) => TransitionPlacesTests.Song(bpm, first, parts);

    private static readonly Dictionary<string, BeatGrid> Grids = new()
    {
        // The ending song: its last minute, and the minute from 60 s.
        ["tail126"] = Song(126, 120.1, Full(108), Quiet(16)),
        ["a126"] = Song(126, 60.1, Full(125)),
        ["aLoose"] = Song(103, 60.2, Full(100)) with { Confidence = 0.1 },
        // The next one: its start, and the minute from 45 s.
        ["intro90"] = Song(90, 0.2, Full(68)),
        ["b90"] = Song(90, 45.15, Full(89)),
        ["b122"] = Song(122, 45.15, Full(121)),
        ["b61"] = Song(61, 45.3, Full(60)),
        ["b42"] = Song(42, 45.3, Full(41)),
        ["b176"] = Song(176, 45.1, Full(175)),
        ["bLoose"] = Song(131, 45.1, Full(130)) with { Confidence = 0.12 },
        ["bEnd"] = Song(90, 135.1, Full(90)),
    };

    private static readonly FlowEdges Whole = new(0, 180, 0, 200, false);
    private static readonly TransitionChoice Match = new() { TempoMatch = true };
    private static TransitionChoice Rate(double rate) => new() { TempoRate = rate };
    private static TransitionChoice Placed(TransitionChoice choice) => choice with { OutAt = 90100, InAt = 60397 };

    // MARK: The shared cases

    private static JsonNode Node(TransitionChoice c) => JsonSerializer.SerializeToNode(c, FlowJsonContext.Default.TransitionChoice)!;
    private static TransitionChoice Choice(JsonNode? json) => json!.Deserialize(FlowJsonContext.Default.TransitionChoice)!;
    private static JsonNode Again(JsonNode node) => JsonNode.Parse(node.ToJsonString())!;
    private static JsonObject Edges(FlowEdges e) => new() { ["startA"] = e.StartA, ["endA"] = e.EndA, ["startB"] = e.StartB, ["endB"] = e.EndB, ["repeats"] = e.Repeats };
    private static FlowEdges Edges(JsonNode? e) => new((double)e!["startA"]!, (double)e["endA"]!, (double)e["startB"]!, (double?)e["endB"], (bool)e["repeats"]!);
    private static JsonObject Pick(TempoPick pick) => new() { ["match"] = pick.Match, ["rate"] = pick.Rate };

    private static JsonObject Read(TransitionChoice c) => new()
    {
        ["style"] = c.Style.RawValue(), ["beats"] = c.Beats, ["outAt"] = c.OutAt, ["inAt"] = c.InAt, ["recipe"] = c.Recipe?.RawValue(),
        ["tempoMatch"] = c.TempoMatch, ["tempoRate"] = c.TempoRate,
    };

    private static JsonObject Expected(FlowPlan plan) => new()
    {
        ["style"] = plan.Style.RawValue(), ["recipe"] = plan.Recipe?.RawValue(), ["blend"] = plan.Score?.Blend.RawValue(), ["beats"] = plan.Beats, ["lead"] = plan.LeadBeats,
        ["outStart"] = Math.Round(plan.OutStart, 6), ["outEnd"] = Math.Round(plan.OutEnd, 6), ["inStart"] = Math.Round(plan.InStart, 6), ["rate"] = Math.Round(plan.Rate, 9),
        // The two run at two tempos on purpose; and why this way, which must not speak of one beat then.
        ["free"] = plan.RunsFree, ["reasons"] = plan.Reasons is { } reasons ? new JsonArray([.. reasons.Select(r => (JsonNode)JsonNamingPolicy.CamelCase.ConvertName(r.ToString()))]) : null,
    };

    private static JsonObject Expected(TempoRow row) => new()
    {
        ["rate"] = Math.Round(row.Rate, 9), ["value"] = row.Value, ["percent"] = row.IsPercent, ["from"] = row.From,
        ["mode"] = JsonNamingPolicy.CamelCase.ConvertName(row.Mode.ToString()), ["canMatch"] = row.Match is not null, ["canChange"] = row.CanChange,
    };

    private static (FlowPlan? Plan, TempoRow Row) Plan(JsonNode c, JsonNode grids, TransitionChoice? instead = null)
    {
        BeatGrid? Grid(string side, string key) => (string?)c[side]![key] is { } name ? grids[name].Deserialize(FlowJsonContext.Default.BeatGrid) : null;
        FlowInfo Info(string side) => new() { Intro = Grid(side, "intro"), Tail = Grid(side, "tail"), Place = Grid(side, "place"), Lead = (double)c[side]!["lead"]!, Length = (double?)c[side]!["length"] };
        var edges = Edges(c["edges"]);
        var choice = instead ?? Choice(c["choice"]);
        double rateA = (double)c["rateA"]!, rateB = (double)c["rateB"]!;
        FlowInfo a = Info("a"), b = Info("b");
        var plan = FlowTempo.Plan(a, b, edges.EndA, choice, (bool)c["effects"]!, null, rateA, rateB, taste: c["taste"]?.Deserialize(FlowJsonContext.Default.FlowTaste), edges: edges);
        return (plan, TempoRow.Of(choice, plan, a, b, rateA, rateB));
    }

    private static JsonNode Shared => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "transition-tempo.json")))!;

    [Fact]
    public void WhatIsReadAndWritten()
    {
        // SONGLESS_WRITE_FIXTURES=<folder>: written again (the cases, and what this planner makes of them).
        if (Environment.GetEnvironmentVariable("SONGLESS_WRITE_FIXTURES") is { Length: > 0 } folder) Write(Path.Combine(folder, "transition-tempo.json"));
        var cases = Shared["json"]!.AsArray();
        Assert.True(cases.Count >= 35);
        foreach (var c in cases)
        {
            var text = (string)c!["text"]!;
            var choice = JsonSerializer.Deserialize(text, FlowJsonContext.Default.TransitionChoice)!;
            Assert.True(JsonNode.DeepEquals(c["read"], Again(Read(choice))), text + " " + Read(choice).ToJsonString());
            Assert.True(JsonNode.DeepEquals(c["written"], Again(Node(choice))), text + " " + Node(choice).ToJsonString());
            Assert.Equal(choice, Choice(Again(Node(choice))));
        }
        // Past what a number can be (not every reader gets that far).
        Assert.Equal(new TransitionChoice { Style = TransitionStyle.Fade, Beats = 8 }, JsonSerializer.Deserialize("""{"style":"fade","beats":8,"tempoRate":1e999}""", FlowJsonContext.Default.TransitionChoice));
        foreach (var bad in new[] { double.NaN, double.PositiveInfinity, 0, -1, 0.69999, 1.43001 }) Assert.Null(Rate(bad).TempoRate);
    }

    /// <summary>Where it counts, and what an older app leaves of it.</summary>
    [Fact]
    public void WhatIsKeptOfIt()
    {
        foreach (var c in Shared["kept"]!.AsArray())
        {
            var choice = Choice(c!["choice"]);
            void Same(string key, TransitionChoice got) => Assert.True(Choice(c[key]) == got, $"{c["name"]} {key} {got}");
            Same("fitted", choice.Fitted(Whole));
            Same("withoutPlaces", choice.WithoutPlaces());
            Same("asDefault", choice.AsDefault());
            Same("unpinned", choice.Unpinned());
        }
        foreach (var c in Shared["left"]!.AsArray())
            Assert.True((bool)c!["left"]! == Choice(c["choice"]).IsLeftBy(Choice(c["copy"])), c.ToJsonString());
    }

    [Fact]
    public void ThePlansAtATempo()
    {
        var root = Shared;
        var cases = root["plan"]!.AsArray();
        Assert.True(cases.Count >= 70);
        foreach (var c in cases)
        {
            var name = (string)c!["name"]!;
            var (plan, row) = Plan(c, root["grids"]!);
            Assert.True(plan is not null, name);
            Assert.True(JsonNode.DeepEquals(c["expect"], Again(Expected(plan!))), name + "\n" + c["expect"]!.ToJsonString() + "\n" + Expected(plan!).ToJsonString());
            Assert.True(JsonNode.DeepEquals(c["row"], Again(Expected(row))), name + "\n" + c["row"]!.ToJsonString() + "\n" + Expected(row).ToJsonString());
        }
    }

    private static (FlowPlan? Planned, FlowPlan? Fade, TempoRow Row) Fallback(JsonNode c, JsonNode grids, TransitionChoice? instead = null)
    {
        BeatGrid? Grid(string side) => (string?)c[side] is { } name ? grids[name].Deserialize(FlowJsonContext.Default.BeatGrid) : null;
        var choice = instead ?? Choice(c["choice"]);
        double end = (double)c["aEnd"]!, rateA = (double)c["rateA"]!, rateB = (double)c["rateB"]!;
        FlowInfo a = new() { Tail = Grid("a"), Length = end }, b = new() { Intro = choice.InAt is null ? Grid("b") : null, Place = choice.InAt is null ? null : Grid("b"), Lead = 0.2, Length = 200 };
        var fade = FlowTempo.FallbackFade(end, (double)c["earliest"]!, choice.InAt / 1000.0 ?? 0.2, rateA, rateB, choice, a, b);
        return (FlowTempo.Plan(a, b, end, choice, true, null, rateA, rateB, edges: Whole), fade, TempoRow.Of(choice, fade, a, b, rateA, rateB));
    }

    /// <summary>The plain fade that is left where nothing can be planned, or its moment was missed, runs at the tempo picked too.</summary>
    [Fact]
    public void ThePlainFadeTakesTheTempo()
    {
        var root = Shared;
        var cases = root["fallback"]!.AsArray();
        Assert.True(cases.Count >= 16);
        foreach (var c in cases)
        {
            var name = (string)c!["name"]!;
            var choice = Choice(c["choice"]);
            var (planned, fade, row) = Fallback(c, root["grids"]!);
            Assert.Equal((bool)c["planned"]!, planned is not null);
            Assert.True(JsonNode.DeepEquals(c["expect"], Again(Expected(fade!))), name + "\n" + c["expect"]!.ToJsonString() + "\n" + Expected(fade!).ToJsonString());
            Assert.True(JsonNode.DeepEquals(c["row"], Again(Expected(row))), name + "\n" + c["row"]!.ToJsonString() + "\n" + Expected(row).ToJsonString());
            // The row shows what plays, and all but the tempo is as without one.
            double rateA = (double)c["rateA"]!, rateB = (double)c["rateB"]!;
            Assert.True(Math.Abs(fade!.Rate / rateB - row.Rate) < 1e-9, name);
            var plain = FlowTempo.FallbackFade((double)c["aEnd"]!, (double)c["earliest"]!, choice.InAt / 1000.0 ?? 0.2, rateA, rateB)!;
            Assert.Equal(plain, fade with { Rate = plain.Rate, RunsFree = false });
            if (row.Mode == TempoMode.Automatic) Assert.Equal(plain, fade);
        }
        // Too late for one: none, whatever is picked.
        Assert.Null(FlowTempo.FallbackFade(180, 179.2, 0, 1, 1, Rate(1.2), new FlowInfo(), new FlowInfo()));
        // The one the Windows player settles on starts as before.
        var start = new FallbackStart();
        Assert.Equal((174, 1.2), (start.Plan(180, 170, 0, 1, 1, true, Rate(1.2), new FlowInfo(), new FlowInfo())!.OutStart, start.Plan(180, 170.1, 0, 1, 1, true, Rate(1.2), new FlowInfo(), new FlowInfo())!.Rate));
    }

    /// <summary>What the orders say of them, whatever the fixture was written with.</summary>
    [Fact]
    public void ThePlansAreWhatWasAskedFor()
    {
        var root = Shared;
        int free = 0, matched = 0;
        foreach (var c in root["plan"]!.AsArray())
        {
            var name = (string)c!["name"]!;
            var choice = Choice(c["choice"]);
            var rateB = (double)c["rateB"]!;
            var (plan, row) = Plan(c, root["grids"]!);
            var automatic = Plan(c, root["grids"]!, choice with { TempoMatch = false, TempoRate = null }).Plan!;
            if (plan!.Style == TransitionStyle.Cut)
            {
                // Flow doesn't pick one by itself for two songs that are to be on one beat.
                Assert.True(row.Mode != TempoMode.Match || choice.Style == TransitionStyle.Cut || choice.Recipe == FlowRecipe.Cut, name);
                Assert.True(!plan.RunsFree && !row.CanChange && Math.Abs(plan.Rate / rateB - 1) <= FlowPlanner.MaxBend, name);
                continue;
            }
            // The row shows what plays.
            Assert.True(Math.Abs(plan.Rate / rateB - row.Rate) < 0.0006, $"{name} {plan.Rate} {row.Rate}");
            if (row.Mode is TempoMode.Match || row.Mode is TempoMode.Own && row.Match is { } near && Math.Abs(1 / near - 1) <= 0.001)
            {
                Assert.False(plan.RunsFree, name);
                Assert.True(Math.Abs(plan.Rate / rateB - row.Match!.Value) < 0.0006, name);
                matched++;
            }
            else if (row.Mode != TempoMode.Automatic)
            {
                // Style, way, length and places as automatic (a place leaves only so much room).
                Assert.Equal((automatic.Style, automatic.Recipe, automatic.Score?.Blend, automatic.OutStart, automatic.InStart), (plan.Style, plan.Recipe, plan.Score?.Blend, plan.OutStart, plan.InStart));
                Assert.True(plan.RunsFree && !(plan.Reasons?.Contains(FlowReason.SameBeat) ?? false), name);
                Assert.True((string)c["b"]!["place"]! == "bEnd" || plan.Beats == automatic.Beats, name);
                free++;
            }
            else Assert.Equal(automatic.Rate, plan.Rate);
            // The next song is still there after it.
            var edges = Edges(c["edges"]);
            if (plan.Beats > 1) Assert.True(plan.InStart + (plan.OutEnd - plan.OutStart) / (double)c["rateA"]! * plan.Rate <= edges.EndB!.Value - 0.99, name);
        }
        Assert.True(free >= 25 && matched >= 25, $"{free} {matched}");
    }

    [Fact]
    public void TheRowOfTheEditor()
    {
        var cases = Shared["row"]!.AsArray();
        Assert.True(cases.Count >= 45);
        foreach (var c in cases)
        {
            var row = Row(c!);
            var pick = (string)c!["do"]! switch
            {
                "up" => row.Step(up: true), "down" => row.Step(up: false), "upFine" => row.Step(up: true, fine: true), "downFine" => row.Step(up: false, fine: true),
                _ => row.Typed((double)c["typed"]!)!.Value,
            };
            Assert.True(JsonNode.DeepEquals(c["pick"], Again(Pick(pick))), c.ToJsonString() + " " + pick);
            var then = Row(c, pick);
            Assert.True((double)c["then"]! == then.Value, c.ToJsonString() + " " + then);
        }
    }

    /// <summary>A row by its two tempos, as the cases have it: <c>now</c> is what the plan shown bends the next song by.</summary>
    private static TempoRow Row(JsonNode c, TempoPick? pick = null)
    {
        BeatGrid? Beat(string key) => (double?)c[key] is { } bpm ? new BeatGrid { Bpm = bpm, Confidence = 0.95 } : null;
        var choice = pick is { } p ? new TransitionChoice { TempoMatch = p.Match, TempoRate = p.Rate } : new() { TempoMatch = (bool)c["match"]!, TempoRate = (double?)c["rate"] };
        var shown = new FlowPlan((bool)c["cut"]! ? TransitionStyle.Cut : TransitionStyle.Fade, 0, 8, 0, (double)c["now"]!, 0.5, 16);
        return TempoRow.Of(choice, shown, Beat("a"), Beat("b"), 1, 1);
    }

    // MARK: Writing them

    private static void Write(string path)
    {
        var grids = new JsonObject();
        foreach (var (name, grid) in Grids) grids[name] = JsonSerializer.SerializeToNode(grid, FlowJsonContext.Default.BeatGrid);
        grids = Again(grids).AsObject();
        var root = new JsonObject
        {
            ["about"] = "How fast the next song plays in a transition (TransitionTempo.cs, its Swift port, and what both planners make of it), and the editor's Tempo row. json: read and written. kept: what is left of a choice (fitted: at edges 0-180 / 0-200). left: whether copy is what an older app has of choice. plan: as in transition-places.json; free: the songs run at two tempos on purpose; row: what the row shows of it. fallback: the plain fade over the ending song's last seconds (a, b: the beats known where the songs meet), and whether anything else could have been planned. row: a and b are the two songs' BPM as heard, now what the plan shown bends the next one by; do up/down/upFine/downFine/typed gives pick, and the row shows then. Made-up measurements; written by TransitionTempoTests.cs (SONGLESS_WRITE_FIXTURES).",
            ["json"] = JsonCases(), ["kept"] = KeptCases(), ["left"] = LeftCases(), ["grids"] = grids, ["plan"] = PlanCases(grids), ["fallback"] = FallbackCases(grids), ["row"] = RowCases(),
        };
        File.WriteAllText(path, root.ToJsonString() + "\n");
    }

    private static JsonArray JsonCases()
    {
        var texts = new List<string>
        {
            """{"style":"auto","beats":0}""", """{"style":"auto","beats":0,"tempoMatch":true}""", """{"style":"auto","beats":0,"tempoRate":1.2}""", """{"style":"auto","beats":0,"tempoRate":1}""",
            // Both: both stay, the match counts.
            """{"style":"blend","beats":16,"tempoMatch":true,"tempoRate":0.9}""",
            // The old default's shape beside a tempo was picked; beside a damaged one it wasn't.
            """{"style":"auto","beats":16,"tempoMatch":true}""", """{"style":"auto","beats":16,"tempoRate":1.1}""", """{"style":"auto","beats":16,"tempoRate":2}""", """{"style":"auto","beats":16,"tempoMatch":false}""",
            """{"style":"auto","beats":16,"exactBeats":14,"outAt":61250,"inAt":45120,"recipe":"wash","tempoRate":1.2,"flow":"classic"}""",
            """{"style":"auto","beats":0,"flow":"experimental","blend":"silk","tempoMatch":true}""",
        };
        foreach (var rate in new[] { "0.7", "0.70001", "0.699999", "1.43", "1.42999", "1.430001", "1.234567", "0.8888849", "1.0000001", "1.0", "0", "-1", "null", "\"1.2\"", "true", "[1.2]", """{"at":1.2}""" })
            texts.Add($$"""{"style":"fade","beats":8,"tempoRate":{{rate}}}""");
        foreach (var match in new[] { "false", "null", "0", "\"true\"", "[true]", "{}" }) texts.Add($$"""{"style":"fade","beats":8,"outAt":61250,"tempoMatch":{{match}},"tempoRate":1.2}""");
        texts.Add("""{"tempoMatch":[1,{"a":2}],"tempoRate":{"b":[3]},"style":"echo","beats":4,"inAt":45120}""");
        return [.. texts.Select(text =>
        {
            var choice = JsonSerializer.Deserialize(text, FlowJsonContext.Default.TransitionChoice)!;
            return (JsonNode)new JsonObject { ["text"] = text, ["read"] = Read(choice), ["written"] = Node(choice) };
        })];
    }

    /// <summary>What must come out is written here, not computed.</summary>
    private static JsonArray KeptCases()
    {
        var cases = new JsonArray();
        void Add(string name, TransitionChoice choice, TransitionChoice fitted, TransitionChoice plain, TransitionChoice? asDefault = null, TransitionChoice? unpinned = null) => cases.Add((JsonNode)new JsonObject
        {
            ["name"] = name, ["choice"] = Node(choice), ["fitted"] = Node(fitted), ["withoutPlaces"] = Node(plain), ["asDefault"] = Node(asDefault ?? plain), ["unpinned"] = Node(unpinned ?? plain),
        });
        var fade = new TransitionChoice { Style = TransitionStyle.Fade, Beats = 8 };
        Add("a match", fade with { TempoMatch = true }, fade with { TempoMatch = true }, fade);
        Add("a rate", fade with { TempoRate = 1.2 }, fade with { TempoRate = 1.2 }, fade);
        Add("a rate and places", Placed(fade) with { TempoRate = 1.2 }, Placed(fade) with { TempoRate = 1.2 }, fade);
        // The two songs are the same whether their places hold or not.
        Add("a rate and places that don't hold", fade with { OutAt = 1000, InAt = 199000, TempoRate = 1.2, Recipe = FlowRecipe.Wash }, fade with { TempoRate = 1.2 }, fade);
        Add("moved, 14 beats", new() { Beats = 14, OutShift = -4, TempoMatch = true }, new() { Beats = 14, OutShift = -4, TempoMatch = true }, new() { Beats = 14, OutShift = -4 },
            new() { OutShift = -4 }, new() { Beats = 14 });
        return cases;
    }

    private static JsonArray LeftCases()
    {
        var cases = new JsonArray();
        void Add(TransitionChoice choice, TransitionChoice copy, bool left) => cases.Add((JsonNode)new JsonObject { ["choice"] = Node(choice), ["copy"] = Node(copy), ["left"] = left });
        var whole = Placed(new() { Beats = 14, Version = FlowVersion.Classic, Recipe = FlowRecipe.Wash, TempoRate = 1.2 });
        // An app that knows places, one that knows neither, one that knows all.
        Add(whole, whole with { TempoRate = null }, true);
        Add(whole, new() { Beats = 16, Version = FlowVersion.Classic }, true);
        Add(whole, whole, false);
        Add(whole, whole with { TempoRate = 1.1 }, false);
        Add(whole, whole with { TempoRate = null, Beats = 8 }, false);
        Add(whole, whole with { Recipe = null, OutAt = null, InAt = null }, false);
        Add(Match, new(), true);
        Add(new(), Match, false);
        Add(new() { Beats = 14 }, new() { Beats = 16 }, true);
        return cases;
    }

    private static JsonArray PlanCases(JsonObject grids)
    {
        var cases = new JsonArray();
        void Add(string name, TransitionChoice choice, string? a = "a126", string? b = "b90", FlowEdges? edges = null, bool effects = true, double rateA = 1, double rateB = 1)
        {
            foreach (var experimental in new[] { false, true })
            {
                if (experimental && (choice.Style != TransitionStyle.Auto || choice.Recipe is not null)) continue;
                JsonNode c = new JsonObject
                {
                    ["name"] = name + (experimental ? ", experimental" : ""),
                    ["a"] = new JsonObject { ["intro"] = null, ["tail"] = "tail126", ["place"] = choice.OutAt is null ? null : a, ["lead"] = 0.1, ["length"] = 180 },
                    ["b"] = new JsonObject { ["intro"] = "intro90", ["tail"] = null, ["place"] = choice.InAt is null ? null : b, ["lead"] = 0.2, ["length"] = 200 },
                    ["edges"] = Edges(edges ?? Whole), ["choice"] = Node(choice), ["effects"] = effects, ["rateA"] = rateA, ["rateB"] = rateB,
                    ["taste"] = experimental ? JsonSerializer.SerializeToNode(new FlowTaste(), FlowJsonContext.Default.FlowTaste) : null,
                };
                c = Again(c);
                var (plan, row) = Plan(c, grids);
                (c["expect"], c["row"]) = (Expected(plan!), Expected(row));
                cases.Add(c);
            }
        }
        // 90 into 126: too far apart to be bent unasked.
        foreach (var (name, tempo) in new (string, TransitionChoice)[] { ("automatic", new()), ("match", Match), ("own", Rate(1)), ("1.2", Rate(1.2)), ("0.7", Rate(0.7)), ("the matching rate", Rate(1.4)), ("0.05 % off it", Rate(1.4007)), ("0.2 % off it", Rate(1.4028)) })
        {
            Add($"{name}", tempo);
            Add($"{name}, at places", Placed(tempo));
        }
        foreach (var style in Enum.GetValues<TransitionStyle>().Where(s => s != TransitionStyle.Auto))
            foreach (var (name, tempo) in new (string, TransitionChoice)[] { ("match", Match), ("1.2", Rate(1.2)) })
                Add($"{style.RawValue()}, {name}", Placed(tempo) with { Style = style, Beats = 16 });
        // 122 into 126: bent anyway, unless the listener says otherwise.
        foreach (var (name, tempo) in new (string, TransitionChoice)[] { ("automatic", new()), ("match", Match), ("own", Rate(1)), ("1.1", Rate(1.1)) }) Add($"near, {name}", Placed(tempo), b: "b122");
        foreach (var (name, tempo) in new (string, TransitionChoice)[] { ("automatic", new()), ("match", Match), ("own", Rate(1)) }) Add($"near, cut, {name}", Placed(tempo) with { Style = TransitionStyle.Cut }, b: "b122");
        // In halves and doubles.
        Add("half time, match", Placed(Match), b: "b61");
        Add("double time, match", Placed(Match), b: "b176");
        Add("three times apart, match", Placed(Match), b: "b42");
        // Without a beat in both a match is as automatic; a rate is one all the same.
        Add("no beat in the next one, match", Placed(Match), b: "bLoose");
        Add("no beat in the next one, 1.2", Placed(Rate(1.2)), b: "bLoose");
        Add("no beat in the ending one, match", Placed(Match), a: "aLoose");
        Add("no beat in the ending one, 1.2", Placed(Rate(1.2)), a: "aLoose");
        Add("nothing known, 0.8", Placed(Rate(0.8)), a: null, b: null);
        Add("a hand-made mix, 1.2", Placed(Rate(1.2)) with { Beats = 20, Mix = new TransitionMix { Volume = MixVolume.Overlap, EQ = MixEQ.SwapMiddle } });
        foreach (var recipe in FlowRecipes.All)
        {
            Add($"kept {recipe.RawValue()}, match", Placed(Match) with { Beats = 8, Recipe = recipe });
            if (!recipe.IsMatched()) Add($"kept {recipe.RawValue()}, 1.2", Placed(Rate(1.2)) with { Beats = 8, Recipe = recipe });
        }
        // How much of the next song it takes goes by its tempo.
        Add("the next one runs out, automatic", new() { OutAt = 90100, InAt = 189000, Beats = 32 }, b: "bEnd");
        Add("the next one runs out, 1.4", new() { OutAt = 90100, InAt = 189000, Beats = 32, TempoRate = 1.35 }, b: "bEnd");
        Add("the next one runs out, match", new() { OutAt = 90100, InAt = 189000, Beats = 32, TempoMatch = true }, b: "bEnd");
        // Beside the tempos the listener plays the songs at.
        Add("own tempos, match", Placed(Match), rateA: 0.9, rateB: 1.1);
        Add("own tempos, 1.2", Placed(Rate(1.2)), rateA: 0.9, rateB: 1.1);
        Add("own tempos, own", Placed(Rate(1)), rateA: 0.9, rateB: 1.1);
        Add("without effects, match", Placed(Match), effects: false);
        Add("moved by beats, match", Match with { OutShift = -4, InShift = 4 });
        Add("moved by beats, 1.2", Rate(1.2) with { OutShift = -4, InShift = 4 });
        return cases;
    }

    private static JsonArray FallbackCases(JsonObject grids)
    {
        var cases = new JsonArray();
        void Add(string name, TransitionChoice choice, string? a = "aLoose", string? b = "intro90", double earliest = 0, double rateA = 1, double rateB = 1)
        {
            JsonNode c = new JsonObject { ["name"] = name, ["a"] = a, ["b"] = b, ["choice"] = Node(choice), ["aEnd"] = 180, ["earliest"] = earliest, ["rateA"] = rateA, ["rateB"] = rateB };
            c = Again(c);
            var (planned, fade, row) = Fallback(c, grids);
            (c["planned"], c["expect"], c["row"]) = (planned is not null, Expected(fade!), Expected(row));
            cases.Add(c);
        }
        // No beat in the ending song: nothing to echo or cut on.
        foreach (var style in new[] { TransitionStyle.Echo, TransitionStyle.Cut })
            foreach (var (name, tempo) in new (string, TransitionChoice)[] { ("no tempo", new()), ("1.2", Rate(1.2)), ("0.7", Rate(0.7)), ("own", Rate(1)), ("match", Match) })
                Add($"{style.RawValue()}, {name}", tempo with { Style = style });
        Add("echo, nothing known, 0.8", Rate(0.8) with { Style = TransitionStyle.Echo }, a: null, b: null);
        Add("echo, a place in the next one, 1.2", Rate(1.2) with { Style = TransitionStyle.Echo, InAt = 60397 }, b: "b90");
        // Beside the tempos the listener plays the songs at.
        Add("echo, own tempos, no tempo", new() { Style = TransitionStyle.Echo }, rateA: 0.9, rateB: 1.1);
        Add("echo, own tempos, 1.2", Rate(1.2) with { Style = TransitionStyle.Echo }, rateA: 0.9, rateB: 1.1);
        Add("cut, own tempos, own", Rate(1) with { Style = TransitionStyle.Cut }, rateA: 0.9, rateB: 1.1);
        // Missed: both beats are known.
        foreach (var (name, tempo) in new (string, TransitionChoice)[] { ("no tempo", new()), ("1.2", Rate(1.2)), ("match", Match), ("0.05 % off it", Rate(1.4007)) }) Add($"missed, {name}", tempo, a: "tail126", earliest: 176.5);
        Add("missed, own tempos, match", Match, a: "tail126", earliest: 176.5, rateA: 0.9, rateB: 1.1);
        return cases;
    }

    /// <summary>What must come out is written here, not computed.</summary>
    private static JsonArray RowCases()
    {
        var cases = new JsonArray();
        void Add(double? a, double? b, TransitionChoice choice, string what, TempoPick pick, double then, double now = 1, bool cut = false, double? typed = null) => cases.Add((JsonNode)new JsonObject
        {
            ["a"] = a, ["b"] = b, ["match"] = choice.TempoMatch, ["rate"] = choice.TempoRate, ["now"] = now, ["cut"] = cut, ["do"] = what, ["typed"] = typed, ["pick"] = Pick(pick), ["then"] = then,
        });
        var on = TempoPick.OnBeat;
        static TempoPick At(double rate) => new(false, rate);
        // 100 into 126 (rates that can be read): a BPM at a time, from its own.
        Add(126, 100, new(), "up", At(1.01), 101);
        Add(126, 100, new(), "down", At(0.99), 99);
        Add(126, 100, Rate(1.24), "up", At(1.25), 125);
        Add(126, 100, Rate(1.25), "up", on, 126);
        Add(126, 100, Match, "up", At(1.27), 127);
        Add(126, 100, Match, "down", At(1.25), 125);
        Add(126, 100, Rate(1.27), "down", on, 126);
        Add(126, 100, Rate(1.01), "down", At(1), 100);
        Add(126, 100, Rate(0.99), "up", At(1), 100);
        Add(126, 100, Rate(1), "up", At(1.01), 101);
        Add(126, 100, Rate(1.2), "upFine", At(1.201), 120.1);
        Add(126, 100, Rate(1.2), "downFine", At(1.199), 119.9);
        // A tenth of a BPM beside the match is as good as the match; away from it further.
        Add(126, 100, Rate(1.258), "upFine", on, 126);
        Add(126, 100, Match, "upFine", At(1.262), 126.2);
        Add(126, 100, Match, "downFine", At(1.258), 125.8);
        // Tempos that aren't whole: to a whole one, and to a stop on the way.
        Add(126.4, 100, Rate(1.26), "up", on, 126.4);
        Add(126.4, 100, Match, "up", At(1.27), 127);
        Add(126.4, 100, Match, "down", At(1.25), 125);
        Add(126.4, 100, Rate(1.27), "down", on, 126.4);
        Add(150, 120.5, new(), "up", At(1.01245), 122);
        Add(150, 120.5, Rate(1.01245), "down", At(1.00415), 121);
        Add(150, 120.5, Rate(1.00415), "down", At(1), 120.5);
        Add(150, 120.5, Rate(0.99585), "up", At(1), 120.5);
        // Own and match both on the way: the nearer first.
        Add(100.4, 100, Rate(0.99), "up", At(1), 100);
        Add(100.4, 100, Rate(1), "up", on, 100.4);
        Add(100.4, 100, Rate(1.01), "down", on, 100.4);
        Add(100.4, 100, Match, "down", At(1), 100);
        // The same tempo: one stop.
        Add(100, 100, Rate(1.01), "down", on, 100);
        Add(100, 100, Match, "down", At(0.99), 99);
        Add(100.05, 100, Rate(0.99), "up", on, 100.1);
        // Bent by itself already.
        Add(126, 122, new(), "up", At(1.04098), 127, now: 126 / 122.0);
        Add(126, 122, new(), "down", At(1.02459), 125, now: 126 / 122.0);
        // Half time: 61 meets 126 as 63.
        Add(126, 61, Rate(1.01639), "up", on, 63);
        // Three times apart nothing meets, not even in doubles.
        Add(180, 60, Match, "up", At(1.01667), 61);
        // As far as it goes.
        Add(126, 100, Rate(1.42), "up", At(1.43), 143);
        Add(126, 100, Rate(1.43), "up", At(1.43), 143);
        Add(126, 101, Rate(0.70297), "down", At(0.7), 70.7);
        Add(126, 101, Rate(0.7), "down", At(0.7), 70.7);
        Add(126, 101, Rate(0.7), "up", At(0.71287), 72);
        // Typed.
        Add(126, 100, new(), "typed", At(1.123), 112.3, typed: 112.34);
        Add(126, 100, new(), "typed", on, 126, typed: 126);
        Add(126, 100, new(), "typed", on, 126, typed: 125.9);
        Add(126, 100, Match, "typed", At(1), 100, typed: 100);
        Add(126, 100, new(), "typed", At(1.43), 143, typed: 999);
        Add(126, 100, new(), "typed", At(0.7), 70, typed: -5);
        Add(126.44, 100, new(), "typed", on, 126.4, typed: 126.4);
        // Percent, where the next song has no beat.
        Add(126, null, new(), "up", At(1.01), 1);
        Add(126, null, new(), "down", At(0.99), -1);
        Add(null, null, Rate(1.024), "up", At(1.03), 3);
        Add(null, null, Rate(1.005), "down", At(1), 0);
        Add(null, null, Rate(0.97), "upFine", At(0.971), -2.9);
        Add(null, null, Match, "up", At(1.01), 1);
        Add(null, null, new(), "typed", At(0.875), -12.5, typed: -12.5);
        Add(null, null, Rate(1.43), "up", At(1.43), 43);
        // Only this song has none: BPM, and nothing to match.
        Add(null, 100, Rate(1.25), "up", At(1.26), 126);
        // A cut has no overlap.
        Add(126, 100, new(), "up", TempoPick.Automatic, 100, cut: true);
        Add(126, 100, Match, "down", on, 100, cut: true);
        return cases;
    }

    // MARK: What the row shows

    [Fact]
    public void TheValueAndWhatIsBesideTheTitle()
    {
        static TempoRow Row(double? a, double? b, TransitionChoice choice, double now = 1) => TempoRow.Of(choice, new FlowPlan(TransitionStyle.Fade, 0, 8, 0, now, 0.5, 16),
            a is { } x ? new BeatGrid { Bpm = x, Confidence = 0.95 } : null, b is { } y ? new BeatGrid { Bpm = y, Confidence = 0.95 } : null, 1, 1);
        var row = Row(126, 90, Match);
        Assert.Equal((126.0, 90.0, TempoMode.Match), (row.Value, row.From!.Value, row.Mode));
        row = Row(126, 90, new());
        Assert.Equal((90.0, (double?)null, TempoMode.Automatic), (row.Value, row.From, row.Mode));
        // So near its own that both would read the same: nothing beside it.
        Assert.Null(Row(126, 90, Rate(1.0004)).From);
        Assert.Equal((TempoMode.Own, TempoMode.Set), (Row(126, 90, Rate(1)).Mode, Row(126, 90, Rate(1.1)).Mode));
        row = Row(126, null, Rate(1.03));
        Assert.Equal((3.0, true, (double?)null, (double?)null), (row.Value, row.IsPercent, row.From, row.Match));
        // A match that can't be made counts as nothing picked.
        Assert.Equal(TempoMode.Automatic, Row(126, null, Match).Mode);
        Assert.Null(Row(126, 90, new()).Typed(double.NaN));
        Assert.Equal(TempoRow.Of(new(), null, new FlowInfo(), new FlowInfo()), new TempoRow(1, null, null, TempoMode.Automatic, true));
        // -0 would read "-0 %".
        Assert.Equal("0", Row(null, null, Rate(0.9999)).Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Held down from one end to the other, and tenth by tenth: it never sticks, and stops at both.</summary>
    [Fact]
    public void HeldDownItGetsEverywhere()
    {
        for (var a = 70.0; a < 180; a += 7.3)
            for (var b = 61.0; b < 190; b += 5.9)
                foreach (var fine in new[] { false, true })
                    foreach (var up in new[] { true, false })
                    {
                        TempoRow Row(TempoPick pick) => TempoRow.Of(new() { TempoMatch = pick.Match, TempoRate = pick.Rate }, null, new BeatGrid { Bpm = a, Confidence = 0.95 }, new BeatGrid { Bpm = b, Confidence = 0.95 }, 1, 1);
                        var row = Row(new(false, up ? TransitionChoice.LeastRate : TransitionChoice.MostRate));
                        bool own = false, match = false;
                        for (var i = 0; i < 2000 && (up ? row.CanRaise : row.CanLower); i++)
                        {
                            var next = Row(row.Step(up, fine));
                            Assert.True(up ? next.Rate > row.Rate : next.Rate < row.Rate, $"{a} {b} {fine} {up}: {row} {next}");
                            row = next;
                            (own, match) = (own || row.Rate == 1, match || row.Mode == TempoMode.Match);
                        }
                        Assert.True(!(up ? row.CanRaise : row.CanLower) && match == (row.Match is not null) && (own || row.Match is { } m && Math.Abs(m - 1) <= 0.001 + 1e-9), $"{a} {b} {fine} {up} {own} {match}");
                    }
    }

    // MARK: In the app

    [Fact]
    public void OnlyAPairHasOne()
    {
        var s = new FlowSettings { Flow = true };
        s.SetTransition(Match, "a");
        Assert.Equal(new TransitionChoice(), s.ResolvedTransition("a", "b", null));
        s.SetTransition(Rate(1.2), "a", "b");
        Assert.Equal(Rate(1.2), s.ResolvedTransition("a", "b", null));
        // Touched is touched.
        foreach (var choice in new[] { Match, Rate(1) })
        {
            Assert.Null(new FlowVariety().For(choice));
            Assert.Null(new FlowVariety().BlendsFor(choice));
        }
        s.Version = FlowVersion.Experimental;
        Assert.Null(s.TasteFor(Match));
        Assert.NotNull(s.TasteFor(Match with { Version = FlowVersion.Experimental }));
    }

    [Fact]
    public void ItIsInTheBackupAndInTheFile()
    {
        var choice = Placed(Rate(1.2)) with { Version = FlowVersion.Classic };
        var state = new BackupState();
        state.Flow.SetTransition(choice, "youtubeMusic:a", "youtubeMusic:b");
        var back = new BackupState();
        Assert.Empty(BackupSettings.Read(BackupSettings.Write(state), back));
        Assert.Equal(choice, back.Flow.PairTransitions["youtubeMusic:a>youtubeMusic:b"]);
        Assert.Empty(BackupSettings.Read(new Dictionary<string, object> { ["playback.flowDefault"] = Node(Match with { Beats = 8 }).ToJsonString() }, back));
        Assert.Equal(new TransitionChoice { Beats = 8 }, back.Flow.FlowDefault);
        var mix = new Mix { Id = Guid.NewGuid(), Title = "T", Tracks = [.. "abc".Select(c => new Track { ProviderID = c.ToString(), Provider = ProviderId.YouTubeMusic, Title = c.ToString() })] };
        // One picked for the first song alone goes into the file for the pair, without a tempo it can't have.
        state.Flow.SetTransition(Match with { Style = TransitionStyle.Echo, Beats = 4 }, "youtubeMusic:b");
        var file = SharedPlaylist.Read(SharedPlaylist.Of(mix, state.Flow).Encode(DateTimeOffset.UnixEpoch));
        Assert.Equal(choice, file.Transitions["youtubeMusic:a>youtubeMusic:b"]);
        Assert.Equal(new TransitionChoice { Style = TransitionStyle.Echo, Beats = 4 }, file.Transitions["youtubeMusic:b>youtubeMusic:c"]);
        Assert.Equal(choice, SharedRecords.TransitionFrom(Again(SharedRecords.ForTransition("pair:youtubeMusic:a>youtubeMusic:b", 5, choice).Data!)));
    }

    /// <summary>The editor's moves: a tempo stays through all of them but Reset Positions, and goes with the songs to the other Flow.</summary>
    [Fact]
    public void ItStaysThroughTheEditorsMoves()
    {
        FlowInfo a = new() { Tail = Grids["tail126"], Place = Grids["a126"], Length = 180 }, b = new() { Intro = Grids["intro90"], Place = Grids["b90"], Lead = 0.2, Length = 200 };
        var shown = FlowTempo.Plan(a, b, 180, new(), true, null, 1, 1, edges: Whole)!;
        var choice = new TransitionChoice().Paced(shown, TempoPick.OnBeat);
        Assert.Equal((true, (double?)null), (choice.TempoMatch, choice.TempoRate));
        choice = choice.Paced(shown, new(false, 1.2));
        Assert.Equal((false, 1.2), (choice.TempoMatch, choice.TempoRate!.Value));
        foreach (var moved in new[] { choice.Pinned(shown), choice.Lengthened(shown, 12), new TransitionTurns(choice, FlowVersion.Classic).Turn(choice, shown, FlowVersion.Experimental, new()), shown.Kept(choice) }) Assert.Equal(1.2, moved.TempoRate);
        Assert.False(choice.Pinned(shown).Unpinned().HasTempo);
        Assert.False(choice.Paced(shown, TempoPick.Automatic).HasTempo);
    }

    /// <summary>What is saved plays elsewhere as the editor showed it, and the other ways it offers run at the tempo too.</summary>
    [Fact]
    public void WhatIsKeptPlaysTheSame()
    {
        FlowInfo a = new() { Tail = Grids["tail126"], Place = Grids["a126"], Length = 180 }, b = new() { Intro = Grids["intro90"], Place = Grids["b90"], Lead = 0.2, Length = 200 };
        foreach (var tempo in new[] { Match, Rate(1.2), Rate(1) })
            foreach (var taste in new[] { null, new FlowTaste() })
            {
                var choice = Placed(tempo);
                var shown = FlowTempo.Plan(a, b, 180, choice, true, null, 1, 1, taste: taste, edges: Whole)!;
                var saved = Choice(Again(Node(shown.Kept(choice))));
                Assert.True(FlowTempo.Plan(a, b, 180, saved, true, null, 1, 1, taste: taste, edges: Whole)!.SameTiming(shown));
                if (taste is null) continue;
                var all = FlowTempo.Variants(a, b, 180, choice, true, 1, 1, taste, Whole);
                Assert.True(all.Count > 1);
                Assert.All(all, p => Assert.Equal(shown.Rate, p.Rate, 9));
            }
    }

    // MARK: Nothing pulls at it

    [Fact]
    public void TheMenderLeavesTwoTemposAlone()
    {
        FlowInfo a = new() { Tail = Grids["tail126"], Place = Grids["a126"], Length = 180 }, b = new() { Intro = Grids["intro90"], Place = Grids["b122"], Lead = 0.2, Length = 200 };
        FlowPlan Plan(TransitionChoice tempo) => FlowTempo.Plan(a, b, 180, Placed(tempo) with { Style = TransitionStyle.Filter, Beats = 16 }, true, null, 1, 1, edges: Whole)!;
        Assert.True(FlowMender.OnBeat(Plan(Match), 1, a.Place, b.Place));
        // Half a percent beside the beat, as somebody set it: near enough for a slip, and isn't one.
        var beside = Plan(Rate(126 / 122.0 + 0.005));
        Assert.True(Math.Abs(beside.Rate * 122 / 126 - 1) is > 0.001 and < 0.007);
        Assert.False(FlowMender.OnBeat(beside, 1, a.Place, b.Place));
        Assert.False(FlowMender.OnBeat(Plan(Rate(1)), 1, a.Place, b.Place));
        // Matched from far apart it is watched like any other.
        Assert.True(FlowMender.OnBeat(Plan(Match) with { Rate = 1.4 }, 1, a.Place, Grids["b90"]));
    }

    /// <summary>Measured anew, a transition moved by beats goes with its beat where the two run together, and stays where they
    /// don't (<c>OnBeatsOf</c>); its rate is the one that was set.</summary>
    [Fact]
    public void MeasuredAnewOnlyAMatchGoesAlong()
    {
        BeatGrid tail = Grids["tail126"], intro = Song(122, 0.2, Full(100));
        FlowInfo a = new() { Tail = tail with { FirstBeat = tail.FirstBeat + 0.1 }, TailBefore = tail, Length = 180, Analyzer = BeatAnalyzer.Version };
        FlowInfo b = new() { Intro = intro, IntroBefore = intro, Lead = 0.2, Length = 200, Analyzer = BeatAnalyzer.Version };
        FlowPlan Plan(TransitionChoice tempo, FlowInfo from) =>
            FlowTempo.Plan(from, b, 180, tempo with { Style = TransitionStyle.Filter, Beats = 16, OutShift = -8 }, true, null, 1, 1, edges: Whole)!;
        FlowInfo before = a with { Tail = tail, TailBefore = null };
        double Moved(TransitionChoice tempo) => Plan(tempo, a).OutStart - Plan(tempo, before).OutStart;
        Assert.True(Math.Abs(Moved(Match)) > 0.05, $"{Moved(Match)}");
        foreach (var rate in new[] { 1, 1.2, 126 / 122.0 + 0.004 })
        {
            Assert.Equal(0, Moved(Rate(rate)), 9);
            Assert.Equal(Rate(rate).TempoRate!.Value, Plan(Rate(rate), a).Rate, 9);
            // An echo goes from beat to beat whatever the tempos: its place may move, the tempo doesn't.
            Assert.Equal(Rate(rate).TempoRate!.Value, FlowTempo.Plan(a, b, 180, Rate(rate) with { Style = TransitionStyle.Echo, Beats = 4, OutShift = -8 }, true, null, 1, 1, edges: Whole)!.Rate, 9);
        }
    }

    // MARK: The hub

    /// <summary>An app updated from one that knew places but no tempo reads the hub's transitions once more, and one that went back
    /// a version for a while does too.</summary>
    [Fact]
    public void AnUpdatedAppGetsTheTemposOnce()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"tempo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            const string id = "pair:youtubeMusic:a>youtubeMusic:b";
            var state = Path.Combine(folder, "hub.json");
            var whole = Placed(Rate(1.2)) with { Version = FlowVersion.Classic };
            var record = SharedRecords.ForTransition(id, 1000, whole);
            var flow = new FlowSettings();
            // As the app from before wrote it: places known, the tempo dropped on the way.
            var ledger = new TransitionLedger(new TransitionSyncState { HasPlaces = true }, () => 5000);
            ledger.Observe(flow);
            flow.Changed = () => ledger.Observe(flow);
            LibrarySync Open() => new(new MixStore(null), new PlayLog(null), state, transitions: ledger, flow: flow);
            var before = Open();
            before.Apply([SharedRecords.ForTransition(id, 1000, whole with { TempoRate = null })]);
            before.SetRevision(3);
            var root = JsonNode.Parse(File.ReadAllText(state))!;
            root["transitionPlaces"] = true;
            File.WriteAllText(state, root.ToJsonString());

            void CatchUp(LibrarySync library)
            {
                Assert.True(library.NeedsEverything);
                library.Answered(0, 3, "library");
                library.Apply([record]);
                library.SetRevision(3);
                library.CaughtUp();
                Assert.False(library.NeedsEverything);
            }
            var updated = Open();
            CatchUp(updated);
            Assert.Equal(whole, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
            root = JsonNode.Parse(File.ReadAllText(state))!;
            Assert.True((bool)root["transitionPlaces"]! && (bool)root["transitionTempo"]!);
            Assert.True(ledger.State is { HasPlaces: true, HasTempo: true });
            Assert.False(Open().NeedsEverything);

            // The app from before again: its state file has no word on tempos.
            root.AsObject().Remove("transitionTempo");
            File.WriteAllText(state, root.ToJsonString());
            CatchUp(Open());
            // Or only the settings were written by it.
            ledger.State.HasTempo = false;
            CatchUp(Open());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnOlderAppsCopyDoesntCostTheTempo()
    {
        const string id = "pair:youtubeMusic:a>youtubeMusic:b";
        var whole = Placed(Match) with { Version = FlowVersion.Classic };
        var flow = new FlowSettings();
        var ledger = new TransitionLedger(null, () => 5000);
        ledger.Observe(flow);
        flow.Changed = () => ledger.Observe(flow);
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1000, whole)]);
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1000, whole with { TempoMatch = false })]);
        Assert.Equal(whole, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
        Assert.Equal(1001, Assert.Single(ledger.Pending(new Dictionary<string, long> { [id] = 1000 }, flow)).UpdatedAt);
        // A change made there is one.
        ledger.Apply(flow, [SharedRecords.ForTransition(id, 1002, whole with { TempoMatch = false })]);
        Assert.False(flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b")!.HasTempo);
    }
}
