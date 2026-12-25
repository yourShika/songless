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

    /// <summary>Further from its own tempo than Flow bends a song unasked (<see cref="TransitionChoice.TempoMatch"/>,
    /// <see cref="TransitionChoice.TempoRate"/>): that isn't kept for minutes. When the way back fails the song takes its own at
    /// once, with a step that may be heard.</summary>
    public static bool IsFar(double bent, double own) => own > 0 && Math.Abs(bent / own - 1) > FlowPlanner.MaxBend + 0.005;

    /// <summary>How far ahead the second player is started for a song that is far from its own tempo, try by try, and how long it
    /// may take to open before (s): such a song doesn't wait long.</summary>
    public static IReadOnlyList<double> FarLeads { get; } = [1.5, 2.5];
    public const double FarOpening = 3;

    /// <summary>How far beside the first player the second one starts (s of the song), so that the two are at the same place in
    /// the middle of the time the sound moves over: at two tempos they part again. As near as Flow bends unasked that is a few
    /// ms, and they start at the same place.</summary>
    /// <param name="middle">From the start of the second player to there (s by the clock).</param>
    public static double Beside(double bent, double own, double middle) => IsFar(bent, own) ? (bent - own) * middle : 0;
}
