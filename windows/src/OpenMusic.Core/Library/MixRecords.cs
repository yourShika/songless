using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessHubKit/HubMixRecords.swift: Songless playlists as library records (PROTOCOL.md section 7a), one
// `mix` record each, and what doesn't fit into one (the hub takes 512 KiB of data a record) in `mix.part` records sent
// before it. The shapes must stay what the iPhone sends and reads.

/// <summary>The parts of a playlist the hub has, so the ones a new version doesn't use any more can go.</summary>
/// <param name="Songs">How many parts with songs.</param>
public sealed record MixParts(int Songs = 0, bool Cover = false)
{
    public bool IsEmpty => Songs == 0 && !Cover;

    /// <summary>After the hub got or sent this part (<see cref="MixRecords.PartOf"/>).</summary>
    public MixParts Take(string key, bool deleted) =>
        key == "cover" ? this with { Cover = !deleted }
        : int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < MixRecords.MaxParts
            ? this with { Songs = deleted ? Math.Min(Songs, index) : Math.Max(Songs, index + 1) }
            : this;
}

public static class MixRecords
{
    public const string PartCollection = "mix.part";

    /// <summary>Songs go into parts of about this size.</summary>
    internal const int PartData = 400 * 1024;
    /// <summary>Far more than any playlist (some 60,000 songs); past it one isn't shared.</summary>
    internal const int MaxParts = 64;

    /// <summary>A playlist's records in the order they must be sent: the parts first, the <c>mix</c> record last. Null when
    /// it is too large even in parts.</summary>
    /// <param name="madeFrom">The version (Unix seconds) this PC and the hub last had in common; null for none.</param>
    /// <param name="had">The parts the hub has of it; the ones it doesn't need any more are removed.</param>
    /// <param name="gone">The own songs a listener took out (<see cref="OwnPlaylists.ToSend"/>).</param>
    public static List<SharedRecord>? Pack(Mix mix, long? madeFrom = null, MixParts? had = null, IReadOnlyList<string>? gone = null)
    {
        had ??= new MixParts();
        var id = SharedRecords.MixId(mix.Id);
        var updated = SharedRecords.Version(mix) * 1000;
        var whole = SharedRecords.ForMix(mix, madeFrom, gone);
        if (Size(whole.Data!) <= SharedRecords.MaxDataLength) return [.. Surplus(id, had, new MixParts(), updated), whole];

        var used = new MixParts();
        var records = new List<SharedRecord>();
        // Without its cover it may fit; the cover goes ahead on its own.
        var coverApart = mix.Cover is { Length: > 0 };
        if (coverApart)
        {
            var cover = new JsonObject { ["cover"] = Convert.ToBase64String(mix.Cover!) };
            if (Size(cover) <= SharedRecords.MaxDataLength)
            {
                records.Add(new SharedRecord(PartCollection, $"{id}/cover", updated, Data: cover));
                used = used with { Cover = true };
            }
            var bare = SharedRecords.ForMix(mix with { Cover = null }, madeFrom, gone);
            bare.Data!["coverApart"] = true;
            if (Size(bare.Data) <= SharedRecords.MaxDataLength) return [.. records, .. Surplus(id, had, used, updated), bare];
        }

        var parts = new List<JsonArray> { new() };
        var bytes = 0;
        foreach (var track in mix.Tracks)
        {
            var node = SharedRecords.TrackNode(track);
            var length = Size(node) + 1;
            if (length > PartData) return null;
            if (bytes + length > PartData)
            {
                parts.Add(new JsonArray());
                bytes = 0;
            }
            parts[^1].Add((JsonNode)node);
            bytes += length;
        }
        if (parts.Count > MaxParts) return null;
        for (var i = 0; i < parts.Count; i++) records.Add(new SharedRecord(PartCollection, $"{id}/{i}", updated, Data: new JsonObject { ["tracks"] = parts[i] }));
        used = used with { Songs = parts.Count };
        records.AddRange(Surplus(id, had, used, updated));
        // No `title`, so a version of the app that doesn't know parts skips it and keeps the playlist it has.
        var manifest = new JsonObject
        {
            ["name"] = mix.Title,
            ["parts"] = parts.Count,
            ["count"] = mix.Tracks.Count,
            ["created"] = mix.Created.ToUnixTimeMilliseconds(),
            ["updated"] = updated,
        };
        if (mix.About is { } about) manifest["about"] = about;
        if (mix.Pinned is { } pinned) manifest["pinned"] = pinned.ToUnixTimeMilliseconds();
        if (madeFrom is { } version) manifest["base"] = version * 1000;
        if (coverApart) manifest["coverApart"] = true;
        if (gone is { Count: > 0 }) manifest["gone"] = SharedRecords.Ids(gone);
        if (Size(manifest) > SharedRecords.MaxDataLength) return null;
        records.Add(new SharedRecord(SharedRecords.MixCollection, id, updated, Data: manifest));
        return records;
    }

    /// <summary>A deleted playlist's records: its parts go too.</summary>
    public static List<SharedRecord> Removal(Guid id, DateTimeOffset at, MixParts? had = null)
    {
        var removal = SharedRecords.Removal(id, at);
        return [.. Surplus(removal.Id, had ?? new MixParts(), new MixParts(), removal.UpdatedAt), removal];
    }

    /// <summary>The playlist a <c>mix.part</c> record belongs to (its id in uppercase), and which part it is ("0", "1" …,
    /// "cover").</summary>
    public static (string Mix, string Key)? PartOf(SharedRecord record)
    {
        if (record.Collection != PartCollection) return null;
        var mark = record.Id.LastIndexOf('/');
        return mark > 0 ? (record.Id[..mark].ToUpperInvariant(), record.Id[(mark + 1)..]) : null;
    }

    private static IEnumerable<SharedRecord> Surplus(string id, MixParts had, MixParts used, long at)
    {
        for (var i = used.Songs; i < had.Songs; i++) yield return new SharedRecord(PartCollection, $"{id}/{i}", at, Deleted: true);
        if (had.Cover && !used.Cover) yield return new SharedRecord(PartCollection, $"{id}/cover", at, Deleted: true);
    }

    /// <summary>The length of the JSON text, as the hub counts it (bytes, so never less).</summary>
    internal static int Size(JsonNode data) => Encoding.UTF8.GetByteCount(SharedRecords.Text(data));
}

/// <summary>Puts playlists from the hub together again: keeps the parts until their <c>mix</c> record arrives.</summary>
public sealed class MixInbox
{
    /// <summary>Parts by record id ("&lt;playlist&gt;/&lt;index&gt;" or "&lt;playlist&gt;/cover").</summary>
    private readonly Dictionary<string, (long UpdatedAt, JsonObject Data)> _parts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _incomplete = new(StringComparer.Ordinal);

    /// <summary>Playlists whose <c>mix</c> record came without all of its parts (the app was closed in between).</summary>
    public IReadOnlySet<string> Incomplete => _incomplete;

    public enum Outcome
    {
        Mix,
        /// <summary>Songs are missing: ask the hub for everything once more (<see cref="Incomplete"/> has the playlist then).</summary>
        Waiting,
        /// <summary>Not a playlist this version reads.</summary>
        Unreadable,
    }

    /// <param name="MadeFrom">The version (Unix seconds) it was made from, when it says so.</param>
    /// <param name="CoverMissing">Its cover was too large to come along: a device keeps the one it has.</param>
    public sealed record Taken(Outcome Outcome, Mix? Mix = null, long? MadeFrom = null, bool CoverMissing = false)
    {
        /// <summary>The own songs a listener took out of it, as it says (docs/own-files.md).</summary>
        public IReadOnlyList<string> Gone { get; init; } = [];
    }

    public void TakePart(SharedRecord record)
    {
        if (MixRecords.PartOf(record) is not var (mix, key)) return;
        if (record.Deleted) _parts.Remove($"{mix}/{key}");
        else if (record.Data is JsonObject data) _parts[$"{mix}/{key}"] = (record.UpdatedAt, data);
    }

    /// <summary>The playlist of a <c>mix</c> record that isn't a removal.</summary>
    public Taken Take(Guid id, SharedRecord record)
    {
        var key = SharedRecords.MixId(id);
        if (record.Data is not JsonObject data) return new(Outcome.Unreadable);
        var madeFrom = SharedRecords.Long(data["base"]) / 1000;
        var coverApart = data["coverApart"] is JsonValue v && v.TryGetValue<bool>(out var apart) && apart;
        if (SharedRecords.MixFrom(id, data, record.UpdatedAt) is not { } mix)
        {
            if (SharedRecords.String(data["name"]) is not { } name
                || SharedRecords.Long(data["parts"]) is not { } count || count is <= 0 or > MixRecords.MaxParts) return new(Outcome.Unreadable);
            var tracks = new JsonArray();
            for (var i = 0; i < count; i++)
            {
                if (Part($"{key}/{i}", record.UpdatedAt)?["tracks"] is not JsonArray some)
                {
                    _incomplete.Add(key);
                    return new(Outcome.Waiting);
                }
                foreach (var track in some) tracks.Add(track?.DeepClone());
            }
            if (tracks.Count != SharedRecords.Long(data["count"])) return new(Outcome.Unreadable);
            var all = (JsonObject)data.DeepClone();
            all["title"] = name;
            all["tracks"] = tracks;
            if (SharedRecords.MixFrom(id, all, record.UpdatedAt) is not { } joined) return new(Outcome.Unreadable);
            mix = joined;
        }
        if (coverApart && MixStore.Base64(Part($"{key}/cover", record.UpdatedAt)?["cover"]) is { } cover)
        {
            mix = mix with { Cover = cover };
            coverApart = false;
        }
        Forget(key);
        return new(Outcome.Mix, mix, madeFrom, coverApart) { Gone = OwnPlaylists.GoneFrom(data["gone"]) };
    }

    /// <summary>The playlist is here (or gone): its parts aren't needed any more.</summary>
    public void Forget(string mixId)
    {
        _incomplete.Remove(mixId);
        foreach (var key in _parts.Keys.Where(k => k.StartsWith(mixId + "/", StringComparison.Ordinal)).ToList()) _parts.Remove(key);
    }

    /// <summary>Asked the hub for everything and some parts are still missing: their device sends them again when it's back.</summary>
    public void GiveUp() => _incomplete.Clear();

    private JsonObject? Part(string id, long version) => _parts.TryGetValue(id, out var part) && part.UpdatedAt == version ? part.Data : null;
}
