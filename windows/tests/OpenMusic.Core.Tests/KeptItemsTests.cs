using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

public class KeptItemsTests
{
    private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public void AnAnswerIsStaleAfterTwentyMinutes()
    {
        var kept = new KeptItems(() => _now);
        kept.Set("home", "shelves");
        _now += KeptItems.MaxAge;
        Assert.False(kept.IsStale("home"));
        _now += TimeSpan.FromSeconds(1);
        Assert.True(kept.IsStale("home"));
        Assert.True(kept.TryGet<string>("home", out var old)); // still shown
        Assert.Equal("shelves", old);
        kept.Touch("home");
        Assert.False(kept.IsStale("home"));
        Assert.False(kept.IsStale("new"));
    }

    /// <summary>A song was liked, so the list was forgotten while its page is still open behind: going back asks again.</summary>
    [Fact]
    public void AForgottenAnswerIsMissing()
    {
        var kept = new KeptItems(() => _now);
        kept.Set("library:liked", "70 songs");
        Assert.False(kept.IsMissing("library:liked"));
        kept.RemoveWhere(k => k.StartsWith("library:", StringComparison.Ordinal));
        Assert.False(kept.IsStale("library:liked"));
        Assert.True(kept.IsMissing("library:liked"));
        kept.Touch("library:liked"); // nothing there to be current
        Assert.True(kept.IsMissing("library:liked"));
        kept.Set("library:liked", "71 songs");
        Assert.False(kept.IsMissing("library:liked"));
    }

    [Fact]
    public void AServiceThatJustFailedRestsAMoment()
    {
        var kept = new KeptItems(() => _now);
        kept.NoteMissed("home");
        Assert.False(kept.IsMissing("home"));
        _now += KeptItems.MissRest;
        Assert.True(kept.IsMissing("home"));
        // Changed since: at once.
        kept.NoteMissed("home");
        kept.Remove("home");
        Assert.True(kept.IsMissing("home"));
    }
}
