using OpenMusic.Core.Support;
using Rules = OpenMusic.Core.Support.AutoModeTrigger.Rules;
using static OpenMusic.Core.Support.AutoModeTrigger.Act;

namespace OpenMusic.Core.Tests;

/// <summary>The cases of Tests/SonglessLogicTests/AutoModeTriggerTests.swift.</summary>
public sealed class AutoModeTriggerTests
{
    private static readonly Rules All = new(Opens: true, Resumes: true, Closes: true);
    private static DateTimeOffset At(double seconds) => DateTimeOffset.FromUnixTimeSeconds(1_000_000).AddSeconds(seconds);

    [Fact]
    public void OpensInFront()
    {
        var t = new AutoModeTrigger();
        Assert.Empty(t.Update(false, true, All, At(0)));
        Assert.Equal([Resume, Open], t.Update(true, true, All, At(5)));
        Assert.Empty(t.Update(true, true, All, At(6)));
        Assert.Empty(t.Update(true, false, All, At(7)));
        Assert.Empty(t.Update(true, true, All, At(8)));
    }

    [Fact]
    public void WaitsForTheFront()
    {
        var t = new AutoModeTrigger();
        t.Update(false, false, All, At(0));
        Assert.Equal([Resume], t.Update(true, false, All, At(5)));
        Assert.Equal([Open], t.Update(true, true, All, At(60)));
    }

    [Fact]
    public void WokenInTheBackgroundPlaysNothing()
    {
        var t = new AutoModeTrigger();
        Assert.Empty(t.Update(true, false, All, At(0)));
        Assert.Equal([Resume, Open], t.Update(true, true, All, At(5)));
    }

    [Fact]
    public void GoneBeforeTheFront()
    {
        var t = new AutoModeTrigger();
        t.Update(true, false, All, At(0));
        Assert.Empty(t.Update(false, false, All, At(50)));
        Assert.Empty(t.Update(false, true, All, At(90)));
    }

    [Fact]
    public void WaitsWhileBusy()
    {
        var t = new AutoModeTrigger();
        Assert.Empty(t.Update(true, true, All, At(0), busy: true));
        Assert.Equal([Resume, Open], t.Update(true, true, All, At(9)));
    }

    [Fact]
    public void ClosesAfterTheCarIsGone()
    {
        var t = new AutoModeTrigger();
        t.Update(true, true, All, At(0));
        Assert.Empty(t.Update(false, true, All, At(100)));
        Assert.Equal([Close], t.Update(false, true, All, At(116)));
        Assert.Empty(t.Update(false, true, All, At(200)));
    }

    [Fact]
    public void ACallIsNotANewConnection()
    {
        var t = new AutoModeTrigger();
        t.Update(true, true, All, At(0));
        t.ChangedByHand();
        Assert.Empty(t.Update(false, true, All, At(100)));
        Assert.Empty(t.Update(true, true, All, At(104)));
        Assert.Empty(t.Update(false, true, All, At(200)));
        Assert.Equal([Resume, Open], t.Update(true, true, All, At(300)));
    }

    [Fact]
    public void OpenedByHandStays()
    {
        var t = new AutoModeTrigger();
        t.Update(true, true, new Rules(Opens: false, Resumes: false, Closes: true), At(0));
        t.ChangedByHand();
        Assert.Empty(t.Update(false, true, All, At(100)));
        Assert.Empty(t.Update(false, true, All, At(130)));
    }

    [Fact]
    public void ALinkForTheCarClosesAgain()
    {
        var t = new AutoModeTrigger();
        t.Update(false, true, All, At(0));
        Assert.Equal([Resume, Open], t.Update(true, true, All, At(5)));
        Assert.Empty(t.OpenedByLink(All, At(6)));
        Assert.Empty(t.Update(false, true, All, At(100)));
        Assert.Equal([Close], t.Update(false, true, All, At(116)));
    }

    [Fact]
    public void ALinkBeforeTheFrontResumes()
    {
        var t = new AutoModeTrigger();
        t.Update(true, false, All, At(0));
        Assert.Equal([Resume], t.OpenedByLink(All, At(1)));
        // It is open already, and the music goes on only once.
        Assert.Empty(t.Update(true, true, All, At(2)));
        t.Update(false, true, All, At(100));
        Assert.Equal([Close], t.Update(false, true, All, At(116)));
    }

    [Fact]
    public void ALinkBeforeTheSoundArrives()
    {
        // Only the Shortcuts automation opens it, and the car's sound comes a few seconds later.
        var closing = new Rules(Opens: false, Resumes: false, Closes: true);
        var t = new AutoModeTrigger();
        Assert.Empty(t.OpenedByLink(closing, At(0)));
        Assert.Empty(t.Update(true, true, closing, At(4)));
        t.Update(false, true, closing, At(100));
        Assert.Equal([Close], t.Update(false, true, closing, At(116)));
    }

    [Fact]
    public void ALinkWithoutTheCarIsByHand()
    {
        var closing = new Rules(Opens: false, Resumes: true, Closes: true);
        var t = new AutoModeTrigger();
        t.Update(false, true, closing, At(0));
        Assert.Empty(t.OpenedByLink(closing, At(1)));
        // Connected much later: that is another matter.
        Assert.Equal([Resume], t.Update(true, true, closing, At(600)));
        t.Update(false, true, closing, At(700));
        Assert.Empty(t.Update(false, true, closing, At(716)));
    }

    [Fact]
    public void ClosedByHandAfterALink()
    {
        var t = new AutoModeTrigger();
        t.OpenedByLink(All, At(0));
        t.ChangedByHand();
        t.Update(true, true, new Rules(Opens: false, Resumes: false, Closes: true), At(4));
        t.Update(false, true, All, At(100));
        Assert.Empty(t.Update(false, true, All, At(116)));
    }

    [Fact]
    public void OffDoesNothing()
    {
        var t = new AutoModeTrigger();
        var off = new Rules(Opens: false, Resumes: false, Closes: true);
        Assert.Empty(t.Update(true, true, off, At(0)));
        // Switched on while connected: from the next connection on.
        Assert.Empty(t.Update(true, true, All, At(5)));
    }

    [Fact]
    public void OneKeyPerDevice()
    {
        Assert.Equal("A1:B2:C3:D4:E5:F6", AutoModeTrigger.Key("a1:b2:C3:D4:E5:F6-tacl", false));
        Assert.Equal("A1:B2:C3:D4:E5:F6", AutoModeTrigger.Key("A1:B2:C3:D4:E5:F6-tsco", false));
        Assert.Equal("Speaker", AutoModeTrigger.Key("Speaker", false));
        Assert.Equal("carplay", AutoModeTrigger.Key("A1:B2:C3:D4:E5:F6-CarAudio", true));
    }
}
