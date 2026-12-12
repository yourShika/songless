using OpenMusic.Core.Support;
using Step = OpenMusic.Core.Support.LockHandover.Step;

namespace OpenMusic.Core.Tests;

/// <summary>What locking and unlocking the PC does to the music (Settings › Devices).</summary>
public class LockHandoverTests
{
    [Theory]
    [InlineData(LockAction.Keep, true, true, Step.None)]
    [InlineData(LockAction.Pause, true, true, Step.Pause)]
    [InlineData(LockAction.Offer, true, true, Step.PauseAndOffer)]
    [InlineData(LockAction.Move, true, true, Step.Move)]
    // The phone's app is closed: the music waits for it.
    [InlineData(LockAction.Move, true, false, Step.PauseAndOffer)]
    // Nothing plays here: nothing to do.
    [InlineData(LockAction.Pause, false, true, Step.None)]
    [InlineData(LockAction.Move, false, true, Step.None)]
    public void LockingDoesWhatWasChosen(LockAction action, bool playing, bool reachable, Step expected) =>
        Assert.Equal(expected, new LockHandover().Locked(action, playing, reachable));

    [Fact]
    public void AMoveThatFailsPausesAndOffers()
    {
        var handover = new LockHandover();
        handover.Locked(LockAction.Move, playing: true, reachable: true);
        Assert.Equal(Step.PauseAndOffer, handover.Moved(ok: false, playing: true));
        Assert.Equal(Step.Resume, handover.Unlocked(UnlockAction.Continue, playing: false, canResume: true, elsewhere: null));

        handover.Locked(LockAction.Move, playing: true, reachable: true);
        Assert.Equal(Step.None, handover.Moved(ok: true, playing: false));
        Assert.Equal(Step.TakeBack, handover.Unlocked(UnlockAction.Continue, playing: false, canResume: true, elsewhere: true));
    }

    [Theory]
    [InlineData(UnlockAction.Nothing, Step.None)]
    [InlineData(UnlockAction.Ask, Step.AskResume)]
    [InlineData(UnlockAction.Continue, Step.Resume)]
    public void MusicPausedByLockingComesBackAsChosen(UnlockAction action, Step expected)
    {
        var handover = new LockHandover();
        handover.Locked(LockAction.Pause, playing: true, reachable: false);
        Assert.Equal(expected, handover.Unlocked(action, playing: false, canResume: true, elsewhere: null));
        // Once: the next unlock has nothing to bring back.
        Assert.Equal(Step.None, handover.Unlocked(action, playing: false, canResume: true, elsewhere: null));
    }

    [Fact]
    public void MusicTheUserPausedStaysPaused()
    {
        var handover = new LockHandover();
        // Paused before locking.
        handover.Locked(LockAction.Pause, playing: false, reachable: false);
        Assert.Equal(Step.None, handover.Unlocked(UnlockAction.Continue, playing: false, canResume: true, elsewhere: null));
        // Started again on the lock screen and paused there.
        handover.Locked(LockAction.Pause, playing: true, reachable: false);
        handover.PlaysAgain();
        Assert.Equal(Step.None, handover.Unlocked(UnlockAction.Continue, playing: false, canResume: true, elsewhere: null));
        // Nothing left to play.
        handover.Locked(LockAction.Pause, playing: true, reachable: false);
        Assert.Equal(Step.None, handover.Unlocked(UnlockAction.Continue, playing: false, canResume: false, elsewhere: null));
    }

    [Fact]
    public void MusicThatPlaysHereIsLeftAlone()
    {
        var handover = new LockHandover();
        handover.Locked(LockAction.Keep, playing: true, reachable: true);
        Assert.Equal(Step.None, handover.Unlocked(UnlockAction.Continue, playing: true, canResume: true, elsewhere: null));
    }

    [Theory]
    // The phone took the music from here and plays: back by itself, or asked.
    [InlineData(true, UnlockAction.Continue, true, Step.TakeBack)]
    [InlineData(true, UnlockAction.Ask, true, Step.AskTakeBack)]
    // Paused there meanwhile: only asked.
    [InlineData(true, UnlockAction.Continue, false, Step.AskTakeBack)]
    [InlineData(true, UnlockAction.Ask, false, Step.AskTakeBack)]
    // The phone's own music: asked while it plays, never taken.
    [InlineData(false, UnlockAction.Continue, true, Step.AskTakeBack)]
    [InlineData(false, UnlockAction.Ask, true, Step.AskTakeBack)]
    [InlineData(false, UnlockAction.Ask, false, Step.None)]
    [InlineData(true, UnlockAction.Nothing, true, Step.None)]
    public void MusicOnAnotherDevice(bool playedHere, UnlockAction action, bool playsThere, Step expected)
    {
        var handover = new LockHandover();
        handover.Locked(LockAction.Offer, playedHere, reachable: false);
        Assert.Equal(expected, handover.Unlocked(action, playing: false, canResume: true, elsewhere: playsThere));
    }

    [Fact]
    public void UnknownSavedValuesAreTheDefaults()
    {
        Assert.Equal(LockAction.Move, LockHandover.ParseLock("move"));
        Assert.Equal(LockAction.Offer, LockHandover.ParseLock("offer"));
        Assert.Equal(LockAction.Pause, LockHandover.ParseLock("pause"));
        Assert.Equal(LockAction.Keep, LockHandover.ParseLock("later"));
        Assert.Equal(LockAction.Keep, LockHandover.ParseLock(null));
        Assert.Equal(UnlockAction.Ask, LockHandover.ParseUnlock("ask"));
        Assert.Equal(UnlockAction.Continue, LockHandover.ParseUnlock("continue"));
        Assert.Equal(UnlockAction.Nothing, LockHandover.ParseUnlock(""));
    }
}
