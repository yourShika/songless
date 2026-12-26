using System.Buffers;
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
    /// <summary>The revision at which the last <see cref="LibraryStore.LogFile"/> begins whose records are all in here.</summary>
    public long? Log { get; set; }
    public List<StoredRecord> Records { get; set; } = [];
    /// <summary>How many records <see cref="LibraryStore.Read(Stream)"/> left out, because no device could get them.</summary>
    [JsonIgnore]
    public int Skipped { get; set; }
}

/// <summary>
/// <c>library.json</c>: the records every device shares, newest change wins. Not thread-safe: the engine calls it
/// under its lock. Saved at most every few seconds by the engine (and on shutdown); until then what it took is in
/// <c>library.log</c>, so a hub that is killed has everything it confirmed.
/// </summary>
internal sealed class LibraryStore
{
    public const string FileName = "library.json";
    /// <summary>The records taken since <see cref="FileName"/> was written (<see cref="WriteDown"/>), as JSON values one after the other.
    /// The first is that file without its records, which says what they belong to.</summary>
    public const string LogFile = "library.log";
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

    private readonly string _path, _logPath;
    /// <summary>How far the log is good; -1 when something is missing from it.</summary>
    private long _logged;
    /// <summary>The revision in <see cref="FileName"/>.</summary>
    private long _savedRevision;
    /// <summary>The revision at which the log on the disk begins (<see cref="LibraryFile.Log"/>).</summary>
    private long? _logStart;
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

    private LibraryStore(string directory) => (_path, _logPath) = (Path.Combine(directory, FileName), Path.Combine(directory, LogFile));

    /// <summary>Where a <c>library.json</c> that couldn't be read was put (<c>library.broken-&lt;time&gt;.json</c>); null when
    /// there was none.</summary>
    public string? SetAside { get; private set; }

    /// <summary>How many records of the file were left out (<see cref="LibraryFile.Skipped"/>).</summary>
    public int Skipped { get; private set; }

    /// <param name="now">Unix ms.</param>
    public static LibraryStore Open(string directory, long now)
    {
        // A new library is saved at once, so that it keeps its id; and one with a log, which is then done with.
        var store = new LibraryStore(directory);
        store.Dirty = !File.Exists(store._path) || File.Exists(store._logPath);
        if (File.Exists(store._path))
        {
            LibraryFile file;
            try
            {
                file = Read(store._path);
                store._savedRevision = file.Revision;
                store._logged = AddLog(file, store._logPath);
                store._logStart = file.Log;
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

    /// <summary>A folder's library with what its log adds.</summary>
    internal static LibraryFile ReadWithLog(string directory)
    {
        var file = Read(Path.Combine(directory, FileName));
        AddLog(file, Path.Combine(directory, LogFile));
        return file;
    }

    /// <summary>Adds the log's records to the library it belongs to. One that the library already has (killed before the log was
    /// deleted) is done with. One that belongs to another state of it, or couldn't be
    /// written (<see cref="WriteDown"/>), says that something confirmed may be missing: then the library loses its id, and with a new one
    /// every device compares everything (PROTOCOL.md 7a, "A library that was started again").</summary>
    /// <returns>How far the log is good. What comes after broke off while it was written, so nobody was told of it.</returns>
    private static long AddLog(LibraryFile file, string path)
    {
        if (!File.Exists(path)) return 0;
        var good = 0L;
        try
        {
            var reader = new Utf8JsonReader(File.ReadAllBytes(path), new JsonReaderOptions { AllowMultipleValues = true });
            if (reader.Read() && JsonSerializer.Deserialize(ref reader, LibraryJsonContext.Default.LibraryFile) is { Id.Length: > 0 } start
                && start.Id == file.Id && (start.Revision == file.Revision || start.Revision == file.Log))
            {
                if (start.Revision != file.Revision) return 0;
                file.Log = start.Revision;
                good = reader.BytesConsumed;
                while (reader.Read() && JsonSerializer.Deserialize(ref reader, LibraryJsonContext.Default.StoredRecord) is { } record)
                {
                    file.Records.Add(record);
                    file.Revision = record.Revision;
                    good = reader.BytesConsumed;
                }
            }
        }
        catch (JsonException)
        {
            // It broke off here.
        }
        if (good == 0) file.Id = null;
        return good;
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

    /// <summary>Puts what <see cref="Apply"/> took on the disk. Before anybody hears of it: a device doesn't send again what was
    /// confirmed, and one that saw a revision never asks for it again. If it can't be written, the log is left empty until the next
    /// <see cref="Save"/> (<see cref="AddLog"/>); so is one that got as large as a library, because the saves fail. If it throws, the
    /// log may not even be empty (somebody else holds it) and look whole: then only a <see cref="Save"/> helps.</summary>
    public void WriteDown(IEnumerable<LibraryRecord> applied)
    {
        var from = _logged;
        _logged = -1;
        // Without a buffer: what it can't write it would try again when it closes.
        using var stream = HubStore.OpenPrivateFile(_logPath, FileMode.OpenOrCreate, bufferSize: 0);
        try
        {
            if (from is < 0 or > MaxBytes) return;
            var text = new ArrayBufferWriter<byte>();
            if (from == 0) text.Write(JsonSerializer.SerializeToUtf8Bytes(new LibraryFile { Id = Id, Revision = _savedRevision }, LibraryJsonContext.Default.LibraryFile));
            foreach (var record in applied) text.Write(JsonSerializer.SerializeToUtf8Bytes(StoredRecord.From(record), LibraryJsonContext.Default.StoredRecord));
            if (from == 0) _logStart = _savedRevision;
            stream.SetLength(from);
            stream.Position = from;
            stream.Write(text.WrittenSpan);
            stream.Flush(flushToDisk: true);
            _logged = stream.Position;
        }
        finally
        {
            if (_logged < 0) stream.SetLength(0);
        }
    }

    public void Save()
    {
        Write(_path, new LibraryFile { Id = Id, Revision = Revision, Log = _logStart, Records = _records.Values.OrderBy(r => r.Revision).ToList() });
        (_savedRevision, _logged, Dirty) = (Revision, 0, false);
        try
        {
            File.Delete(_logPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Somebody holds it. The library says that it has what is in there.
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LibraryFile))]
internal sealed partial class LibraryJsonContext : JsonSerializerContext;
