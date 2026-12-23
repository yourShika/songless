using OpenMusic.Core;
using Place = OpenMusic.Core.FlowMarkMotion.Place;

namespace OpenMusic.Core.Tests;

public class FlowMarkMotionTests
{
    private static readonly Place There = new(100, 200);

    [Fact]
    public void TheNumbersAreTheSameOnEveryApp()
    {
        // Swift has the same test (FlowMarkMotionTests.swift).
        Assert.Equal((0.60, 0.35, 0.50, 0.50, 0.90), (FlowMarkMotion.ComeSeconds, FlowMarkMotion.ComeWidth, FlowMarkMotion.MoveSeconds, FlowMarkMotion.ColorSeconds, FlowMarkMotion.GlintSeconds));
        Assert.Equal((0.40, 0.15, 0.35, 6, 0.20), (FlowMarkMotion.GoSeconds, FlowMarkMotion.SkipSeconds, FlowMarkMotion.WordsSeconds, FlowMarkMotion.WordsRise, FlowMarkMotion.CalmSeconds));
    }

    [Theory]
    [InlineData(-1, 0, 0, 0)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(0.25, 0.578125, 0.015625, 0.0625)]
    [InlineData(0.5, 0.875, 0.125, 0.5)]
    [InlineData(0.75, 0.984375, 0.421875, 0.9375)]
    [InlineData(1, 1, 1, 1)]
    [InlineData(2, 1, 1, 1)]
    public void Curves(double progress, double comes, double goes, double glides)
    {
        Assert.Equal(comes, FlowMarkMotion.EaseOut(progress), 9);
        Assert.Equal(goes, FlowMarkMotion.EaseIn(progress), 9);
        Assert.Equal(glides, FlowMarkMotion.EaseInOut(progress), 9);
    }

    [Fact]
    public void ItGrowsOutOfTheLineAboutItsMiddle()
    {
        var folded = FlowMarkMotion.Folded(There);
        Same(new Place(132.5, 167.5, 0), folded);
        Assert.Equal(4, folded.Height(4, 8), 9);
        Same(folded, FlowMarkMotion.Come(folded, There, 0));
        Same(There, FlowMarkMotion.Come(folded, There, 1));
        var half = FlowMarkMotion.Come(folded, There, 0.5);
        Assert.Equal(150, (half.Start + half.End) / 2, 9);
        Assert.Equal(7.5, half.Height(4, 8), 9);
    }

    [Fact]
    public void ABegunOneGrowsFromItsLeftEnd()
    {
        var folded = FlowMarkMotion.Folded(There, fromStart: true);
        Same(new Place(100, 135, 0), folded);
        foreach (var progress in new[] { 0, 0.2, 0.7, 1 }) Assert.Equal(100, FlowMarkMotion.Come(folded, There, progress).Start, 9);
    }

    [Fact]
    public void GoingIsComingBackwards()
    {
        var folded = FlowMarkMotion.Folded(There);
        for (var p = 0.0; p <= 1; p += 0.1) Same(FlowMarkMotion.Come(folded, There, 1 - p), FlowMarkMotion.Go(There, folded, p));
    }

    [Fact]
    public void ANewPlaceWhileItMovesGoesOnFromWhereItIs()
    {
        var folded = FlowMarkMotion.Folded(There);
        var cut = FlowMarkMotion.Come(folded, There, 0.3);
        Same(cut, FlowMarkMotion.Move(cut, new Place(300, 360), 0));
        Same(new Place(300, 360), FlowMarkMotion.Move(cut, new Place(300, 360), 1));
        // Called off on the way, too.
        Same(cut, FlowMarkMotion.Go(cut, FlowMarkMotion.Folded(There), 0));
    }

    [Fact]
    public void NeverAStepBetweenTwoFrames()
    {
        // At 60 frames a second the fastest move (it comes) opens it by less than a tenth from one frame to the next.
        var folded = FlowMarkMotion.Folded(There);
        var frame = 1 / (60 * FlowMarkMotion.ComeSeconds);
        for (var p = 0.0; p < 1; p += frame)
        {
            var (now, next) = (FlowMarkMotion.Come(folded, There, p), FlowMarkMotion.Come(folded, There, p + frame));
            Assert.InRange(next.Open - now.Open, 0, 0.1);
            Assert.True(next.Start <= now.Start && next.End >= now.End);
        }
    }

    [Fact]
    public void TheGlintRunsOverAllOfIt()
    {
        Assert.Equal(-0.3, FlowMarkMotion.Glint(0, 0.3), 9);
        Assert.Equal(1.3, FlowMarkMotion.Glint(1, 0.3), 9);
        Assert.True(FlowMarkMotion.Glint(0.4, 0.3) < FlowMarkMotion.Glint(0.5, 0.3));
    }

    private static void Same(Place expected, Place actual)
    {
        Assert.Equal(expected.Start, actual.Start, 9);
        Assert.Equal(expected.End, actual.End, 9);
        Assert.Equal(expected.Open, actual.Open, 9);
    }
}
