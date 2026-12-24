namespace OpenMusic.Core.Tests;

/// <summary>The way back to a song's own tempo after a transition, when the second player didn't meet it. Port of
/// Tests/SonglessLogicTests/TempoPatienceTests.swift.</summary>
public class TempoPatienceTests
{
    [Fact]
    public void ItIsTriedAgainALittleLaterThenLeft()
    {
        Assert.Equal(5, TempoPatience.Again(1, 200));
        Assert.Equal(15, TempoPatience.Again(2, 200));
        Assert.Null(TempoPatience.Again(3, 200));
        Assert.Null(TempoPatience.Again(0, 200));
        Assert.Equal(5, TempoPatience.Again(1, double.PositiveInfinity));
    }

    /// <summary>The free player is needed for the next song.</summary>
    [Fact]
    public void NotWhenTheNextSongNeedsThePlayer()
    {
        Assert.Equal(5, TempoPatience.Again(1, 65));
        Assert.Null(TempoPatience.Again(1, 64.9));
        Assert.Null(TempoPatience.Again(2, 74.9));
        Assert.Null(TempoPatience.Again(1, -1));
        Assert.Null(TempoPatience.Again(1, double.NaN));
    }

    /// <summary>A song that keeps another transition's tempo goes into the next one on the beat: the planner is given the
    /// tempo it is heard at, not its own.</summary>
    [Theory]
    [InlineData(0.983)]
    [InlineData(1.034)]
    public void TheNextTransitionMeetsTheTempoTheSongKept(double kept)
    {
        var met = 0;
        foreach (var (a, b) in FlowChooserTests.Pairs(40))
        {
            var plan = FlowTempo.Plan(a, b, 180, new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16 }, true, null, kept, 1);
            if (plan is null || plan.Style != TransitionStyle.Blend || a.Tail is not { } tail || b.Intro is not { } intro) continue;
            var ratio = intro.Bpm * plan.Rate / (tail.Bpm * kept);
            Assert.True(new[] { 0.5, 1, 2 }.Any(whole => Math.Abs(ratio / whole - 1) < 0.005), $"{ratio}");
            met++;
        }
        Assert.True(met > 5, $"only {met} pairs blend");
    }
}
