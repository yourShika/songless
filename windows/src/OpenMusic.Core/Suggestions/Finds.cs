namespace OpenMusic.Core.Suggestions;

/// <summary>
/// "Finds": songs Songless picked (radio, Autoplay, Shuffle &amp; Discover, the new songs of Your Mix) and the listener heard
/// to the end. They wait in a list until the listener keeps them or lets them go. Port of Sources/SonglessLogic/Finds.swift,
/// the same rules.
/// </summary>
public static class Finds
{
    /// <summary>So many songs are shown at most; older ones stay out of sight.</summary>
    public const int Shown = 200;

    /// <summary>Whether <paramref name="seconds"/> of listening are most of a song of <paramref name="length"/> seconds.
    /// Skipping ahead doesn't count as listening.</summary>
    public static bool HeardMost(double seconds, double? length) => length is >= 30 and var whole && seconds >= whole * 0.7;

    /// <summary>What is already known about a song when it was heard.</summary>
    /// <param name="IsListed">It is in the list, or was kept or let go (also as another service's copy).</param>
    /// <param name="IsInPlaylist">It is in one of the listener's own playlists.</param>
    public readonly record struct Known(bool IsListed = false, bool IsLiked = false, bool IsInPlaylist = false, bool IsBlocked = false);

    /// <summary>Whether a heard song is a find: Songless suggested it, and the listener doesn't have it yet.</summary>
    public static bool IsFind(bool suggested, Known known) =>
        suggested && !known.IsListed && !known.IsLiked && !known.IsInPlaylist && !known.IsBlocked;
}
