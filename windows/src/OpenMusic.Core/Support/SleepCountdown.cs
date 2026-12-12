namespace OpenMusic.Core.Support;

/// <summary>The sleep timer's remaining time as the player shows it: whole minutes, and seconds in the last one.</summary>
public static class SleepCountdown
{
    /// <summary>The minutes to show (rounded up: a timer of 30 starts at 30), or null in the last minute.</summary>
    public static int? Minutes(double secondsLeft) => secondsLeft > 60 ? (int)Math.Ceiling(secondsLeft / 60) : null;

    /// <summary>Seconds until the shown time changes, so nothing has to look at it in between.</summary>
    public static double UntilChange(double secondsLeft) =>
        Minutes(secondsLeft) is { } minutes ? secondsLeft - (minutes - 1) * 60 : 1;
}
