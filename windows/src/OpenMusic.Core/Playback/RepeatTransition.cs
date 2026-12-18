namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/RepeatTransition.swift.

/// <summary>Repeat One with a transition (Settings › Transitions: Crossfade or Flow): the song goes into its own start the
/// way it goes into a next song. The player hands the engine the playing song as the next one, the engine opens it a
/// second time, and at the end the copy takes over; the player stays on the same queue entry and counts it as a new play.
/// The same on the iPhone and in the Android app.</summary>
public static class RepeatTransition
{
    /// <summary>Repeat One started the song over this short a while ago and it ended again: it can't be played (a song the
    /// player jumped to the end of), so the next one plays instead.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(2);

    /// <summary>Whether the player hands the engine the playing song as its next one. Not in listening sync (the group
    /// starts the song again), and not when the sleep timer stops after it. Whether a transition goes into it is the
    /// engine's to say (without one it starts the song over at its end, as always).</summary>
    public static bool PreparesItself(bool repeatOne, bool inSync, bool stopsAfterThisSong) =>
        repeatOne && !inSync && !stopsAfterThisSong;

    /// <summary>The pair is a song followed by itself.</summary>
    public static bool IsRepeat(string currentId, string nextId) => currentId == nextId;

    /// <summary>Whether the engine goes into the song's own start like into a next song: with Flow for the pair
    /// (<paramref name="flowForPair"/>), or with a crossfade (Settings › Transitions: one of a second or more). Whether it
    /// then crossfades or goes in without a gap (a song too short for the crossfade) is decided as for a next song.</summary>
    public static bool GoesIntoItself(bool flowForPair, double crossfadeSeconds) =>
        flowForPair || TransitionModes.Of(false, crossfadeSeconds) != TransitionMode.None;

    /// <summary>The song coming in, as the log names it: "Song → Song (repeat)" when it is the same one.</summary>
    public static string Incoming(string title, bool repeat) => repeat ? title + " (repeat)" : title;

    /// <summary>Repeat One's song ended again this soon after it was started over (<see cref="Gap"/>): the next song
    /// plays.</summary>
    public static bool EndedAtOnce(DateTimeOffset? repeatedAt, DateTimeOffset now) => repeatedAt is { } at && now - at < Gap;
}
