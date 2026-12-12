namespace OpenMusic.Core.Support;

/// <summary>What happens to the music when this PC is locked (Settings › Devices).</summary>
public enum LockAction
{
    /// <summary>It plays on (the default).</summary>
    Keep,
    /// <summary>It pauses.</summary>
    Pause,
    /// <summary>It pauses, and the other devices on the hub can continue it.</summary>
    Offer,
    /// <summary>It moves to the chosen device; when that one can't take it, as <see cref="Offer"/>.</summary>
    Move,
}

/// <summary>What happens when this PC is unlocked.</summary>
public enum UnlockAction
{
    /// <summary>Nothing (the default).</summary>
    Nothing,
    /// <summary>A notice offers "Continue on This PC".</summary>
    Ask,
    /// <summary>The music that locking stopped or moved continues here by itself.</summary>
    Continue,
}

/// <summary>
/// The music while this PC is locked: remembers what locking did to it, so unlocking brings back only that. Music paused by
/// the user stays paused, and music that plays here isn't touched. Pure decisions; LockWatcher in the app carries them out.
/// </summary>
public sealed class LockHandover
{
    public enum Step
    {
        None,
        Pause,
        /// <summary>Pause and offer the music to the other devices.</summary>
        PauseAndOffer,
        /// <summary>Move it to the chosen device, then tell <see cref="Moved"/> how that went.</summary>
        Move,
        /// <summary>Play on here.</summary>
        Resume,
        /// <summary>Ask whether to play on here.</summary>
        AskResume,
        /// <summary>Bring the other device's music here.</summary>
        TakeBack,
        /// <summary>Ask whether to bring it here.</summary>
        AskTakeBack,
    }

    /// <summary>Music played here when the PC was locked.</summary>
    private bool _played;
    /// <summary>Locking paused it, and nothing played here since.</summary>
    private bool _paused;

    /// <summary>The PC was locked.</summary>
    /// <param name="playing">Music plays here.</param>
    /// <param name="reachable">The chosen device is online.</param>
    public Step Locked(LockAction action, bool playing, bool reachable)
    {
        _played = playing;
        _paused = false;
        if (!playing) return Step.None;
        switch (action)
        {
            case LockAction.Pause:
                _paused = true;
                return Step.Pause;
            case LockAction.Move when reachable:
                return Step.Move;
            case LockAction.Offer or LockAction.Move:
                _paused = true;
                return Step.PauseAndOffer;
            default:
                return Step.None;
        }
    }

    /// <summary>Moving to the other device ended; <paramref name="playing"/>: music still plays here.</summary>
    public Step Moved(bool ok, bool playing)
    {
        if (ok || !playing) return Step.None;
        _paused = true;
        return Step.PauseAndOffer;
    }

    /// <summary>Music plays again, here (a media key on the lock screen) or on the device that took it: nothing is left to
    /// resume here.</summary>
    public void PlaysAgain() => _paused = false;

    /// <summary>The PC was unlocked.</summary>
    /// <param name="playing">Music plays here.</param>
    /// <param name="canResume">A song is still loaded here.</param>
    /// <param name="elsewhere">Another device is where the music is; whether it plays. Null: none.</param>
    public Step Unlocked(UnlockAction action, bool playing, bool canResume, bool? elsewhere)
    {
        var (played, paused) = (_played, _paused);
        _played = _paused = false;
        if (action == UnlockAction.Nothing || playing) return Step.None;
        if (elsewhere is { } playsThere)
        {
            // By itself only music that came from here and still plays; anything else is the user's to decide.
            if (playsThere && played && action == UnlockAction.Continue) return Step.TakeBack;
            return playsThere || played ? Step.AskTakeBack : Step.None;
        }
        if (!paused || !canResume) return Step.None;
        return action == UnlockAction.Continue ? Step.Resume : Step.AskResume;
    }

    /// <summary>The saved names ("keep", "pause", "offer", "move"); anything else is the default.</summary>
    public static LockAction ParseLock(string? value) => value switch
    {
        "pause" => LockAction.Pause,
        "offer" => LockAction.Offer,
        "move" => LockAction.Move,
        _ => LockAction.Keep,
    };

    /// <summary>The saved names ("nothing", "ask", "continue"); anything else is the default.</summary>
    public static UnlockAction ParseUnlock(string? value) => value switch
    {
        "ask" => UnlockAction.Ask,
        "continue" => UnlockAction.Continue,
        _ => UnlockAction.Nothing,
    };
}
