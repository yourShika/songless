namespace Songless.Hub.Protocol;

/// <summary>
/// Finding the entry a <c>playIndex</c> or <c>queueRemove</c> means. The queue may have moved on since the sender saw
/// it, so the command names the place and the song: the song at that place if it is the one, else the same song
/// nearest to it, else none. SonglessHubKit has the same rule (HubQueuePlaces).
/// </summary>
public static class QueuePlaces
{
    /// <summary>The entry's index in <paramref name="queue"/> (song ids), or null when the song isn't there.</summary>
    public static int? Find(IReadOnlyList<string> queue, int index, string song)
    {
        if (index >= 0 && index < queue.Count && queue[index] == song) return index;
        int? best = null;
        for (var i = 0; i < queue.Count; i++)
            if (queue[i] == song && (best is null || Math.Abs(i - index) < Math.Abs(best.Value - index)))
                best = i;
        return best;
    }

    /// <summary>The part of a queue of <paramref name="count"/> songs that goes out with a state: some songs before the
    /// current one and more after it.</summary>
    public static (int Start, int Count) Window(int count, int index, int before, int after)
    {
        if (count <= 0) return (0, 0);
        var current = Math.Clamp(index, 0, count - 1);
        var start = Math.Max(0, current - before);
        return (start, Math.Min(count, current + after + 1) - start);
    }
}
