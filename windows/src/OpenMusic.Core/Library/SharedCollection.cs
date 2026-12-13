using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessHubKit/SharedCollection.swift: the same rules; names, caps and flags of the collections are the same too.

/// <summary>What happens to a new record when a collection is full.</summary>
public enum WhenFull
{
    /// <summary>The oldest one makes room (other devices keep theirs). For what Songless collects by itself.</summary>
    DropOldest,
    /// <summary>It isn't taken. For what the listener made, which must not go by itself; another device's records still
    /// come in.</summary>
    Refuse,
}

/// <summary>A <see cref="SharedSpec{T}"/> of any record type, for the list of all collections.</summary>
/// <param name="Name">At most 32 characters, the same on both apps.</param>
/// <param name="IsAutomatic">Songless writes these by itself while music plays (found songs, measurements): in a Private
/// Session nothing is written, except by hand (<c>byHand</c>).</param>
public abstract record SharedSpec(string Name, int Cap, WhenFull WhenFull, bool IsAutomatic, bool IsInBackup)
{
    /// <summary>Many and never urgent (measurements): sent last, a few at a time, and only while the hub is reached over the
    /// local network (<see cref="SharedRecordStore.SendBulkAsync"/>).</summary>
    public bool IsBulk { get; init; }

    internal abstract SharedCollection Make(SharedRecordStore store, string? path);
}

/// <summary>Declares a collection of <see cref="SharedRecordStore"/>: its name on the hub, the type of its records and its
/// rules. Every collection is listed in <see cref="SharedRecordStore.Declared"/>, so its records are taken from the hub and
/// from a backup whether the feature was used yet or not.</summary>
/// <param name="Type">From a source-generated context with <c>WhenWritingNull</c> and camelCase names (the iPhone's
/// Codable leaves unset fields out too).</param>
public sealed record SharedSpec<T>(string Name, JsonTypeInfo<T> Type, int Cap, WhenFull WhenFull = WhenFull.DropOldest, bool IsAutomatic = false,
    bool IsInBackup = true) : SharedSpec(Name, Cap, WhenFull, IsAutomatic, IsInBackup) where T : class
{
    internal override SharedCollection Make(SharedRecordStore store, string? path) => new SharedCollection<T>(this, store, path);
}

/// <summary>What became of a write.</summary>
public enum SharedWrite
{
    Saved,
    /// <summary>The record already said the same.</summary>
    Unchanged,
    /// <summary>The collection is full and takes no new ones (<see cref="WhenFull.Refuse"/>).</summary>
    Full,
    /// <summary>Songless would have written it by itself during a Private Session.</summary>
    Paused,
    /// <summary>Its id or its data is larger than the hub takes, or it couldn't be written as a JSON object.</summary>
    Invalid,
}

public static class SharedWriteExtensions
{
    /// <summary>The record is as asked.</summary>
    public static bool IsDone(this SharedWrite write) => write is SharedWrite.Saved or SharedWrite.Unchanged;
}

/// <summary>The records that changed at once.</summary>
/// <param name="IsRemote">They came from another device (through the hub).</param>
public sealed record SharedChange(IReadOnlySet<string> Ids, bool IsRemote);

/// <summary>A collection without its record type, as the hub sync and the backup use it.</summary>
public abstract class SharedCollection
{
    private readonly SharedSpec _spec;
    private Task<(SharedLedger Ledger, object Decoded)>? _loading;
    private SharedLedger _ledger = new();

    private protected SharedCollection(SharedSpec spec, SharedRecordStore store, string? path)
    {
        _spec = spec;
        Store = store;
        if (path is null) return;
        File = JsonFileStore<SharedLedger>.Lenient(path, SharedLedger.Decode);
    }

    /// <summary>Reads and decodes the file off the UI thread from the start; the first use waits for what is left of it.</summary>
    private protected void StartLoading()
    {
        if (File is not { } file) return;
        _loading = Task.Run(() =>
        {
            var ledger = file.Load() ?? new SharedLedger();
            if (file.Problem is not null) ledger.StartOver();
            return (ledger, DecodeAll(ledger));
        });
    }

    private protected SharedRecordStore Store { get; }

    /// <summary>Its file; null keeps it in memory.</summary>
    internal JsonFileStore<SharedLedger>? File { get; }

    internal SharedLedger Ledger
    {
        get
        {
            if (_loading is not { } loading) return _ledger;
            _loading = null;
            (_ledger, var decoded) = loading.GetAwaiter().GetResult();
            Take(decoded);
            // A file read in part (or from its last good version) is written back, so the next start doesn't tell again.
            if (File!.Problem is { SavesBlocked: false }) Store.Touched(this);
            return _ledger;
        }
    }

    public string Name => _spec.Name;
    public int Cap => _spec.Cap;
    public bool IsInBackup => _spec.IsInBackup;
    internal bool IsBulk => _spec.IsBulk;
    private protected bool IsAutomatic => _spec.IsAutomatic;
    private protected bool RefusesWhenFull => _spec.WhenFull == WhenFull.Refuse;

    /// <summary>What went wrong reading the file at launch, for a notice.</summary>
    public JsonFileProblem? Problem => Ledger is null ? null : File?.Problem;

    /// <summary>Raised after every change, with the ids.</summary>
    public event Action<SharedChange>? Changed;

    /// <summary>How many records there are.</summary>
    public int Count => Ledger.Records.Count;

    public bool Contains(string id) => Ledger.Records.ContainsKey(id);

    /// <summary>Every record's id.</summary>
    public IReadOnlyList<string> Ids => [.. Ledger.Records.Keys];

    /// <summary>When a record last changed (Unix ms). Null: there is none.</summary>
    public long? ChangedAt(string id) => Ledger.Records.TryGetValue(id, out var entry) ? entry.At : null;

    /// <summary>When a record was removed, here or on another device (Unix ms). Null: never, or it is back.</summary>
    public long? RemovedAt(string id) => Ledger.Removals.TryGetValue(id, out var at) ? at : null;

    /// <summary>Removes a record here and on every device. False when there is none.</summary>
    public bool Remove(string id) => Remove([id]) == 1;

    /// <summary>Removes records, as one change. Returns how many there were.</summary>
    public int Remove(IEnumerable<string> ids)
    {
        var ledger = Ledger;
        var now = Store.Now();
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
            if (ledger.Remove(id, now)) changed.Add(id);
        var count = changed.Count;
        Finish(changed, remote: false);
        return count;
    }

    private const long Month = 30 * 86_400_000L;

    /// <summary>Full, and a new record is wanted (<see cref="WhenFull.Refuse"/>): records of things that don't exist anymore
    /// make room. A record whose thing just isn't here goes only after a month without a change: it may still come from
    /// another device.</summary>
    /// <param name="here">The ids of what there is, with what can still be brought back.</param>
    /// <param name="gone">The ids of what was deleted.</param>
    /// <returns>Whether there is room for another.</returns>
    public bool MakeRoom(IReadOnlySet<string> here, IReadOnlySet<string> gone)
    {
        if (Count < Cap) return true;
        var old = Store.Now() - Month;
        Remove([.. Ledger.Records.Where(r => !here.Contains(r.Key) && (gone.Contains(r.Key) || r.Value.At < old)).Select(r => r.Key)]);
        return Count < Cap;
    }

    /// <summary>The collection as a backup keeps it: the data (JSON) by id.</summary>
    internal Dictionary<string, string> Backup() => Ledger.Records.ToDictionary(p => p.Key, p => p.Value.Json, StringComparer.Ordinal);

    /// <summary>Records from a backup join the ones here; the backup's wins for the same id. What that changes counts as
    /// changed now, so the hub gives it to the other devices instead of bringing its own version back. Returns how many
    /// changed.</summary>
    internal int Restore(IReadOnlyDictionary<string, string> records)
    {
        var ledger = Ledger;
        var now = Store.Now();
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, json) in records)
            if (Fits(id, json) && ledger.Set(id, json, now)) changed.Add(id);
        var count = changed.Count;
        Finish(changed, remote: false);
        return count;
    }

    /// <summary>Records from the hub.</summary>
    internal void Receive(IEnumerable<SharedRecord> records)
    {
        var ledger = Ledger;
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records)
            if (ledger.Receive(record.Id, record.UpdatedAt, record.Deleted, record.Deleted ? null : SharedLedger.Canonical(record.Data))) changed.Add(record.Id);
        Finish(changed, remote: true);
    }

    private protected void Finish(HashSet<string> changed, bool remote)
    {
        changed.UnionWith(Ledger.Trim(RefusesWhenFull ? null : Cap, Math.Max(1000, Cap)));
        // Even without a change to see, the hub sync may have moved times: they are saved.
        if (remote || changed.Count > 0) Store.Touched(this);
        if (changed.Count == 0) return;
        Forget(changed);
        var change = new SharedChange(changed, remote);
        if (!remote)
        {
            Changed?.Invoke(change);
            Store.RaiseLocalChanged();
            return;
        }
        // The records are here now. Whoever can't take one of them doesn't keep the rest of the library from coming.
        foreach (var listener in (Changed?.GetInvocationList() ?? []).Cast<Action<SharedChange>>())
        {
            try
            {
                listener(change);
            }
            catch (Exception e)
            {
                Store.RaiseListenerFailed(Name, e);
            }
        }
    }

    private protected static bool Fits(string id, string json) =>
        id.Length is > 0 and <= SharedLedger.MaxIdLength && Encoding.UTF8.GetByteCount(json) <= SharedLedger.MaxDataBytes;

    // The typed side's cache. DecodeAll runs off the UI thread.
    private protected abstract object DecodeAll(SharedLedger ledger);
    private protected abstract void Take(object decoded);
    private protected abstract void Forget(IEnumerable<string> ids);
}

/// <summary>
/// A collection's records, read and written as <typeparamref name="T"/>. From <see cref="SharedRecordStore.Get{T}"/>.
/// <para>A record's data may hold fields this version doesn't know (from a newer one on another device): writing the record
/// keeps them. A record this version can't read at all isn't in <see cref="All"/> and <see cref="Get"/>, but stays and is
/// shared on.</para>
/// Single-threaded: use from the UI thread, like the stores.
/// </summary>
public sealed class SharedCollection<T> : SharedCollection where T : class
{
    private readonly JsonTypeInfo<T> _type;
    /// <summary>Null: can't be read.</summary>
    private Dictionary<string, T?> _decoded = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, T>? _all;

    internal SharedCollection(SharedSpec<T> spec, SharedRecordStore store, string? path) : base(spec, store, path)
    {
        _type = spec.Type;
        StartLoading();
    }

    /// <summary>The record, or null when there is none (or this version can't read it).</summary>
    public T? Get(string id)
    {
        var ledger = Ledger;
        if (_decoded.TryGetValue(id, out var known)) return known;
        if (!ledger.Records.TryGetValue(id, out var entry)) return null;
        return _decoded[id] = Decode(entry.Json);
    }

    /// <summary>Every record, by id (a new dictionary after every change).</summary>
    public IReadOnlyDictionary<string, T> All
    {
        get
        {
            var ledger = Ledger;
            if (_all is { } all) return all;
            var list = new Dictionary<string, T>(ledger.Records.Count, StringComparer.Ordinal);
            foreach (var id in ledger.Records.Keys)
                if (Get(id) is { } value) list[id] = value;
            return _all = list;
        }
    }

    /// <summary>Writes a record here and on every device.</summary>
    /// <param name="byHand">The listener did this, so it counts in a Private Session too
    /// (<see cref="SharedSpec.IsAutomatic"/>).</param>
    public SharedWrite Set(string id, T value, bool byHand = false) => Set([KeyValuePair.Create(id, value)], byHand)[id];

    /// <summary>Writes records as one change. Returns what became of each.</summary>
    public IReadOnlyDictionary<string, SharedWrite> Set(IEnumerable<KeyValuePair<string, T>> values, bool byHand = false)
    {
        var ledger = Ledger;
        var paused = IsAutomatic && !byHand && Store.IsPrivate();
        var now = Store.Now();
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var result = new Dictionary<string, SharedWrite>(StringComparer.Ordinal);
        foreach (var (id, value) in values)
        {
            if (paused) result[id] = SharedWrite.Paused;
            else if (Merged(id, value) is not { } json || !Fits(id, json)) result[id] = SharedWrite.Invalid;
            else if (RefusesWhenFull && !ledger.Records.ContainsKey(id) && ledger.Records.Count >= Cap) result[id] = SharedWrite.Full;
            else if (!ledger.Set(id, json, now)) result[id] = SharedWrite.Unchanged;
            else
            {
                result[id] = SharedWrite.Saved;
                changed.Add(id);
            }
        }
        Finish(changed, remote: false);
        return result;
    }

    /// <summary>Changes kept elsewhere on this device, each with the time it was made (Unix ms; a null value is a removal):
    /// the ones later than what is known of the record here are taken, with that time. Returns the ids that changed.</summary>
    public IReadOnlySet<string> Take(IEnumerable<(string Id, T? Value, long At)> changes)
    {
        var ledger = Ledger;
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, value, at) in changes)
        {
            var has = ledger.Records.TryGetValue(id, out var entry);
            if (at is <= 0 or > SharedLedger.MaxTime || at <= Math.Max(has ? entry.At : 0, ledger.Removals.GetValueOrDefault(id))) continue;
            if (value is null ? ledger.Remove(id, at)
                : (has || !RefusesWhenFull || ledger.Records.Count < Cap) && Merged(id, value) is { } json && Fits(id, json) && ledger.Set(id, json, at)) changed.Add(id);
        }
        var told = changed.ToHashSet(StringComparer.Ordinal);
        Finish(changed, remote: false);
        return told;
    }

    /// <summary>The value as JSON, with the fields of the record here that this version doesn't know.</summary>
    private string? Merged(string id, T value)
    {
        if (Encode(value) is not { } data) return null;
        if (Ledger.Records.TryGetValue(id, out var entry) && Get(id) is { } known && Encode(known) is { } knownData)
        {
            using var old = JsonDocument.Parse(entry.Json);
            foreach (var field in old.RootElement.EnumerateObject())
                if (!knownData.ContainsKey(field.Name) && !data.ContainsKey(field.Name)) data[field.Name] = JsonNode.Parse(field.Value.GetRawText());
        }
        return SharedLedger.Canonical(data);
    }

    private JsonObject? Encode(T value)
    {
        if (JsonSerializer.SerializeToNode(value, _type) is not JsonObject data) return null;
        foreach (var unset in data.Where(p => p.Value is null).Select(p => p.Key).ToList()) data.Remove(unset);
        return data;
    }

    private T? Decode(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, _type);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            return null;
        }
    }

    private protected override object DecodeAll(SharedLedger ledger) =>
        ledger.Records.ToDictionary(p => p.Key, p => Decode(p.Value.Json), StringComparer.Ordinal);

    private protected override void Take(object decoded) => _decoded = (Dictionary<string, T?>)decoded;

    private protected override void Forget(IEnumerable<string> ids)
    {
        foreach (var id in ids) _decoded.Remove(id);
        _all = null;
    }
}
