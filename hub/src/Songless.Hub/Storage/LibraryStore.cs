using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Songless.Hub.Protocol;

namespace Songless.Hub.Storage;

internal sealed class LibraryFile
{
    public int Version { get; set; } = 1;
    /// <summary>Which library this is (<see cref="LibrarySyncResult.Library"/>). A file from before gets one.</summary>
    public string? Id { get; set; }
    public long Revision { get; set; }
    public List<LibraryRecord> Records { get; set; } = [];
}

/// <summary>
/// <c>library.json</c>: the records every device shares, newest change wins. Not thread-safe: the engine calls it
/// under its lock. Saved at most every few seconds by the engine (and on shutdown).
/// </summary>
internal sealed class LibraryStore
{
    public const string FileName = "library.json";
    /// <summary>Records kept at most (removals included); past it the oldest removals go first, then the oldest measurements
    /// (<see cref="LibraryRecords.Measurements"/>), then the oldest records.</summary>
    public const int MaxRecords = 200_000;
    /// <summary>One record's data, serialised, in bytes.</summary>
    public const int MaxRecordBytes = 512 * 1024;
    public const int MaxCollectionLength = 32;
    public const int MaxIdLength = 256;
    public const int MaxPerPut = 500;
    public const int DefaultSyncLimit = 500;

    private readonly string _path;
    private readonly Dictionary<(string, string), LibraryRecord> _records = [];
    /// <summary>A clear dated further ahead than this (ms) comes from a wrong clock and is limited to now.</summary>
    private const long ClearSlack = 60_000;
    /// <summary>Plays up to this second were cleared (the marker <see cref="LibraryRecords.ClearedId"/>); 0 for never.</summary>
    private long _playsCleared;

    public string Id { get; private set; } = Guid.NewGuid().ToString("N");
    public long Revision { get; private set; }
    public bool Dirty { get; private set; }

    private LibraryStore(string path) => _path = path;

    /// <summary>Where a <c>library.json</c> that couldn't be read was put (<c>library.broken-&lt;time&gt;.json</c>); null when
    /// there was none.</summary>
    public string? SetAside { get; private set; }

    /// <param name="now">Unix ms.</param>
    public static LibraryStore Open(string directory, long now)
    {
        var store = new LibraryStore(Path.Combine(directory, FileName));
        if (File.Exists(store._path))
        {
            LibraryFile file;
            try
            {
                file = JsonSerializer.Deserialize(File.ReadAllText(store._path), LibraryJsonContext.Default.LibraryFile) ?? new LibraryFile();
            }
            catch (JsonException)
            {
                // A damaged file (a disk error) doesn't stop the hub: it's kept beside, and the library starts again with a
                // new id, so every device sends what it has once more (PROTOCOL.md 7a, "A library that was started again").
                var aside = Path.Combine(directory, $"library.broken-{DateTimeOffset.FromUnixTimeMilliseconds(now):yyyyMMdd-HHmmss}.json");
                File.Move(store._path, aside, overwrite: true);
                store.SetAside = aside;
                store.Dirty = true;
                return store;
            }
            store.Revision = file.Revision;
            if (file.Id is { Length: > 0 } id) store.Id = id;
            else store.Dirty = true;
            foreach (var record in file.Records ?? [])
                if (record is { Collection.Length: > 0, Id.Length: > 0 }) store._records[(record.Collection, record.Id)] = record;
            // A hub from before only stored the marker, as it came.
            if (store._records.TryGetValue((LibraryRecords.Plays, LibraryRecords.ClearedId), out var marker))
            {
                var limited = Limited(marker, now);
                if (!ReferenceEquals(limited, marker))
                {
                    store._records[(marker.Collection, marker.Id)] = limited;
                    store.Dirty = true;
                }
                store.ClearPlays(Before(limited) ?? 0);
            }
        }
        return store;
    }

    public int Count => _records.Count;

    /// <summary>Takes the records that are newer than what the hub has; returns them as stored (with revisions).</summary>
    public List<LibraryRecord> Apply(IEnumerable<LibraryRecord> records, string deviceId, long now)
    {
        var applied = new List<LibraryRecord>();
        foreach (var sent in records)
        {
            var record = IsClear(sent) ? Limited(sent, now) : sent;
            var key = (record.Collection, record.Id);
            // A play cleared meanwhile that a device still sends (it was offline): gone already.
            if (IsPlay(record) && record.UpdatedAt / 1000 <= _playsCleared) continue;
            if (_records.TryGetValue(key, out var existing))
            {
                // Newest wins; on a tie only a removal replaces a record (the same change sent again by another device,
                // a play both heard of, changes nothing and goes out to nobody).
                var newer = record.UpdatedAt > existing.UpdatedAt
                            || (record.UpdatedAt == existing.UpdatedAt && record.Deleted && !existing.Deleted);
                if (!newer) continue;
            }
            Revision++;
            var stored = record with
            {
                Revision = Revision,
                DeviceId = deviceId,
                Data = record.Deleted ? null : record.Data,
            };
            _records[key] = stored;
            applied.Add(stored);
            if (!IsClear(record) || Before(record) is not { } before) continue;
            ClearPlays(before);
            if (Before(sent) is { } asSent && asSent > before) applied.AddRange(RemoveAhead(asSent, deviceId));
        }
        if (applied.Count > 0)
        {
            Dirty = true;
            Trim();
        }
        return applied;
    }

    private static bool IsPlay(LibraryRecord record) => record is { Collection: LibraryRecords.Plays, Id: not LibraryRecords.ClearedId };
    private static bool IsClear(LibraryRecord record) => record is { Collection: LibraryRecords.Plays, Id: LibraryRecords.ClearedId };

    /// <summary>The time in a clear marker, in Unix seconds.</summary>
    private static long? Before(LibraryRecord marker) =>
        marker.Data is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty("before", out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var ms) ? ms / 1000 : null;

    /// <summary>A clear marker from a clock that is ahead, dated now, so it doesn't swallow the plays to come, here or on
    /// the devices it goes to. Any other marker as it is.</summary>
    private static LibraryRecord Limited(LibraryRecord marker, long now)
    {
        var limit = (now + ClearSlack) / 1000 * 1000;
        if (Before(marker) is not { } before || before * 1000 <= limit) return marker;
        return marker with
        {
            UpdatedAt = Math.Min(marker.UpdatedAt, limit),
            Data = JsonDocument.Parse($$"""{"before":{{limit}}}""").RootElement.Clone(),
        };
    }

    /// <summary>The plays already here that the clear meant but its limited time doesn't reach (dated by the same wrong
    /// clock) become removals, which the devices get one by one.</summary>
    private List<LibraryRecord> RemoveAhead(long before, string deviceId)
    {
        var removals = new List<LibraryRecord>();
        foreach (var record in _records.Values.Where(r => IsPlay(r) && !r.Deleted && r.UpdatedAt / 1000 <= before).ToList())
        {
            var removal = record with { Revision = ++Revision, DeviceId = deviceId, Deleted = true, Data = null };
            _records[(record.Collection, record.Id)] = removal;
            removals.Add(removal);
        }
        return removals;
    }

    /// <summary>Drops the plays (and their removals) up to this second. The devices do the same when they get the
    /// marker, so nothing is sent for each of them.</summary>
    private void ClearPlays(long before)
    {
        if (before <= _playsCleared) return;
        _playsCleared = before;
        foreach (var key in _records.Where(r => IsPlay(r.Value) && r.Value.UpdatedAt / 1000 <= before).Select(r => r.Key).ToList()) _records.Remove(key);
        Dirty = true;
    }

    /// <summary>Records changed after <paramref name="since"/>, oldest change first.</summary>
    public LibrarySyncResult Since(long since, int limit)
    {
        // Past the hub's counter: the hub's library was started again, so the device gets everything.
        if (since > Revision || since < 0) since = 0;
        var newer = _records.Values.Where(r => r.Revision > since).OrderBy(r => r.Revision).ToList();
        var page = Pages(newer, limit).FirstOrDefault() ?? [];
        return new LibrarySyncResult
        {
            Records = page,
            Revision = page.Count > 0 ? page[^1].Revision : since,
            More = newer.Count > page.Count,
            Library = Id,
        };
    }

    /// <summary>Bytes a page of records may take in one message (under the 1 MiB limit, with room for the envelope).</summary>
    public const int PageBytes = 768 * 1024;

    /// <summary>Splits records into pages of at most <paramref name="limit"/> records and about <see cref="PageBytes"/>.</summary>
    public static IEnumerable<List<LibraryRecord>> Pages(IEnumerable<LibraryRecord> records, int limit)
    {
        var page = new List<LibraryRecord>();
        var bytes = 0;
        foreach (var record in records)
        {
            var size = SentBytes(record);
            if (page.Count > 0 && (page.Count >= limit || bytes + size > PageBytes))
            {
                yield return page;
                page = [];
                bytes = 0;
            }
            page.Add(record);
            bytes += size;
        }
        if (page.Count > 0) yield return page;
    }

    /// <summary>The bytes a record takes in a message. Not its characters: a Japanese or Cyrillic text is up to three times as
    /// long in UTF-8, and devices close the connection over a message of more than 1 MiB.</summary>
    private static int SentBytes(LibraryRecord record) => JsonSerializer.SerializeToUtf8Bytes(record, HubProtocol.Json).Length + 1;

    /// <summary>The bytes of a record's data.</summary>
    public static int DataBytes(JsonElement data) => Encoding.UTF8.GetByteCount(data.GetRawText());

    private void Trim()
    {
        if (_records.Count <= MaxRecords) return;
        var drop = _records.Values.Where(r => r is not { Collection: LibraryRecords.Plays, Id: LibraryRecords.ClearedId })
            .OrderBy(r => r.Deleted ? 0 : LibraryRecords.Measurements.Contains(r.Collection) ? 1 : 2).ThenBy(r => r.Revision).Take(_records.Count - MaxRecords).ToList();
        foreach (var record in drop) _records.Remove((record.Collection, record.Id));
    }

    public void Save()
    {
        var file = new LibraryFile { Id = Id, Revision = Revision, Records = _records.Values.OrderBy(r => r.Revision).ToList() };
        HubStore.WritePrivateFile(_path, JsonSerializer.SerializeToUtf8Bytes(file, LibraryJsonContext.Default.LibraryFile));
        Dirty = false;
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LibraryFile))]
internal sealed partial class LibraryJsonContext : JsonSerializerContext;
