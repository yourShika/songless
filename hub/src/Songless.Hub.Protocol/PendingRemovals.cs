namespace Songless.Hub.Protocol;

/// <summary>
/// The entries a <c>queueRemove</c> was sent for and that still show, until the other device's queue comes without them.
/// A second tap would find the next copy of the same song (<see cref="QueuePlaces.Find"/>). SonglessHubKit has the same
/// rule (HubPendingRemovals).
/// </summary>
public sealed class PendingRemovals
{
    /// <summary>The row, its song and how often the song was in the queue then.</summary>
    private readonly Dictionary<string, (string Song, int Copies)> _rows = new(StringComparer.Ordinal);

    public bool Contains(string row) => _rows.ContainsKey(row);

    /// <summary>Removes <paramref name="row"/> from <paramref name="queue"/> (song ids); false when that is under way.</summary>
    public bool Add(string row, string song, IEnumerable<string> queue) => _rows.TryAdd(row, (song, queue.Count(s => s == song)));

    /// <summary>The queue as the device published it: a song with fewer entries than before was removed.</summary>
    public void Update(IReadOnlyCollection<string> queue)
    {
        foreach (var (row, (song, copies)) in _rows.ToList())
            if (queue.Count(s => s == song) < copies) _rows.Remove(row);
    }

    /// <summary>It failed, or the queue never showed it.</summary>
    public void Drop(string row) => _rows.Remove(row);

    public void Clear() => _rows.Clear();
}
