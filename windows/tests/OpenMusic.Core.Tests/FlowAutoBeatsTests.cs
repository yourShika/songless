using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OpenMusic.Core.Tests;

/// <summary>Flow picks a transition's length (beats 0, "Automatic"): the shared cases in Fixtures/flow-auto-beats.json
/// (written by scripts/windows-fixtures/flow-auto-beats.py), which the iPhone's planner is tested against too
/// (Tests/OpenMusicCoreTests/FlowAutoBeatsTests.swift), the old default read as automatic, and the JSON of both.</summary>
public class FlowAutoBeatsTests
{
    private static readonly JsonObject Fixture = JsonNode.Parse(T.Fixture("flow-auto-beats"))!.AsObject();

    private static JsonArray Cases => Fixture["cases"]!.AsArray();

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var c in Cases) data.Add((string)c!["name"]!);
        return data;
    }

    public static TheoryData<int> ChoiceRows()
    {
        var data = new TheoryData<int>();
        for (var i = 0; i < Fixture["choices"]!.AsArray().Count; i++) data.Add(i);
        return data;
    }

    private static TransitionChoice Choice(JsonNode json) => json.Deserialize(FlowJsonContext.Default.TransitionChoice)!;

    private static FlowPlan? Plan(JsonNode c) =>
        FlowPlanner.Plan(c["a"]!.Deserialize(FlowJsonContext.Default.FlowInfo)!, c["b"]!.Deserialize(FlowJsonContext.Default.FlowInfo)!,
            (double)c["aEnd"]!, Choice(c["choice"]!), (bool)c["effects"]!);

    [Fact]
    public void TheFixtureCoversEveryRule()
    {
        Assert.True(Cases.Count >= 15);
        Assert.Equal(Cases.Count, Cases.Select(c => (string)c!["name"]!).Distinct().Count());
        // Every automatic length comes out of some case, and each style Flow can end up with.
        var plans = Cases.Select(c => Plan(c!)).OfType<FlowPlan>().ToList();
        foreach (var n in TransitionChoice.BeatOptions) Assert.Contains(plans, p => p.Beats == n && p.Style != TransitionStyle.Fade);
        foreach (var s in new[] { TransitionStyle.Blend, TransitionStyle.Filter, TransitionStyle.Echo, TransitionStyle.Fade, TransitionStyle.Cut })
            Assert.Contains(plans, p => p.Style == s);
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void PlansAsTheSharedCaseSays(string name)
    {
        var c = Cases.Single(x => (string)x!["name"]! == name)!;
        var plan = Plan(c);
        if (c["expect"] is not { } e)
        {
            Assert.Null(plan);
            return;
        }
        Assert.NotNull(plan);
        Assert.Equal((string)e["style"]!, plan.Style.RawValue());
        Assert.Equal((int)e["beats"]!, plan.Beats);
        Assert.Equal((double)e["outStart"]!, plan.OutStart, 6);
        Assert.Equal((double)e["outEnd"]!, plan.OutEnd, 6);
        Assert.Equal((double)e["inStart"]!, plan.InStart, 6);
        Assert.Equal((double)e["rate"]!, plan.Rate, 6);
        // The same again (nothing random, nothing remembered).
        Assert.Equal(plan, Plan(c));
    }

    [Theory]
    [MemberData(nameof(ChoiceRows))]
    public void StoredChoicesReadAndWrite(int row)
    {
        var c = Fixture["choices"]![row]!;
        var json = c["json"]!.ToJsonString();
        var read = JsonSerializer.Deserialize(json, FlowJsonContext.Default.TransitionChoice)!;
        Assert.Equal((int)c["beats"]!, read.Beats);
        Assert.Equal(read.Beats == 0, read.IsAutomaticLength);
        // Reflection-based reading (as some callers do) migrates the same way.
        Assert.Equal(read, JsonSerializer.Deserialize<TransitionChoice>(json));
        var written = JsonSerializer.Serialize(read, FlowJsonContext.Relaxed.TransitionChoice);
        if (c["written"] is { } expected) Assert.Equal((string)expected!, written);
        // An app from before there were two Flows doesn't know "flow" and "blend": it has to see the same length.
        var older = JsonNode.Parse(written)!.AsObject();
        older.Remove("flow");
        older.Remove("blend");
        Assert.Equal(read.Beats, older.Deserialize(FlowJsonContext.Default.TransitionChoice)!.Beats);
        // Which Flow plays it: with Flow Classic on, only one kept with the other one isn't Classic's.
        Assert.Equal((string)c["plays"]!, Plays(FlowVersion.Experimental));
        Assert.Equal(read.Version == FlowVersion.Experimental ? "experimental" : "classic", Plays(FlowVersion.Classic));
        string Plays(FlowVersion on) => read is { Style: TransitionStyle.Auto, Mix: null } && new FlowSettings { Version = on }.TasteFor(read) is not null ? "experimental" : "classic";
        // What was written reads back as the same choice.
        Assert.Equal(read, JsonSerializer.Deserialize(written, FlowJsonContext.Default.TransitionChoice));
    }

    [Fact]
    public void TheDefaultIsAnAutomaticLength()
    {
        var choice = new TransitionChoice();
        Assert.Equal(TransitionStyle.Auto, choice.Style);
        Assert.Equal(TransitionChoice.AutomaticBeats, choice.Beats);
        Assert.True(choice.IsAutomaticLength);
        Assert.False((choice with { Beats = 16 }).IsAutomaticLength);
        Assert.Equal([0, 4, 8, 16, 32], TransitionChoice.LengthOptions);
        Assert.Equal([4, 8, 16, 32], TransitionChoice.BeatOptions);
        Assert.Equal("""{"style":"auto","beats":0}""", JsonSerializer.Serialize(choice, FlowJsonContext.Default.TransitionChoice));
        Assert.True(new FlowSettings().FlowDefault.IsAutomaticLength);
        // Picked on purpose, the old default's shape stays 16 through a save and a load.
        var sixteen = choice with { Beats = 16 };
        var json = JsonSerializer.Serialize(sixteen, FlowJsonContext.Default.TransitionChoice);
        Assert.Equal("""{"style":"auto","beats":16,"fixedLength":true}""", json);
        Assert.Equal(sixteen, JsonSerializer.Deserialize(json, FlowJsonContext.Default.TransitionChoice));
        // Any other 16 is written as before.
        Assert.Equal("""{"style":"blend","beats":16}""", JsonSerializer.Serialize(sixteen with { Style = TransitionStyle.Blend }, FlowJsonContext.Default.TransitionChoice));
    }

    [Fact]
    public void AContextOutsideCoreKeepsASixteenPickedOnPurpose()
    {
        // The app saves Flow's settings (and backs them up) through its own source-generated context, AppSettingsJson in
        // OpenMusic.App, which silently leaves out any member it can't see: every JSON member of the stored types must be
        // public. (This assembly sees Core's internals, so the round trip below alone wouldn't catch an internal one.)
        foreach (var type in new[] { typeof(FlowSettings), typeof(TransitionChoice), typeof(TransitionMix), typeof(TransitionCurve), typeof(CurvePair), typeof(FlowInfo), typeof(BeatGrid) })
            foreach (var m in type.GetMembers(BindingFlags.Instance | BindingFlags.NonPublic))
                Assert.False(m.IsDefined(typeof(JsonIncludeAttribute)) || m.IsDefined(typeof(JsonPropertyNameAttribute)), $"{type.Name}.{m.Name} isn't public");
        Assert.True(typeof(TransitionChoice).GetProperty(nameof(TransitionChoice.FixedLength))!.GetMethod!.IsPublic);

        // Flow (Automatic) with 16 beats picked on purpose, as Settings › Flow's default and a song's own: still 16 after
        // a save and a load through a context like the app's.
        var s = new FlowSettings { Flow = true, FlowDefault = new TransitionChoice { Beats = 16 } };
        s.SetTransition(new TransitionChoice { Beats = 16 }, after: "youtubeMusic:x");
        s.SetTransition(new TransitionChoice(), after: "youtubeMusic:y");
        var json = JsonSerializer.Serialize(s, OutsideCoreJson.Default.FlowSettings);
        var node = JsonNode.Parse(json)!;
        Assert.Equal("""{"style":"auto","beats":16,"fixedLength":true}""", node["flowDefault"]!.ToJsonString());
        Assert.Equal("""{"style":"auto","beats":16,"fixedLength":true}""", node["transitions"]!["youtubeMusic:x"]!.ToJsonString());
        Assert.Equal("""{"style":"auto","beats":0}""", node["transitions"]!["youtubeMusic:y"]!.ToJsonString());
        var back = JsonSerializer.Deserialize(json, OutsideCoreJson.Default.FlowSettings)!.Normalize();
        Assert.Equal(16, back.FlowDefault.Beats);
        Assert.False(back.FlowDefault.IsAutomaticLength);
        Assert.Equal(16, back.TransitionAfter("youtubeMusic:x")!.Beats);
        Assert.True(back.TransitionAfter("youtubeMusic:y")!.IsAutomaticLength);
        Assert.Equal(s.Transitions, back.Transitions);
        // The same JSON read through Core's own context.
        Assert.Equal(16, JsonSerializer.Deserialize(json, FlowJsonContext.Default.FlowSettings)!.FlowDefault.Beats);
    }

    [Fact]
    public void SettingsKeepAutomaticLengths()
    {
        var s = new FlowSettings { Flow = true };
        s.SetTransition(new TransitionChoice { Style = TransitionStyle.Echo }, after: "youtubeMusic:x");
        s.SetTransition(new TransitionChoice { Beats = 16 }, from: "youtubeMusic:x", to: "youtubeMusic:y");
        var json = JsonSerializer.Serialize(s, FlowJsonContext.Default.FlowSettings);
        var node = JsonNode.Parse(json)!;
        Assert.Equal("""{"style":"auto","beats":0}""", node["flowDefault"]!.ToJsonString());
        Assert.Equal("""{"style":"echo","beats":0}""", node["transitions"]!["youtubeMusic:x"]!.ToJsonString());
        var back = JsonSerializer.Deserialize(json, FlowJsonContext.Default.FlowSettings)!.Normalize();
        Assert.True(back.FlowDefault.IsAutomaticLength);
        Assert.Equal(s.Transitions, back.Transitions);
        Assert.Equal(16, back.TransitionBetween("youtubeMusic:x", "youtubeMusic:y")!.Beats);

        // A settings file from before: its default (Automatic, 16 beats) becomes automatic, picked lengths stay.
        const string old = """{"flow":true,"flowDefault":{"style":"auto","beats":16},"transitions":{"a":{"style":"auto","beats":16},"b":{"style":"blend","beats":16},"c":{"style":"auto","beats":8}},"pairTransitions":{"a>b":{"style":"auto","beats":16,"inShift":4}}}""";
        var read = JsonSerializer.Deserialize(old, FlowJsonContext.Default.FlowSettings)!.Normalize();
        Assert.True(read.FlowDefault.IsAutomaticLength);
        Assert.True(read.TransitionAfter("a")!.IsAutomaticLength);
        Assert.Equal(16, read.TransitionAfter("b")!.Beats);
        Assert.Equal(8, read.TransitionAfter("c")!.Beats);
        Assert.Equal(16, read.TransitionBetween("a", "b")!.Beats);
        // A length that isn't one of the options becomes automatic.
        Assert.True(JsonSerializer.Deserialize("""{"flowDefault":{"style":"blend","beats":5}}""", FlowJsonContext.Default.FlowSettings)!.Normalize().FlowDefault.IsAutomaticLength);
        Assert.Equal(32, JsonSerializer.Deserialize("""{"flowDefault":{"style":"blend","beats":32}}""", FlowJsonContext.Default.FlowSettings)!.Normalize().FlowDefault.Beats);
    }

    // The rules one by one, on the planner's own helpers.

    private static BeatGrid Grid(double bpm, int beats, float level = 0.5f, double confidence = 0.9, (int From, int To, float Level)[]? parts = null)
    {
        var e = Enumerable.Repeat(level, beats).ToArray();
        foreach (var (from, to, v) in parts ?? [])
            for (var i = from; i < to; i++) e[i] = v;
        return new BeatGrid { Bpm = bpm, FirstBeat = 0, BarPhase = 0, Confidence = confidence, Energy = e };
    }

    [Fact]
    public void FullAndSteadyAreMeasuredAgainstTheSongItself()
    {
        var flat = Grid(120, 64).Energy;
        Assert.True(FlowPlanner.IsFull(flat, 48, 64));
        Assert.True(FlowPlanner.IsSteady(flat, 32, 64));
        // Under its loud part: steady, not full.
        var calm = Grid(120, 64, 0.6f, parts: [(32, 64, 0.35f)]).Energy;
        Assert.False(FlowPlanner.IsFull(calm, 48, 64));
        Assert.True(FlowPlanner.IsSteady(calm, 32, 64));
        // A bar three times as loud as another isn't steady; too few beats or outside what was measured is neither.
        var uneven = Grid(120, 64, 0.2f, parts: [(40, 44, 0.6f)]).Energy;
        Assert.False(FlowPlanner.IsSteady(uneven, 32, 64));
        Assert.False(FlowPlanner.IsSteady(flat, 40, 64));
        Assert.False(FlowPlanner.IsFull(flat, 56, 72));
        Assert.False(FlowPlanner.IsFull(flat, -4, 12));
        Assert.False(FlowPlanner.IsFull(new float[16], 0, 16));
    }

    [Fact]
    public void EachRuleMovesTheLength()
    {
        var a = Grid(120, 120);
        var steadyA = Grid(120, 120, 0.6f, parts: [(88, 120, 0.35f)]);
        var steadyB = Grid(121, 92, 0.6f, parts: [(0, 40, 0.45f)]);
        // Full into full: 8. Both steady, tempo close: 32; bent 4 %: 16; bent 7 %: 8.
        Assert.Equal(8, FlowPlanner.AutoBeats(TransitionStyle.Blend, a, 119, Grid(124, 92), 0, 0.032));
        Assert.Equal(32, FlowPlanner.AutoBeats(TransitionStyle.Blend, steadyA, 119, steadyB, 0, 0.008));
        Assert.Equal(16, FlowPlanner.AutoBeats(TransitionStyle.Blend, steadyA, 119, steadyB, 0, 0.04));
        Assert.Equal(8, FlowPlanner.AutoBeats(TransitionStyle.Blend, steadyA, 119, steadyB, 0, 0.07));
        // Echo stays within 4 and 8, Filter within 8 and 16.
        Assert.Equal(8, FlowPlanner.AutoBeats(TransitionStyle.Echo, steadyA, 119, null, 0, null));
        Assert.Equal(4, FlowPlanner.AutoBeats(TransitionStyle.Echo, Grid(75, 75), 74, null, 0, null));
        Assert.Equal(8, FlowPlanner.AutoBeats(TransitionStyle.Filter, a, 119, null, 0, null));
        Assert.Equal(16, FlowPlanner.AutoBeats(TransitionStyle.Filter, a, 119, null, 0, 0.01));
        // A quiet outro of 39 beats: 32 (an Echo: 8, as long as it can).
        var outro = Grid(120, 120, 0.5f, parts: [(76, 120, 0.05f)]);
        Assert.Equal(32, FlowPlanner.AutoBeats(TransitionStyle.Blend, outro, 119, Grid(124, 92), 0, 0.032));
        Assert.Equal(8, FlowPlanner.AutoBeats(TransitionStyle.Echo, outro, 119, null, 0, null));
        // B's build-up of 16 beats: 16, of 8 beats (dropped in at a bar): 8.
        Assert.Equal(16, FlowPlanner.AutoBeats(TransitionStyle.Blend, a, 119, Grid(124, 92, 0.6f, parts: [(0, 16, 0.1f)]), 0, 0.032));
        Assert.Equal(8, FlowPlanner.AutoBeats(TransitionStyle.Blend, steadyA, 119, Grid(124, 92, 0.6f, parts: [(0, 8, 0.1f)]), 0, 0.04));
        // Seconds: 32 beats at 72 BPM (27 s) is out, 8 at 174 BPM (2.8 s) too short.
        Assert.Equal(16, FlowPlanner.AutoBeats(TransitionStyle.Blend, Grid(72, 72, 0.6f, parts: [(40, 72, 0.35f)]), 71,
            Grid(72.5, 60, 0.6f, parts: [(0, 40, 0.45f)]), 0, 0.007));
        Assert.Equal(16, FlowPlanner.AutoBeats(TransitionStyle.Blend, Grid(174, 174), 173, Grid(172, 128), 0, 0.012));
        // Bars Flow isn't sure of: no phrase bonus, so a plain fade takes 16 only by its style.
        Assert.Equal(16, FlowPlanner.AutoBeats(TransitionStyle.Fade, Grid(120, 120, confidence: 0.4), 119, null, 0, null));
        // What fits: 29 beats measured leaves 4, 8 and 16; 11 leaves only 4, even for a Filter.
        Assert.Equal(16, FlowPlanner.AutoBeats(TransitionStyle.Blend, Grid(120, 30), 29, steadyB, 0, 0.008));
        Assert.Equal(4, FlowPlanner.AutoBeats(TransitionStyle.Filter, Grid(120, 12), 11, null, 0, null));
    }

    [Fact]
    public void AFadeWithoutABeatTakesAboutEightSeconds()
    {
        var song = new FlowInfo { Lead = 0, Length = 180 };
        Assert.Equal(16, FlowPlanner.FadeBeats(song, 180, 0));
        Assert.Equal(8, FlowPlanner.FadeBeats(song, 80, 0));
        // A quiet ending measured on a beat Flow doesn't trust: 16 s.
        var quiet = song with { Tail = Grid(120, 120, 0.5f, confidence: 0.1, parts: [(88, 120, 0.05f)]) with { FirstBeat = 120 } };
        Assert.Equal(32, FlowPlanner.FadeBeats(quiet, 180, 0));
        // No longer than what fits before A's end (moved 1 s earlier: 4 s don't fit in 4.5 s with a second to spare, 2 s
        // do); nothing fits: the shortest (the plan then gives up).
        Assert.Equal(4, FlowPlanner.FadeBeats(song, 5.5, -1));
        Assert.Equal(4, FlowPlanner.FadeBeats(song, 2, 0));
        Assert.Null(FlowPlanner.Plan(song, new FlowInfo { Lead = 0 }, 2, new TransitionChoice()));
    }

    [Fact]
    public void TheEditorsMovesKeepTheLengthFlowPicked()
    {
        var a = new FlowInfo { Tail = Grid(120, 120) with { FirstBeat = 120 }, Lead = 0, Length = 180 };
        var b = new FlowInfo { Intro = Grid(124, 92) with { FirstBeat = 0.1 }, Lead = 0.1, Length = 200 };
        var auto = FlowPlanner.Plan(a, b, 180, new TransitionChoice())!;
        // Moved 8 beats earlier and 4 later into B: the same way, as long.
        var moved = FlowPlanner.Plan(a, b, 180, new TransitionChoice { OutShift = -8, InShift = 4 })!;
        Assert.Equal((auto.Recipe, auto.Beats), (moved.Recipe, moved.Beats));
        Assert.Equal(auto.OutStart - 4, moved.OutStart, 6);
        Assert.Equal(auto.OutEnd - 4, moved.OutEnd, 6);
        Assert.Equal(auto.InStart + 4 * 60.0 / 124, moved.InStart, 6);
        // A length picked on top of that wins.
        Assert.Equal(32, FlowPlanner.Plan(a, b, 180, new TransitionChoice { Beats = 32 })!.Beats);
    }
}

/// <summary>A source-generated context outside OpenMusic.Core, like the app's AppSettingsJson (settings and backups).</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(FlowSettings))]
internal sealed partial class OutsideCoreJson : JsonSerializerContext;
