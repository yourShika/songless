using OpenMusic.Core;

namespace OpenMusic.Core.Tests;

/// <summary>How fast a player really goes (<see cref="PaceMeter"/>): BUG-26, a player told ×1 that kept ×1.004 put the
/// next transition 37 ms off the beat.</summary>
public class PaceMeterTests
{
    /// <summary>Ticks every 0.25 s, a little late now and then, as a UI timer is.</summary>
    private static void Feed(PaceMeter meter, double from, double seconds, double position, double plays, double told, Random? late = null)
    {
        for (var t = 0.0; t <= seconds; t += 0.25)
        {
            var clock = from + t + (late?.NextDouble() ?? 0) * 0.02;
            meter.Add(clock, position + (clock - from) * plays, told);
        }
    }

    [Fact]
    public void ARateKeptFromBeforeIsSeen()
    {
        var meter = new PaceMeter();
        Feed(meter, 100, 4, 50, 1.004, 1, new Random(7));
        Assert.Equal(1.004, meter.Rate!.Value, 4);
        Assert.True(meter.IsOff());
        // At the rate it was told: not off (late ticks and all).
        var right = new PaceMeter();
        Feed(right, 100, 4, 50, 1, 1, new Random(7));
        Assert.Equal(1, right.Rate!.Value, 3);
        Assert.False(right.IsOff());
    }

    [Fact]
    public void NothingUntilItHasPlayedLongEnough()
    {
        var meter = new PaceMeter();
        Feed(meter, 0, 2, 10, 1.004, 1);
        Assert.Null(meter.Rate);
        Assert.False(meter.IsOff());
    }

    [Fact]
    public void ASeekANewRateOrAGapStartOver()
    {
        var meter = new PaceMeter();
        Feed(meter, 0, 4, 10, 1.004, 1);
        Assert.NotNull(meter.Rate);
        // Moved: what was before doesn't count.
        meter.Add(4.25, 60, 1);
        Assert.Null(meter.Rate);
        Feed(meter, 5, 3, 61, 1.004, 1);
        Assert.Equal(1.004, meter.Rate!.Value, 4);
        // Told another rate: measured anew.
        meter.Add(8.25, 64.1, 1.01);
        Assert.Null(meter.Rate);
        Assert.Equal(1.01, meter.Told);
        // Paused for a while (no ticks).
        Feed(meter, 9, 3, 65, 1.01, 1.01);
        meter.Add(15, 68.1, 1.01);
        Assert.Null(meter.Rate);
        meter.Clear();
        Assert.True(double.IsNaN(meter.Told));
    }

    [Fact]
    public void OnlyARateThatStaysOffIsToldAgain()
    {
        // Held up once by 12 ms: off at first, and right again in the seconds after.
        var meter = new PaceMeter();
        Feed(meter, 0, 2.25, 10, 1, 1);
        Feed(meter, 2.5, 1.75, 12.488, 1, 1);
        Assert.True(meter.IsOff());
        Assert.False(meter.StaysOff());
        Assert.Null(meter.Rate);
        Feed(meter, 4.5, 4, 14.488, 1, 1);
        Assert.False(meter.IsOff());
        Assert.False(meter.StaysOff());
        // Really another rate: the second time.
        Feed(meter, 9, 4, 18.988, 1.004, 1);
        Assert.False(meter.StaysOff());
        Feed(meter, 13.25, 4, 23.255, 1.004, 1);
        Assert.True(meter.StaysOff());
        // Another song in between: from the start.
        meter = new PaceMeter();
        Feed(meter, 0, 4, 10, 1.004, 1);
        Assert.False(meter.StaysOff());
        meter.Clear();
        Feed(meter, 5, 4, 30, 1.004, 1);
        Assert.False(meter.StaysOff());
    }

    [Fact]
    public void AStandstillRightAfterASeekIsNoSlowerRate()
    {
        // Seen in the app: moved to 8 s before a transition, the player stood 40 ms and then played at ×1, and was taken for
        // one at ×0.993.
        var meter = new PaceMeter();
        Feed(meter, 0, 4, 10, 1, 1);
        meter.Add(4.25, 60, 1);
        Feed(meter, 4.5, 2.5, 60.21, 1, 1);
        Assert.Equal(1, meter.Rate!.Value, 4);
        Assert.False(meter.IsOff());
        // The same when it starts.
        meter.Clear();
        meter.Add(20, 60, 1);
        Feed(meter, 20.25, 2.5, 60.21, 1, 1);
        Assert.Equal(1, meter.Rate!.Value, 4);
    }

    [Fact]
    public void OnlyTheLastSecondsCount()
    {
        // ×1.004 at first, then the rate it was told: after the window only the right one is left.
        var meter = new PaceMeter();
        var position = 10.0;
        for (var t = 0.0; t <= 20; t += 0.25)
        {
            meter.Add(t, position, 1);
            position += 0.25 * (t < 8 ? 1.004 : 1);
        }
        Assert.Equal(1, meter.Rate!.Value, 4);
    }
}
