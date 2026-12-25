using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>What the transition editor does to a choice (<see cref="TransitionEdits"/>), without a window: a chosen place
/// stays where it is whatever comes next, and so does the way the songs go together.</summary>
public class TransitionEditsTests
{
    private static BeatGrid Song(double bpm, double first, int beats) => TransitionPlacesTests.Song(bpm, first, (beats, 0.3, 0.25, 0.1));

    private static readonly FlowInfo A = new() { Intro = Song(120, 0.1, 88), Tail = Song(120, 120.1, 118), Length = 180 };
    private static readonly FlowInfo B = new() { Intro = Song(122, 0.2, 90), Tail = Song(122, 140.2, 118), Lead = 0.1, Length = 200 };
    private static readonly FlowEdges Edges = new(0, 180, 0, 200, false);

    /// <summary>As the editor plans: with the beat around the places.</summary>
    private static FlowPlan Plan(TransitionChoice choice, IReadOnlyList<SungLine>? sung = null)
    {
        var held = choice.Fitted(Edges);
        var a = A with { Sung = sung, Place = held.OutAt is null ? null : Song(120, 60.1, 119) };
        var b = B with { Place = held.InAt is null ? null : Song(122, 45.15, 121) };
        return FlowTempo.Plan(a, b, Edges.EndA, held, true, null, 1, 1, null, choice.Version == FlowVersion.Experimental ? new FlowTaste() : null, null, Edges)!;
    }

    public static TheoryData<FlowVersion> Versions => new() { FlowVersion.Classic, FlowVersion.Experimental };

    private static TransitionChoice Placed(FlowVersion version, int outAt = 75600, int inAt = 60000)
    {
        var choice = new TransitionChoice { Version = version };
        choice = choice.Placed(Plan(choice), Edges, version, leaving: true, outAt, sure: true);
        return choice.Placed(Plan(choice), Edges, version, leaving: false, inAt, sure: true);
    }

    [Theory, MemberData(nameof(Versions))]
    public void MovingOneSongLeavesTheOtherAndTheWay(FlowVersion version)
    {
        var before = new TransitionChoice { Version = version };
        var shown = Plan(before);
        Assert.NotEqual(TransitionStyle.Cut, shown.Style);
        var moved = before.Placed(shown, Edges, version, leaving: true, 75600, sure: true);
        Assert.Equal((75600, TransitionPlaces.Ms(shown.InStart)), (moved.OutAt, moved.InAt));
        // What was shown is written where it was left to Flow, so the next step can't turn it into something else.
        Assert.Equal((shown.Beats, shown.Recipe, shown.Score?.Blend), (moved.Beats, moved.Recipe, moved.Blend));
        var next = moved.Placed(Plan(moved), Edges, version, leaving: false, 60010, sure: true);
        Assert.Equal((75600, 60010), (next.OutAt, next.InAt));
        Assert.Equal((moved.Beats, moved.Recipe, moved.Blend, version), (next.Beats, next.Recipe, next.Blend, next.Version));
        Assert.Equal((75.6, 60.01), (Plan(next).OutStart, Plan(next).InStart));
        // While a beat is still being measured the plan says nothing of the way.
        var unsure = before.Placed(shown, Edges, version, leaving: true, 75600, sure: false);
        Assert.Equal((true, (FlowRecipe?)null, (FlowBlend?)null), (unsure.IsAutomaticLength, unsure.Recipe, unsure.Blend));
    }

    [Theory, MemberData(nameof(Versions))]
    public void APlaceStaysThroughEverythingElse(FlowVersion version)
    {
        var choice = Placed(version);
        void Stays(TransitionChoice changed, string what)
        {
            Assert.True((changed.OutAt, changed.InAt, changed.OutShift, changed.InShift) == (75600, 60000, 0, 0), what);
            var plan = Plan(changed);
            Assert.True((plan.OutStart, plan.InStart) == (75.6, 60), what);
        }
        for (var beats = 0; beats <= TransitionChoice.MostBeats; beats++) Stays(choice.Lengthened(Plan(choice), beats), $"{beats} beats");
        if (version == FlowVersion.Classic)
            foreach (var style in TransitionStyles.All)
            {
                Stays(choice.Styled(Plan(choice), style, null), style.RawValue());
                Assert.Null(choice.Styled(Plan(choice), style, null).Recipe);
            }
        else
            foreach (var blend in Enum.GetValues<FlowBlend>()) Stays(choice with { Blend = blend }, blend.RawValue());
        Stays(choice.Styled(Plan(choice), TransitionStyle.Blend, TransitionMix.Of(TransitionStyle.Echo)), "a mix");
        // To the other Flow and back, with an exact length.
        var exact = choice.Lengthened(Plan(choice), 14);
        var other = version == FlowVersion.Classic ? FlowVersion.Experimental : FlowVersion.Classic;
        var turns = new TransitionTurns(choice, version);
        turns.PicksLength(14);
        var there = turns.Turn(exact, Plan(exact), other, new TransitionChoice());
        Stays(there, "the other Flow");
        Assert.Equal((14, other, (FlowRecipe?)null, (FlowBlend?)null), (there.Beats, there.Version, there.Recipe, there.Blend));
        var longer = there.Lengthened(Plan(there), 20);
        // Only looked at: it is what it was, and plays so.
        Assert.Equal(exact, turns.Turn(there, Plan(there), version, new TransitionChoice()));
        Assert.Equal(there, turns.Turn(exact, Plan(exact), other, new TransitionChoice()));
        turns.PicksLength(20);
        var back = turns.Turn(longer, Plan(longer), version, new TransitionChoice());
        Stays(back, "back");
        Assert.Equal(20, back.Beats);
        Assert.Equal((exact.Recipe, exact.Blend), (back.Recipe, back.Blend));
    }

    /// <summary>The shared cases (Fixtures/transition-turns.json), which the iPhone runs too: only looking at the other Flow is never
    /// a change, and a length goes along only once it was picked: one that a move wrote down never replaces a kept one.</summary>
    [Fact]
    public void TurningBetweenTheFlows()
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "transition-turns.json")))!;
        var shown = new FlowPlan(TransitionStyle.Fade, (double)root["outStart"]!, 180, (double)root["inStart"]!, 1, 0.5, (int)root["beats"]!);
        static TransitionChoice Read(JsonNode? json) => json!.Deserialize(FlowJsonContext.Default.TransitionChoice)!;
        var cases = root["cases"]!.AsArray();
        Assert.True(cases.Count >= 35);
        foreach (var c in cases)
        {
            var name = (string)c!["name"]!;
            var version = (string)c["flow"]! == "classic" ? FlowVersion.Classic : FlowVersion.Experimental;
            var now = Read(c["opened"]);
            var turns = new TransitionTurns(now, version);
            var other = Read(c["fresh"]);
            Assert.False(turns.IsEdited(now, version), name);
            foreach (var step in c["steps"]!.AsArray())
            {
                if (step!["turn"] is not null)
                {
                    version = version == FlowVersion.Classic ? FlowVersion.Experimental : FlowVersion.Classic;
                    (now, other) = (turns.Turn(now, shown, version, Read(c["fresh"])), now);
                }
                else if (step["beats"] is { } beats)
                {
                    turns.PicksLength((int)beats);
                    now = now.Lengthened(shown, (int)beats);
                }
                else if (step["style"] is { } style)
                {
                    now = now.Styled(shown, TransitionStyles.All.First(s => s.RawValue() == (string)style!), null);
                    if (now.Style != TransitionStyle.Auto) continue;
                    // (as the apps do it: Flow's length comes with it)
                    turns.PicksLength(TransitionChoice.AutomaticBeats);
                    now = now with { Beats = TransitionChoice.AutomaticBeats };
                }
                else if (step["reset"] is not null) now = now.Unpinned();
                else if (step["tempo"] is { } tempo) now = now.Paced(shown, new TempoPick(false, (double)tempo));
                else now = now.Placed(shown, Edges, version, leaving: true, (int)step["outAt"]!, sure: (bool?)step["sure"] == true);
            }
            Assert.True(now with { Version = null } == Read(c["now"]), $"{name}: {now}");
            Assert.True(other with { Version = null } == Read(c["other"]), $"{name}, the other: {other}");
            Assert.True(turns.IsEdited(now, version) == (bool)c["edited"]!, name);
        }
    }

    [Fact]
    public void OldMovesBecomePlacesWithTheFirstChange()
    {
        var old = new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -8, InShift = 4, Version = FlowVersion.Classic };
        var shown = Plan(old);
        foreach (var changed in new[]
        {
            old.Lengthened(shown, 32), old.Styled(shown, TransitionStyle.Echo, null), new TransitionTurns(old, FlowVersion.Classic).Turn(old, shown, FlowVersion.Experimental, new TransitionChoice()),
        })
        {
            Assert.Equal((TransitionPlaces.Ms(shown.OutStart), TransitionPlaces.Ms(shown.InStart), 0, 0), (changed.OutAt, changed.InAt, changed.OutShift, changed.InShift));
        }
        // Without the change it stays as it was; nothing is pinned for a pair left to Flow.
        Assert.Equal(-8, old.OutShift);
        Assert.False(new TransitionChoice().Lengthened(shown, 14).HasPlace);
    }

    [Fact]
    public void APlaceStopsWhereTheSongsDo()
    {
        var choice = Placed(FlowVersion.Classic);
        Assert.Equal(5000, choice.Placed(Plan(choice), Edges, FlowVersion.Classic, true, -300, true).OutAt);
        Assert.Equal(179000, choice.Placed(Plan(choice), Edges, FlowVersion.Classic, true, 500_000, true).OutAt);
        Assert.Equal(0, choice.Placed(Plan(choice), Edges, FlowVersion.Classic, false, -300, true).InAt);
        Assert.Equal(195000, choice.Placed(Plan(choice), Edges, FlowVersion.Classic, false, 500_000, true).InAt);
        // One that a later trim put out of reach is counted from what is shown now, not from where it was.
        var trimmed = Edges with { EndA = 70 };
        var moved = choice.Placed(new FlowPlan(TransitionStyle.Fade, 62, 70, 60, 1, 0.5, 16), trimmed, FlowVersion.Classic, false, 60010, sure: false);
        Assert.Equal((62000, 60010), (moved.OutAt, moved.InAt));
    }

    [Theory, MemberData(nameof(Versions))]
    public void WhatIsKeptIsCompleteAndComesOutTheSame(FlowVersion version)
    {
        // Automatic picked again at chosen places: Save writes what it came to.
        var choice = Placed(version) with { Recipe = null, Blend = null, Beats = TransitionChoice.AutomaticBeats };
        var shown = Plan(choice, sung: [new(70, 74), new(80, 83)]);
        Assert.NotEqual(TransitionStyle.Cut, shown.Style);
        var kept = choice.Completed(shown);
        Assert.Equal((shown.Beats, shown.Recipe, shown.Score?.Blend), (kept.Beats, kept.Recipe, kept.Blend));
        // Elsewhere, without the lyrics: the same place, way and length.
        var there = Plan(kept);
        Assert.Equal((shown.OutStart, shown.InStart, shown.Beats, shown.Recipe, shown.Score?.Blend), (there.OutStart, there.InStart, there.Beats, there.Recipe, there.Score?.Blend));
        // Kept again it is what it was, and a pair without a place stays as it is.
        Assert.Equal(kept, kept.Completed(Plan(kept)));
        Assert.Equal(new TransitionChoice(), new TransitionChoice().Completed(shown));
        Assert.Equal(choice, choice.Completed(null));
    }

    [Fact]
    public void ResetGivesThePlacesBackToFlow()
    {
        var choice = Placed(FlowVersion.Classic).Unpinned();
        Assert.Equal((false, (FlowRecipe?)null), (choice.HasPlace, choice.Recipe));
        Assert.Equal(Plan(choice).OutStart, Plan(new TransitionChoice { Version = FlowVersion.Classic, Beats = choice.Beats }).OutStart);
    }
}
