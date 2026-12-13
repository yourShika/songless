namespace OpenMusic.Core.Tests;

/// <summary>The bot-check pause: one try per few minutes, quiet failures don't extend it, the first answer ends it.</summary>
[Collection("YouTubeBotCheck")]
public class YouTubeBotCheckTests : IDisposable
{
    private DateTimeOffset _now = new(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);

    public YouTubeBotCheckTests()
    {
        YouTubeBotCheck.Reset();
        YouTubeBotCheck.Now = () => _now;
    }

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        YouTubeBotCheck.Now = () => DateTimeOffset.UtcNow;
    }

    [Fact]
    public void TriesComeFurtherAndFurtherApart()
    {
        Assert.True(YouTubeBotCheck.MayAskPlayer());
        Assert.True(YouTubeBotCheck.Note("ANDROID_VR: Sign in to confirm you’re not a bot"));
        Assert.True(YouTubeBotCheck.IsPaused);
        // The refused request was a try itself.
        Assert.False(YouTubeBotCheck.MayAskPlayer());
        foreach (var wait in new[] { 3, 6, 12, 24, 30, 30 })
        {
            _now += TimeSpan.FromMinutes(wait - 1);
            Assert.False(YouTubeBotCheck.MayAskPlayer());
            _now += TimeSpan.FromMinutes(1);
            Assert.False(YouTubeBotCheck.MayAskPlayer(userInitiated: false));
            Assert.True(YouTubeBotCheck.MayAskPlayer());
            Assert.False(YouTubeBotCheck.MayAskPlayer());
            YouTubeBotCheck.Note("not a bot");
        }
        _now += YouTubeBotCheck.Pause;
        Assert.False(YouTubeBotCheck.IsPaused);
        Assert.True(YouTubeBotCheck.MayAskPlayer());
        Assert.True(YouTubeBotCheck.MayAskPlayer());
    }

    [Fact]
    public void ThePauseOutlivesTheApp()
    {
        YouTubeBotCheck.Note("not a bot");
        var saved = YouTubeBotCheck.State;
        YouTubeBotCheck.Reset();
        _now += TimeSpan.FromMinutes(2);
        YouTubeBotCheck.Restore(saved);
        Assert.True(YouTubeBotCheck.IsPaused);
        Assert.True(YouTubeBotCheck.ExtrasAreResting);
        Assert.False(YouTubeBotCheck.MayAskPlayer());
        _now += TimeSpan.FromMinutes(1);
        Assert.True(YouTubeBotCheck.MayAskPlayer());

        // Over meanwhile, or from a clock that ran ahead: nothing to take up.
        YouTubeBotCheck.Reset();
        _now += TimeSpan.FromHours(3);
        YouTubeBotCheck.Restore(saved);
        Assert.False(YouTubeBotCheck.IsPaused);
        _now -= TimeSpan.FromDays(2);
        YouTubeBotCheck.Restore(saved);
        Assert.False(YouTubeBotCheck.IsPaused);
        Assert.False(YouTubeBotCheck.ExtrasAreResting);
    }

    [Fact]
    public void QuietFailuresDontExtendThePause()
    {
        YouTubeBotCheck.Note("not a bot");
        var until = YouTubeBotCheck.PausedUntil;
        _now += TimeSpan.FromMinutes(10);
        Assert.True(YouTubeBotCheck.Note(YouTubeBotCheck.QuietMessage));
        Assert.Equal(until, YouTubeBotCheck.PausedUntil);
        Assert.False(YouTubeBotCheck.Note("Video unavailable"));
    }

    [Fact]
    public void AnAnswerEndsThePause()
    {
        YouTubeBotCheck.Note("not a bot");
        YouTubeBotCheck.NoteAnswered();
        Assert.False(YouTubeBotCheck.IsPaused);
        Assert.Null(YouTubeBotCheck.PausedUntil);
    }
}
