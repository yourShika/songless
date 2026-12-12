using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessHubKit/SharedLedger.swift: the same rules and the same file. Both run the cases in
// Tests/SonglessLogicTests/Fixtures/shared-records.json.

/// <summary>
/// One collection of <see cref="SharedRecordStore"/> on this PC: its records and removals with their times (Unix ms), and
/// which of them the hub doesn't have yet. Only the rules, no files and no clock: hub/PROTOCOL.md 7a "Further collections".
/// </summary>
public sealed class SharedLedger
{
    /// <param name="At">When it last changed, Unix ms.</param>
    /// <param name="Json">Always an object, written one way (<see cref="Canonical"/>), so equal data is equal text.</param>
    public readonly record struct Entry(long At, string Json);

    /// <summary>The hub refuses longer ids (and the whole message with them).</summary>
    public const int MaxIdLength = 256;
    /// <summary>The hub takes 512 KiB of data a record; a little less, because it counts its own way of writing it.</summary>
    public const int MaxDataBytes = 500 * 1024;
    /// <summary>A change dated further ahead of the hub's clock than this (ms) comes from a wrong clock
    /// (<see cref="CorrectDates"/>).</summary>
    public const long AheadOfHub = 5 * 60 * 1000;
    /// <summary>Times (and other numbers in records) beyond this aren't real ones: a tampered backup, a broken app. Up to it
    /// a double counts exactly, and adding to one can't overflow.</summary>
    public const long MaxTime = 9_000_000_000_000_000;

    private readonly Dictionary<string, Entry> _records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _removals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _pending = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, Entry> Records => _records;

    /// <summary>What was removed, and when: an older copy on another device doesn't bring it back.</summary>
    public IReadOnlyDictionary<string, long> Removals => _removals;

    /// <summary>The ids whose record or removal here the hub doesn't have, with the time of the version it has (0: none
    /// known).</summary>
    public IReadOnlyDictionary<string, long> Pending => _pending;

    /// <summary>The hub <see cref="Pending"/> is about: the one these records were last shared with. Null: none yet.</summary>
    public string? Hub { get; private set; }

    /// <summary>What that hub had before this PC took part in the collection, while it isn't all here: the hub's revisions up
    /// to <c>To</c>, read as far as <c>From</c>. Null: it is.</summary>
    public (long From, long To)? Missing { get; private set; }

    // MARK: Changes here

    /// <summary>Sets a record. False when it already says the same. Later than every time seen for it, so a clock that is
    /// behind doesn't lose the change.</summary>
    public bool Set(string id, string json, long now)
    {
        var has = _records.TryGetValue(id, out var entry);
        if (has && entry.Json == json) return false;
        var last = Math.Max(has ? entry.At : 0, _removals.GetValueOrDefault(id));
        Changed(id, last);
        _removals.Remove(id);
        _records[id] = new Entry(Later(last, now), json);
        return true;
    }

    /// <summary>Removes a record. False when there is none.</summary>
    public bool Remove(string id, long now)
    {
        if (!_records.Remove(id, out var entry)) return false;
        Changed(id, entry.At);
        _removals[id] = Later(entry.At, now);
        return true;
    }

    private static long Later(long than, long now) => Math.Min(Math.Max(now, than + 1), MaxTime);

    /// <summary>Not waiting to be sent before: the hub has the version from <paramref name="last"/>. (Without a hub nothing
    /// waits; <see cref="Adopt"/> sends everything.)</summary>
    private void Changed(string id, long last)
    {
        if (Hub is not null) _pending.TryAdd(id, last);
    }

    // MARK: From the hub

    /// <summary>Another device's record (or one of this PC's own, in a catch-up). The hub's rule: the later one wins, on a
    /// tie a removal; between two records of the same moment the hub kept the one it got first, which is this one. Returns
    /// whether the record here changed. One that can't be read (<paramref name="json"/> null, no real time) is left alone.</summary>
    public bool Receive(string id, long at, bool deleted, string? json)
    {
        if (id.Length == 0 || at is <= 0 or > MaxTime || (!deleted && json is null)) return false;
        var has = _records.TryGetValue(id, out var mine);
        if (has && at < mine.At)
        {
            _pending[id] = at;
            return false;
        }
        if (_removals.TryGetValue(id, out var gone) && at <= gone)
        {
            if (deleted && at == gone) _pending.Remove(id);
            else _pending[id] = at;
            return false;
        }
        _pending.Remove(id);
        if (deleted)
        {
            _removals[id] = at;
            return _records.Remove(id);
        }
        _removals.Remove(id);
        _records[id] = new Entry(at, json!);
        return !has || mine.Json != json;
    }

    /// <summary>Before records go to or come from a hub. It may have records from before this PC took part in the collection
    /// with it (a new version of Songless that knows a new collection, another hub in between): then they are
    /// <see cref="Missing"/>. Returns whether anything changed.</summary>
    /// <param name="seen">The hub's revision the usual catch-up starts from; what is newer comes with that.</param>
    public bool Adopt(string hub, long seen)
    {
        var isNew = Hub != hub;
        var before = Missing;
        if (isNew)
        {
            Hub = hub;
            Missing = (0, seen);
            SendEverything();
        }
        if (Missing is { } some) Missing = some.From < Math.Min(some.To, seen) ? (some.From, Math.Min(some.To, seen)) : null;
        return isNew || Missing != before;
    }

    /// <summary>The hub's records up to this revision were read, from where <see cref="Missing"/> started or earlier.</summary>
    public void Read(long to)
    {
        if (Missing is { } some && to > some.From) Missing = to < some.To ? (to, some.To) : null;
    }

    /// <summary>The hub lost its library (a lower revision than the one this PC saw): it gets everything again. What it has
    /// now all comes with the usual catch-up.</summary>
    public void HubStartedOver()
    {
        Missing = null;
        SendEverything();
    }

    /// <summary>After the saved file was damaged: the hub fills in what this PC lost.</summary>
    public void StartOver()
    {
        Hub = null;
        Missing = null;
        _pending.Clear();
    }

    private void SendEverything()
    {
        _pending.Clear();
        foreach (var id in _records.Keys) _pending[id] = 0;
        foreach (var id in _removals.Keys) _pending[id] = 0;
    }

    // MARK: To the hub

    /// <summary>Changes dated ahead of the hub's clock get its time, still later than the version the hub has: otherwise
    /// they would win over everyone's later changes for as long as the clock was ahead.</summary>
    public void CorrectDates(long hubNow)
    {
        hubNow = Math.Min(hubNow, MaxTime);
        foreach (var (id, last) in _pending)
        {
            var corrected = Math.Max(hubNow, last + 1);
            if (_records.TryGetValue(id, out var entry))
            {
                if (entry.At > hubNow + AheadOfHub && corrected < entry.At) _records[id] = entry with { At = corrected };
            }
            else if (_removals.TryGetValue(id, out var at) && at > hubNow + AheadOfHub && corrected < at) _removals[id] = corrected;
        }
    }

    /// <summary>What the hub doesn't have, the oldest change first; <c>Json</c> null for a removal.</summary>
    public IEnumerable<(string Id, long At, string? Json)> ToSend()
    {
        var list = new List<(string Id, long At, string? Json)>(_pending.Count);
        foreach (var id in _pending.Keys)
        {
            if (_records.TryGetValue(id, out var entry)) list.Add((id, entry.At, entry.Json));
            else if (_removals.TryGetValue(id, out var at)) list.Add((id, at, null));
        }
        list.Sort((a, b) => a.At != b.At ? a.At.CompareTo(b.At) : string.CompareOrdinal(a.Id, b.Id));
        return list;
    }

    /// <summary>The hub took the version from <paramref name="at"/>. One changed here meanwhile still waits.</summary>
    public void Sent(string id, long at)
    {
        if (!_pending.TryGetValue(id, out var last)) return;
        var mine = _records.TryGetValue(id, out var entry) ? entry.At : _removals.GetValueOrDefault(id);
        if (mine <= at) _pending.Remove(id);
        else _pending[id] = Math.Max(last, at);
    }

    // MARK: Limits

    /// <summary>Over <paramref name="cap"/> the oldest records go (not as removals: other devices keep theirs), and the
    /// oldest of more than <paramref name="maxRemovals"/> removals are forgotten. Returns the records that went.</summary>
    public IReadOnlyList<string> Trim(int? cap, int maxRemovals)
    {
        IReadOnlyList<string> gone = [];
        if (cap is { } limit && _records.Count > limit)
        {
            gone = Oldest(_records.Select(p => (p.Key, p.Value.At)), _records.Count - limit);
            foreach (var id in gone)
            {
                _records.Remove(id);
                _pending.Remove(id);
            }
        }
        if (_removals.Count > maxRemovals)
        {
            foreach (var id in Oldest(_removals.Select(p => (p.Key, p.Value)), _removals.Count - maxRemovals))
            {
                _removals.Remove(id);
                _pending.Remove(id);
            }
        }
        return gone;
    }

    private static List<string> Oldest(IEnumerable<(string Id, long At)> times, int count)
    {
        if (count == 1) return [times.MinBy(t => t, Comparer<(string Id, long At)>.Create(ByAge)).Id];
        var all = times.ToList();
        all.Sort(ByAge);
        return [.. all.Take(count).Select(t => t.Id)];
    }

    private static int ByAge((string Id, long At) a, (string Id, long At) b) => a.At != b.At ? a.At.CompareTo(b.At) : string.CompareOrdinal(a.Id, b.Id);

    // MARK: JSON

    private static readonly JsonWriterOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>An object as text with its keys sorted and whole numbers written as such (the iPhone keeps every number as
    /// a Double). Null for anything else.</summary>
    public static string? Canonical(JsonNode? data)
    {
        if (data is not JsonObject) return null;
        try
        {
            using var document = JsonDocument.Parse(data.ToJsonString());
            return Canonical(document.RootElement);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <inheritdoc cref="Canonical(JsonNode?)"/>
    public static string? Canonical(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, Relaxed)) Write(data, writer);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Write(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(property.Value, writer);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray()) Write(item, writer);
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var whole)) writer.WriteNumberValue(whole);
                else if (element.TryGetDouble(out var d) && double.IsFinite(d))
                {
                    if (Math.Floor(d) == d && Math.Abs(d) < 9e15) writer.WriteNumberValue((long)d);
                    else writer.WriteNumberValue(d);
                }
                else element.WriteTo(writer);
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    // MARK: The file

    // { "version": 1, "hub"?, "missing"?: { "from", "to" }, "records": { id: { "at", "data" } }, "removed": { id: at },
    // "pending": { id: at } }, the same on both apps.

    /// <summary>Throws when the bytes aren't a collection's file; a record that can't be read is left out and counted.</summary>
    public static (SharedLedger Ledger, int Skipped) Decode(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Object)
            throw new JsonException("no records");
        var ledger = new SharedLedger();
        var skipped = 0;
        foreach (var property in records.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("at", out var time) && Time(time) is > 0 and var at
                && property.Value.TryGetProperty("data", out var data) && Canonical(data) is { } json) ledger._records[property.Name] = new Entry(at, json);
            else skipped++;
        }
        if (root.TryGetProperty("hub", out var hub) && hub.ValueKind == JsonValueKind.String) ledger.Hub = hub.GetString();
        if (ledger.Hub is not null && root.TryGetProperty("missing", out var missing) && missing.ValueKind == JsonValueKind.Object
            && missing.TryGetProperty("from", out var from) && Time(from) is { } start && missing.TryGetProperty("to", out var to) && Time(to) is { } end)
            ledger.Missing = (start, end);
        foreach (var (id, at) in Times(root, "removed"))
            if (!ledger._records.ContainsKey(id)) ledger._removals[id] = at;
        foreach (var (id, at) in Times(root, "pending"))
            if (ledger._records.ContainsKey(id) || ledger._removals.ContainsKey(id)) ledger._pending[id] = at;
        return (ledger, skipped);
    }

    private static long? Time(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && Math.Abs(d) <= MaxTime ? (long)d : null;

    private static IEnumerable<(string Id, long At)> Times(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var times) || times.ValueKind != JsonValueKind.Object) yield break;
        foreach (var property in times.EnumerateObject())
            if (Time(property.Value) is { } at) yield return (property.Name, at);
    }

    /// <summary>What to write, taken on the UI thread; <see cref="Snapshot.Encode"/> runs anywhere.</summary>
    public Snapshot Copy() => new(Hub, Missing, [.. _records], [.. _removals], [.. _pending]);

    public sealed record Snapshot(string? Hub, (long From, long To)? Missing, KeyValuePair<string, Entry>[] Records, KeyValuePair<string, long>[] Removals,
        KeyValuePair<string, long>[] Pending)
    {
        public byte[] Encode()
        {
            var buffer = new System.Buffers.ArrayBufferWriter<byte>(1024 + Records.Length * 200);
            using (var writer = new Utf8JsonWriter(buffer, Relaxed))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", 1);
                if (Hub is not null) writer.WriteString("hub", Hub);
                if (Missing is { } missing)
                {
                    writer.WriteStartObject("missing");
                    writer.WriteNumber("from", missing.From);
                    writer.WriteNumber("to", missing.To);
                    writer.WriteEndObject();
                }
                writer.WriteStartObject("records");
                foreach (var (id, entry) in Records)
                {
                    writer.WriteStartObject(id);
                    writer.WriteNumber("at", entry.At);
                    writer.WritePropertyName("data");
                    writer.WriteRawValue(entry.Json, skipInputValidation: true);
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
                WriteTimes(writer, "removed", Removals);
                WriteTimes(writer, "pending", Pending);
                writer.WriteEndObject();
            }
            return buffer.WrittenSpan.ToArray();
        }

        private static void WriteTimes(Utf8JsonWriter writer, string name, KeyValuePair<string, long>[] times)
        {
            writer.WriteStartObject(name);
            foreach (var (id, at) in times) writer.WriteNumber(id, at);
            writer.WriteEndObject();
        }
    }
}
