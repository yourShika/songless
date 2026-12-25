using System.Text.Json;
using Songless.Mobile.PlayerViews;

namespace OpenMusic.Core.Tests;

/// <summary>The Android app's transition editor without its looks: it shows, moves and keeps what the engine plays. By itself:
/// the planner keeps its last answers for whoever asks, and so many questions would push other tests' out.</summary>
[CollectionDefinition("AndroidTransition", DisableParallelization = true)]
[Collection("AndroidTransition")]
public class AndroidTransitionTests
{
    private const double End = 180;
    private static readonly FlowTaste Taste = new();
    private static readonly TransitionChoice Automatic = new();

    /// <summary>Pairs whose first song was measured, but whose beat isn't sure enough to be trusted.</summary>
    private static IEnumerable<(FlowInfo A, FlowInfo B)> Unsure(int count) =>
        FlowChooserTests.Pairs(count).Where(p => p.A.Tail is not null).Select(p => (p.A with { Tail = p.A.Tail! with { Confidence = 0.1 } }, p.B));

    /// <summary>As the editor has it once the beat around every place is measured: here the songs go on as they began.</summary>
    private static TransitionPair Measured(FlowInfo a, FlowInfo b, double rateA = 1, double rateB = 1, bool repeats = false) => new(a, b, End, rateA, rateB, repeats)
    {
        Around = (place, first) => new((first ? a : b) with { Place = place is null ? null : first ? a.Tail : b.Intro }, null, true),
    };

    [Fact]
    public void MovingOneSongLeavesTheOtherWhereItIs()
    {
        var moved = 0;
        foreach (var (rateA, rateB) in new[] { (1.0, 1.0), (1.1, 0.95) })
            foreach (var (a, b) in Unsure(20).Concat(FlowChooserTests.Pairs(10)))
                foreach (var taste in new[] { Taste, null })
                {
                    var pair = Measured(a, b, rateA, rateB);
                    var shown = pair.Plan(Automatic, taste)!;
                    var choice = Automatic;
                    foreach (var (first, step, count) in new[] { (true, PlaceStep.Beat, -8), (false, PlaceStep.Beat, 1), (false, PlaceStep.Quarter, 3), (true, PlaceStep.Fine, 2), (false, PlaceStep.Bar, 6), (true, PlaceStep.Bar, -20) })
                    {
                        var before = pair.Plan(choice, taste)!;
                        var next = pair.Moved(choice, before, true, first, step, count)!;
                        var plan = pair.Plan(next, taste)!;
                        Assert.Equal(next.OutAt!.Value / 1000.0, plan.OutStart, 1e-6);
                        Assert.Equal(next.InAt!.Value / 1000.0, plan.InStart, 1e-6);
                        Assert.Equal(first ? TransitionPlaces.Ms(before.InStart) : TransitionPlaces.Ms(before.OutStart), first ? next.InAt : next.OutAt);
                        // Still the same transition, for as long.
                        Assert.Equal((shown.Style, shown.Beats, shown.Recipe, shown.Score?.Blend), (plan.Style, plan.Beats, plan.Recipe, plan.Score?.Blend));
                        // By the step it slid under the finger.
                        if (step == PlaceStep.Beat && first) Assert.Equal(before.OutStart + count * pair.Step(next, plan, true), plan.OutStart, 0.002);
                        // Back by as much, it is where it was.
                        var back = pair.Moved(next, plan, true, first, step, -count)!;
                        Assert.Equal(first ? TransitionPlaces.Ms(before.OutStart) : TransitionPlaces.Ms(before.InStart), first ? back.OutAt : back.InAt);
                        choice = next;
                        moved++;
                    }
                }
        Assert.True(moved > 400, $"{moved}");
    }

    [Fact]
    public void ThePlacesStayWhateverElseIsPicked()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(25))
        {
            var pair = Measured(a, b);
            var shown = pair.Plan(Automatic, Taste)!;
            var chosen = pair.Placed(pair.Placed(Automatic, shown, true, true, _ => 71_234)!, shown, true, false, _ => 33_321)!;
            Assert.Equal((71_234, 33_321), (chosen.OutAt, chosen.InAt));
            var others = Enumerable.Range(1, TransitionChoice.MostBeats).Append(TransitionChoice.AutomaticBeats).Select(beats => (chosen with { Beats = beats }, (FlowTaste?)Taste))
                .Concat(pair.Variants(chosen, Taste).Select(v => (chosen with { Blend = v.Score!.Blend }, (FlowTaste?)Taste)))
                .Concat(TransitionStyles.All.Select(style => (chosen with { Style = style, Version = FlowVersion.Classic, Blend = null, Recipe = null }, (FlowTaste?)null)))
                .Append((TransitionPair.Across(Automatic with { Version = FlowVersion.Classic }, chosen), null));
            foreach (var (choice, taste) in others)
            {
                var plan = pair.Plan(choice, taste)!;
                Assert.Equal((71.234, 33.321), (Math.Round(plan.OutStart, 6), Math.Round(plan.InStart, 6)));
                if (choice.Beats > 0 && plan.Style != TransitionStyle.Cut) Assert.Equal(choice.Beats, plan.Beats);
            }
            Assert.Equal(TransitionChoice.MostBeats, pair.Longest(chosen, Taste));
        }
    }

    /// <summary>What the Tempo row shows is what plays, at the ends of the songs and at places in them, and the other Flow has it
    /// too. Also where it can only be a plain fade: an echo without a beat to time it by.</summary>
    [Fact]
    public void ThePickedTempoIsTheOneThatPlays()
    {
        int matched = 0, free = 0, plain = 0;
        foreach (var (rateA, rateB) in new[] { (1.0, 1.0), (1.1, 0.95) })
            foreach (var (a, b) in FlowChooserTests.Pairs(25).Concat(Unsure(10)))
                foreach (var places in new[] { false, true })
                {
                    var pair = Measured(a, b, rateA, rateB);
                    var start = places ? Automatic with { OutAt = 71_234, InAt = 33_321 } : Automatic;
                    var shown = pair.Plan(start, Taste)!;
                    var row = pair.Tempo(start, shown);
                    Assert.Equal(TempoMode.Automatic, row.Mode);
                    foreach (var pick in new[] { TempoPick.OnBeat, TempoPick.Own, new TempoPick(false, 0.8), new TempoPick(false, 1.31) })
                        foreach (var (taste, style) in new[] { (Taste, TransitionStyle.Auto), (null, TransitionStyle.Auto), ((FlowTaste?)null, TransitionStyle.Echo) })
                        {
                            var choice = start.Paced(shown, pick);
                            if (taste is null) choice = TransitionPair.Across(Automatic with { Version = FlowVersion.Classic, Style = style }, choice);
                            Assert.Equal((pick.Match, pick.Rate), (choice.TempoMatch, choice.TempoRate));
                            var plan = pair.Plan(choice, taste)!;
                            if (plan.Style == TransitionStyle.Cut) continue;
                            if (style == TransitionStyle.Echo && plan.Style == TransitionStyle.Fade) plain++;
                            var now = pair.Tempo(choice, plan);
                            Assert.Equal(plan.Rate / rateB, now.Rate, 1e-6);
                            if (pick.Match && row.Match is null) Assert.Equal(TempoMode.Automatic, now.Mode);
                            else if (pick.Match) { Assert.Equal(row.Match!.Value, now.Rate, 1e-6); matched++; }
                            else { Assert.True(plan.RunsFree || now.Mode == TempoMode.Match, $"{pick}"); free++; }
                        }
                }
        Assert.True(matched > 40 && free > 100 && plain > 20, $"{matched}, {free}, {plain}");
    }

    /// <summary>The ending song has no trusted beat at its end (a fade-out): what the editor plans for an echo or a cut, a plain fade,
    /// has the picked tempo as playback does, and the row says the same.</summary>
    [Theory]
    [InlineData(TransitionStyle.Echo)]
    [InlineData(TransitionStyle.Cut)]
    [InlineData(TransitionStyle.Fade)]
    public void WithoutABeatToTimeItByThePickedTempoCountsToo(TransitionStyle style)
    {
        foreach (var rateB in new[] { 1.0, 0.95 })
            foreach (var (a, b) in FlowChooserTests.Pairs(5))
            {
                var pair = new TransitionPair(a with { Tail = null }, b, End, 1, rateB, repeats: false);
                var choice = Automatic with { Version = FlowVersion.Classic, Style = style, TempoRate = 1.2 };
                var plan = pair.Plan(choice, null)!;
                Assert.Equal(TransitionStyle.Fade, plan.Style);
                Assert.Equal(1.2 * rateB, plan.Rate, 1e-6);
                Assert.Equal(1.2, pair.Tempo(choice, plan).Rate, 1e-6);
                Assert.Equal(rateB, pair.Plan(choice with { TempoRate = null }, null)!.Rate, 1e-6);
            }
    }

    [Fact]
    public void AMovePastTheEndStopsThere()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(15).Concat(Unsure(15)))
        {
            var pair = Measured(a, b, 1.1);
            var shown = pair.Plan(Automatic, Taste)!;
            var far = pair.Moved(Automatic, shown, true, first: true, PlaceStep.Bar, 500)!;
            Assert.Equal((int)((End - TransitionPlaces.BeforeEnd) * 1000), far.OutAt);
            Assert.Same(far, pair.Moved(far, pair.Plan(far, Taste)!, true, first: true, PlaceStep.Beat, 3));
            var early = pair.Moved(Automatic, shown, true, first: true, PlaceStep.Bar, -500)!;
            Assert.Equal((int)(TransitionPlaces.AfterStart * 1000), early.OutAt);
            Assert.Equal(0, pair.Moved(Automatic, shown, true, first: false, PlaceStep.Bar, -500)?.InAt ?? 0);
            // Let go beside a bar: on it, and never out of what is allowed.
            Assert.InRange(pair.AtBar(far, far.OutAt!.Value, true), 0, far.OutAt!.Value);
            Assert.InRange(pair.AtBar(early, early.OutAt!.Value, true), early.OutAt!.Value, 180_000);
        }
    }

    [Fact]
    public void WhatIsSavedAtAPlacePlaysTheSameWithoutTheLyrics()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(40))
            foreach (var (taste, version) in new[] { (Taste, FlowVersion.Experimental), (null, FlowVersion.Classic) })
            {
                IReadOnlyList<SungLine> sung = [new(70, 78), new(80, 95)];
                var pair = Measured(a with { Sung = sung }, b with { Sung = [new(20, 31)] });
                var choice = Automatic with { Version = version, OutAt = 72_000, InAt = 30_000 };
                var plan = pair.Plan(choice, taste)!;
                var again = Measured(a, b).Plan(TransitionPair.Kept(choice, plan, version), taste)!;
                Assert.Equal((plan.OutStart, plan.InStart, plan.Beats, plan.Style, plan.Recipe, plan.Score?.Blend), (again.OutStart, again.InStart, again.Beats, again.Style, again.Recipe, again.Score?.Blend));
                // Not from a plan that was only a stand-in.
                Assert.Equal(choice, TransitionPair.Kept(choice, plan, version, isKnown: false));
            }
    }

    [Fact]
    public void TheTwoFlowsShareThePlacesAndAPickedLength()
    {
        var experimental = new TransitionChoice { Version = FlowVersion.Experimental, Blend = FlowBlend.Silk };
        var classic = new TransitionChoice { Version = FlowVersion.Classic, Style = TransitionStyle.Echo, Beats = 8, OutShift = 2 };
        var moved = experimental with { OutAt = 90_000, InAt = 12_000, Beats = 14 };
        Assert.Equal(classic with { OutAt = 90_000, InAt = 12_000, Beats = 14, OutShift = 0 }, TransitionPair.Across(classic, moved));
        // An automatic length is each one's own; a cut has none; there and back changes nothing.
        Assert.Equal(8, TransitionPair.Across(classic, moved with { Beats = 0 }).Beats);
        Assert.Equal(0, TransitionPair.Across(new TransitionChoice { Style = TransitionStyle.Cut }, moved).Beats);
        Assert.Equal(moved, TransitionPair.Across(moved, TransitionPair.Across(classic, moved)));
    }

    [Fact]
    public void WhileAPlaceIsMeasuredTheSongsGoOnAsTheyWere()
    {
        var (a, b) = FlowChooserTests.Pairs(1).First();
        var pair = new TransitionPair(a, b, End, 1, 1, repeats: false) { Around = (place, first) => new(first ? a : b, place is null ? null : 60, place is null) };
        var shown = pair.Plan(Automatic, Taste)!;
        var choice = pair.Placed(Automatic, shown, true, true, _ => 60_000)!;
        var slid = pair.Slid(shown, choice);
        Assert.Equal((60, TransitionPlaces.Ms(shown.InStart) / 1000.0, shown.Beats, shown.Score?.Blend), (slid.OutStart, slid.InStart, slid.Beats, slid.Score?.Blend));
        // The way that was seen before goes along, not one weighed without the beat.
        Assert.Equal(shown.Beats, choice.Beats);
        var next = pair.Placed(choice with { Beats = 0 }, slid, false, true, _ => 70_000)!;
        Assert.Equal((70_000, 0), (next.OutAt, next.Beats));
    }

    [Fact]
    public void ItShowsTheWayThatWasAnnounced()
    {
        var others = 0;
        foreach (var (a, b) in FlowChooserTests.Pairs(60))
            foreach (var taste in new[] { Taste, null })
            {
                // As the engine plans it: the best way is the one that played last.
                var best = FlowTempo.Plan(a, b, End, Automatic, true, null, 1, 1, taste: taste)!;
                IReadOnlyList<FlowRecipe> ways = best.Recipe is { } recipe ? [recipe, recipe] : [];
                IReadOnlyList<FlowBlend> blends = best.Score is { } score ? [score.Blend] : [];
                var announced = FlowTempo.Plan(a, b, End, Automatic, true, null, 1, 1, ways, taste, blends)!;
                if ((announced.Recipe, announced.Score?.Blend) != (best.Recipe, best.Score?.Blend)) others++;
                Assert.Equal(announced, new TransitionPair(a, b, End, 1, 1, repeats: false) { Recent = ways, RecentBlends = blends }.Plan(Automatic, taste));
                // A song into itself, and one that was kept, don't vary.
                Assert.Equal(best, new TransitionPair(a, b, End, 1, 1, repeats: true) { Recent = ways, RecentBlends = blends }.Plan(Automatic, taste));
                var kept = best.Kept(Automatic);
                Assert.Equal(best.OutStart, new TransitionPair(a, b, End, 1, 1, repeats: false) { Recent = ways, RecentBlends = blends }.Plan(kept, taste)!.OutStart);
            }
        Assert.True(others > 30, $"{others}");
    }

    [Fact]
    public void APlaceThatDoesntHoldNowIsMovedFromWhereTheSongIsSeen()
    {
        var (a, b) = FlowChooserTests.Pairs(1).First();
        // Chosen at 100 s, and then the listener set the song to end at 60 s, the next one to start at 30 s.
        var chosen = Automatic with { OutAt = 100_000, InAt = 10_000 };
        var pair = new TransitionPair(a.EndingAt(60), b.StartingAt(30), 60, 1, 1, false) { Edges = new FlowEdges(0, 60, 30, b.Length, false) };
        var shown = pair.Plan(chosen, Taste)!;
        foreach (var first in new[] { true, false })
        {
            var moved = pair.Moved(chosen, shown, true, first, PlaceStep.Fine, first ? -1 : 1)!;
            Assert.Equal(TransitionPlaces.Ms(shown.OutStart) - (first ? 10 : 0), moved.OutAt);
            Assert.Equal(TransitionPlaces.Ms(shown.InStart) + (first ? 0 : 10), moved.InAt);
        }
    }

    /// <summary>Moved by beats before places were kept, on a phone that shares (<see cref="FlowEdges.MovedFrom"/>): the editor
    /// shows the pair where the iPhone played it, and a step moves it from there. The shared cases of
    /// <see cref="MovedTransitionTests"/>, as they were saved and as the iPhone wrote their places down.</summary>
    [Fact]
    public void TransitionsMovedBeforePlacesWereKeptAreMovedFromWhereTheyPlay()
    {
        var shared = MovedTransitionTests.Shared;
        var (moved, written) = (0, 0);
        foreach (var c in shared["plan"]!.AsArray())
        {
            var name = (string)c!["name"]!;
            var (tail, intro) = (MovedTransitionTests.Grid(shared["grids"]![(string)c["tail"]!]), MovedTransitionTests.Grid(shared["grids"]![(string)c["intro"]!]));
            var (real, stated, rateA) = ((double)c["real"]!, (double)c["stated"]!, (double)c["rateA"]!);
            var taste = c["taste"]?.Deserialize(FlowJsonContext.Default.FlowTaste);
            FlowInfo a = new() { Tail = tail, Lead = 0.1, Length = real }, b = new() { Intro = intro, Lead = 0.2, Length = 200 };
            var pair = new TransitionPair(a, b, real, rateA, 1, repeats: false)
            {
                Edges = new FlowEdges(0, real, 0, 200, false, TransitionPlaces.MovedLength(stated, real)),
                Around = (place, first) => new((first ? a : b) with { Place = place is null ? null : first ? tail : intro }, null, true),
            };
            foreach (var choice in new[] { MovedTransitionTests.Choice(c["choice"]), c["settled"] is { } kept ? MovedTransitionTests.Choice(kept) : null })
            {
                if (choice is null) continue;
                var shown = pair.Plan(choice, taste)!;
                MovedTransitionTests.Same(c["expect"]!, shown, name);
                if (choice.HasPlace) written++;
                foreach (var first in new[] { true, false })
                {
                    var step = first ? -1 : 1;
                    var next = pair.Moved(choice, shown, true, first, PlaceStep.Beat, step)!;
                    Assert.Equal((0, 0), (next.OutShift, next.InShift));
                    var plan = pair.Plan(next, taste)!;
                    var (left, entered) = (plan.OutStart - shown.OutStart, plan.InStart - shown.InStart);
                    Assert.True(Math.Abs(left - (first ? step * tail.Period : 0)) < 0.0015 && Math.Abs(entered - (first ? 0 : step * intro.Period)) < 0.0015, $"{name}: {left} and {entered}");
                    // (moved so late that the song ends first: at a place, as many beats as there are left)
                    var beats = !first && shown.OutEnd == real ? shown.Beats - 1 : shown.Beats;
                    Assert.Equal((beats, shown.Style, shown.Recipe, shown.Score?.Blend), (plan.Beats, plan.Style, plan.Recipe, plan.Score?.Blend));
                    moved++;
                }
            }
        }
        Assert.True(moved > 200 && written >= 100, $"{moved}, {written}");
    }

    [Fact]
    public void ASongsOwnTempoIsNoBend()
    {
        // 120 and 132: apart as measured, one tempo as they are played, and the other way round.
        Assert.True(TransitionPair.TemposTooFar(120, 132, 1, 1));
        Assert.False(TransitionPair.TemposTooFar(120, 132, 1.1, 1));
        Assert.False(TransitionPair.TemposTooFar(120, 120, 1, 1));
        Assert.True(TransitionPair.TemposTooFar(120, 120, 1, 1.15));
        Assert.False(TransitionPair.TemposTooFar(null, 120, 1, 1));
        var unmatched = 0;
        foreach (var (a, b) in FlowChooserTests.Pairs(60))
        {
            var pair = new TransitionPair(a, b, End, 1, 1.1, repeats: false);
            var plan = pair.Plan(Automatic, Taste)!;
            if (plan.Style == TransitionStyle.Blend) continue;
            Assert.Equal(1, pair.Bend(plan), 1e-9);
            unmatched++;
        }
        Assert.True(unmatched > 10, $"{unmatched}");
    }

    [Fact]
    public void WhatIsSavedStaysWithItsFlow()
    {
        // Nothing but the plain fade: still Flow Experimental's.
        var fade = FlowTempo.FallbackFade(End, 0.5, 0, 1, 1)!;
        Assert.Equal(new TransitionChoice { Version = FlowVersion.Experimental }, TransitionPair.Kept(Automatic with { Blend = FlowBlend.Silk }, fade, FlowVersion.Experimental));
        // Not measured now: a way kept before stays.
        Assert.Equal(FlowBlend.Silk, TransitionPair.Kept(Automatic with { Blend = FlowBlend.Silk }, null, FlowVersion.Experimental).Blend);
        Assert.Equal(new TransitionChoice { Version = FlowVersion.Classic }, TransitionPair.Kept(Automatic with { Blend = FlowBlend.Silk }, fade, FlowVersion.Classic));
        var (a, b) = FlowChooserTests.Pairs(1).First();
        var plan = new TransitionPair(a, b, End, 1, 1, repeats: false).Plan(Automatic, Taste)!;
        Assert.Equal(new TransitionChoice { Version = FlowVersion.Experimental, Blend = plan.Score!.Blend }, TransitionPair.Kept(Automatic, plan, FlowVersion.Experimental));
    }
}
