using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Tests;

/// <summary>Transitions moved by beats before places were kept: which end they are counted back from
/// (<see cref="TransitionPlaces.MovedLength"/>), and the places the iPhone writes down for them. The shared cases are in
/// Tests/SonglessLogicTests/Fixtures/transition-moved.json, which the iPhone runs too (MovedTransitionTests.swift).</summary>
public class MovedTransitionTests
{
    private const double Stated = 180;
    private static readonly BeatGrid Tail = TransitionPlacesTests.Song(120, 120.1, (100, 0.3, 0.25, 0.1), (18, 0.01, 0.05, 0.02));
    private static readonly BeatGrid Even = TransitionPlacesTests.Song(120, 120.1, (119, 0.3, 0.25, 0.1));
    private static readonly BeatGrid Slow = TransitionPlacesTests.Song(87, 120.25, (86, 0.3, 0.25, 0.1));
    private static readonly BeatGrid Intro = TransitionPlacesTests.Song(122, 0.2, (16, 0.01, 0.05, 0.02), (75, 0.3, 0.25, 0.1));
    private static readonly BeatGrid SlowIntro = TransitionPlacesTests.Song(90, 0.3, (16, 0.01, 0.05, 0.02), (51, 0.3, 0.25, 0.1));

    private static FlowEdges Edges(double real, double? stated) =>
        new(0, real, 0, 200, false, TransitionPlaces.MovedLength(stated, real));

    private static FlowPlan? Plan(BeatGrid tail, BeatGrid? intro, TransitionChoice choice, FlowEdges edges, double rateA = 1, FlowTaste? taste = null)
    {
        FlowInfo a = new() { Tail = tail, Lead = 0.1, Length = edges.EndA }, b = new() { Intro = intro, Lead = 0.2, Length = 200 };
        var held = choice.Fitted(edges);
        // As the engines: the beat at a place, where it is known.
        if (held.OutAt is { } outAt) a = a with { Place = TransitionPlaces.KnownAt(a, outAt / 1000.0, leaving: true) };
        if (held.InAt is { } inAt) b = b with { Place = TransitionPlaces.KnownAt(b, inAt / 1000.0, leaving: false) };
        return FlowTempo.Plan(a, b, edges.EndA, held, true, null, rateA, 1, taste: taste, edges: edges);
    }

    /// <summary>What the iPhone writes down (Swift: <c>TransitionChoice.withPlaces</c>).</summary>
    private static TransitionChoice? WithPlaces(BeatGrid tail, BeatGrid intro, TransitionChoice choice, FlowPlan plan, FlowEdges edges, double rateA, FlowTaste? taste)
    {
        if (choice is { OutShift: 0, InShift: 0 }) return null;
        var placed = plan.WithWay(choice with
        {
            OutAt = TransitionPlaces.Ms(plan.OutStart), InAt = TransitionPlaces.Ms(plan.InStart),
            Version = choice.Version ?? (plan.Score is null ? FlowVersion.Classic : FlowVersion.Experimental),
        });
        if (placed.Fitted(edges) is not { OutAt: not null, InAt: not null } held || TransitionPlaces.KnownAt(new() { Tail = tail }, plan.OutStart, true) is null
            || TransitionPlaces.KnownAt(new() { Intro = intro }, plan.InStart, false) is null) return null;
        return Plan(tail, intro, held, edges, rateA, taste) is { } there && there.Style == plan.Style && there.Recipe == plan.Recipe && there.Score?.Blend == plan.Score?.Blend
            && there.Beats == plan.Beats && Math.Abs(there.Rate - plan.Rate) < 1e-6 && Math.Abs(there.Length - plan.Length) < 0.002 ? placed : null;
    }

    // MARK: The shared cases

    private static readonly string FixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "transition-moved.json");
    internal static JsonNode Shared => JsonNode.Parse(File.ReadAllText(FixturePath))!;
    private static JsonNode Node(TransitionChoice c) => JsonSerializer.SerializeToNode(c, FlowJsonContext.Default.TransitionChoice)!;
    internal static TransitionChoice Choice(JsonNode? json) => json!.Deserialize(FlowJsonContext.Default.TransitionChoice)!;
    internal static BeatGrid Grid(JsonNode? json) => json!.Deserialize(FlowJsonContext.Default.BeatGrid)!;

    private static JsonObject Expected(FlowPlan p) => new()
    {
        ["style"] = p.Style.RawValue(), ["recipe"] = p.Recipe?.RawValue(), ["blend"] = p.Score?.Blend.RawValue(), ["beats"] = p.Beats,
        ["outStart"] = Math.Round(p.OutStart, 6), ["outEnd"] = Math.Round(p.OutEnd, 6), ["inStart"] = Math.Round(p.InStart, 6), ["rate"] = Math.Round(p.Rate, 9),
    };

    internal static void Same(JsonNode expect, FlowPlan? plan, string name)
    {
        Assert.True(plan is not null, name);
        var got = Expected(plan!);
        foreach (var key in new[] { "style", "recipe", "blend", "beats" }) Assert.True(JsonNode.DeepEquals(expect[key], got[key]), $"{name}: {key} {got[key]}");
        foreach (var key in new[] { "outStart", "outEnd", "inStart" }) Assert.True(Math.Abs((double)expect[key]! - (double)got[key]!) <= 0.0005, $"{name}: {key} {got[key]}");
        Assert.Equal((double)expect["rate"]!, (double)got["rate"]!, 1e-6);
    }

    [Fact]
    public void TheLengthTheyWereMadeWith()
    {
        // SONGLESS_WRITE_FIXTURES=<folder>: written again (the cases, and what this planner makes of them).
        if (Environment.GetEnvironmentVariable("SONGLESS_WRITE_FIXTURES") is { Length: > 0 } folder) Write(Path.Combine(folder, "transition-moved.json"));
        var cases = Shared["length"]!.AsArray();
        Assert.True(cases.Count >= 10);
        foreach (var c in cases)
            Assert.True((double?)c!["moved"] == TransitionPlaces.MovedLength((double?)c["stated"], (double?)c["real"]), c.ToJsonString());
    }

    [Fact]
    public void WhereTheyPlay()
    {
        var shared = Shared;
        var cases = shared["plan"]!.AsArray();
        Assert.True(cases.Count >= 40);
        var settled = 0;
        foreach (var c in cases)
        {
            var (name, choice) = ((string)c!["name"]!, Choice(c["choice"]));
            var (tail, intro) = (Grid(shared["grids"]![(string)c["tail"]!]), Grid(shared["grids"]![(string)c["intro"]!]));
            var (real, rateA, taste) = ((double)c["real"]!, (double)c["rateA"]!, c["taste"]?.Deserialize(FlowJsonContext.Default.FlowTaste));
            Same(c["expect"]!, Plan(tail, intro, choice, Edges(real, (double)c["stated"]!), rateA, taste), name);
            if (c["settled"] is not { } kept) continue;
            // What the iPhone wrote down lies at the same places here, whatever this device takes the song's length to be.
            settled++;
            var written = Choice(kept);
            Assert.Equal((choice.OutShift, choice.InShift), (written.OutShift, written.InShift));
            foreach (var stated in new double?[] { null, Stated, 179, 181 }) Same(c["expect"]!, Plan(tail, intro, written, Edges(real, stated), rateA, taste), name + ", settled");
        }
        Assert.True(settled >= cases.Count / 2, $"{settled} of {cases.Count}");
    }

    /// <summary>The iPhone went by the length the service says: there they stay, to the bar, on every device. What isn't moved
    /// goes by the real one.</summary>
    [Theory]
    [InlineData(179.07)]
    [InlineData(180.93)]
    public void AsTheIPhonePlayedThem(double real)
    {
        var moved = new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -32 };
        var unmoved = moved with { OutShift = 0 };
        FlowPlan Released(TransitionChoice choice, double end) => FlowPlanner.Plan(new() { Tail = Even }, new() { Intro = Intro, Lead = 0.2 }, end, choice)!;
        Assert.Equal(Released(moved, Stated).OutStart, Plan(Even, Intro, moved, Edges(real, Stated))!.OutStart);
        Assert.Equal(Released(unmoved, real).OutStart, Plan(Even, Intro, unmoved, Edges(real, Stated))!.OutStart);
        // (a PC that shares nothing: as it always played there)
        Assert.Equal(Released(moved, real).OutStart, Plan(Even, Intro, moved, Edges(real, null))!.OutStart);
        // One beat pattern, two ends: a bar apart.
        if (real > Stated) Assert.Equal(2, Released(moved, real).OutStart - Released(moved, Stated).OutStart, 6);
    }

    /// <summary>Never past the song: over when it is, and where it would begin only with its last second, by the real end.</summary>
    [Fact]
    public void NotPastTheSongsEnd()
    {
        var late = new TransitionChoice { Style = TransitionStyle.Cut, OutShift = 40 };
        var edges = new FlowEdges(0, 178.05, 0, 200, false, 180);
        Assert.True(Plan(Even, Intro, late with { OutShift = 1 }, edges)!.OutStart < 177.05);
        Assert.Equal(FlowPlanner.Plan(new() { Tail = Even }, new() { Intro = Intro, Lead = 0.2 }, 178.05, late)!.OutStart, Plan(Even, Intro, late, edges)!.OutStart);
        // A cut in the last second is over in time: it stays.
        var last = FlowPlanner.Plan(new() { Tail = Even }, new() { Intro = Intro, Lead = 0.2 }, 180, late)!;
        Assert.Equal(last.OutStart, Plan(Even, Intro, late, new(0, last.OutEnd + 0.4, 0, 200, false, 180))!.OutStart);
        Assert.Equal(179.07, Plan(Even, Intro, new() { Style = TransitionStyle.Blend, Beats = 8, OutShift = 2 }, Edges(179.07, Stated))!.OutEnd);
    }

    /// <summary>The moves stay beside the places, for apps that don't know those. Once a place doesn't count they don't either:
    /// Flow's own transition follows.</summary>
    [Fact]
    public void MovesBesideAPlaceDontCount()
    {
        var kept = new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -32, InShift = 4, OutAt = 154_100, InAt = 2_167 };
        var edges = Edges(179.07, Stated);
        Assert.Equal((154_100, 2_167, 0, 0), (kept.Fitted(edges).OutAt!.Value, kept.Fitted(edges).InAt!.Value, kept.Fitted(edges).OutShift, kept.Fitted(edges).InShift));
        var passed = kept.Fitted(edges, now: 160);
        Assert.Equal((null, 2_167, 0, 0), (passed.OutAt, passed.InAt, passed.OutShift, passed.InShift));
        Assert.Equal(edges.EndA, edges.EndFor(passed));
        // One without places keeps its moves.
        var moved = kept.WithoutPlaces();
        Assert.Same(moved, moved.Fitted(edges));
        Assert.Equal(Stated, edges.EndFor(moved));
    }

    /// <summary>What the iPhone wrote down is a millisecond newer than what this device has: taken, but never over a change made
    /// here meanwhile.</summary>
    [Fact]
    public void TheIPhonesPlacesArrive()
    {
        var flow = new FlowSettings();
        var moved = new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -32 };
        var placed = moved with { OutAt = 154_100, InAt = 200, Version = FlowVersion.Classic };
        flow.PairTransitions["a>b"] = moved;
        var now = 5_000L;
        var ledger = new Library.TransitionLedger(new(), () => now);
        ledger.Observe(flow);
        var record = Library.SharedRecords.ForTransition("pair:a>b", Library.TransitionLedger.LegacyStamp + 1, placed);
        Assert.Equal(1, ledger.Apply(flow, [record]));
        Assert.Equal(placed, flow.PairTransitions["a>b"]);
        var own = moved with { OutShift = -16 };
        flow.PairTransitions["a>b"] = own;
        Assert.Equal(0, ledger.Apply(flow, [record with { UpdatedAt = 1_002 }]));
        Assert.Equal(own, flow.PairTransitions["a>b"]);
    }

    private static void Write(string path)
    {
        var grids = new Dictionary<string, BeatGrid> { ["tail"] = Tail, ["even"] = Even, ["slow"] = Slow, ["intro"] = Intro, ["slowIntro"] = SlowIntro };
        var lengths = new JsonArray();
        foreach (var (stated, real) in new (double?, double?)[]
                 { (180, 179.07), (180, 180.93), (180, 178.01), (180, 177.9), (180, 182), (180, 182.1), (180, 180), (180, 180.0004), (180, 180.02), (179.93, 179.07), (180.001, 179.07), (180.0001, 179.07), (0, 1), (null, 179.07), (180, null) })
            lengths.Add(new JsonObject { ["stated"] = stated, ["real"] = real, ["moved"] = TransitionPlaces.MovedLength(stated, real) });
        var plans = new JsonArray();
        var taste = new FlowTaste();
        TransitionChoice T(TransitionStyle style, int beats, int outShift, int inShift) => new() { Style = style, Beats = beats, OutShift = outShift, InShift = inShift };
        var choices = new List<(string Name, TransitionChoice Choice, FlowTaste? Taste)>();
        foreach (var style in new[] { TransitionStyle.Auto, TransitionStyle.Blend, TransitionStyle.Filter, TransitionStyle.Echo, TransitionStyle.Fade, TransitionStyle.Cut })
        {
            choices.Add(($"{style.RawValue()} 16, 32 earlier", T(style, 16, -32, 0), null));
            choices.Add(($"{style.RawValue()} automatic, 4 earlier, 3 in", T(style, 0, -4, 3), null));
        }
        choices.Add(("blend 32, 64 earlier", T(TransitionStyle.Blend, 32, -64, 0), null));
        choices.Add(("blend 8, 2 later", T(TransitionStyle.Blend, 8, 2, 0), null));
        choices.Add(("only the next song", T(TransitionStyle.Blend, 16, 0, 7), null));
        choices.Add(("not moved", T(TransitionStyle.Blend, 16, 0, 0), null));
        choices.Add(("not moved, automatic", T(TransitionStyle.Auto, 0, 0, 0), null));
        choices.Add(("experimental", T(TransitionStyle.Auto, 16, -16, 0) with { Version = FlowVersion.Experimental }, taste));
        choices.Add(("experimental, automatic, silk", T(TransitionStyle.Auto, 0, -8, 4) with { Version = FlowVersion.Experimental, Blend = FlowBlend.Silk }, taste));
        foreach (var (tail, intro) in new[] { ("tail", "intro"), ("even", "intro"), ("slow", "slowIntro") })
            foreach (var real in new[] { 179.07, 180.93 })
                foreach (var (name, choice, with) in choices)
                    Add(FormattableString.Invariant($"{tail}, {real}, {name}"), tail, intro, real, 1, choice, with);
        Add("own tempo", "even", "intro", 179.07, 1.02, T(TransitionStyle.Blend, 16, -32, 0), null);
        Add("the service is right", "even", "intro", 180, 1, T(TransitionStyle.Blend, 16, -32, 0), null);
        File.WriteAllText(path, new JsonObject
        {
            ["about"] = "Transitions moved by beats before places were kept: the length they are counted back from, where they play (stated: what the service says, real: how long the song is) and what the iPhone writes down for them. Written by windows/tests MovedTransitionTests (SONGLESS_WRITE_FIXTURES=<folder>).",
            ["length"] = lengths, ["grids"] = new JsonObject(grids.Select(g => KeyValuePair.Create(g.Key, JsonSerializer.SerializeToNode(g.Value, FlowJsonContext.Default.BeatGrid)))), ["plan"] = plans,
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");

        void Add(string name, string tail, string intro, double real, double rateA, TransitionChoice choice, FlowTaste? with)
        {
            var edges = Edges(real, Stated);
            if (Plan(grids[tail], grids[intro], choice, edges, rateA, with) is not { } plan) return;
            plans.Add(new JsonObject
            {
                ["name"] = name, ["tail"] = tail, ["intro"] = intro, ["real"] = real, ["stated"] = Stated, ["rateA"] = rateA, ["choice"] = Node(choice),
                ["taste"] = with is null ? null : JsonSerializer.SerializeToNode(with, FlowJsonContext.Default.FlowTaste), ["expect"] = Expected(plan),
                ["settled"] = WithPlaces(grids[tail], grids[intro], choice, plan, edges, rateA, with) is { } settled ? Node(settled) : null,
            });
        }
    }
}
