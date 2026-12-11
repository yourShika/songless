using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of iOS/OpenMusic/Mixes/MixStore.swift and the backup file of iOS/OpenMusic/Settings/BackupPage.swift. The JSON is
// what the iPhone writes (JSONEncoder, dates as ISO 8601), so a mixes.json or a backup from the phone opens here and one
// written here opens there.

/// <summary>A playlist kept by Songless itself. Unlike a service's playlist it holds songs from every service side by
/// side; each song still plays through its own service.</summary>
public sealed record Mix
{
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public IReadOnlyList<Track> Tracks { get; init; } = [];
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset Updated { get; init; }
    /// <summary>The listener's own words about it, under the title (iOS <c>about</c>).</summary>
    public string? About { get; init; }
    /// <summary>A cover the listener picked: a square JPEG of at most 600 px, shared with the other devices (iOS
    /// <c>cover</c>, base64 in JSON as Swift writes <c>Data</c>). Null: the songs' covers.</summary>
    public byte[]? Cover { get; init; }
    /// <summary>Pinned to the top of Library, in the order pinned (whole seconds). Null: not pinned.</summary>
    public DateTimeOffset? Pinned { get; init; }

    /// <summary>What "Playing from …" shows and what marks the mix as the one playing.</summary>
    public PlaybackContext Context => new(PlaybackContextKind.Playlist, Title, "mix:" + Id.ToString().ToUpperInvariant());

    /// <summary>The services its songs come from, in Swift's order.</summary>
    public IReadOnlyList<ProviderId> Services => ProviderIdExtensions.Every.Where(id => Tracks.Any(t => t.Provider == id)).ToList();

    /// <summary>The first covers, for a mosaic.</summary>
    public IReadOnlyList<Uri> Covers(int pixels) =>
        Tracks.Select(t => t.Artwork?.Url(pixels)).OfType<Uri>().Distinct().Take(4).ToList();
}

/// <summary>
/// The listener's own playlists, saved as JSON (<c>mixes.json</c>, the iPhone's format). A null path keeps everything in
/// memory (demo runs, tests). Single-threaded: use from the UI thread.
/// <para>Deleted playlists are remembered for a month (<see cref="Removed"/>, in <c>mixes-removed.json</c> next to
/// <c>mixes.json</c>) so the Songless Hub can pass the removal on. <see cref="ApplyRemote"/> and
/// <see cref="RemoveRemote"/> take other devices' changes; the newest change of a playlist wins.</para>
/// </summary>
public sealed class MixStore
{
    /// <summary>A month is enough for every device to hear of a removal.</summary>
    public static readonly TimeSpan KeepRemovals = TimeSpan.FromDays(30);

    private readonly JsonFileStore<List<Mix>>? _file;
    private readonly string? _removedPath;
    private readonly Func<DateTimeOffset> _clock;
    private List<Mix> _mixes = [];
    private Dictionary<Guid, DateTimeOffset> _removed = [];

    /// <param name="clock">Now (tests); the store keeps whole seconds of it.</param>
    public MixStore(string? path, Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        if (path is null) return;
        _removedPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "mixes-removed.json");
        _removed = LoadRemoved(_removedPath);
        // A playlist that can't be read is left out and the others load; a file that can't be read at all is set aside
        // and the last good version (mixes.json.bak) used instead. Nothing is written over unseen (JsonFileStore).
        _file = JsonFileStore<List<Mix>>.Lenient(path, bytes =>
        {
            var list = DecodeLenient(System.Text.Encoding.UTF8.GetString(bytes), out var skipped);
            return ([.. list], skipped);
        }, () => _clock().ToLocalTime());
        _mixes = _file.Load() ?? [];
        // Partly read: what was read is written back at once (the file as it was is kept aside), so the next start reads
        // a clean file instead of copying it aside and telling again.
        if (Problem is { PartlyRead: true, SavesBlocked: false }) WriteFile();
    }

    /// <summary>What went wrong reading mixes.json at launch (damaged, partly read, set aside, taken from the .bak), for
    /// a notice. Null when it read fine or there was none.</summary>
    public JsonFileProblem? Problem => _file?.Problem;

    /// <summary>Why the saved file couldn't be read in full, for the log.</summary>
    public string? LoadError => Problem?.Error;

    /// <summary>Raised after every change, here or from another device.</summary>
    public event Action? Changed;

    /// <summary>Raised after a change made here (not one from another device): the hub sends it on.</summary>
    public event Action? LocalChanged;

    public IReadOnlyList<Mix> All => _mixes;

    /// <summary>Playlists deleted (here or elsewhere) in the last month, and when (whole seconds).</summary>
    public IReadOnlyDictionary<Guid, DateTimeOffset> Removed => _removed;

    /// <summary>Pinned first (in the order pinned), then newest first, as Library lists them.</summary>
    public IReadOnlyList<Mix> Sorted =>
    [
        .. _mixes.Where(m => m.Pinned is not null).OrderBy(m => m.Pinned),
        .. _mixes.Where(m => m.Pinned is null).OrderByDescending(m => m.Updated),
    ];

    public Mix? Get(Guid id) => _mixes.FirstOrDefault(m => m.Id == id);

    public Mix Create(string title, IEnumerable<Track>? tracks = null)
    {
        var name = title.Trim();
        var now = Now();
        var mix = new Mix { Id = Guid.NewGuid(), Title = name.Length == 0 ? "New Playlist" : name, Tracks = Unique(tracks ?? []), Created = now, Updated = now };
        _mixes.Add(mix);
        Save();
        return mix;
    }

    /// <summary>Adds songs the mix doesn't have yet, at the end. Returns how many were added.</summary>
    public int Add(IEnumerable<Track> tracks, Guid id)
    {
        var i = Index(id);
        if (i < 0) return 0;
        var seen = _mixes[i].Tracks.Select(t => t.Id).ToHashSet();
        var fresh = tracks.Where(t => seen.Add(t.Id)).ToList();
        if (fresh.Count == 0) return 0;
        Touch(i, _mixes[i] with { Tracks = [.. _mixes[i].Tracks, .. fresh] });
        return fresh.Count;
    }

    public void Remove(Track track, Guid id)
    {
        var i = Index(id);
        if (i < 0) return;
        Touch(i, _mixes[i] with { Tracks = _mixes[i].Tracks.Where(t => t.Id != track.Id).ToList() });
    }

    /// <summary>Moves the song at <paramref name="from"/> to <paramref name="to"/> (both indexes in the current list).</summary>
    public void Move(Guid id, int from, int to)
    {
        var i = Index(id);
        if (i < 0) return;
        var list = _mixes[i].Tracks.ToList();
        if (from < 0 || from >= list.Count) return;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(Math.Clamp(to, 0, list.Count), item);
        Touch(i, _mixes[i] with { Tracks = list });
    }

    public void Rename(Guid id, string title)
    {
        var name = title.Trim();
        var i = Index(id);
        if (i < 0 || name.Length == 0) return;
        Touch(i, _mixes[i] with { Title = name });
    }

    /// <summary>Title, description and cover from Edit Details. <paramref name="cover"/>: null keeps the cover, an empty
    /// array removes it (back to the songs' covers), anything else is the new JPEG.</summary>
    public void Edit(Guid id, string title, string about, byte[]? cover)
    {
        var i = Index(id);
        if (i < 0) return;
        var mix = _mixes[i];
        var name = title.Trim();
        var words = about.Trim();
        mix = mix with
        {
            Title = name.Length == 0 ? mix.Title : name,
            About = words.Length == 0 ? null : words,
            Cover = cover is null ? mix.Cover : cover.Length == 0 ? null : cover,
        };
        Touch(i, mix);
    }

    /// <summary>Pin to Top / Unpin: pinned playlists come first in Library, in the order they were pinned.</summary>
    public void SetPinned(Guid id, bool pinned)
    {
        var i = Index(id);
        if (i < 0 || (_mixes[i].Pinned is not null) == pinned) return;
        // After every other pin, so a playlist pinned in the same second still goes last.
        var at = Now();
        if (pinned && _mixes.Where(m => m.Pinned is not null).Select(m => m.Pinned!.Value).DefaultIfEmpty(DateTimeOffset.MinValue).Max() is var last && last >= at)
            at = last.AddSeconds(1);
        Touch(i, _mixes[i] with { Pinned = pinned ? at : null });
    }

    /// <summary>Removes the playlist; returns it and where it was, for Undo (<see cref="Reinsert"/>).</summary>
    public (Mix Mix, int Index)? Delete(Guid id)
    {
        var i = Index(id);
        if (i < 0) return null;
        var mix = _mixes[i];
        _mixes.RemoveAt(i);
        // After its last change, so the removal wins over it everywhere and counts as newer than the version the hub has.
        _removed[id] = Later(mix.Updated);
        SaveRemoved();
        Save();
        return (mix, i);
    }

    /// <summary>Undo of <see cref="Delete"/>: the playlist back where it was, newer than its removal, so the other
    /// devices get it back too.</summary>
    public void Reinsert(Mix mix, int index)
    {
        if (Index(mix.Id) >= 0) return;
        var updated = Later(mix.Updated);
        if (_removed.Remove(mix.Id, out var gone) && updated <= gone) updated = gone.AddSeconds(1);
        SaveRemoved();
        _mixes.Insert(Math.Clamp(index, 0, _mixes.Count), mix with { Updated = updated });
        Save();
    }

    // MARK: From another device (the hub)

    /// <summary>Another device's version of a playlist: taken when it is newer than this one and than its removal here.
    /// Not a change made here (<see cref="LocalChanged"/> isn't raised). Returns whether it was taken.</summary>
    public bool ApplyRemote(Mix mix)
    {
        if (_removed.TryGetValue(mix.Id, out var gone) && gone >= mix.Updated) return false;
        var i = Index(mix.Id);
        if (i >= 0)
        {
            if (mix.Updated <= _mixes[i].Updated) return false;
            _mixes[i] = mix;
        }
        else
        {
            _mixes.Add(mix);
        }
        if (_removed.Remove(mix.Id)) SaveRemoved();
        Save(local: false);
        return true;
    }

    /// <summary>Another device deleted the playlist at <paramref name="at"/>: it goes here too, unless it was changed
    /// here after that. Returns whether it went (or was gone already).</summary>
    public bool RemoveRemote(Guid id, DateTimeOffset at)
    {
        var i = Index(id);
        if (i >= 0)
        {
            if (_mixes[i].Updated > at) return false;
            _mixes.RemoveAt(i);
        }
        if (!_removed.TryGetValue(id, out var known) || known < at) _removed[id] = at;
        SaveRemoved();
        if (i >= 0) Save(local: false);
        return true;
    }

    /// <summary>A restored backup: its playlists join these; one with the same id replaces the one here.</summary>
    public void Restore(IEnumerable<Mix> list)
    {
        foreach (var mix in list)
        {
            var i = Index(mix.Id);
            if (i >= 0) _mixes[i] = mix;
            else _mixes.Add(mix);
        }
        Save();
    }

    /// <summary>Demo runs: replace everything without touching disk.</summary>
    public void Seed(IEnumerable<Mix> list)
    {
        _mixes = [.. list];
        Changed?.Invoke();
    }

    private int Index(Guid id) => _mixes.FindIndex(m => m.Id == id);

    private void Touch(int i, Mix updated)
    {
        _mixes[i] = updated with { Updated = Later(_mixes[i].Updated) };
        Save();
    }

    /// <summary>Whole seconds: Swift's ISO 8601 decoder refuses fractions.</summary>
    private DateTimeOffset Now() => WholeSeconds(_clock());

    internal static DateTimeOffset WholeSeconds(DateTimeOffset date) =>
        DateTimeOffset.FromUnixTimeSeconds(date.ToUnixTimeSeconds());

    /// <summary>Now, but at least a second after <paramref name="previous"/>: the hub compares whole seconds, and an
    /// edit in the same second as the version it has would not count as newer.</summary>
    private DateTimeOffset Later(DateTimeOffset previous)
    {
        var now = Now();
        var next = WholeSeconds(previous).AddSeconds(1);
        return now >= next ? now : next;
    }

    private static List<Track> Unique(IEnumerable<Track> tracks)
    {
        var seen = new HashSet<string>();
        return tracks.Where(t => seen.Add(t.Id)).ToList();
    }

    private void Save(bool local = true)
    {
        Changed?.Invoke();
        if (local) LocalChanged?.Invoke();
        WriteFile();
    }

    private void WriteFile()
    {
        if (_file is null) return;
        try
        {
            _file.Save(System.Text.Encoding.UTF8.GetBytes(Encode(_mixes)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveError?.Invoke(e.Message);
        }
    }

    /// <summary>A save failed (disk full, no access): the message, for a notice.</summary>
    public event Action<string>? SaveError;

    private void SaveRemoved()
    {
        var cutoff = _clock() - KeepRemovals;
        _removed = _removed.Where(p => p.Value > cutoff).ToDictionary();
        if (_removedPath is null) return;
        try
        {
            var node = new JsonObject();
            foreach (var (id, at) in _removed.OrderBy(p => p.Value)) node[id.ToString().ToUpperInvariant()] = at.ToUnixTimeSeconds();
            JsonFileStore<JsonObject>.Write(_removedPath, System.Text.Encoding.UTF8.GetBytes(node.ToJsonString(Indented)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveError?.Invoke(e.Message);
        }
    }

    /// <summary><c>{ "UUID": unix seconds }</c>.</summary>
    private static Dictionary<Guid, DateTimeOffset> LoadRemoved(string path)
    {
        var removed = new Dictionary<Guid, DateTimeOffset>();
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject node) return removed;
            foreach (var (key, value) in node)
            {
                if (Guid.TryParse(key, out var id) && value is JsonValue v && v.TryGetValue<long>(out var seconds))
                    removed[id] = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Lost removals only mean another device may send a deleted playlist back once.
        }
        return removed;
    }

    // MARK: JSON (the iPhone's shape)

    public static string Encode(IEnumerable<Mix> mixes) => ToNode(mixes).ToJsonString(Indented);

    public static IReadOnlyList<Mix> Decode(string json) => FromNode(JsonNode.Parse(json) as JsonArray ?? throw new JsonException("not a list of playlists"));

    /// <summary><see cref="Decode"/>, but a playlist that can't be read is left out (<paramref name="skipped"/> counts
    /// them) instead of failing the whole file. Throws only when the file isn't a list at all.</summary>
    public static IReadOnlyList<Mix> DecodeLenient(string json, out int skipped) =>
        FromNodeLenient(JsonNode.Parse(json) as JsonArray ?? throw new JsonException("not a list of playlists"), out skipped);

    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonArray ToNode(IEnumerable<Mix> mixes)
    {
        var array = new JsonArray();
        foreach (var m in mixes)
        {
            // Keys sorted; the optional ones left out when unset, as Swift's synthesized Codable does.
            var node = new JsonObject();
            if (m.About is { } about) node["about"] = about;
            if (m.Cover is { Length: > 0 } cover) node["cover"] = Convert.ToBase64String(cover);
            node["created"] = Iso(m.Created);
            node["id"] = m.Id.ToString().ToUpperInvariant();
            if (m.Pinned is { } pinned) node["pinned"] = Iso(pinned);
            node["title"] = m.Title;
            node["tracks"] = JsonNode.Parse(OpenMusicJson.Serialize(m.Tracks.ToList(), OpenMusicJsonContext.Default.ListTrack));
            node["updated"] = Iso(m.Updated);
            array.Add((JsonNode)node);
        }
        return array;
    }

    public static IReadOnlyList<Mix> FromNode(JsonArray array) => [.. array.OfType<JsonObject>().Select(MixFrom)];

    /// <summary><see cref="FromNode"/>, leaving out (and counting) entries that aren't a readable playlist.</summary>
    public static IReadOnlyList<Mix> FromNodeLenient(JsonArray array, out int skipped)
    {
        var list = new List<Mix>();
        skipped = 0;
        foreach (var entry in array)
        {
            try
            {
                if (entry is not JsonObject node) throw new JsonException("not a playlist");
                var mix = MixFrom(node);
                // Swift refuses a song with a null where it needs a value; so does this, instead of failing later.
                if (!mix.Tracks.All(t => QueueStore.IsWellFormed(t))) throw new JsonException("a song in the playlist is damaged");
                list.Add(mix);
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or NullReferenceException
                                          or ArgumentException or OverflowException or KeyNotFoundException or NotSupportedException)
            {
                skipped++;
            }
        }
        return list;
    }

    private static Mix MixFrom(JsonObject node)
    {
        var tracks = node["tracks"] is JsonArray t
            ? OpenMusicJson.Deserialize(t.ToJsonString(), OpenMusicJsonContext.Default.ListTrack) ?? []
            : [];
        return new Mix
        {
            Id = Guid.Parse(node["id"]!.GetValue<string>()),
            Title = node["title"]?.GetValue<string>() ?? "Playlist",
            Tracks = tracks,
            Created = ParseIso(node["created"]),
            Updated = ParseIso(node["updated"] ?? node["created"]),
            About = node["about"] is JsonValue a && a.TryGetValue<string>(out var about) && about.Length > 0 ? about : null,
            Cover = Base64(node["cover"]),
            Pinned = node["pinned"] is { } pinned && pinned.GetValueKind() is JsonValueKind.String or JsonValueKind.Number ? ParseIso(pinned) : null,
        };
    }

    /// <summary>Swift's <c>Data</c> in JSON: base64 text. Null when missing, empty or not base64.</summary>
    internal static byte[]? Base64(JsonNode? node)
    {
        if (node is not JsonValue v || !v.TryGetValue<string>(out var text) || text.Length == 0) return null;
        try
        {
            var bytes = Convert.FromBase64String(text);
            return bytes.Length == 0 ? null : bytes;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    internal static string Iso(DateTimeOffset date) => date.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    internal static DateTimeOffset ParseIso(JsonNode? node)
    {
        if (node is null) return DateTimeOffset.UtcNow;
        // Swift writes ISO 8601 text; an older file written with the default strategy has seconds since 2001.
        if (node.GetValueKind() == JsonValueKind.Number) return new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(node.GetValue<double>());
        return DateTimeOffset.Parse(node.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    }
}

/// <summary>
/// One file with everything Songless keeps on the device: playlists, history and settings (SonglessBackup on the iPhone).
/// Sign-ins are not in it. Settings are the iPhone's keys (<c>playback.*</c>, <c>canvas.*</c>) with simple values, each
/// written as Swift writes an enum with an associated value: <c>{"bool":{"_0":true}}</c>, <c>{"number":{"_0":6}}</c>,
/// <c>{"text":{"_0":"smooth"}}</c>.
/// </summary>
public sealed record SonglessBackup
{
    public int Version { get; init; } = 1;
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<Mix> Playlists { get; init; } = [];
    public IReadOnlyList<PlayedTrack> History { get; init; } = [];
    /// <summary>bool, double or string values by key.</summary>
    public IReadOnlyDictionary<string, object> Settings { get; init; } = new Dictionary<string, object>();

    public static readonly string[] Prefixes = ["playback.", "canvas."];

    public string Encode()
    {
        var settings = new JsonObject();
        foreach (var (key, value) in Settings.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            JsonNode? inner = value switch
            {
                bool b => new JsonObject { ["bool"] = new JsonObject { ["_0"] = b } },
                string s => new JsonObject { ["text"] = new JsonObject { ["_0"] = s } },
                IConvertible n => new JsonObject { ["number"] = new JsonObject { ["_0"] = Convert.ToDouble(n, CultureInfo.InvariantCulture) } },
                _ => null,
            };
            if (inner is not null) settings[key] = inner;
        }
        var history = new JsonArray();
        foreach (var p in History)
        {
            var entry = new JsonObject();
            if (p.Context is { } context) entry["context"] = JsonNode.Parse(OpenMusicJson.Serialize(context, OpenMusicJsonContext.Default.PlaybackContext));
            entry["playedAt"] = MixStore.Iso(p.PlayedAt);
            entry["track"] = JsonNode.Parse(OpenMusicJson.Serialize(p.Track, OpenMusicJsonContext.Default.Track));
            history.Add((JsonNode)entry);
        }
        // Keys sorted, as the iPhone writes them (.sortedKeys).
        var root = new JsonObject
        {
            ["created"] = MixStore.Iso(Created),
            ["history"] = history,
            ["playlists"] = MixStore.ToNode(Playlists),
            ["settings"] = settings,
            ["version"] = Version,
        };
        return root.ToJsonString(MixStore.Indented);
    }

    public static SonglessBackup Decode(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject root || root["playlists"] is not JsonArray playlists)
            throw new JsonException("This file has no playlists.");
        var history = new List<PlayedTrack>();
        if (root["history"] is JsonArray h)
        {
            foreach (var entry in h.OfType<JsonObject>())
            {
                if (entry["track"] is not { } t || OpenMusicJson.Deserialize(t.ToJsonString(), OpenMusicJsonContext.Default.Track) is not { } track) continue;
                var context = entry["context"] is { } c ? OpenMusicJson.Deserialize(c.ToJsonString(), OpenMusicJsonContext.Default.PlaybackContext) : null;
                history.Add(new PlayedTrack(track, MixStore.ParseIso(entry["playedAt"]), context));
            }
        }
        var settings = new Dictionary<string, object>();
        if (root["settings"] is JsonObject s)
        {
            foreach (var (key, node) in s)
            {
                if (node is not JsonObject value) continue;
                if (value["bool"]?["_0"] is { } b && b.GetValueKind() is JsonValueKind.True or JsonValueKind.False) settings[key] = b.GetValue<bool>();
                else if (value["number"]?["_0"] is { } n && n.GetValueKind() == JsonValueKind.Number) settings[key] = n.GetValue<double>();
                else if (value["text"]?["_0"] is { } x && x.GetValueKind() == JsonValueKind.String) settings[key] = x.GetValue<string>();
            }
        }
        return new SonglessBackup
        {
            Version = root["version"]?.GetValue<int>() ?? 1,
            Created = MixStore.ParseIso(root["created"]),
            Playlists = MixStore.FromNode(playlists),
            History = history,
            Settings = settings,
        };
    }
}
