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
/// </summary>
public sealed class MixStore
{
    private readonly string? _path;
    private List<Mix> _mixes = [];

    public MixStore(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            _mixes = [.. Decode(File.ReadAllText(path))];
        }
        catch (Exception e) when (e is IOException or JsonException or FormatException or UnauthorizedAccessException)
        {
            LoadError = e.Message;
        }
    }

    /// <summary>Why the saved file couldn't be read (the store starts empty then and doesn't overwrite it until a change).</summary>
    public string? LoadError { get; }

    /// <summary>Raised after every change.</summary>
    public event Action? Changed;

    public IReadOnlyList<Mix> All => _mixes;

    /// <summary>Newest first, as Library lists them.</summary>
    public IReadOnlyList<Mix> Sorted => [.. _mixes.OrderByDescending(m => m.Updated)];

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

    public void Delete(Guid id)
    {
        _mixes.RemoveAll(m => m.Id == id);
        Save();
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
        _mixes[i] = updated with { Updated = Now() };
        Save();
    }

    /// <summary>Whole seconds: Swift's ISO 8601 decoder refuses fractions.</summary>
    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, TimeSpan.Zero);
    }

    private static List<Track> Unique(IEnumerable<Track> tracks)
    {
        var seen = new HashSet<string>();
        return tracks.Where(t => seen.Add(t.Id)).ToList();
    }

    private void Save()
    {
        Changed?.Invoke();
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, Encode(_mixes));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveError?.Invoke(e.Message);
        }
    }

    /// <summary>A save failed (disk full, no access): the message, for a notice.</summary>
    public event Action<string>? SaveError;

    // MARK: JSON (the iPhone's shape)

    public static string Encode(IEnumerable<Mix> mixes) => ToNode(mixes).ToJsonString(Indented);

    public static IReadOnlyList<Mix> Decode(string json) => FromNode(JsonNode.Parse(json) as JsonArray ?? throw new JsonException("not a list of playlists"));

    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonArray ToNode(IEnumerable<Mix> mixes)
    {
        var array = new JsonArray();
        foreach (var m in mixes)
        {
            array.Add((JsonNode)new JsonObject
            {
                ["created"] = Iso(m.Created),
                ["id"] = m.Id.ToString().ToUpperInvariant(),
                ["title"] = m.Title,
                ["tracks"] = JsonNode.Parse(OpenMusicJson.Serialize(m.Tracks.ToList(), OpenMusicJsonContext.Default.ListTrack)),
                ["updated"] = Iso(m.Updated),
            });
        }
        return array;
    }

    public static IReadOnlyList<Mix> FromNode(JsonArray array)
    {
        var list = new List<Mix>();
        foreach (var node in array.OfType<JsonObject>())
        {
            var tracks = node["tracks"] is JsonArray t
                ? OpenMusicJson.Deserialize(t.ToJsonString(), OpenMusicJsonContext.Default.ListTrack) ?? []
                : [];
            list.Add(new Mix
            {
                Id = Guid.Parse(node["id"]!.GetValue<string>()),
                Title = node["title"]?.GetValue<string>() ?? "Playlist",
                Tracks = tracks,
                Created = ParseIso(node["created"]),
                Updated = ParseIso(node["updated"] ?? node["created"]),
            });
        }
        return list;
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
