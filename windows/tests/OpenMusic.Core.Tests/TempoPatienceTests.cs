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

    /// <summary>A tempo picked for the transition may be far from the song's own: that way back is short, and what Flow bends
    /// unasked goes as it did.</summary>
    [Fact]
    public void FarFromItsOwnTempoItDoesntWait()
    {
        foreach (var bent in new[] { 0.92, 0.97, 1, 1.03, 1.08 })
        {
            Assert.False(TempoPatience.IsFar(bent, 1) || TempoPatience.IsFar(bent * 1.25, 1.25), $"{bent}");
            Assert.Equal(0, TempoPatience.Beside(bent, 1, 0.07));
        }
        foreach (var bent in new[] { 0.7, 0.9, 1.1, 1.43 }) Assert.True(TempoPatience.IsFar(bent, 1) && TempoPatience.IsFar(bent * 1.25, 1.25), $"{bent}");
        Assert.False(TempoPatience.IsFar(1.4, 0));
        Assert.True(TempoPatience.FarLeads.Sum() + TempoPatience.FarOpening <= 7);
    }

    /// <summary>The two players are at one place in the middle of the move, and no more than a few ms apart at its ends.</summary>
    [Theory]
    [InlineData(1.43, 1)]
    [InlineData(0.7, 1)]
    [InlineData(1.2, 1)]
    [InlineData(1.6, 1.25)]
    public void TheyMeetWhileTheSoundMoves(double bent, double own)
    {
        double Apart(double since) => TempoPatience.Beside(bent, own, 0.07) + (own - bent) * since;
        Assert.Equal(0, Apart(0.07), 1e-9);
        foreach (var since in new[] { 0.03, 0.11 }) Assert.True(Math.Abs(Apart(since)) < 0.018, $"{Apart(since)}");
    }
}
