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
        Assert.Equal(Step.PauseAndOffer, handover.Moved(ok: false, playing: true, "phone"));
        Assert.Equal(Step.Resume, handover.Unlocked(UnlockAction.Continue, playing: false, canResume: true, elsewhere: null));

        handover.Locked(LockAction.Move, playing: true, reachable: true);
        Assert.Equal(Step.None, handover.Moved(ok: true, playing: false, "phone"));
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

    [Theory]
    // Moved to the phone, paused there, and the phone put away: it isn't on the hub any more.
    [InlineData(false, UnlockAction.Ask, Step.AskResume)]
    [InlineData(false, UnlockAction.Continue, Step.AskResume)]
    // The phone took the offer instead.
    [InlineData(true, UnlockAction.Ask, Step.AskResume)]
    [InlineData(true, UnlockAction.Continue, Step.AskResume)]
    [InlineData(true, UnlockAction.Nothing, Step.None)]
    public void MusicAnotherDeviceTookIsAskedForWhenThatDeviceIsGone(bool offered, UnlockAction action, Step expected)
    {
        var handover = new LockHandover();
        handover.Locked(offered ? LockAction.Offer : LockAction.Move, playing: true, reachable: true);
        if (offered) handover.PlaysOn("phone");
        else handover.Moved(ok: true, playing: false, "phone");
        Assert.Equal("phone", handover.TakenBy);
        Assert.Equal(expected, handover.Unlocked(action, playing: false, canResume: true, elsewhere: null));
        // Once.
        Assert.Null(handover.TakenBy);
        Assert.Equal(Step.None, handover.Unlocked(action, playing: false, canResume: true, elsewhere: null));
    }

    [Fact]
    public void AnotherDevicesOwnMusicTakesNothing()
    {
        var handover = new LockHandover();
        // Nothing played here.
        handover.Locked(LockAction.Offer, playing: false, reachable: true);
        handover.PlaysOn("phone");
        Assert.Null(handover.TakenBy);
        // It came here again before the unlock.
        handover.Locked(LockAction.Move, playing: true, reachable: true);
        handover.Moved(ok: true, playing: false, "phone");
        handover.PlaysAgain();
        Assert.Equal(Step.None, handover.Unlocked(UnlockAction.Ask, playing: false, canResume: true, elsewhere: null));
        // Unlocked while it was still moving.
        handover.Locked(LockAction.Move, playing: true, reachable: true);
        handover.Unlocked(UnlockAction.Ask, playing: true, canResume: true, elsewhere: null);
        Assert.Equal(Step.None, handover.Moved(ok: true, playing: false, "phone"));
        Assert.Null(handover.TakenBy);
    }

    private static readonly TimeSpan Now = TimeSpan.Zero;

    [Fact]
    public void TheUnlockWaitsForTheHub()
    {
        // The PC slept: the hub isn't connected yet.
        var handover = new LockHandover();
        handover.Locked(LockAction.Move, playing: true, reachable: true);
        handover.Moved(ok: true, playing: false, "phone");
        Assert.True(handover.Waits(UnlockAction.Continue, playing: false, connecting: true, mayComeBack: false, Now));
        Assert.True(handover.Waits(UnlockAction.Ask, playing: false, connecting: true, mayComeBack: false, TimeSpan.FromSeconds(25)));
        Assert.False(handover.Waits(UnlockAction.Ask, playing: false, connecting: true, mayComeBack: false, TimeSpan.FromSeconds(30)));
        // Connected, and the phone comes back a few seconds later.
        Assert.True(handover.Waits(UnlockAction.Continue, playing: false, connecting: false, mayComeBack: true, TimeSpan.FromSeconds(5)));
        Assert.False(handover.Waits(UnlockAction.Continue, playing: false, connecting: false, mayComeBack: false, TimeSpan.FromSeconds(9)));
        Assert.Equal(Step.TakeBack, handover.Unlocked(UnlockAction.Continue, playing: false, canResume: true, elsewhere: true));
    }

    [Fact]
    public void NothingWaitsWhereTheHubDoesNotMatter()
    {
        var handover = new LockHandover();
        handover.Locked(LockAction.Pause, playing: true, reachable: true);
        Assert.False(handover.Waits(UnlockAction.Nothing, playing: false, connecting: true, mayComeBack: false, Now));
        Assert.False(handover.Waits(UnlockAction.Continue, playing: true, connecting: true, mayComeBack: false, Now));
        Assert.False(handover.Waits(UnlockAction.Continue, playing: false, connecting: false, mayComeBack: false, Now));
        // Only paused: a hub that can't be reached doesn't hold it up for long.
        Assert.True(handover.Waits(UnlockAction.Continue, playing: false, connecting: true, mayComeBack: false, Now));
        Assert.False(handover.Waits(UnlockAction.Continue, playing: false, connecting: true, mayComeBack: false, TimeSpan.FromSeconds(3)));
        // Offered: somebody may have taken it.
        handover.Locked(LockAction.Offer, playing: true, reachable: true);
        Assert.True(handover.Waits(UnlockAction.Continue, playing: false, connecting: true, mayComeBack: false, TimeSpan.FromSeconds(3)));
        Assert.False(handover.Waits(UnlockAction.Continue, playing: false, connecting: true, mayComeBack: false, TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void LockingAgainWhileItWaitsKeepsWhatHappened()
    {
        var handover = new LockHandover();
        handover.Locked(LockAction.Move, playing: true, reachable: true);
        handover.Moved(ok: true, playing: false, "phone");
        Assert.Equal(Step.None, handover.Locked(LockAction.Move, playing: false, reachable: true));
        Assert.Equal(Step.TakeBack, handover.Unlocked(UnlockAction.Continue, playing: false, canResume: true, elsewhere: true));
        // Still offered.
        handover.Locked(LockAction.Offer, playing: true, reachable: true);
        Assert.Equal(Step.PauseAndOffer, handover.Locked(LockAction.Offer, playing: false, reachable: true));
        Assert.Equal(Step.Resume, handover.Unlocked(UnlockAction.Continue, playing: false, canResume: true, elsewhere: null));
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
