namespace OpenMusic.Core.Tests;

/// <summary>The extras' budget (Canvas, beats in lists) and their rest after YouTube's bot check.</summary>
[Collection("YouTubeBotCheck")]
public class YouTubeRequestsTests : IDisposable
{
    private DateTimeOffset _now = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);
    private readonly List<string> _log = [];

    public YouTubeRequestsTests()
    {
        YouTubeBotCheck.Reset();
        YouTubeRequests.Reset();
        YouTubeBotCheck.Now = () => _now;
        YouTubeBotCheck.Log = _log.Add;
    }

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        YouTubeRequests.Reset();
        YouTubeBotCheck.Now = () => DateTimeOffset.UtcNow;
        YouTubeBotCheck.Log = null;
    }

    private static int Take(YouTubeExtra kind, int tries) => Enumerable.Range(0, tries).Count(_ => YouTubeRequests.TryExtra(kind));

    [Fact]
    public void ExtrasHaveABudgetOfTheirOwn()
    {
        Assert.Equal(YouTubeRequests.ExtrasShort, Take(YouTubeExtra.Canvas, 50));
        Assert.Equal(YouTubeRequests.ExtrasShort, Take(YouTubeExtra.ListBeats, 50));
        _now += TimeSpan.FromMinutes(11);
        Assert.Equal(YouTubeRequests.ExtrasShort, Take(YouTubeExtra.Canvas, 50));
        var hour = YouTubeRequests.ExtrasShort * 2;
        for (var i = 0; i < 4; i++)
        {
            _now += TimeSpan.FromMinutes(10);
            hour += Take(YouTubeExtra.Canvas, 50);
        }
        Assert.Equal(YouTubeRequests.ExtrasLong, hour);
    }

    [Fact]
    public void NoExtrasWhileMuchIsAskedAnyway()
    {
        for (var i = 0; i < YouTubeRequests.BusyShort; i++) YouTubeRequests.Note("player");
        Assert.False(YouTubeRequests.TryExtra(YouTubeExtra.Canvas));
        _now += TimeSpan.FromMinutes(10);
        Assert.True(YouTubeRequests.TryExtra(YouTubeExtra.Canvas));
    }

    [Fact]
    public void ExtrasRestLongAfterYouTubeAnswersAgain()
    {
        YouTubeBotCheck.Note("Sign in to confirm you’re not a bot");
        Assert.False(YouTubeRequests.TryExtra(YouTubeExtra.Canvas));
        _now += TimeSpan.FromMinutes(5);
        YouTubeBotCheck.NoteAnswered();
        Assert.False(YouTubeBotCheck.IsPaused);
        Assert.False(YouTubeRequests.TryExtra(YouTubeExtra.Canvas));
        Assert.False(YouTubeRequests.TryExtra(YouTubeExtra.ListBeats));
        _now += YouTubeBotCheck.ExtrasRest;
        Assert.True(YouTubeRequests.TryExtra(YouTubeExtra.Canvas));
    }

    [Fact]
    public void DownloadsTakeTurns()
    {
        Assert.Equal(TimeSpan.Zero, YouTubeRequests.TakeDownloadTurn());
        Assert.Equal(YouTubeRequests.DownloadGap, YouTubeRequests.TakeDownloadTurn());
        _now += TimeSpan.FromMinutes(1);
        Assert.Equal(TimeSpan.Zero, YouTubeRequests.TakeDownloadTurn());
        // The clock set back a day doesn't stop them.
        _now -= TimeSpan.FromDays(1);
        Assert.Equal(TimeSpan.Zero, YouTubeRequests.TakeDownloadTurn());
    }

    [Fact]
    public void TheLogCountsTheRequests()
    {
        YouTubeRequests.Note("player");
        YouTubeRequests.Note("player");
        YouTubeRequests.Note("search");
        Assert.Equal("3 requests in 10 min (player 2, search 1), 3 in an hour", YouTubeRequests.Summary());
        Assert.Empty(_log);
        _now += TimeSpan.FromMinutes(10);
        YouTubeRequests.Note("browse");
        Assert.Equal("youtube: 0 requests in 10 min, 3 in an hour", Assert.Single(_log));
    }
}
