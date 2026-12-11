using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Library;

// Port of the record handling in iOS/OpenMusic/Hub/HubLibrarySync.swift. hub/PROTOCOL.md section 7a is the wire format;
// the shapes here must stay byte-for-byte what the iPhone sends, since both read each other's records.

/// <summary>A shared record as the Songless Hub carries it (<c>LibraryRecord</c> without the hub's own fields).</summary>
public sealed record SharedRecord(string Collection, string Id, long UpdatedAt, bool Deleted = false, JsonNode? Data = null);

/// <summary>The records Songless shares through the hub: playlists (<c>mix</c>), plays (<c>play</c>) and Flow's
/// transitions (<c>transition</c>, <see cref="TransitionLedger"/>).</summary>
public static class SharedRecords
{
    public const string MixCollection = "mix";
    public const string PlayCollection = "play";

    /// <summary>The hub refuses a record whose data is larger than this (its JSON text).</summary>
    public const int MaxDataLength = 512 * 1024;

    /// <summary>A playlist's id on the hub: its UUID in uppercase, as Swift's <c>uuidString</c>.</summary>
    public static string MixId(Guid id) => id.ToString().ToUpperInvariant();

    /// <summary>The version the hub compares: whole Unix seconds of the playlist's last change.</summary>
    public static long Version(Mix mix) => mix.Updated.ToUnixTimeSeconds();

    /// <summary><c>{ title, tracks, created, updated, about?, cover?, pinned? }</c>, dates as Unix ms (<c>updated</c> whole
    /// seconds × 1000); <c>cover</c> is the JPEG as base64 (Swift's <c>Data</c>). The optional ones are left out when unset.</summary>
    public static SharedRecord ForMix(Mix mix)
    {
        var data = new JsonObject
        {
            ["title"] = mix.Title,
            ["tracks"] = new JsonArray([.. mix.Tracks.Select(t => (JsonNode)TrackNode(t))]),
            ["created"] = mix.Created.ToUnixTimeMilliseconds(),
            ["updated"] = Version(mix) * 1000,
        };
        if (mix.About is { } about) data["about"] = about;
        if (mix.Cover is { Length: > 0 } cover) data["cover"] = Convert.ToBase64String(cover);
        if (mix.Pinned is { } pinned) data["pinned"] = pinned.ToUnixTimeMilliseconds();
        return new(MixCollection, MixId(mix.Id), Version(mix) * 1000, Data: data);
    }

    /// <summary>A deleted playlist: <c>deleted: true</c>, no data, the removal's time.</summary>
    public static SharedRecord Removal(Guid id, DateTimeOffset at) => new(MixCollection, MixId(id), at.ToUnixTimeSeconds() * 1000, Deleted: true);

    /// <summary><c>{ track, at, seconds }</c>, <c>at</c> as Unix ms (whole seconds × 1000); id <c>&lt;provider&gt;:&lt;id&gt;@&lt;unix seconds&gt;</c>.</summary>
    public static SharedRecord ForPlay(PlayLog.Play play) => new(PlayCollection, play.Id, play.At.ToUnixTimeSeconds() * 1000, Data: new JsonObject
    {
        ["track"] = TrackNode(play.Track),
        ["at"] = play.At.ToUnixTimeSeconds() * 1000,
        ["seconds"] = play.Seconds,
    });

    /// <summary>A playlist from another device's record (ids in any case). Null when the data isn't a playlist.</summary>
    public static Mix? MixFrom(Guid id, JsonNode? data, long updatedAt = 0)
    {
        if (data is not JsonObject node || String(node["title"]) is not { } title) return null;
        var tracks = node["tracks"] is JsonArray list ? list.Select(TrackFrom).OfType<Track>().ToList() : [];
        var updated = Long(node["updated"]) ?? updatedAt;
        var created = Long(node["created"]) ?? updated;
        return new Mix
        {
            Id = id,
            Title = title,
            Tracks = tracks,
            Created = DateTimeOffset.FromUnixTimeMilliseconds(created),
            // Whole seconds, as the store keeps them (mixes.json has no fractions).
            Updated = DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, updated) / 1000),
            About = String(node["about"]) is { Length: > 0 } about ? about : null,
            Cover = MixStore.Base64(node["cover"]),
            Pinned = Long(node["pinned"]) is { } pinned ? DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, pinned) / 1000) : null,
        };
    }

    /// <summary>A play from another device's record. Null when the data isn't one, or for a service this app doesn't know.</summary>
    public static PlayLog.Play? PlayFrom(JsonNode? data)
    {
        if (data is not JsonObject node || TrackFrom(node["track"]) is not { } track || Long(node["at"]) is not { } at) return null;
        var seconds = node["seconds"] is JsonValue v && v.TryGetValue<double>(out var s) ? s : 180;
        return new PlayLog.Play { Track = track, At = DateTimeOffset.FromUnixTimeMilliseconds(at), Seconds = seconds, Synced = true };
    }

    /// <summary>A transition (<see cref="TransitionLedger"/>): id <c>song:&lt;song id&gt;</c> or <c>pair:&lt;a&gt;&gt;&lt;b&gt;</c>,
    /// data the TransitionChoice JSON the backup and settings keep (<c>{"style":"blend","beats":16}</c>, the shifts and
    /// the mix only when set), written as the iPhone's JSONEncoder does.</summary>
    public static SharedRecord ForTransition(string id, long updatedAt, TransitionChoice choice) =>
        new(TransitionLedger.Collection, id, updatedAt, Data: JsonSerializer.SerializeToNode(choice, FlowJsonContext.Relaxed.TransitionChoice));

    /// <summary>A transition reset to the default: <c>deleted: true</c>, no data.</summary>
    public static SharedRecord TransitionRemoval(string id, long updatedAt) => new(TransitionLedger.Collection, id, updatedAt, Deleted: true);

    /// <summary>A transition from another device's record. Null when the data isn't one (or has a style this version
    /// doesn't know).</summary>
    public static TransitionChoice? TransitionFrom(JsonNode? data)
    {
        if (data is not JsonObject node) return null;
        try
        {
            // HubJSON on the iPhone keeps every number as a Double; whole ones are read as whole numbers here.
            return Whole(node).Deserialize(FlowJsonContext.Default.TransitionChoice);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static JsonNode? Whole(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Whole(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Whole)]),
        JsonValue v when v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var d)
            && Math.Floor(d) == d && Math.Abs(d) < 9e15 => JsonValue.Create((long)d),
        _ => node?.DeepClone(),
    };

    /// <summary>A song as the hub carries it (PROTOCOL.md section 6 <c>Track</c>). Provider values the other devices need
    /// travel in <c>extra</c>; long ones (stream data) stay here.</summary>
    public static JsonObject TrackNode(Track track)
    {
        var node = new JsonObject
        {
            ["id"] = track.ProviderID,
            ["provider"] = track.Provider.RawValue(),
            ["title"] = track.Title,
            ["artists"] = new JsonArray([.. track.Artists.Select(a => (JsonNode)Ref("name", a.Name, a.Id))]),
        };
        if (track.Album is { } album) node["album"] = Ref("title", album.Title, album.Id);
        if (track.Artwork?.Url(600) is { IsAbsoluteUri: true } art && (art.Scheme == Uri.UriSchemeHttps || art.Scheme == Uri.UriSchemeHttp))
            node["artworkUrl"] = art.ToString();
        if (track.Duration is { } duration) node["durationMs"] = (long)Math.Round(duration * 1000, MidpointRounding.AwayFromZero);
        var extra = track.Extra.Where(e => e.Value.Length <= 256).OrderBy(e => e.Key, StringComparer.Ordinal).ToList();
        if (extra.Count > 0)
        {
            var map = new JsonObject();
            foreach (var (key, value) in extra) map[key] = value;
            node["extra"] = map;
        }
        return node;
    }

    /// <summary>A song from another device. Null for a service this app doesn't have.</summary>
    public static Track? TrackFrom(JsonNode? data)
    {
        if (data is not JsonObject node || String(node["id"]) is not { Length: > 0 } id
            || String(node["provider"]) is not { } raw || ProviderIdExtensions.Parse(raw) is not { } provider) return null;
        var artists = node["artists"] is JsonArray list
            ? list.OfType<JsonObject>().Where(a => String(a["name"]) is not null).Select(a => new ArtistRef(String(a["id"]), String(a["name"])!)).ToList()
            : [];
        var extra = new Dictionary<string, string>();
        if (node["extra"] is JsonObject map)
            foreach (var (key, value) in map)
                if (String(value) is { } text) extra[key] = text;
        return new Track
        {
            ProviderID = id,
            Provider = provider,
            Title = String(node["title"]) ?? "",
            Artists = artists,
            Album = node["album"] is JsonObject album && String(album["title"]) is { } albumTitle ? new AlbumRef(String(album["id"]), albumTitle) : null,
            Duration = Long(node["durationMs"]) is { } ms ? ms / 1000.0 : null,
            Artwork = Uri.TryCreate(String(node["artworkUrl"]), UriKind.Absolute, out var art) ? Artwork.FromUrl(art) : null,
            Extra = extra,
        };
    }

    private static JsonObject Ref(string key, string value, string? id)
    {
        var node = new JsonObject { [key] = value };
        if (id is not null) node["id"] = id;
        return node;
    }

    private static string? String(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static long? Long(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<double>(out var d) && double.IsFinite(d)) return (long)d;
        return null;
    }
}

/// <summary>
/// The Songless playlists, plays and transitions on one hub: what this PC has seen of the hub (its revision, and the
/// version of each playlist and transition the hub has from here or sent here, saved per hub), records from the hub
/// applied to <see cref="MixStore"/>, <see cref="PlayLog"/> and <see cref="FlowSettings"/> (through
/// <see cref="TransitionLedger"/>), and the records to send. The newest change of a playlist or transition wins; plays
/// only add up.
/// Single-threaded: use from the UI thread, like the stores. The transport is the app's (HubService).
/// </summary>
public sealed class LibrarySync
{
    /// <summary>Plays per put (a message holds 1 MiB).</summary>
    public const int PlaysPerPut = 400;
    /// <summary>Playlists per put, fewer when they are big.</summary>
    public const int MixesPerPut = 20;
    /// <summary>Data per put, well under the 1 MiB message.</summary>
    public const int BytesPerPut = 700 * 1024;
    /// <summary>Transitions per put (fewer when they carry drawn curves).</summary>
    public const int TransitionsPerPut = 400;

    private readonly MixStore _mixes;
    private readonly PlayLog _plays;
    private readonly string? _statePath;
    private readonly Dictionary<string, long> _known = new(StringComparer.Ordinal);
    private readonly TransitionLedger? _transitions;
    private readonly FlowSettings? _flow;
    /// <summary>The time (Unix ms) of each transition the hub has from here or sent here, by record id.</summary>
    private readonly Dictionary<string, long> _knownTransitions = new(StringComparer.Ordinal);

    /// <param name="statePath">This hub's state file, or null to keep it in memory.</param>
    /// <param name="startOver">Forget what the hub was known to have (revision 0, no versions), so the next catch-up
    /// fetches everything again: after mixes.json or play-log.json was damaged, the hub fills in what this PC lost
    /// (the newest version of each playlist still wins).</param>
    /// <param name="transitions">Flow's transitions and their times; null leaves transitions out (records of them are
    /// skipped and none are sent).</param>
    public LibrarySync(MixStore mixes, PlayLog plays, string? statePath, bool startOver = false, TransitionLedger? transitions = null,
        FlowSettings? flow = null)
    {
        _mixes = mixes;
        _plays = plays;
        _statePath = statePath;
        if (transitions is not null && flow is not null)
        {
            _transitions = transitions;
            _flow = flow;
        }
        // Starting over is written at once: the damaged file is set aside (or replaced by its .bak) this run, so the next
        // start sees no problem and would otherwise read the old revision back if the hub isn't reached before then.
        if (startOver) Save();
        else Load();
    }

    /// <summary>The hub revision this PC has seen (0: nothing yet).</summary>
    public long Revision { get; private set; }

    /// <summary>The version (Unix seconds) of each playlist the hub has from here or sent here, by uppercase id.</summary>
    public IReadOnlyDictionary<string, long> Known => _known;

    /// <summary>The time (Unix ms) of each transition the hub has from here or sent here, by record id.</summary>
    public IReadOnlyDictionary<string, long> KnownTransitions => _knownTransitions;

    public void SetRevision(long revision)
    {
        if (revision == Revision) return;
        Revision = revision;
        Save();
    }

    /// <summary>Records from the hub (a catch-up page or another device's change).</summary>
    public void Apply(IEnumerable<SharedRecord> records)
    {
        var plays = new List<PlayLog.Play>();
        var transitions = new List<SharedRecord>();
        var knownChanged = false;
        foreach (var record in records)
        {
            switch (record.Collection)
            {
                case SharedRecords.MixCollection:
                    if (!Guid.TryParse(record.Id, out var id)) continue;
                    if (record.Deleted) _mixes.RemoveRemote(id, DateTimeOffset.FromUnixTimeMilliseconds(record.UpdatedAt));
                    else if (SharedRecords.MixFrom(id, record.Data, record.UpdatedAt) is { } mix) _mixes.ApplyRemote(mix);
                    var key = SharedRecords.MixId(id);
                    var version = record.UpdatedAt / 1000;
                    if (version > _known.GetValueOrDefault(key))
                    {
                        _known[key] = version;
                        knownChanged = true;
                    }
                    break;
                case SharedRecords.PlayCollection:
                    if (!record.Deleted && SharedRecords.PlayFrom(record.Data) is { } play) plays.Add(play);
                    break;
                case TransitionLedger.Collection:
                    if (_transitions is null) continue;
                    transitions.Add(record);
                    if (record.UpdatedAt > _knownTransitions.GetValueOrDefault(record.Id))
                    {
                        _knownTransitions[record.Id] = record.UpdatedAt;
                        knownChanged = true;
                    }
                    break;
                default:
                    continue; // a kind this version doesn't know
            }
        }
        // Into the settings before the hub's times are saved: what the hub has is what this PC has then.
        if (transitions.Count > 0) _transitions!.Apply(_flow!, transitions);
        if (knownChanged) Save();
        if (plays.Count > 0) _plays.MergeRemote(plays);
    }

    /// <summary>Playlists changed or deleted here since the hub last had them, in puts (at most
    /// <see cref="MixesPerPut"/> and about <see cref="BytesPerPut"/> each). A playlist too big for the hub is left out
    /// (<paramref name="tooBig"/> counts them). Call <see cref="Sent"/> after each put.</summary>
    public IReadOnlyList<IReadOnlyList<SharedRecord>> PendingMixes(out int tooBig)
    {
        tooBig = 0;
        var records = new List<(SharedRecord Record, int Size)>();
        foreach (var mix in _mixes.All)
        {
            if (SharedRecords.Version(mix) <= _known.GetValueOrDefault(SharedRecords.MixId(mix.Id))) continue;
            var record = SharedRecords.ForMix(mix);
            var size = record.Data!.ToJsonString().Length;
            if (size > SharedRecords.MaxDataLength)
            {
                tooBig++;
                continue;
            }
            records.Add((record, size));
        }
        foreach (var (id, at) in _mixes.Removed)
        {
            if (_mixes.Get(id) is not null || at.ToUnixTimeSeconds() <= _known.GetValueOrDefault(SharedRecords.MixId(id))) continue;
            records.Add((SharedRecords.Removal(id, at), 0));
        }
        var batches = new List<IReadOnlyList<SharedRecord>>();
        var batch = new List<SharedRecord>();
        var bytes = 0;
        foreach (var (record, size) in records)
        {
            if (batch.Count > 0 && (batch.Count == MixesPerPut || bytes + size > BytesPerPut))
            {
                batches.Add(batch);
                batch = [];
                bytes = 0;
            }
            batch.Add(record);
            bytes += size;
        }
        if (batch.Count > 0) batches.Add(batch);
        return batches;
    }

    /// <summary>Transitions changed or reset here since the hub last had them, in puts (at most
    /// <see cref="TransitionsPerPut"/> and about <see cref="BytesPerPut"/> each). Call <see cref="Sent"/> after each put.</summary>
    public IReadOnlyList<IReadOnlyList<SharedRecord>> PendingTransitions()
    {
        if (_transitions is null) return [];
        var batches = new List<IReadOnlyList<SharedRecord>>();
        var batch = new List<SharedRecord>();
        var bytes = 0;
        foreach (var record in _transitions.Pending(_knownTransitions, _flow!))
        {
            var size = record.Id.Length + (record.Data?.ToJsonString().Length ?? 0);
            if (size > SharedRecords.MaxDataLength) continue;
            if (batch.Count > 0 && (batch.Count == TransitionsPerPut || bytes + size > BytesPerPut))
            {
                batches.Add(batch);
                batch = [];
                bytes = 0;
            }
            batch.Add(record);
            bytes += size;
        }
        if (batch.Count > 0) batches.Add(batch);
        return batches;
    }

    /// <summary>Plays not on the hub yet, in puts of <see cref="PlaysPerPut"/>.</summary>
    public IReadOnlyList<IReadOnlyList<SharedRecord>> PendingPlays() =>
        [.. _plays.Unsynced.Chunk(PlaysPerPut).Select(chunk => (IReadOnlyList<SharedRecord>)[.. chunk.Select(SharedRecords.ForPlay)])];

    /// <summary>The hub has these records now (it took them, or had them already or newer).</summary>
    public void Sent(IEnumerable<SharedRecord> records)
    {
        var knownChanged = false;
        var plays = new List<string>();
        foreach (var record in records)
        {
            if (record.Collection == SharedRecords.PlayCollection)
            {
                plays.Add(record.Id);
                continue;
            }
            if (record.Collection == TransitionLedger.Collection)
            {
                if (record.UpdatedAt <= _knownTransitions.GetValueOrDefault(record.Id)) continue;
                _knownTransitions[record.Id] = record.UpdatedAt;
                knownChanged = true;
                continue;
            }
            if (record.Collection != SharedRecords.MixCollection) continue;
            var version = record.UpdatedAt / 1000;
            if (version <= _known.GetValueOrDefault(record.Id)) continue;
            _known[record.Id] = version;
            knownChanged = true;
        }
        if (knownChanged) Save();
        if (plays.Count > 0) _plays.MarkSynced(plays);
    }

    // MARK: State file: { "revision": n, "mixes": { "UUID": unix seconds }, "transitions": { "song:…": unix ms } }

    private void Load()
    {
        if (_statePath is null || !File.Exists(_statePath)) return;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(_statePath)) is not JsonObject root) return;
            if (root["revision"] is JsonValue r && r.TryGetValue<long>(out var revision)) Revision = revision;
            if (root["mixes"] is JsonObject mixes)
                foreach (var (key, value) in mixes)
                    if (value is JsonValue v && v.TryGetValue<long>(out var version)) _known[key.ToUpperInvariant()] = version;
            if (root["transitions"] is JsonObject transitions)
                foreach (var (key, value) in transitions)
                    if (value is JsonValue v && v.TryGetValue<long>(out var at)) _knownTransitions[key] = at;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Starting over from revision 0 only fetches and sends again what the hub already has.
        }
    }

    private void Save()
    {
        if (_statePath is null) return;
        var mixes = new JsonObject();
        foreach (var (key, version) in _known.OrderBy(p => p.Key, StringComparer.Ordinal)) mixes[key] = version;
        var root = new JsonObject { ["revision"] = Revision, ["mixes"] = mixes };
        if (_transitions is not null)
        {
            // Only what the ledger still keeps: a forgotten removal needs no time.
            foreach (var key in _knownTransitions.Keys.Where(k => !_transitions.Tracks(k)).ToList()) _knownTransitions.Remove(key);
            var transitions = new JsonObject();
            foreach (var (key, at) in _knownTransitions.OrderBy(p => p.Key, StringComparer.Ordinal)) transitions[key] = at;
            root["transitions"] = transitions;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_statePath))!);
            var temp = _statePath + ".tmp";
            File.WriteAllText(temp, root.ToJsonString());
            File.Move(temp, _statePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Kept in memory; the next save tries again.
        }
    }

    /// <summary>A file name for a hub's state: its id when that is plain, else a hash of it.</summary>
    public static string StateFileName(string hubId)
    {
        if (hubId.Length is > 0 and <= 64 && hubId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return $"library-{hubId}.json";
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(hubId));
        return "library-" + Convert.ToHexStringLower(hash.AsSpan(0, 12)) + ".json";
    }
}
