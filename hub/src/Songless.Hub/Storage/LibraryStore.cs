using System.Runtime.InteropServices;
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
    public List<StoredRecord> Records { get; set; } = [];
    /// <summary>How many records <see cref="LibraryStore.Read(Stream)"/> left out, because no device could get them.</summary>
    [JsonIgnore]
    public int Skipped { get; set; }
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
    /// <summary>All records together (<see cref="Bytes"/>). A larger library from before still opens; it only can't grow.</summary>
    public const long MaxBytes = 64L * 1024 * 1024;
    /// <summary>One record's data, serialised, in bytes.</summary>
    public const int MaxRecordBytes = 512 * 1024;
    public const int MaxCollectionLength = 32;
    public const int MaxIdLength = 256;
    public const int MaxPerPut = 500;
    public const int DefaultSyncLimit = 500;

    private readonly string _path;
    private readonly Dictionary<(string, string), StoredRecord> _records = [];
    /// <summary>A clear dated further ahead than this (ms) comes from a wrong clock and is limited to now.</summary>
    private const long ClearSlack = 60_000;
    /// <summary>Every other record's date reaches at most this far ahead of the hub (ms). The apps correct theirs from five
    /// minutes on.</summary>
    public const long MaxAhead = 10 * 60_000;
    /// <summary>Plays up to this second were cleared (the marker <see cref="LibraryRecords.ClearedId"/>); 0 for never.</summary>
    private long _playsCleared;

    public string Id { get; private set; } = Guid.NewGuid().ToString("N");
    public long Revision { get; private set; }
    /// <summary>The size of the records, as <see cref="MaxBytes"/> limits it.</summary>
    public long Bytes { get; private set; }
    public bool Dirty { get; private set; }

    private LibraryStore(string path) => _path = path;

    /// <summary>Where a <c>library.json</c> that couldn't be read was put (<c>library.broken-&lt;time&gt;.json</c>); null when
    /// there was none.</summary>
    public string? SetAside { get; private set; }

    /// <summary>How many records of the file were left out (<see cref="LibraryFile.Skipped"/>).</summary>
    public int Skipped { get; private set; }

    /// <param name="now">Unix ms.</param>
    public static LibraryStore Open(string directory, long now)
    {
        var store = new LibraryStore(Path.Combine(directory, FileName));
        if (File.Exists(store._path))
        {
            LibraryFile file;
            try
            {
                file = Read(store._path);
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
            store.Skipped = file.Skipped;
            if (file.Skipped > 0) store.Dirty = true;
            foreach (var record in file.Records) store.Keep(record);
            // A hub from before only stored the marker, as it came.
            if (store._records.TryGetValue((LibraryRecords.Plays, LibraryRecords.ClearedId), out var stored))
            {
                var marker = stored.ToRecord();
                var limited = Limited(marker, now);
                if (!ReferenceEquals(limited, marker))
                {
                    store.Keep(StoredRecord.From(limited));
                    store.Dirty = true;
                }
                store.ClearPlays(Before(limited) ?? 0);
            }
        }
        return store;
    }

    public int Count => _records.Count;

    /// <summary>A <c>library.json</c>, through a stream: as one text it wouldn't fit beside itself.</summary>
    internal static LibraryFile Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(stream);
    }

    internal static LibraryFile Read(Stream stream)
    {
        var file = JsonSerializer.Deserialize(stream, LibraryJsonContext.Default.LibraryFile) ?? new LibraryFile();
        var all = file.Records ?? [];
        file.Records = [.. all.Where(r => r is { Collection.Length: > 0, Id.Length: > 0 } && (r.Data is null || StoredRecord.CanBeSent(r.Data)))];
        file.Skipped = all.Count - file.Records.Count;
        return file;
    }

    internal static void Write(string path, LibraryFile file) =>
        HubStore.WritePrivateFile(path, stream => JsonSerializer.Serialize(stream, file, LibraryJsonContext.Default.LibraryFile));

    private void Keep(StoredRecord record)
    {
        Drop((record.Collection, record.Id));
        _records[(record.Collection, record.Id)] = record;
        Bytes += record.Weight;
    }

    private void Drop((string, string) key)
    {
        if (_records.Remove(key, out var record)) Bytes -= record.Weight;
    }

    /// <summary>The record as the hub would take it, its date limited; null when it has a newer one, or cleared the play.</summary>
    private LibraryRecord? Accept(LibraryRecord sent, (long UpdatedAt, bool Deleted)? existing, long now)
    {
        var record = IsClear(sent) ? Limited(sent, now) : IsPlay(sent) ? sent : Dated(sent, existing?.UpdatedAt, now);
        // A play cleared meanwhile that a device still sends (it was offline): gone already.
        if (IsPlay(record) && record.UpdatedAt / 1000 <= _playsCleared) return null;
        if (existing is not { } has) return record;
        // Newest wins; on a tie only a removal replaces a record (the same change sent again by another device,
        // a play both heard of, changes nothing and goes out to nobody).
        return record.UpdatedAt > has.UpdatedAt || (record.UpdatedAt == has.UpdatedAt && record.Deleted && !has.Deleted) ? record : null;
    }

    /// <summary>Whether <see cref="Apply"/> may take these: not when the library would grow past <see cref="MaxBytes"/>. Removals
    /// and a clear always may.</summary>
    public bool HasRoomFor(IEnumerable<LibraryRecord> records, long now)
    {
        var growth = 0L;
        var put = new Dictionary<(string, string), (long UpdatedAt, bool Deleted, long Weight)>();
        foreach (var sent in records)
        {
            var key = (sent.Collection, sent.Id);
            (long UpdatedAt, bool Deleted, long Weight)? existing = put.TryGetValue(key, out var before) ? before
                : _records.TryGetValue(key, out var stored) ? (stored.UpdatedAt, stored.Deleted, stored.Weight) : null;
            if (Accept(sent, existing is { } has ? (has.UpdatedAt, has.Deleted) : null, now) is not { } record) continue;
            var weight = StoredRecord.WeightOf(record is { Deleted: false, Data: { } data } ? DataBytes(data) : 0, record.Id);
            var more = weight - (existing?.Weight ?? 0);
            growth += record.Deleted || IsClear(record) ? Math.Min(0, more) : more;
            put[key] = (record.UpdatedAt, record.Deleted, weight);
        }
        return growth <= 0 || Bytes + growth <= MaxBytes;
    }

    /// <summary>Takes the records that are newer than what the hub has; returns them as stored (with revisions).</summary>
    public List<LibraryRecord> Apply(IEnumerable<LibraryRecord> records, string deviceId, long now)
    {
        var applied = new List<LibraryRecord>();
        var before = Bytes;
        foreach (var sent in records)
        {
            (long, bool)? existing = _records.TryGetValue((sent.Collection, sent.Id), out var has) ? (has.UpdatedAt, has.Deleted) : null;
            if (Accept(sent, existing, now) is not { } record) continue;
            var stored = record with
            {
                Revision = ++Revision,
                DeviceId = deviceId,
                Data = record.Deleted ? null : record.Data,
            };
            Keep(StoredRecord.From(stored));
            applied.Add(stored);
            if (!IsClear(record) || Before(record) is not { } cleared) continue;
            ClearPlays(cleared);
            if (Before(sent) is { } asSent && asSent > cleared) applied.AddRange(RemoveAhead(asSent, deviceId));
        }
        if (applied.Count > 0)
        {
            Dirty = true;
            Trim(Math.Max(MaxBytes, before));
        }
        return applied;
    }

    /// <summary>A record from a clock far ahead (or from somebody who wants to win over everything to come) gets the latest date
    /// the hub allows, a playlist's data as well. When the version the hub has is itself further ahead (from a hub before this
    /// rule), it gets one just after it. Whole seconds, as the devices compare playlists.</summary>
    private static LibraryRecord Dated(LibraryRecord record, long? existing, long now)
    {
        var latest = now + MaxAhead;
        if (record.UpdatedAt > latest)
            record = record with { UpdatedAt = Math.Min(record.UpdatedAt, existing > latest ? existing.Value + 1000 : latest / 1000 * 1000) };
        if (record is { Collection: LibraryRecords.Playlists, Deleted: false, Data: { } data }
            && PlaylistDates.Read(data, PlaylistDates.Updated) is { } updated && updated > latest && updated != record.UpdatedAt)
            record = record with { Data = PlaylistDates.With(data, (PlaylistDates.Updated, record.UpdatedAt)) };
        return record;
    }

    private static bool IsPlay(LibraryRecord record) => IsPlay((record.Collection, record.Id));
    private static bool IsPlay((string Collection, string Id) key) => key is { Collection: LibraryRecords.Plays, Id: not LibraryRecords.ClearedId };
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
        foreach (var (key, record) in _records.Where(r => IsPlay(r.Key) && !r.Value.Deleted && r.Value.UpdatedAt / 1000 <= before).ToList())
        {
            var removal = record with { Revision = ++Revision, DeviceId = deviceId, Deleted = true, Data = null };
            Keep(removal);
            removals.Add(removal.ToRecord());
        }
        return removals;
    }

    /// <summary>Drops the plays (and their removals) up to this second. The devices do the same when they get the
    /// marker, so nothing is sent for each of them.</summary>
    private void ClearPlays(long before)
    {
        if (before <= _playsCleared) return;
        _playsCleared = before;
        foreach (var key in _records.Where(r => IsPlay(r.Key) && r.Value.UpdatedAt / 1000 <= before).Select(r => r.Key).ToList()) Drop(key);
        Dirty = true;
    }

    /// <summary>Records changed after <paramref name="since"/>, oldest change first.</summary>
    public LibrarySyncResult Since(long since, int limit, int maxBytes = PageBytes)
    {
        // Past the hub's counter: the hub's library was started again, so the device gets everything.
        if (since > Revision || since < 0) since = 0;
        var newer = _records.Values.Where(r => r.Revision > since).OrderBy(r => r.Revision).ToList();
        var page = Pages(newer.Select(r => r.ToRecord()), limit, maxBytes).FirstOrDefault() ?? [];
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
    /// <summary>The smallest page a device can ask for.</summary>
    public const int LeastPageBytes = 16 * 1024;
    /// <summary>A device that asked for small pages is told of a message with more than this (<c>library.coming</c>).</summary>
    public const int ComingBytes = 64 * 1024;

    /// <summary>The size of the pieces for a device that asks for pages of <paramref name="page"/> bytes: a few steps, since every
    /// size is made anew for each put.</summary>
    public static int PieceBytes(int page) =>
        page >= PageBytes ? PageBytes : LeastPageBytes << System.Numerics.BitOperations.Log2((uint)(Math.Max(page, LeastPageBytes) / LeastPageBytes));

    /// <summary>Splits records into pages of at most <paramref name="limit"/> records and about <paramref name="maxBytes"/>.</summary>
    public static IEnumerable<List<LibraryRecord>> Pages(IEnumerable<LibraryRecord> records, int limit, int maxBytes = PageBytes)
    {
        var page = new List<LibraryRecord>();
        var bytes = 0;
        foreach (var record in records)
        {
            var size = SentBytes(record);
            if (page.Count > 0 && (page.Count >= limit || bytes + size > maxBytes))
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
    public static int SentBytes(LibraryRecord record) => JsonSerializer.SerializeToUtf8Bytes(record, HubProtocol.Json).Length + 1;

    /// <summary>The bytes of a record's data.</summary>
    public static int DataBytes(JsonElement data) => JsonMarshal.GetRawUtf8Value(data).Length;

    /// <param name="bytes">Past it the oldest removals go: they always get in, and shouldn't fill the hub.</param>
    private void Trim(long bytes)
    {
        if (_records.Count > MaxRecords)
        {
            var drop = _records.Where(r => r.Key is not (LibraryRecords.Plays, LibraryRecords.ClearedId))
                .OrderBy(r => r.Value.Deleted ? 0 : LibraryRecords.Measurements.Contains(r.Value.Collection) ? 1 : 2).ThenBy(r => r.Value.Revision)
                .Take(_records.Count - MaxRecords).Select(r => r.Key).ToList();
            foreach (var key in drop) Drop(key);
        }
        if (Bytes <= bytes) return;
        foreach (var removal in _records.Values.Where(r => r.Deleted).OrderBy(r => r.Revision).ToList())
        {
            if (Bytes <= bytes) return;
            Drop((removal.Collection, removal.Id));
        }
    }

    public void Save()
    {
        Write(_path, new LibraryFile { Id = Id, Revision = Revision, Records = _records.Values.OrderBy(r => r.Revision).ToList() });
        Dirty = false;
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LibraryFile))]
internal sealed partial class LibraryJsonContext : JsonSerializerContext;
