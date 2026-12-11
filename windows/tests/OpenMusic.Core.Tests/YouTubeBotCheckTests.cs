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
    public void OneTryEveryFewMinutesWhilePaused()
    {
        Assert.True(YouTubeBotCheck.MayAskPlayer());
        Assert.True(YouTubeBotCheck.Note("ANDROID_VR: Sign in to confirm you’re not a bot"));
        Assert.True(YouTubeBotCheck.IsPaused);
        Assert.True(YouTubeBotCheck.MayAskPlayer());
        Assert.False(YouTubeBotCheck.MayAskPlayer());
        _now += TimeSpan.FromMinutes(2);
        Assert.False(YouTubeBotCheck.MayAskPlayer());
        _now += TimeSpan.FromMinutes(1.5);
        Assert.True(YouTubeBotCheck.MayAskPlayer());
        _now += YouTubeBotCheck.Pause;
        Assert.False(YouTubeBotCheck.IsPaused);
        Assert.True(YouTubeBotCheck.MayAskPlayer());
        Assert.True(YouTubeBotCheck.MayAskPlayer());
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
