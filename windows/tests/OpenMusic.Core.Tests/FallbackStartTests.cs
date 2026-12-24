using OpenMusic.Core;

namespace OpenMusic.Core.Tests;

/// <summary>The short fade that is left after a missed transition comes: its start doesn't run ahead of the song.</summary>
public class FallbackStartTests
{
    private const double End = 200;

    private static FlowPlan? At(FallbackStart fallback, double now, bool isOpen, double end = End, double rate = 1) => fallback.Plan(end, now, 0, rate, 1, isOpen);

    [Fact]
    public void TheSongReachesIt()
    {
        var fallback = new FallbackStart();
        var start = At(fallback, 197, isOpen: true)!.OutStart;
        for (var now = 197.05; now < start; now += 0.05) Assert.Equal(start, At(fallback, now, isOpen: true)!.OutStart, 9);
        // Late by a tick it still begins; a while later there is none.
        Assert.NotNull(At(fallback, start + 0.2, isOpen: true));
        Assert.Null(At(fallback, start + FallbackStart.Late + 0.05, isOpen: true));
    }

    [Fact]
    public void ASongThatIsntOpenHasNoneInTheLastSeconds()
    {
        var fallback = new FallbackStart();
        var usual = At(fallback, 100, isOpen: false)!.OutStart;
        Assert.Equal(usual, At(fallback, 150, isOpen: false)!.OutStart, 9);
        Assert.Null(At(fallback, usual + 0.1, isOpen: false));
        // It opens: from there on it has its start.
        var start = At(fallback, usual + 0.2, isOpen: true)!.OutStart;
        Assert.Equal(usual + 0.2 + FallbackStart.Notice, start, 6);
        Assert.Equal(start, At(fallback, usual + 0.5, isOpen: true)!.OutStart, 9);
    }

    [Fact]
    public void AnotherEndTempoOrPairSetsItAnew()
    {
        var fallback = new FallbackStart();
        var start = At(fallback, 197, isOpen: true)!.OutStart;
        Assert.NotEqual(start, At(fallback, 192, isOpen: true, end: 195)!.OutStart);
        Assert.NotEqual(start, At(fallback, 192, isOpen: true, end: 195, rate: 1.1)!.OutStart);
        At(fallback, 197, isOpen: true);
        fallback.Clear();
        Assert.Equal(198.5, At(fallback, 198, isOpen: true)!.OutStart, 6);
    }

    [Fact]
    public void NoTimeLeftNoFade() => Assert.Null(At(new FallbackStart(), 199.9, isOpen: true));
}
