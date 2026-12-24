using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Tests;

/// <summary>Transitions moved by beats, on songs whose beat is found elsewhere now than when they were made
/// (<see cref="FlowInfo.TailBefore"/>): they stay where they were, but for the half beat it takes for the two songs' beats to
/// meet. The shared cases are in Tests/SonglessLogicTests/Fixtures/transition-counted.json, which the iPhone runs too
/// (CountedTransitionTests.swift).</summary>
public class CountedTransitionTests
{
    private static readonly BeatGrid Tail = TransitionPlacesTests.Song(120, 120.1, (100, 0.3, 0.25, 0.1), (18, 0.01, 0.05, 0.02));
    private static readonly BeatGrid Intro = TransitionPlacesTests.Song(122, 0.2, (16, 0.01, 0.05, 0.02), (75, 0.3, 0.25, 0.1));
    private static readonly BeatGrid Slow = TransitionPlacesTests.Song(61, 0.3, (4, 0.01, 0.05, 0.02), (40, 0.3, 0.25, 0.1));
    private static readonly FlowEdges Edges = new(0, 179.07, 0, 200, false, 180);

    /// <summary>The same music with the beat half a beat on, and the bar on another of its beats.</summary>
    private static BeatGrid Half(BeatGrid grid, int bar, double late = 0) => grid with { FirstBeat = grid.FirstBeat + grid.Period / 2 + late, BarPhase = bar };

    private static FlowInfo A(BeatGrid tail, BeatGrid? before = null, int? analyzer = BeatAnalyzer.Version) => new() { Tail = tail, TailBefore = before, Lead = 0.1, Length = 179.07, Analyzer = analyzer };
    private static FlowInfo B(BeatGrid intro, BeatGrid? before = null, int? analyzer = BeatAnalyzer.Version) => new() { Intro = intro, IntroBefore = before, Lead = 0.2, Length = 200, Analyzer = analyzer };

    private static TransitionChoice Moved(int outShift, int inShift, TransitionStyle style = TransitionStyle.Blend, int beats = 32) => new() { Style = style, Beats = beats, OutShift = outShift, InShift = inShift };

    private static FlowPlan Plan(FlowInfo a, FlowInfo b, TransitionChoice choice, FlowEdges? edges = null, double rateA = 1, FlowTaste? taste = null, double? earliest = null) =>
        TryPlan(a, b, choice, edges ?? Edges, rateA, taste, earliest)!;

    private static FlowPlan? TryPlan(FlowInfo a, FlowInfo b, TransitionChoice choice, FlowEdges edges, double rateA, FlowTaste? taste, double? earliest = null)
    {
        var held = choice.Fitted(edges);
        if (held.OutAt is { } outAt) a = a with { Place = TransitionPlaces.KnownAt(a, outAt / 1000.0, leaving: true) };
        if (held.InAt is { } inAt) b = b with { Place = TransitionPlaces.KnownAt(b, inAt / 1000.0, leaving: false) };
        return FlowTempo.Plan(a, b, edges.EndA, held, true, earliest, rateA, 1, taste: taste, edges: edges);
    }

    /// <summary>How far the two songs' beats are apart where the next one comes in, in the quicker one's beats.</summary>
    private static double Apart(FlowPlan plan, BeatGrid a, BeatGrid b, double rateA = 1)
    {
        double periodA = a.Period / rateA, periodB = b.Period / plan.Rate, beat = Math.Min(periodA, periodB);
        var apart = ((a.FirstBeat - plan.OutStart) / rateA - (b.FirstBeat - plan.InStart) / plan.Rate) / beat;
        return Math.Abs(apart - Math.Round(apart));
    }

    [Fact]
    public void ItGoesOnBeingCountedOnTheBeatItWasMadeOn()
    {
        var was = Plan(A(Tail), B(Intro), Moved(-64, 31));
        // Only the next song's beat is elsewhere: it goes half a beat on, and the other one stays.
        for (var bar = 0; bar < 4; bar++)
        {
            var now = Plan(A(Tail), B(Half(Intro, bar), Intro), Moved(-64, 31));
            Assert.Equal((was.OutStart, was.OutEnd, was.Rate, was.Beats), (now.OutStart, now.OutEnd, now.Rate, now.Beats));
            Assert.Equal(Intro.Period / 2, Math.Abs(now.InStart - was.InStart), 6);
            Assert.InRange(Apart(now, Tail, Half(Intro, bar)), 0, 1e-6);
        }
        // Only this one's.
        var later = Half(Tail, 2);
        var moved = Plan(A(later, Tail), B(Intro), Moved(-64, 31));
        Assert.Equal((was.InStart, was.Rate), (moved.InStart, moved.Rate));
        Assert.Equal(0.25, Math.Abs(moved.OutStart - was.OutStart), 6);
        Assert.Equal(was.Length, moved.Length, 6);
        Assert.InRange(Apart(moved, later, Intro), 0, 1e-6);
        // Both: their beats met before, and do now.
        var both = Plan(A(later, Tail), B(Half(Intro, 1), Intro), Moved(-64, 31));
        Assert.Equal((was.OutStart, was.InStart), (both.OutStart, both.InStart));
    }

    [Fact]
    public void TheHalfBeatGoesWhereTheBarsMeet()
    {
        var was = Plan(A(Tail), B(Intro), Moved(-64, 31));
        static int Bar(BeatGrid g, double at) => ((FlowPin.Nearest(g, at) - g.BarPhase) % 4 + 4) % 4;
        var met = 0;
        for (var bar = 0; bar < 4; bar++)
        {
            var now = Half(Intro, bar);
            var plan = Plan(A(Tail), B(now, Intro), Moved(-64, 31));
            bool before = Bar(now, was.InStart - now.Period / 2) == Bar(Tail, was.OutStart), after = Bar(now, was.InStart + now.Period / 2) == Bar(Tail, was.OutStart);
            if (before || after) met++;
            // Neither: a little later.
            Assert.Equal(before ? -1 : 1, Math.Sign(plan.InStart - was.InStart));
            Assert.True(!before && !after || Bar(now, plan.InStart) == Bar(Tail, plan.OutStart));
        }
        Assert.Equal(2, met);
    }

    /// <summary>The half beat is found to a hair, and a song measured again has its tempo a hair apart: the beats still meet from
    /// the start to the end.</summary>
    [Fact]
    public void TheyMeetToTheMillisecond()
    {
        var was = Plan(A(Tail), B(Intro), Moved(-64, 31));
        foreach (var late in new[] { -0.03, -0.004, 0.011, 0.03 })
        {
            BeatGrid a = Half(Tail, 1, late) with { Bpm = 120.03 }, b = Half(Intro, 0, -late);
            foreach (var (nowA, nowB) in new[] { (a, b), (Tail, b), (a, Intro) })
            {
                var plan = Plan(A(nowA, nowA == Tail ? null : Tail), B(nowB, nowB == Intro ? null : Intro), Moved(-64, 31));
                Assert.InRange(Apart(plan, nowA, nowB), 0, 1e-5);
                Assert.Equal(nowA.Bpm / nowB.Bpm, plan.Rate, 9);
                Assert.Equal(32 * nowA.Period, plan.Length, 9);
                Assert.InRange(Math.Abs(plan.OutStart - was.OutStart), 0, 0.31);
                Assert.InRange(Math.Abs(plan.InStart - was.InStart), 0, 0.31);
            }
        }
    }

    [Fact]
    public void WhatHasNothingToGoByStaysAsItWas()
    {
        var was = Plan(A(Tail), B(Intro), Moved(-64, 31));
        // One song not measured again yet: it could be off as well.
        Assert.Equal((was.OutStart, was.InStart), Starts(Plan(A(Half(Tail, 2), Tail), B(Intro, analyzer: null), Moved(-64, 31))));
        Assert.Equal((was.OutStart, was.InStart), Starts(Plan(A(Tail, analyzer: null), B(Half(Intro, 2), Intro), Moved(-64, 31))));
        // Two tempos that don't run together, and a fade by time.
        var other = Intro with { Bpm = 97 };
        Assert.Equal(Starts(Plan(A(Tail), B(other), Moved(-8, 4, beats: 8))), Starts(Plan(A(Tail), B(Half(other, 1), other), Moved(-8, 4, beats: 8))));
        var loose = Tail with { Confidence = 0.1 };
        Assert.Equal(Starts(Plan(A(loose), B(Intro), Moved(-8, 0))), Starts(Plan(A(Half(Tail, 1), loose), B(Intro), Moved(-8, 0))));
        // Another tempo was found.
        Assert.Equal(Starts(was), Starts(Plan(A(Half(Tail, 1) with { Bpm = 60 }, Tail), B(Intro), Moved(-64, 31))));
        static (double, double) Starts(FlowPlan p) => (p.OutStart, p.InStart);
    }

    [Fact]
    public void WithinTheSong()
    {
        // Before the start set for the next song nothing comes in; not later than the end either, nor sooner than it can start.
        var at = Plan(A(Tail), B(Intro), Moved(-64, 0)).InStart;
        var early = Enumerable.Range(0, 4).Select(bar => Plan(A(Tail), B(Half(Intro, bar), Intro), Moved(-64, 0), Edges with { StartB = at })).ToList();
        Assert.All(early, p => Assert.Equal(at + Intro.Period / 2, p.InStart, 6));
        // (One that was moved to before that start stays as far before it as it was, or comes later.)
        Assert.All(Enumerable.Range(0, 4), bar => Assert.Equal(at + Intro.Period / 2, Plan(A(Tail), B(Half(Intro, bar), Intro), Moved(-64, 0), Edges with { StartB = at + 1 }).InStart, 6));
        for (var bar = 0; bar < 4; bar++)
        {
            var tail = Half(Tail, bar);
            var whole = Edges with { EndA = 178.61, MovedFrom = null };
            var late = Plan(A(tail, Tail), B(Intro), Moved(1, 0, beats: 16), whole);
            Assert.True(late.OutEnd <= 178.61);
            Assert.InRange(Apart(late, tail, Intro), 0, 1e-6);
            var from = Plan(A(Tail), B(Intro), Moved(-64, 31)).OutStart - 0.1;
            Assert.True(Plan(A(tail, Tail), B(Intro), Moved(-64, 31), earliest: from).OutStart >= from);
        }
    }

    [Fact]
    public void OverExactlyWhenTheSongIs()
    {
        // Counted from the length the service said, over with the song: an end a rounding later isn't outside of it.
        var over = 0;
        var tail = TransitionPlacesTests.Song(120, 120.1, (119, 0.3, 0.25, 0.1));
        for (var end = 178.5; end < 179.4; end = Math.Round(end + 0.007, 3))
        {
            var edges = Edges with { EndA = end };
            var plan = Plan(A(tail), B(Half(Intro, 1), Intro), Moved(3, 7, beats: 16), edges);
            if (plan.OutEnd == end) over++;
            Assert.True(plan.OutEnd <= end);
            Assert.InRange(Apart(plan, tail, Half(Intro, 1)), 0, 1e-6);
        }
        Assert.True(over > 50, $"{over}");
    }

    [Fact]
    public void TheQuickerSongsBeatsCountForBoth()
    {
        // A tenth of a slow beat is a fifth of the other song's: heard, so it goes.
        foreach (var by in new[] { -0.1, 0.1 })
        {
            var now = Slow with { FirstBeat = Slow.FirstBeat + by * Slow.Period };
            Assert.InRange(Apart(Plan(A(Tail), B(now, Slow), Moved(-32, 4, beats: 16)), Tail, now), 0, 1e-6);
        }
    }

    [Fact]
    public void ATwiceAsSlowSongAndACutOrEcho()
    {
        var was = Plan(A(Tail), B(Slow), Moved(-32, 4, beats: 16));
        Assert.Equal(1, was.Rate * 61 / 60, 6);
        // Half a slow beat on is one of the other song's beats: they still meet.
        var now = Plan(A(Tail), B(Half(Slow, 1), Slow), Moved(-32, 4, beats: 16));
        Assert.Equal((was.OutStart, was.InStart), (now.OutStart, now.InStart));
        var tail = Half(Tail, 0);
        Assert.InRange(Apart(Plan(A(tail, Tail), B(Slow), Moved(-32, 4, beats: 16)), tail, Slow), 0, 1e-6);
        // They go from beat to beat, whatever the tempos.
        var there = Half(Intro with { Bpm = 97 }, 0);
        foreach (var style in new[] { TransitionStyle.Cut, TransitionStyle.Echo })
        {
            var beats = (Plan(A(Tail), B(there, Intro with { Bpm = 97 }), Moved(-8, 8, style, 4)).InStart - there.FirstBeat) / there.Period;
            Assert.Equal(Math.Round(beats), beats, 6);
        }
    }

    /// <summary>What was chosen since, and what was never moved, goes by the beat as it is found now. A place stays where the
    /// listener set it, also one from before.</summary>
    [Fact]
    public void OnlyWhatWasCounted()
    {
        BeatGrid tail = Half(Tail, 2), intro = Half(Intro, 1);
        foreach (var choice in new[] { Moved(0, 0), Moved(0, 0, TransitionStyle.Auto, 0), Moved(-64, 31) with { OutAt = 146_123, InAt = 12_345 } })
        {
            Assert.False(choice.IsCounted);
            var plan = Plan(A(tail, Tail), B(intro, Intro), choice);
            Assert.True(plan.SameTiming(Plan(A(tail), B(intro), choice)));
            if (choice.HasPlace) Assert.Equal((146.123, 12.345), (plan.OutStart, plan.InStart));
        }
        // The editor's ways come from the same places as what plays.
        var picked = Moved(-32, 5, TransitionStyle.Auto, 16);
        var taste = new FlowTaste();
        var ways = FlowTempo.Variants(A(tail, Tail), B(Intro), Edges.EndA, picked, true, 1, 1, taste, Edges);
        Assert.NotEmpty(ways);
        foreach (var way in ways.Where(w => w.Rate != 1)) Assert.InRange(Apart(way, tail, Intro), 0, 1e-6);
        var played = Plan(A(tail, Tail), B(Intro), picked, taste: taste);
        Assert.Contains(ways, w => w.SameTiming(played));
    }

    [Fact]
    public void ASongMeasuredAgainRemembersTheFirstBeat()
    {
        BeatGrid tail = Half(Tail, 2), intro = Half(Intro, 1);
        var old = new FlowInfo { Intro = Intro, Tail = Tail };
        var once = new FlowInfo { Intro = Intro, Tail = tail, Analyzer = 3 }.Remembering(old);
        Assert.Equal((null, Tail), (once.IntroBefore, once.TailBefore));
        // Again, for its loudness or as a file: still the first one, a hair of difference or not.
        var twice = new FlowInfo { Intro = Intro with { FirstBeat = 0.204 }, Tail = tail with { FirstBeat = tail.FirstBeat + 0.01 }, Analyzer = 3 }.Remembering(once);
        Assert.Equal((null, Tail), (twice.IntroBefore, twice.TailBefore));
        // Found where it first was.
        Assert.Null(new FlowInfo { Intro = Intro, Tail = Tail, Analyzer = 3 }.Remembering(twice).TailBefore);
        // Another piece of the song, another bar, no clear beat any more: remembered.
        Assert.Equal(Intro, new FlowInfo { Intro = Intro with { BarPhase = 2 } }.Remembering(old).IntroBefore);
        Assert.Equal(Intro, new FlowInfo { Intro = Intro with { Confidence = 0.1 } }.Remembering(old).IntroBefore);
        Assert.Equal(Tail, new FlowInfo { Tail = Tail with { FirstBeat = Tail.FirstBeat + 4 } }.Remembering(old).TailBefore);
        // What this version's analyzer says itself stands where nothing better is known: nothing measured before, or only roughly.
        var own = new FlowInfo { Intro = intro, IntroBefore = Intro, Analyzer = 3 };
        Assert.Same(own, own.Remembering(null));
        Assert.Same(own, own.Remembering(new FlowInfo { Intro = Half(Intro, 3) with { Bands = null } }));
        // Kept in the file.
        var json = JsonSerializer.Serialize(once, FlowJsonContext.Default.FlowInfo);
        Assert.Equal(once, JsonSerializer.Deserialize(json, FlowJsonContext.Default.FlowInfo));
        Assert.DoesNotContain("introBefore", json);
    }

    // MARK: The shared cases

    private static JsonNode Shared => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "transition-counted.json")))!;
    private static JsonNode Node(TransitionChoice c) => JsonSerializer.SerializeToNode(c, FlowJsonContext.Default.TransitionChoice)!;
    private static TransitionChoice Choice(JsonNode? json) => json!.Deserialize(FlowJsonContext.Default.TransitionChoice)!;

    private static JsonObject Expected(FlowPlan p) => new()
    {
        ["style"] = p.Style.RawValue(), ["recipe"] = p.Recipe?.RawValue(), ["blend"] = p.Score?.Blend.RawValue(), ["beats"] = p.Beats,
        ["outStart"] = Math.Round(p.OutStart, 6), ["outEnd"] = Math.Round(p.OutEnd, 6), ["inStart"] = Math.Round(p.InStart, 6), ["rate"] = Math.Round(p.Rate, 9),
    };

    private static void Same(JsonNode expect, FlowPlan? plan, string name)
    {
        Assert.True(plan is not null, name);
        var got = Expected(plan!);
        foreach (var key in new[] { "style", "recipe", "blend", "beats" }) Assert.True(JsonNode.DeepEquals(expect[key], got[key]), $"{name}: {key} {got[key]}");
        foreach (var key in new[] { "outStart", "outEnd", "inStart" }) Assert.True(Math.Abs((double)expect[key]! - (double)got[key]!) <= 0.0011, $"{name}: {key} {got[key]}");
        Assert.Equal((double)expect["rate"]!, (double)got["rate"]!, 1e-6);
    }

    [Fact]
    public void AsOnTheIPhone()
    {
        // SONGLESS_WRITE_FIXTURES=<folder>: written again (the cases, and what this planner makes of them).
        if (Environment.GetEnvironmentVariable("SONGLESS_WRITE_FIXTURES") is { Length: > 0 } folder) Write(Path.Combine(folder, "transition-counted.json"));
        var shared = Shared;
        var songs = shared["songs"]!.AsObject().ToDictionary(s => s.Key, s => s.Value!.Deserialize(FlowJsonContext.Default.FlowInfo)!);
        var cases = shared["plan"]!.AsArray();
        Assert.True(cases.Count >= 60);
        var settled = 0;
        foreach (var c in cases)
        {
            var name = (string)c!["name"]!;
            var (a, b, rateA) = (songs[(string)c["a"]!], songs[(string)c["b"]!], (double)c["rateA"]!);
            var taste = c["taste"]?.Deserialize(FlowJsonContext.Default.FlowTaste);
            Same(c["expect"]!, TryPlan(a, b, Choice(c["choice"]), Edges, rateA, taste), name);
            if (c["settled"] is not { } kept) continue;
            // What the iPhone wrote down lies there on every device, whichever beat it goes by.
            settled++;
            foreach (var (songA, songB) in new[] { (a, b), (a.AsBefore, b.AsBefore) }) Same(c["expect"]!, TryPlan(songA, songB, Choice(kept), Edges, rateA, taste), name + ", settled");
        }
        Assert.True(settled >= cases.Count / 2, $"{settled} of {cases.Count}");
    }

    private static void Write(string path)
    {
        BeatGrid tail = Half(Tail, 2, 0.012), intro = Half(Intro, 1, -0.02);
        var songs = new Dictionary<string, FlowInfo>
        {
            ["A"] = A(Tail), ["A, half"] = A(tail, Tail), ["A, half, bar 3"] = A(tail with { BarPhase = 3 }, Tail), ["A, not again yet"] = A(Tail, analyzer: null),
            ["B"] = B(Intro), ["B, half"] = B(intro, Intro), ["B, half, bar 2"] = B(intro with { BarPhase = 2 }, Intro), ["B, not again yet"] = B(Intro, analyzer: null),
            ["B, slow"] = B(Half(Slow, 1), Slow),
        };
        var taste = new FlowTaste();
        var choices = new List<(string Name, TransitionChoice Choice, FlowTaste? Taste, double RateA)>
        {
            ("blend 32, 64 earlier, 31 in", Moved(-64, 31), null, 1), ("at its own tempo", Moved(-64, 31), null, 1.02), ("auto 16, 32 earlier", Moved(-32, 0, TransitionStyle.Auto, 16), null, 1),
            ("only the next song", Moved(0, 7, beats: 16), null, 1), ("filter 8, 2 later", Moved(2, 0, TransitionStyle.Filter, 8), null, 1), ("cut", Moved(-8, 5, TransitionStyle.Cut), null, 1),
            ("echo", Moved(-4, 3, TransitionStyle.Echo, 8), null, 1), ("fade", Moved(-6, 0, TransitionStyle.Fade, 16), null, 1),
            ("experimental", Moved(-16, 4, TransitionStyle.Auto, 16) with { Version = FlowVersion.Experimental }, taste, 1),
        };
        var plans = new JsonArray();
        foreach (var (a, b) in new[] { ("A", "B, half"), ("A", "B, half, bar 2"), ("A, half", "B"), ("A, half, bar 3", "B"), ("A, half", "B, half"), ("A, half", "B, not again yet"), ("A, not again yet", "B, half"), ("A", "B, slow"), ("A, half", "B, slow") })
            foreach (var (name, choice, with, rateA) in choices)
            {
                if (TryPlan(songs[a], songs[b], choice, Edges, rateA, with) is not { } plan) continue;
                var placed = plan.WithWay(choice with
                {
                    OutAt = TransitionPlaces.Ms(plan.OutStart), InAt = TransitionPlaces.Ms(plan.InStart), Version = choice.Version ?? (plan.Score is null ? FlowVersion.Classic : FlowVersion.Experimental),
                });
                // (Swift: TransitionChoice.withPlaces)
                var settles = placed.Fitted(Edges) is { OutAt: not null, InAt: not null }
                    && TransitionPlaces.KnownAt(songs[a], plan.OutStart, true) is not null && TransitionPlaces.KnownAt(songs[b], plan.InStart, false) is not null
                    && TryPlan(songs[a], songs[b], placed, Edges, rateA, with) is { } there && there.Style == plan.Style && there.Recipe == plan.Recipe && there.Score?.Blend == plan.Score?.Blend
                    && there.Beats == plan.Beats && Math.Abs(there.Rate - plan.Rate) < 1e-6 && Math.Abs(there.Length - plan.Length) < 0.002;
                plans.Add(new JsonObject
                {
                    ["name"] = $"{a} > {b}: {name}", ["a"] = a, ["b"] = b, ["rateA"] = rateA, ["choice"] = Node(choice), ["taste"] = with is null ? null : JsonSerializer.SerializeToNode(with, FlowJsonContext.Default.FlowTaste),
                    ["expect"] = Expected(plan), ["settled"] = settles ? Node(placed) : null,
                });
            }
        File.WriteAllText(path, new JsonObject
        {
            ["about"] = "Transitions moved by beats on songs whose beat is found elsewhere now than when they were made (introBefore, tailBefore; a song is 179.07 s long and said to be 180): where they play, and what the iPhone writes down for them. Written by windows/tests CountedTransitionTests (SONGLESS_WRITE_FIXTURES=<folder>).",
            ["songs"] = new JsonObject(songs.Select(s => KeyValuePair.Create(s.Key, JsonSerializer.SerializeToNode(s.Value, FlowJsonContext.Default.FlowInfo)))), ["plan"] = plans,
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
    }
}
