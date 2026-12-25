using OpenMusic.Core;

namespace OpenMusic.Core.Tests;

public class FlowMarkTests
{
    private static FlowMark Mark(bool begun = false, string next = "b") => new()
    {
        TrackId = "a", NextId = next, Start = 180, End = 190, NextStart = 4, NextEnd = 14, Length = 10, Style = TransitionStyle.Auto, Recipe = FlowRecipe.Blend, Begun = begun,
    };

    [Theory]
    [InlineData("a", 100, FlowMoment.Planned, 80, 0)]
    [InlineData("a", 165, FlowMoment.Soon, 15, 0)]
    [InlineData("a", 164.9, FlowMoment.Planned, 15.1, 0)]
    [InlineData("a", 180.2, FlowMoment.Soon, 0, 0)]
    [InlineData("a", 190, FlowMoment.None, 0, 0)]
    [InlineData("b", 100, FlowMoment.None, 0, 0)]
    [InlineData(null, 100, FlowMoment.None, 0, 0)]
    [InlineData("a", double.NaN, FlowMoment.None, 0, 0)]
    public void BeforeItBegins(string? current, double position, FlowMoment moment, double seconds, double progress) =>
        Same((moment, seconds, progress), Mark().At(current, position));

    [Theory]
    [InlineData("b", 4, FlowMoment.Running, 10, 0)]
    [InlineData("b", 9, FlowMoment.Running, 5, 0.5)]
    [InlineData("b", 3.5, FlowMoment.Running, 10.5, 0)]
    [InlineData("b", 14, FlowMoment.None, 0, 0)]
    [InlineData("b", 0, FlowMoment.None, 0, 0)]
    [InlineData("a", 185, FlowMoment.None, 0, 0)]
    public void WhileBothPlay(string current, double position, FlowMoment moment, double seconds, double progress) =>
        Same((moment, seconds, progress), Mark(begun: true).At(current, position));

    /// <summary>The mark never counts down to a transition that can't come: not after the next song failed, and not in the last
    /// seconds while it isn't open.</summary>
    [Theory]
    [InlineData(false, false, false, 60, true)]
    [InlineData(false, false, false, 2.4, false)]
    [InlineData(false, true, false, 60, false)]
    [InlineData(false, false, true, 60, false)]
    [InlineData(true, false, false, 1, true)]
    [InlineData(true, true, true, 1, true)]
    public void ItStandsOnlyForWhatCanCome(bool isOpen, bool hasFailed, bool isFallback, double seconds, bool stands) =>
        Assert.Equal(stands, FlowMark.Stands(isOpen, hasFailed, isFallback, seconds));

    private static void Same((FlowMoment Moment, double Seconds, double Progress) expected, (FlowMoment Moment, double Seconds, double Progress) actual)
    {
        Assert.Equal(expected.Moment, actual.Moment);
        Assert.Equal(expected.Seconds, actual.Seconds, 6);
        Assert.Equal(expected.Progress, actual.Progress, 6);
    }

    [Fact]
    public void ASongThatRepeatsIsMarkedAtItsEndAndThenAtItsStart()
    {
        Assert.Equal((180, 190), Mark(next: "a").Range("a"));
        Assert.Equal((4, 14), Mark(begun: true, next: "a").Range("a"));
    }

    [Fact]
    public void ATempoCounts()
    {
        // Counted as it is heard: a song at double speed gets there in half the time.
        Assert.Equal(40, Mark().At("a", 100, 2).Seconds, 6);
        var plan = new FlowPlan(TransitionStyle.Blend, 180, 190, 4, 1.05, 0.5, 20);
        var mark = FlowMark.Of(plan, "a", "b", 1.25);
        Assert.Equal(8, mark.Length, 6);
        // The next song is untouched exactly where the plan leaves it.
        Assert.Equal(1, plan.AtB(mark.NextEnd, 1.25).Gain);
        Assert.NotEqual(FlowMoment.None, (mark with { Begun = true }).At("b", mark.NextEnd - 0.05).Moment);
        Assert.Equal(12.4, mark.NextEnd, 6);
    }

    /// <summary>Made for the two songs or taken back, it looks different even where the same is played.</summary>
    [Fact]
    public void ThePairsOwnIsToldApart()
    {
        var plan = new FlowPlan(TransitionStyle.Blend, 180, 190, 4, 1, 0.5, 20);
        var (own, flows) = (FlowMark.Of(plan, "a", "b", isOwn: true), FlowMark.Of(plan, "a", "b"));
        Assert.True(own.IsOwn && !flows.IsOwn && own != flows);
        Assert.True(!own.LooksLike(flows) && !flows.LooksLike(own) && own.LooksLike(own with { Start = 180.004 }));
    }

    [Fact]
    public void TremblingPlacesLookTheSame()
    {
        Assert.True(Mark().LooksLike(Mark() with { Start = 180.004 }));
        Assert.False(Mark().LooksLike(Mark() with { Start = 180.2 }));
        Assert.False(Mark().LooksLike(Mark(begun: true)));
        Assert.False(Mark().LooksLike(Mark() with { Recipe = null, Blend = FlowBlend.Silk }));
        // The same places at another tempo: over sooner.
        Assert.False(Mark().LooksLike(Mark() with { Length = 8 }));
        Assert.False(Mark().LooksLike(Mark() with { NextEnd = 12 }));
        Assert.True(Mark().LooksLike(Mark() with { NextEnd = 14.004, Length = 10.004 }));
        Assert.False(Mark().LooksLike(null));
    }
}
