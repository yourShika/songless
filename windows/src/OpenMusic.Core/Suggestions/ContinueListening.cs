namespace OpenMusic.Core.Suggestions;

/// <summary>
/// "Continue Listening" on Home: the last places music was left at, from what this device remembers anyway: the queue in the
/// player, the earlier queues and the history. This is the part without a player: which of them are shown, and the order.
/// Port of Sources/SonglessLogic/ContinueListening.swift, the same rules.
/// </summary>
public static class ContinueListening
{
    /// <summary>So many places are shown.</summary>
    public const int Limit = 8;
    /// <summary>A song this long (seconds) is a mix or a set: one alone is a place to come back to.</summary>
    public const double LongSong = 15 * 60;
    /// <summary>A long one counts once this much was heard, and while as much is left.</summary>
    private const double Margin = 60;
    /// <summary>Nothing older comes from the history.</summary>
    private static readonly TimeSpan Oldest = TimeSpan.FromDays(60);

    public enum Kind { Now, Queue, History }

    /// <summary>Something that could be gone on with.</summary>
    /// <param name="List">The album or playlist it is in, as text; null when it is in none that can be opened again.</param>
    public readonly record struct Place(Kind Kind, string? List, DateTimeOffset At);

    /// <summary>Whether <paramref name="position"/> in a song is a place to come back to although it is the only song: a mix
    /// or a set that has begun and isn't over.</summary>
    public static bool IsLongPlace(double position, double? length) =>
        length is >= LongSong and var whole && position >= Margin && whole - position >= Margin;

    /// <summary>Which of <paramref name="places"/> are shown, in order: the one in the player first, then the newest. Each
    /// album or playlist once: the player's and a kept queue know the exact place, the history only the song. A history entry
    /// without a list is no place.</summary>
    public static List<int> Pick(IReadOnlyList<Place> places, DateTimeOffset now, int limit = Limit)
    {
        var lists = new HashSet<string>(StringComparer.Ordinal);
        return Enumerable.Range(0, places.Count)
            .Where(i => places[i].Kind != Kind.History || (places[i].List is not null && now - places[i].At < Oldest))
            // What knows the exact place wins its list.
            .OrderBy(i => places[i].Kind).ThenByDescending(i => places[i].At)
            .Where(i => places[i].List is not { } list || lists.Add(list))
            .ToList()
            .OrderBy(i => places[i].Kind == Kind.Now ? 0 : 1).ThenByDescending(i => places[i].At).ThenBy(i => i)
            .Take(limit).ToList();
    }
}
