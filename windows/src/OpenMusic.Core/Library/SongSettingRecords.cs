using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessHubKit/SongSettingRecords.swift: what the listener set for one song (its start and end, its tempo,
// its Canvas) and the equalizer, as the hub carries them (hub/PROTOCOL.md 7a). Both run the cases in
// Tests/SonglessLogicTests/Fixtures/setting-records.json.

/// <summary>Where a song starts and ends, ms (collection <c>trim</c>, id the song's).</summary>
public sealed record TrimRecord
{
    [JsonConverter(typeof(SharedTimeOrNull))] public long? StartMs { get; init; }
    [JsonConverter(typeof(SharedTimeOrNull))] public long? EndMs { get; init; }

    public static TrimRecord Of(SongTrim trim) => new() { StartMs = trim.StartMs, EndMs = trim.EndMs };

    /// <summary>Null when it says nothing a song can start or end at.</summary>
    [JsonIgnore]
    public SongTrim? Trim
    {
        get
        {
            static int? Ms(long? ms) => ms is > 0 and <= int.MaxValue ? (int)ms : null;
            var trim = new SongTrim(Ms(StartMs), Ms(EndMs));
            return trim.IsEmpty ? null : trim;
        }
    }
}

/// <summary>A song's own tempo (collection <c>speed</c>, id the song's).</summary>
public sealed record SpeedRecord
{
    [JsonConverter(typeof(SharedNumber))] public double? Rate { get; init; }
    public bool? KeepPitch { get; init; }

    public static SpeedRecord Of(SongTempo tempo) => new() { Rate = tempo.Rate, KeepPitch = tempo.KeepPitch };

    /// <summary>Null without a rate.</summary>
    [JsonIgnore] public SongTempo? Tempo => Rate is { } rate ? new SongTempo(rate, KeepPitch ?? true) : null;
}

/// <summary>The equalizer (collection <c>setting</c>, id <see cref="Id"/>), for the devices on which the listener turned
/// "Same Equalizer on All Devices" on.</summary>
public sealed record EqualizerRecord
{
    public const string Id = "eq";

    public bool? On { get; init; }
    /// <summary>The preset the gains came from; missing when they were set by hand.</summary>
    public string? Preset { get; init; }
    /// <summary>dB, 32 Hz to 16 kHz.</summary>
    public double[]? Gains { get; init; }

    public bool Equals(EqualizerRecord? other) =>
        other is not null && On == other.On && Preset == other.Preset && (Gains ?? []).AsSpan().SequenceEqual(other.Gains ?? []);
    public override int GetHashCode() => HashCode.Combine(On, Preset, Gains?.Length);

    public static EqualizerRecord Of(EqualizerSettings settings) =>
        new() { On = settings.IsOn, Preset = settings.Preset, Gains = [.. settings.Gains] };

    /// <summary>Takes it into <paramref name="settings"/>: the gains within range and in half-dB steps, a preset this version
    /// doesn't know as the one the gains match. False (and nothing changed) without ten gains.</summary>
    public bool ApplyTo(EqualizerSettings settings)
    {
        if (Gains is not { Length: Equalizer.BandCount } || !Gains.All(double.IsFinite)) return false;
        settings.Gains = [.. Gains];
        settings.Preset = Preset;
        settings.IsOn = On == true;
        settings.Normalize();
        return true;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(TrimRecord))]
[JsonSerializable(typeof(SpeedRecord))]
[JsonSerializable(typeof(EqualizerRecord))]
[JsonSerializable(typeof(JsonObject))]
internal sealed partial class SongSettingJson : JsonSerializerContext;

/// <summary>The collections of these records.</summary>
public static class SongSettings
{
    public static SharedSpec<TrimRecord> Trim { get; } = new("trim", SongSettingJson.Default.TrimRecord, Cap: 5000);
    public static SharedSpec<SpeedRecord> Speed { get; } = new("speed", SongSettingJson.Default.SpeedRecord, Cap: 5000);
    /// <summary>A Canvas the listener chose, as in the backup's <c>canvas.choices.v1</c> (which is why this isn't in the backup
    /// itself).</summary>
    public static SharedSpec<JsonObject> Canvas { get; } = new("canvas", SongSettingJson.Default.JsonObject, Cap: 5000, WhenFull.Refuse, IsInBackup: false);
    /// <summary>Settings that are the same on the devices that want it. They are in the backup as settings.</summary>
    public static SharedSpec<EqualizerRecord> Setting { get; } = new("setting", SongSettingJson.Default.EqualizerRecord, Cap: 50, WhenFull.Refuse, IsInBackup: false);
}

/// <summary>Keeps one of the player's <see cref="SongRecords{T}"/> (which has its own file) and its collection the same: both
/// know the time of each change, and the later one counts. Every change of the player's goes into the collection at once, so
/// what the collection says after that is right (its times may have been set right by the hub's clock).</summary>
public sealed class SongRecordSharing<T, TRecord> where T : class where TRecord : class
{
    private readonly SharedCollection<TRecord> _shared;
    private readonly Func<SongRecords<T>> _here;
    private readonly Action<SongRecords<T>> _take;
    private readonly Func<T, TRecord> _toShared;
    private readonly Func<TRecord, T?> _fromShared;

    /// <param name="here">What the player has.</param>
    /// <param name="take">Another device changed something: the player's and its file's new records.</param>
    public SongRecordSharing(SharedCollection<TRecord> shared, Func<SongRecords<T>> here, Action<SongRecords<T>> take, Func<T, TRecord> toShared,
        Func<TRecord, T?> fromShared)
    {
        (_shared, _here, _take, _toShared, _fromShared) = (shared, here, take, toShared, fromShared);
        Push(here());
        Pull(shared.Ids);
        shared.Changed += change => Pull(change.Ids);
    }

    /// <summary>The player's records changed.</summary>
    public void Push(SongRecords<T> records) => _shared.Take(
        records.Records.Select(r => (r.Key, (TRecord?)_toShared(r.Value.Data), r.Value.At)).Concat(records.Removed.Select(r => (r.Key, (TRecord?)null, r.Value))));

    private void Pull(IEnumerable<string> ids)
    {
        var records = new Dictionary<string, SongRecords<T>.Entry>(StringComparer.Ordinal);
        var removed = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (_shared.ChangedAt(id) is { } at)
            {
                if (_shared.Get(id) is { } record && _fromShared(record) is { } value) records[id] = new(at, value);
            }
            else if (_shared.RemovedAt(id) is { } gone) removed[id] = gone;
        }
        var all = _here().Copy();
        if (all.Take(records, removed)) _take(all);
    }
}

/// <summary>"Same Equalizer on All Devices": while it is on, this device's equalizer and the shared one are the same. Off (as
/// it is at first: headphones and speakers differ), neither touches the other.</summary>
public sealed class EqualizerSharing
{
    private readonly SharedCollection<EqualizerRecord> _shared;
    private readonly Func<bool> _isOn;
    private readonly Func<EqualizerRecord> _here;
    private readonly Action<EqualizerRecord> _take;
    private bool _taking;

    public EqualizerSharing(SharedCollection<EqualizerRecord> shared, Func<bool> isOn, Func<EqualizerRecord> here, Action<EqualizerRecord> take)
    {
        (_shared, _isOn, _here, _take) = (shared, isOn, here, take);
        if (isOn()) Pull();
        shared.Changed += change =>
        {
            if (change.IsRemote && change.Ids.Contains(EqualizerRecord.Id) && _isOn()) Pull();
        };
    }

    /// <summary>The listener turned the switch on: the equalizer the other devices share comes here, or this one is the
    /// first.</summary>
    public void TurnedOn()
    {
        if (_shared.Get(EqualizerRecord.Id) is { Gains: not null }) Pull();
        else Changed();
    }

    /// <summary>The equalizer (or any setting) changed here.</summary>
    public void Changed()
    {
        if (_taking || !_isOn()) return;
        var here = _here();
        if (here != _shared.Get(EqualizerRecord.Id)) _shared.Set(EqualizerRecord.Id, here);
    }

    private void Pull()
    {
        if (_shared.Get(EqualizerRecord.Id) is not { } record || record == _here()) return;
        _taking = true;
        try { _take(record); }
        finally { _taking = false; }
    }
}

/// <summary>
/// The Canvases chosen by hand and their collection. The choices themselves have no time: each one is compared with the
/// record, which changed last with it. Choices from before they were shared (or after the collection's file was lost) are dated
/// long ago, so they lose to any choice made anywhere since, as Flow's transitions do.
/// </summary>
public sealed class CanvasSharing
{
    /// <summary>The time of a choice nobody knows the time of.</summary>
    public const long LongAgo = 1000;

    private readonly SharedCollection<JsonObject> _shared;
    private readonly Func<IReadOnlyDictionary<string, JsonObject>> _here;
    private readonly Action<IReadOnlyDictionary<string, JsonObject?>> _take;
    private readonly Func<JsonObject, bool> _isReadable;
    private bool _taking;

    /// <param name="here">The choices on this PC, by song.</param>
    /// <param name="take">Choices made on another device; null: back to automatic.</param>
    /// <param name="isReadable">Whether this version knows this kind of choice. One it doesn't stays on the hub as it is.</param>
    public CanvasSharing(SharedCollection<JsonObject> shared, Func<IReadOnlyDictionary<string, JsonObject>> here,
        Action<IReadOnlyDictionary<string, JsonObject?>> take, Func<JsonObject, bool> isReadable)
    {
        (_shared, _here, _take, _isReadable) = (shared, here, take, isReadable);
        var mine = here();
        shared.Take(mine.Where(c => !shared.Contains(c.Key) && shared.RemovedAt(c.Key) is null).Select(c => (c.Key, (JsonObject?)c.Value, LongAgo)));
        Pull([.. shared.Ids, .. mine.Keys]);
        shared.Changed += change =>
        {
            if (change.IsRemote) Pull(change.Ids);
        };
    }

    /// <summary>The listener chose a Canvas for a song, or (null) went back to automatic. Only that removes one everywhere: a
    /// choice that is merely missing here may have been lost with its file, or the file can't be read now.</summary>
    public void Changed(string song, JsonObject? choice)
    {
        if (_taking) return;
        var known = _shared.Get(song);
        if (choice is null)
        {
            if (known is not null && _isReadable(known)) _shared.Remove(song);
        }
        else if (!Same(choice, known)) _shared.Set(song, choice);
    }

    /// <summary>A restored backup's choices joined the ones here.</summary>
    public void Restored()
    {
        if (_taking) return;
        _shared.Set(_here().Where(c => !Same(c.Value, _shared.Get(c.Key))).Select(c => KeyValuePair.Create(c.Key, c.Value)).ToList());
    }

    private void Pull(IEnumerable<string> ids)
    {
        var mine = _here();
        var changed = new Dictionary<string, JsonObject?>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var known = mine.GetValueOrDefault(id);
            if (_shared.Get(id) is { } choice)
            {
                if (_isReadable(choice) && !Same(known, choice)) changed[id] = choice;
            }
            else if (known is not null && _shared.RemovedAt(id) is not null) changed[id] = null;
        }
        if (changed.Count == 0) return;
        _taking = true;
        try { _take(changed); }
        finally { _taking = false; }
    }

    private static bool Same(JsonObject? a, JsonObject? b) => a is not null && b is not null && SharedLedger.Canonical(a) == SharedLedger.Canonical(b);
}
