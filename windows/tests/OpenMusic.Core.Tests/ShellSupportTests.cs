using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>What the Windows player's small parts count with: the wheel, the sleep timer's text, the log.</summary>
public class ShellSupportTests
{
    [Fact]
    public void WheelNotchesCountOneStepEach()
    {
        var wheel = new WheelSteps();
        Assert.Equal(1, wheel.Add(120));
        Assert.Equal(-1, wheel.Add(-120));
        Assert.Equal(3, wheel.Add(360));
    }

    [Fact]
    public void TouchpadDeltasAddUpAndTurningAroundStartsOver()
    {
        var wheel = new WheelSteps();
        Assert.Equal(0, wheel.Add(50));
        Assert.Equal(0, wheel.Add(50));
        Assert.Equal(1, wheel.Add(50));
        Assert.Equal(0, wheel.Add(50)); // 80 now
        Assert.Equal(0, wheel.Add(-100));
        Assert.Equal(-1, wheel.Add(-20));
    }

    [Theory]
    [InlineData(1800, 30)]
    [InlineData(1799.5, 30)]
    [InlineData(1740, 29)]
    [InlineData(61, 2)]
    [InlineData(60, null)]
    [InlineData(0.4, null)]
    public void TheSleepTimerShowsWholeMinutes(double left, int? minutes) => Assert.Equal(minutes, SleepCountdown.Minutes(left));

    [Theory]
    [InlineData(1800)]
    [InlineData(1741)]
    [InlineData(100)]
    [InlineData(60.5)]
    public void TheSleepTimerLooksAgainJustWhenItsMinuteChanges(double left)
    {
        var wait = SleepCountdown.UntilChange(left);
        Assert.InRange(wait, 0.001, 60);
        Assert.Equal(SleepCountdown.Minutes(left), SleepCountdown.Minutes(left - wait + 0.01));
        Assert.NotEqual(SleepCountdown.Minutes(left), SleepCountdown.Minutes(left - wait));
    }

    [Fact]
    public void InTheLastMinuteItLooksEverySecond() => Assert.Equal(1, SleepCountdown.UntilChange(42.3));

    [Fact]
    public void PositionsAreLoggedAtAStartAJumpAndOnceAMinute()
    {
        var log = new PositionLog();
        var start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var lines = new List<int>();
        for (var s = 0; s < 150; s++)
            if (log.IsDue(s, start.AddSeconds(s))) lines.Add(s);
        Assert.Equal([0, 60, 120], lines);
        // A seek.
        Assert.True(log.IsDue(20, start.AddSeconds(150)));
        Assert.False(log.IsDue(21, start.AddSeconds(151)));
        // Paused for a while and played on.
        log.Reset();
        Assert.True(log.IsDue(21, start.AddSeconds(155)));
        Assert.False(log.IsDue(22, start.AddSeconds(156)));
    }

    [Theory]
    [InlineData("  Pairing link songless://pair?hub=http%3A%2F%2Fhost%3A8787&code=12345678", "  Pairing link songless://pair?<redacted>")]
    [InlineData("opened with songless://pair/?code=12345678 now", "opened with songless://pair?<redacted> now")]
    [InlineData("Pairing code 1234 5678 (one use, 10 minutes)", "Pairing code <redacted> (one use, 10 minutes)")]
    [InlineData("pairing code: 12345678", "pairing code: <redacted>")]
    [InlineData("Authorization: Bearer abc.def-1", "Authorization: Bearer <redacted>")]
    [InlineData("SAPISID=abc/def; x=1", "SAPISID=<redacted>; x=1")]
    [InlineData("{\"accessToken\": \"abc\", \"n\": 1}", "{\"accessToken\": \"<redacted>\", \"n\": 1}")]
    public void SecretsDontReachTheLog(string text, string logged) => Assert.Equal(logged, LogRedaction.Redact(text));

    [Theory]
    [InlineData("")]
    [InlineData("songless://play?link=https://open.spotify.com/track/1")]
    [InlineData("player: Playing, position 12.3")]
    [InlineData("The pairing code has 8 digits")]
    public void OrdinaryLinesStayAsTheyAre(string text) => Assert.Equal(text, LogRedaction.Redact(text));

    [Fact]
    public void SongsOfAPrivateSessionDontReachTheLog()
    {
        // FRAGE-03: the player's lines name the song; in a Private Session they don't.
        string[] names = ["Paper Crowns", "Mara Vale", "Mara Vale, June Harlow", "Up"];
        Assert.Equal("player: Playing (private) at 3.0s", LogRedaction.HideNames("player: Playing Paper Crowns at 3.0s", names));
        Assert.Equal("flow: (private) → (private)", LogRedaction.HideNames("flow: paper crowns → Mara Vale, June Harlow", names));
        // Short names would hide ordinary words.
        Assert.Equal("player: Paused Up at 1.0s", LogRedaction.HideNames("player: Paused Up at 1.0s", ["Up"]));
        Assert.Equal("player: Paused", LogRedaction.HideNames("player: Paused", []));
    }

    [Fact]
    public void PickingAPresetTurnsTheEqualizerOn()
    {
        var eq = new EqualizerSettings();
        eq.Pick(EqualizerPreset.Rock);
        Assert.True(eq.IsOn);
        Assert.Equal(EqualizerPreset.Rock, eq.CurrentPreset);
        // Reset only flattens it; a PC without an equalizer keeps the switch off.
        var off = new EqualizerSettings();
        off.Apply(EqualizerPreset.Flat);
        Assert.False(off.IsOn);
        off.Pick(EqualizerPreset.Jazz, available: false);
        Assert.False(off.IsOn);
        Assert.Equal(EqualizerPreset.Jazz, off.CurrentPreset);
    }
}
