namespace OpenMusic.Core;

// As Sources/SonglessLogic/EndJump.swift, for the player on Windows.

/// <summary>A song that stands at its end although it can't have played there: the player jumped (a file it can't read on,
/// or a stream that broke). Such a song isn't over: the engine loads it again instead of going on to the next one.</summary>
public static class EndJump
{
    /// <summary>Whether a song that was at <paramref name="from"/> can't have played to <paramref name="to"/> in
    /// <paramref name="seconds"/>: at up to four times its tempo (a transition's tempo and the player's rate), with room for
    /// where a start and a seek really land.</summary>
    public static bool Jumped(double from, double to, double seconds) => to - from > seconds * 4 + 5;
}
