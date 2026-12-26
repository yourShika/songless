namespace OpenMusic.Core.Library;

/// <summary>What a hub said to one <c>library.put</c>.</summary>
public enum PutAnswer
{
    Taken,
    /// <summary>One of the records isn't as it must be.</summary>
    Refused,
    /// <summary>The library would get too large (<c>libraryFull</c>).</summary>
    Full,
}

/// <summary>A hub refuses a message as a whole; what of it goes after that. Windows and Android send with it, the iPhone with its twin
/// (<c>HubLibraryPut</c> in SonglessHubKit).</summary>
public static class LibraryPut
{
    /// <summary>Sends <paramref name="records"/> as one message. When the hub refuses it for one of them, the others go on their own.
    /// When the library is full, what it still takes goes: else it could never have room again. True: the library is full.</summary>
    /// <param name="put">One message. It throws when that didn't get there; nothing more is sent then.</param>
    /// <param name="taken">The hub took these; after each message.</param>
    public static async Task<bool> SendAsync(IReadOnlyList<SharedRecord> records, Func<IReadOnlyList<SharedRecord>, Task<PutAnswer>> put, Action<IReadOnlyList<SharedRecord>> taken)
    {
        var answer = await put(records);
        if (answer == PutAnswer.Taken)
        {
            taken(records);
            return false;
        }
        var full = answer == PutAnswer.Full;
        IEnumerable<IReadOnlyList<SharedRecord>> parts = full ? FitsAlways(records) : records.Select(r => new[] { r });
        foreach (var part in parts)
            if (part.Count > 0 && part.Count < records.Count) full |= await SendAsync(part, put, taken);
        return full;
    }

    /// <summary>Removals, and a clear of the statistics.</summary>
    private static IReadOnlyList<SharedRecord>[] FitsAlways(IReadOnlyList<SharedRecord> records) =>
        [[.. records.Where(r => r.Deleted)], [.. records.Where(r => r is { Collection: SharedRecords.PlayCollection, Id: SharedRecords.PlaysClearedId, Deleted: false })]];
}
