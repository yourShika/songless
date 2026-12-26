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
    /// <summary>Sends <paramref name="messages"/> in order. When the hub refuses one for one of its records, the others go on their
    /// own. Once the library is full, only what it still takes goes, of that message and the ones after it: else it could never have
    /// room again. The rest waits for the next time: it isn't uploaded for nothing, and no <c>mix</c> gets there without the
    /// parts refused before it. True: the library is full.</summary>
    /// <param name="put">One message. It throws when that didn't get there; nothing more is sent then.</param>
    /// <param name="taken">The hub took these; after each message.</param>
    /// <param name="full">It said so already.</param>
    /// <param name="bytes">What the line carries at once (<c>HubClient.PutBytes</c>), asked before each message: a larger one goes in parts.</param>
    public static async Task<bool> SendAsync(IReadOnlyList<IReadOnlyList<SharedRecord>> messages, Func<IReadOnlyList<SharedRecord>, Task<PutAnswer>> put,
        Action<IReadOnlyList<SharedRecord>> taken, bool full = false, Func<int>? bytes = null)
    {
        // A playlist's own removal comes after those of its parts, maybe in a later message.
        var gone = messages.SelectMany(m => m).Where(r => r is { Collection: SharedRecords.MixCollection, Deleted: true }).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var message in bytes is null ? messages : LibrarySync.Parts(messages, bytes)) await SendOneAsync(message, fitsAlways: false);
        return full;

        async Task SendOneAsync(IReadOnlyList<SharedRecord> records, bool fitsAlways)
        {
            if (records.Count == 0) return;
            if (!full || fitsAlways)
            {
                var answer = await put(records);
                if (answer == PutAnswer.Taken) taken(records);
                else if (answer == PutAnswer.Full) full = true;
                else if (records.Count > 1)
                    foreach (var record in records) await SendOneAsync([record], fitsAlways);
                if (answer != PutAnswer.Full || fitsAlways) return;
            }
            await SendOneAsync([.. records.Where(r => IsRemoval(r, gone))], fitsAlways: true);
            await SendOneAsync([.. records.Where(r => r is { Collection: SharedRecords.PlayCollection, Id: SharedRecords.PlaysClearedId, Deleted: false })], fitsAlways: true);
        }
    }

    /// <summary>A removal that can go by itself. That of a part whose playlist stays can't: the hub's version still needs the part
    /// until the new one is there.</summary>
    private static bool IsRemoval(SharedRecord record, HashSet<string> gone) =>
        record.Deleted && (MixRecords.PartOf(record) is not var (mix, _) || gone.Contains(mix));
}
