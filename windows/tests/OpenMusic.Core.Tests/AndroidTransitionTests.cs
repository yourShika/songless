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

    [Fact]
    public void MovingOneSongLeavesTheOtherWhereItWasPut()
    {
        var moved = 0;
        foreach (var (rateA, rateB) in new[] { (1.0, 1.0), (1.1, 0.95) })
            foreach (var (a, b) in Unsure(20).Concat(FlowChooserTests.Pairs(10)))
            {
                var pair = new TransitionPair(a, b, End, rateA, rateB, repeats: false);
                var shown = pair.Plan(Automatic, Taste)!;
                var choice = pair.Moved(Automatic, shown, Taste, first: true, -8)!;
                var put = pair.Plan(choice, Taste)!;
                Assert.Equal(-8, choice.OutShift);
                Assert.Equal(shown.OutStart - 8 * pair.OutUnit(shown, true), put.OutStart, 1e-6);
                for (var i = 1; i <= 5; i++)
                {
                    var next = pair.Moved(choice, pair.Plan(choice, Taste), Taste, first: false, 1)!;
                    Assert.Equal(-8, next.OutShift);
                    Assert.Equal(i, next.InShift);
                    // By the step it slides under the finger.
                    var plan = pair.Plan(next, Taste)!;
                    Assert.Equal(put.OutStart, plan.OutStart, 1e-6);
                    Assert.Equal(pair.Plan(choice, Taste)!.InStart + pair.InUnit(plan, true), plan.InStart, 1e-6);
                    Assert.Equal(shown.Score, plan.Score);
                    choice = next;
                    moved++;
                }
            }
        Assert.True(moved > 200, $"{moved}");
    }

    [Fact]
    public void AMovePastTheEndStopsThereAndClassicCountsAsEver()
    {
        foreach (var (a, b) in FlowChooserTests.Pairs(15).Concat(Unsure(15)))
        {
            var pair = new TransitionPair(a, b, End, 1.1, 1, repeats: false);
            foreach (var taste in new[] { Taste, null })
            {
                var shown = pair.Plan(Automatic, taste)!;
                var far = pair.Moved(Automatic, shown, taste, first: true, 500)!;
                Assert.InRange(far.OutShift, 0, 100);
                Assert.Same(far, pair.Moved(far, pair.Plan(far, taste), taste, first: true, 3));
                Assert.Null(pair.Moved(Automatic, shown, null, first: false, 4)!.Blend);
                Assert.Equal(4, pair.Moved(Automatic, shown, taste, first: false, 4)!.InShift);
            }
        }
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

    [Fact]
    public void TheLinesShowWhatIsHeard()
    {
        foreach (var level in new Func<FlowFX, double>[] { FlowHeard.Bass, FlowHeard.Middle, FlowHeard.Highs })
        {
            Assert.Equal(1, level(FlowFX.Neutral), 1e-6);
            Assert.Equal(0.5, level(new FlowFX { Gain = 0.5f }), 1e-6);
            Assert.Equal(0, level(new FlowFX { Gain = 0 }));
        }
        // Flow Classic's filters: a high-pass for the bass leaves nearly all of the middle, a closing low-pass takes it.
        Assert.InRange(FlowHeard.Middle(new FlowFX { HighPass = 220 }), 0.8, 0.9);
        Assert.InRange(FlowHeard.Middle(new FlowFX { LowPass = 550 }), 0.45, 0.55);
        Assert.Equal(1, FlowHeard.Middle(new FlowFX { LowPass = 5000 }), 1e-6);
        Assert.Equal(0, FlowHeard.Middle(new FlowFX { LowPass = 60 }));
        // Layered: the top goes first, then the middle, the bass last.
        var layered = FlowComposer.Make(FlowBlend.Layered, 16, 8, 0.5, 0, Taste with { Intensity = 100 }, true);
        var a = layered.Fx(0.5).A;
        Assert.True(FlowHeard.Highs(a) < FlowHeard.Middle(a) && FlowHeard.Middle(a) < FlowHeard.Bass(a));
    }

    [Fact]
    public void WidthAndRoomAreSaidOnlyWhereTheyAreUsed()
    {
        int none = 0, both = 0;
        foreach (var (a, b) in FlowChooserTests.Pairs(40))
        {
            var pair = new TransitionPair(a, b, End, 1, 1, repeats: false);
            Assert.Empty(FlowHeard.Extras(pair.Plan(Automatic, null)!));
            Assert.All(pair.Variants(Automatic, Taste with { Intensity = 0 }), p => Assert.Empty(FlowHeard.Extras(p)));
            foreach (var plan in pair.Variants(Automatic, Taste))
            {
                var fx = Enumerable.Range(0, 200).Select(i => plan.Fx(plan.Length * i / 200).A).ToList();
                var said = FlowHeard.Extras(plan).ToList();
                Assert.Equal(fx.Any(f => f.Width < 1), said.Contains("This song gets narrower as it leaves."));
                Assert.Equal(fx.Any(f => f.Room > 0), said.Contains("This song leaves into a short room."));
                if (said.Count == 0) none++;
                if (said.Count == 2) both++;
            }
        }
        Assert.True(none > 20 && both > 20, $"{none}, {both}");
    }
}
