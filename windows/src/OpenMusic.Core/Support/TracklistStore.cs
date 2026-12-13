using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenMusic.Core.Support;

/// <summary>The songs of the long sets played here, read from what came with their stream (<see cref="Tracklist.Parse"/>):
/// kept, because the next time the stream may come from a download or a cache. Port of
/// Sources/OpenMusicCore/Support/TracklistStore.swift. Any thread.</summary>
public sealed class TracklistStore
{
    /// <summary>The app's; without a file until the app says where (AppServices does at the start).</summary>
    public static TracklistStore Shared { get; set; } = new(null);

    /// <summary>The sets played last; older ones are read again when they play.</summary>
    internal const int Cap = 200;

    internal sealed record Kept(IReadOnlyList<TracklistEntry> Entries, DateTimeOffset At);

    private readonly Lock _gate = new();
    private readonly string? _file;
    private readonly Dictionary<string, Kept> _sets = new(StringComparer.Ordinal);
    /// <summary>Of a Private Session: never written.</summary>
    private readonly HashSet<string> _private = new(StringComparer.Ordinal);

    public TracklistStore(string? file)
    {
        _file = file;
        try
        {
            if (file is null || !File.Exists(file)) return;
            foreach (var (id, kept) in JsonSerializer.Deserialize(File.ReadAllBytes(file), TracklistJson.Default.DictionaryStringKept) ?? [])
                if (kept?.Entries is { Count: > 0 }) _sets[id] = kept;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public Func<bool> IsPrivate { get; set; } = () => false;

    /// <summary>A song's tracklist is there (its id). On the thread that found it.</summary>
    public event Action<string>? Changed;

    public Tracklist? For(string id)
    {
        lock (_gate) return _sets.TryGetValue(id, out var kept) ? new Tracklist(kept.Entries) : null;
    }

    /// <summary>Called with every description that comes along with a stream; short songs and descriptions without times
    /// cost nothing.</summary>
    public static void Note(string? description, double? duration, string id)
    {
        if (string.IsNullOrEmpty(description) || !((duration ?? 0) >= Tracklist.MinLength) || Tracklist.Parse(description, duration) is not { } list) return;
        Shared.Put(list, id);
    }

    public void Put(Tracklist list, string id, DateTimeOffset? at = null)
    {
        lock (_gate)
        {
            if (IsPrivate())
            {
                // Kept from before the Private Session: it stays as it is, and isn't dropped with the session.
                if (_sets.ContainsKey(id) && !_private.Contains(id)) return;
                _private.Add(id);
            }
            else _private.Remove(id);
            _sets[id] = new Kept(list.Entries, at ?? DateTimeOffset.UtcNow);
            if (_sets.Count > Cap) _sets.Remove(_sets.MinBy(s => s.Value.At).Key);
            Save();
        }
        Changed?.Invoke(id);
    }

    /// <summary>A Private Session ended: what came with it goes.</summary>
    public void DropPrivate()
    {
        lock (_gate)
        {
            foreach (var id in _private) _sets.Remove(id);
            _private.Clear();
        }
    }

    private void Save()
    {
        if (_file is null) return;
        try
        {
            var kept = _sets.Where(s => !_private.Contains(s.Key)).ToDictionary(s => s.Key, s => s.Value);
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllBytes(_file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(kept, TracklistJson.Default.DictionaryStringKept));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Dictionary<string, TracklistStore.Kept>))]
internal sealed partial class TracklistJson : JsonSerializerContext;
