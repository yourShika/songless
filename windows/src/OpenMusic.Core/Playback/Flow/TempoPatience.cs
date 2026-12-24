namespace OpenMusic.Core;

/// <summary>After a Flow transition the new song goes back to its own tempo on a second player, which meets the first one
/// without a gap. When it didn't: a new rate on the player that sounds can leave a hole in the middle of the song, so the song
/// stays at the tempo it came in at, the way back is tried again a little later, and after that a pause, a jump or the next
/// song hides the change. Port of Sources/SonglessLogic/Flow/TempoPatience.swift (whose <c>sooner</c> is for AVPlayer
/// alone).</summary>
public static class TempoPatience
{
    /// <summary>How long after each failed way back the next one begins (s by the clock).</summary>
    private static readonly double[] Waits = [5, 15];
    /// <summary>What has to be left of the song then: the way back itself, and the next song still opens in good time.</summary>
    private const double Needs = 60;

    /// <summary>When to try again after the <paramref name="failed"/>th way back that failed. Null: not any more, the song
    /// stays at the tempo it has.</summary>
    /// <param name="left">How long until the song is over, or left at a chosen place (s by the clock).</param>
    public static double? Again(int failed, double left) =>
        failed >= 1 && failed <= Waits.Length && left - Waits[failed - 1] >= Needs ? Waits[failed - 1] : null;
}
