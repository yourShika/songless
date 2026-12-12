using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// A song's own tempo and its own start and end. Port of Sources/SonglessLogic/SongAdjustments.swift, the same rules,
// numbers and JSON; both are checked with the same cases (SongAdjustmentTests).

/// <summary>How fast a song plays, and whether its pitch stays (practising, rapping along) or goes with it (slowed, sped
/// up).</summary>
public sealed record SongTempo
{
    public const double MinRate = 0.5;
    public const double MaxRate = 2;
    /// <summary>What the slider and the buttons move by.</summary>
    public const double Step = 0.05;
    public static SongTempo Normal { get; } = new();

    public SongTempo(double rate = 1, bool keepPitch = true)
    {
        Rate = Clamped(rate);
        KeepPitch = keepPitch;
    }

    public double Rate { get; }
    public bool KeepPitch { get; init; }

    /// <summary>Within the range, in hundredths; 1 for anything that isn't a number.</summary>
    public static double Clamped(double rate) =>
        double.IsFinite(rate) ? Math.Round(Math.Clamp(rate, MinRate, MaxRate) * 100, MidpointRounding.AwayFromZero) / 100 : 1;

    /// <summary>At 1x there is nothing to hear of it, whatever the pitch is set to.</summary>
    public bool IsNormal => Rate == 1;

    /// <summary>The next step up or down, on the grid of <see cref="Step"/>.</summary>
    public SongTempo Moved(int steps) => new((Math.Round(Rate / Step, MidpointRounding.AwayFromZero) + steps) * Step, KeepPitch);
}

/// <summary>Where a song starts and ends for the listener, in ms; either may be missing.</summary>
public sealed record SongTrim
{
    public static SongTrim None { get; } = new();
    /// <summary>What has to be left between the two, seconds.</summary>
    public const double MinLength = 5;

    public SongTrim(int? startMs = null, int? endMs = null)
    {
        StartMs = startMs > 0 ? startMs : null;
        EndMs = endMs > 0 ? endMs : null;
    }

    public int? StartMs { get; }
    public int? EndMs { get; }

    public static SongTrim Of(double? start, double? end) => new(Ms(start), Ms(end));
    private static int? Ms(double? seconds) => seconds is { } s ? (int)Math.Round(s * 1000, MidpointRounding.AwayFromZero) : null;

    public bool IsEmpty => StartMs is null && EndMs is null;
    public double? Start => StartMs / 1000.0;
    public double? End => EndMs / 1000.0;

    /// <summary>What of it holds for a song of <paramref name="length"/> seconds (null: not known yet): a start or an end at
    /// or past the song's end (another cut of it plays), and an end that leaves less than <see cref="MinLength"/>, count
    /// as none.</summary>
    public SongTrim FittedTo(double? length)
    {
        if (IsEmpty) return this;
        double? start = Start, end = End;
        if (start > length - MinLength) start = null;
        if (end > length - 0.05) end = null;
        if (end - (start ?? 0) < MinLength - 0.001) end = null;
        return Of(start, end);
    }

    /// <summary>The start moved to <paramref name="seconds"/>, as far before the end (its own, else the song's) as
    /// <see cref="MinLength"/> allows. 0: none.</summary>
    public SongTrim WithStart(double seconds, double? length)
    {
        var start = Math.Max(0, seconds);
        if ((End ?? length) is { } last) start = Math.Max(0, Math.Min(start, last - MinLength));
        return Of(start < 0.05 ? null : start, End);
    }

    /// <summary>"Start here": from <paramref name="seconds"/> on; an end that comes before there (or right after) goes.</summary>
    public SongTrim StartingHere(double seconds, double? length) =>
        (End < seconds + MinLength ? new SongTrim(StartMs) : this).WithStart(seconds, length);

    /// <summary>"End here": up to <paramref name="seconds"/>; a start that comes after there (or right before) goes.</summary>
    public SongTrim EndingHere(double seconds, double? length) =>
        (Start > seconds - MinLength ? new SongTrim(null, EndMs) : this).WithEnd(seconds, length);

    /// <summary>The end moved to <paramref name="seconds"/>, at least <see cref="MinLength"/> after the start. At the song's
    /// end: none.</summary>
    public SongTrim WithEnd(double seconds, double? length)
    {
        var end = Math.Max((Start ?? 0) + MinLength, seconds);
        return Of(Start, end >= length - 0.05 ? null : end);
    }
}

/// <summary>What the engine does to one song: nothing (<see cref="None"/>) unless the listener asked for it.</summary>
/// <param name="Trim">Where it begins when it's played from its start, and where it ends (fitted to its length with
/// <see cref="SongTrim.FittedTo"/> once that is known).</param>
public sealed record SongAdjustment(SongTempo Tempo, SongTrim Trim)
{
    public static SongAdjustment None { get; } = new(SongTempo.Normal, SongTrim.None);
}

/// <summary>One small thing remembered per song (its tempo, its start and end), with the time of each change and of each
/// removal (unix ms), so that the hub's sync can join in: the newest change wins there, a removal included.
/// <para>JSON: <c>{"version":1,"records":{"&lt;song id&gt;":{"at":ms,"data":{…}}},"removed":{"&lt;song id&gt;":ms}}</c>,
/// the same on both apps.</para></summary>
public sealed class SongRecords<T> where T : class
{
    public sealed record Entry([property: JsonPropertyName("at")] long At, [property: JsonPropertyName("data")] T Data);

    /// <summary>So many songs are remembered; over that the ones changed longest ago go (not as removals).</summary>
    public const int Cap = 5000;
    private const int MaxRemoved = 2000;

    private readonly Dictionary<string, Entry> _records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _removed = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, Entry> Records => _records;
    public IReadOnlyDictionary<string, long> Removed => _removed;
    public T? this[string id] => _records.GetValueOrDefault(id)?.Data;

    public SongRecords<T> Copy()
    {
        var copy = new SongRecords<T>();
        foreach (var (id, entry) in _records) copy._records[id] = entry;
        foreach (var (id, at) in _removed) copy._removed[id] = at;
        return copy;
    }

    /// <summary>Sets or (null) removes a song's value. Always later than what was known of the song, so a clock that is
    /// behind doesn't lose the change. False when it already says the same.</summary>
    public bool Set(string id, T? value, long now)
    {
        var last = Math.Max(_records.GetValueOrDefault(id)?.At ?? 0, _removed.GetValueOrDefault(id));
        if (value is not null)
        {
            if (value.Equals(this[id])) return false;
            _records[id] = new Entry(Math.Max(now, last + 1), value);
            _removed.Remove(id);
            if (_records.Count > Cap) _records.Remove(_records.MinBy(r => r.Value.At).Key);
            return true;
        }
        if (!_records.Remove(id)) return false;
        _removed[id] = Math.Max(now, last + 1);
        if (_removed.Count > MaxRemoved) _removed.Remove(_removed.MinBy(r => r.Value).Key);
        return true;
    }

    /// <summary>Takes these as they are, with their times (the hub's collection settled which change counts). False when no
    /// song's value changed.</summary>
    public bool Take(IReadOnlyDictionary<string, Entry> records, IReadOnlyDictionary<string, long> removed)
    {
        var changed = false;
        foreach (var (id, entry) in records)
        {
            changed |= !EqualityComparer<T>.Default.Equals(this[id], entry.Data);
            _records[id] = entry;
            _removed.Remove(id);
        }
        foreach (var (id, at) in removed)
        {
            changed |= _records.Remove(id);
            _removed[id] = at;
        }
        foreach (var old in _records.OrderBy(r => r.Value.At).Take(_records.Count - Cap).Select(r => r.Key).ToList()) _records.Remove(old);
        foreach (var old in _removed.OrderBy(r => r.Value).Take(_removed.Count - MaxRemoved).Select(r => r.Key).ToList()) _removed.Remove(old);
        return changed;
    }

    /// <summary>The file's bytes. <paramref name="write"/> writes one value as a JSON object.</summary>
    public byte[] Encode(Action<Utf8JsonWriter, T> write)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteStartObject("records");
            foreach (var (id, entry) in _records)
            {
                json.WriteStartObject(id);
                json.WriteNumber("at", entry.At);
                json.WritePropertyName("data");
                write(json, entry.Data);
                json.WriteEndObject();
            }
            json.WriteEndObject();
            json.WriteStartObject("removed");
            foreach (var (id, at) in _removed) json.WriteNumber(id, at);
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    /// <summary>Reads a file; entries that can't be read (<paramref name="read"/> gives null) are left out. Throws when it
    /// isn't such a file.</summary>
    public static SongRecords<T> Decode(byte[] bytes, Func<JsonElement, T?> read)
    {
        using var json = JsonDocument.Parse(bytes);
        var all = new SongRecords<T>();
        if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("records", out var records)
            || records.ValueKind != JsonValueKind.Object) throw new JsonException("Not a file of songs.");
        foreach (var record in records.EnumerateObject())
        {
            if (record.Value.ValueKind == JsonValueKind.Object && record.Value.TryGetProperty("at", out var at) && at.TryGetNumber(out var time)
                && record.Value.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && read(data) is { } value)
                all._records[record.Name] = new Entry(time, value);
        }
        if (json.RootElement.TryGetProperty("removed", out var removed) && removed.ValueKind == JsonValueKind.Object)
        {
            foreach (var gone in removed.EnumerateObject())
            {
                if (!all._records.ContainsKey(gone.Name) && gone.Value.TryGetNumber(out var at)) all._removed[gone.Name] = at;
            }
        }
        return all;
    }
}

/// <summary>The two kinds of <see cref="SongRecords{T}"/> there are, to and from their files.</summary>
public static class SongRecordFiles
{
    internal static bool TryGetNumber(this JsonElement json, out long value)
    {
        value = 0;
        return json.ValueKind == JsonValueKind.Number && json.TryGetInt64(out value);
    }

    public static byte[] Encode(SongRecords<SongTempo> records) => records.Encode((json, tempo) =>
    {
        json.WriteStartObject();
        json.WriteNumber("rate", tempo.Rate);
        json.WriteBoolean("keepPitch", tempo.KeepPitch);
        json.WriteEndObject();
    });

    public static byte[] Encode(SongRecords<SongTrim> records) => records.Encode((json, trim) =>
    {
        json.WriteStartObject();
        if (trim.StartMs is { } start) json.WriteNumber("startMs", start);
        if (trim.EndMs is { } end) json.WriteNumber("endMs", end);
        json.WriteEndObject();
    });

    public static SongRecords<SongTempo> DecodeTempos(byte[] bytes) => SongRecords<SongTempo>.Decode(bytes, json =>
        json.TryGetProperty("rate", out var rate) && rate.ValueKind == JsonValueKind.Number
            ? new SongTempo(rate.GetDouble(), !json.TryGetProperty("keepPitch", out var keep) || keep.ValueKind != JsonValueKind.False)
            : null);

    public static SongRecords<SongTrim> DecodeTrims(byte[] bytes) => SongRecords<SongTrim>.Decode(bytes, json =>
    {
        int? Ms(string name) => json.TryGetProperty(name, out var ms) && ms.ValueKind == JsonValueKind.Number && ms.TryGetInt32(out var value) ? value : null;
        var trim = new SongTrim(Ms("startMs"), Ms("endMs"));
        return trim.IsEmpty ? null : trim;
    });
}

/// <summary>One of the two files on disk (speed.json, trim.json), written in the background.</summary>
public sealed class SongRecordStore<T> where T : class
{
    private readonly PlayerFile<SongRecords<T>> _file;

    internal SongRecordStore(string path, Func<byte[], SongRecords<T>> decode, Func<SongRecords<T>, byte[]> encode) => _file = new(path, decode, encode);

    public Support.JsonFileProblem? Problem => _file.Problem;

    public SongRecords<T> Load() => _file.Load() ?? new SongRecords<T>();

    /// <summary>Saves a copy nobody changes any more.</summary>
    public void Save(SongRecords<T> records) => _file.Save(records);

    /// <summary>Waits for the saves already started (the app closes, tests).</summary>
    public void Flush() => _file.Flush();
}

public static class SongRecordStore
{
    public static SongRecordStore<SongTempo> Tempos(string path) => new(path, SongRecordFiles.DecodeTempos, SongRecordFiles.Encode);
    public static SongRecordStore<SongTrim> Trims(string path) => new(path, SongRecordFiles.DecodeTrims, SongRecordFiles.Encode);
}
