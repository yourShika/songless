namespace OpenMusic.Core.Tests;

public class SpeechDuckingTests
{
    private const double Tick = 0.05;

    /// <summary>Hears <paramref name="peak"/> for a while, moving the gain along; returns the lowest and highest gain on the way.</summary>
    private static (double Min, double Max) Run(SpeechDucking d, double peak, double seconds)
    {
        double min = d.Gain, max = d.Gain;
        for (var t = 0.0; t < seconds - 1e-9; t += Tick)
        {
            d.Hear(peak, Tick);
            d.Step(Tick);
            min = Math.Min(min, d.Gain);
            max = Math.Max(max, d.Gain);
        }
        return (min, max);
    }

    [Fact]
    public void SpeechLowersTheMusicAndQuietBringsItBack()
    {
        var d = new SpeechDucking();
        Run(d, 0.2, 1);
        Assert.True(d.IsSpeaking);
        Assert.Equal(0.35, d.Gain, 3);
        Run(d, 0, 1);
        Assert.Equal(0.35, d.Gain, 3); // the hold
        Run(d, 0, 4);
        Assert.False(d.IsSpeaking);
        Assert.Equal(1, d.Gain);
        Assert.False(d.IsMoving);
    }

    [Fact]
    public void AClickOrAQuietBackgroundIsNoSpeech()
    {
        var d = new SpeechDucking();
        Run(d, 0.8, 0.1);
        Run(d, 0, 1);
        Run(d, 0.8, 0.1);
        Assert.Equal((1, 1), Run(d, 0.015, 10));
    }

    [Fact]
    public void ItDoesNotPumpBetweenWordsAndSentences()
    {
        var d = new SpeechDucking();
        Run(d, 0.2, 1);
        for (var i = 0; i < 10; i++)
        {
            Assert.True(Run(d, 0, 1).Max < 0.36);
            Assert.True(Run(d, 0.2, 0.3).Max < 0.36);
        }
    }

    [Fact]
    public void TheGainMovesSmoothlyDownFastAndUpSlowly()
    {
        var d = new SpeechDucking();
        double Biggest(double peak, double seconds)
        {
            var (biggest, before) = (0.0, d.Gain);
            for (var t = 0.0; t < seconds; t += 0.033)
            {
                d.Hear(peak, 0.033);
                d.Step(0.033);
                biggest = Math.Max(biggest, Math.Abs(d.Gain - before));
                before = d.Gain;
            }
            return biggest;
        }
        var down = Biggest(0.3, 1);
        Assert.InRange(down, 0.05, 0.25);
        var up = Biggest(0, 6);
        Assert.InRange(up, 0.01, down / 2);
    }

    [Fact]
    public void ALongGapBetweenLooksIsNotLongSpeech()
    {
        var d = new SpeechDucking();
        d.Hear(0.5, 5);
        Assert.False(d.IsSpeaking);
    }

    [Fact]
    public void SwitchedOffItComesBackSoftlyAndResetAtOnce()
    {
        var d = new SpeechDucking { LoweredTo = 0 };
        Run(d, 0.2, 2);
        Assert.Equal(0, d.Gain);
        d.Stop();
        d.Step(Tick);
        Assert.InRange(d.Gain, 0.01, 0.3);
        d.Reset();
        Assert.Equal(1, d.Gain);
        Assert.False(d.Step(Tick));
    }

    [Fact]
    public void AChangedLevelIsFollowedWhileSomeoneSpeaks()
    {
        var d = new SpeechDucking();
        Run(d, 0.2, 1);
        d.LoweredTo = 0.6;
        Run(d, 0.2, 4);
        Assert.Equal(0.6, d.Gain, 3);
    }

    [Theory]
    [InlineData("Discord", true)]
    [InlineData("DiscordPTB", true)]
    [InlineData("ts3client_win64", true)]
    [InlineData("TeamSpeak", true)]
    [InlineData("Zoom", true)]
    [InlineData("chrome", false)]
    public void ProgramsAreMatchedByTheirProcess(string process, bool chosen) =>
        Assert.Equal(chosen, SpeechPrograms.IsChosen([SpeechPrograms.Discord, SpeechPrograms.TeamSpeak, "zoom"], process));
}
