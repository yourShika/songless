using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/MixMerge.swift: changes to one Songless playlist on two devices at once, and the versions
// and playlists that are kept for a month after they went. Both run the cases in Tests/SonglessLogicTests/Fixtures/mix-merge.json.

/// <summary>What a playlist was like the last time a device and the hub had the same version, as little as merging needs.
/// Kept per hub on each device.</summary>
public sealed record MixSnapshot
{
    /// <summary>Unix seconds (<see cref="SharedRecords.Version"/>).</summary>
    public required long Version { get; init; }
    public required string Title { get; init; }
    public string? About { get; init; }
    /// <summary><see cref="Hash"/> of the cover; null: none.</summary>
    public string? Cover { get; init; }
    /// <summary>Unix seconds.</summary>
    public long? Pinned { get; init; }
    /// <summary>The songs' ids, in order.</summary>
    public required IReadOnlyList<string> Songs { get; init; }

    public static MixSnapshot Of(Mix mix) => new()
    {
        Version = SharedRecords.Version(mix),
        Title = mix.Title,
        About = mix.About,
        Cover = Hash(mix.Cover),
        Pinned = mix.Pinned?.ToUnixTimeSeconds(),
        Songs = [.. mix.Tracks.Select(t => t.Id)],
    };

    /// <summary>FNV-1a (64 bit) as 16 hex digits: enough to see whether a cover changed. Null for none.</summary>
    public static string? Hash(byte[]? data)
    {
        if (data is not { Length: > 0 }) return null;
        var hash = 0xcbf2_9ce4_8422_2325UL;
        foreach (var b in data) hash = unchecked((hash ^ b) * 0x0000_0100_0000_01b3UL);
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    internal JsonObject ToNode()
    {
        var node = new JsonObject { ["version"] = Version, ["title"] = Title, ["songs"] = new JsonArray([.. Songs.Select(s => (JsonNode)s)]) };
        if (About is not null) node["about"] = About;
        if (Cover is not null) node["cover"] = Cover;
        if (Pinned is { } pinned) node["pinned"] = pinned;
        return node;
    }

    internal static MixSnapshot? From(JsonNode? data)
    {
        if (data is not JsonObject node || SharedRecords.Long(node["version"]) is not { } version || SharedRecords.String(node["title"]) is not { } title
            || node["songs"] is not JsonArray songs) return null;
        return new MixSnapshot
        {
            Version = version,
            Title = title,
            About = SharedRecords.String(node["about"]),
            Cover = SharedRecords.String(node["cover"]),
            Pinned = SharedRecords.Long(node["pinned"]),
            Songs = [.. songs.Select(SharedRecords.String).OfType<string>()],
        };
    }
}

public static class MixMerge
{
    /// <summary>What a version of a playlist from the hub does to the one here.</summary>
    public enum Arrival
    {
        /// <summary>The newer one stays, as ever (<see cref="MixStore.ApplyRemote"/>).</summary>
        Newest,
        /// <summary>Both were changed since the version they had in common.</summary>
        Merge,
    }

    /// <param name="known">The version this device and the hub last had in common (0: none yet).</param>
    /// <param name="madeFrom">The version <paramref name="remote"/> was made from, when it says so.</param>
    /// <param name="own">This device sent it itself.</param>
    public static Arrival ArrivalOf(Mix remote, long? madeFrom, bool own, Mix? local, long known)
    {
        if (local is null || own || known <= 0 || SharedRecords.Version(local) <= known || SharedRecords.Version(remote) <= known
            || madeFrom == SharedRecords.Version(local)) return Arrival.Newest;
        return SameContent(local, remote) && local.Pinned == remote.Pinned ? Arrival.Newest : Arrival.Merge;
    }

    /// <summary>The same name, description, cover and songs in the same order (pins and dates don't count).</summary>
    public static bool SameContent(Mix a, Mix b) =>
        a.Title == b.Title && (a.About ?? "") == (b.About ?? "") && (a.Cover ?? []).AsSpan().SequenceEqual(b.Cover ?? [])
        && a.Tracks.Select(t => t.Id).SequenceEqual(b.Tracks.Select(t => t.Id));

    /// <summary>
    /// One playlist from two that were changed on different devices since <paramref name="common"/>:
    /// a song removed on either side is gone, songs added on either side are there, once; the order is that of the side
    /// that moved songs (both: the newer one's), and the other side's new songs go behind the song they stood behind
    /// there; name, description, cover and pin come from the side that changed them (both: the newer one).
    /// Without <paramref name="common"/> nothing is known to be removed, so every song of both is kept. The result is
    /// newer than both.
    /// </summary>
    public static Mix Merge(MixSnapshot? common, Mix local, Mix remote, DateTimeOffset now)
    {
        var localIsNewer = SharedRecords.Version(local) > SharedRecords.Version(remote);
        var (newer, older) = localIsNewer ? (local, remote) : (remote, local);
        var newerIds = Unique(newer.Tracks.Select(t => t.Id));
        var olderIds = Unique(older.Tracks.Select(t => t.Id));
        var inNewer = newerIds.ToHashSet(StringComparer.Ordinal);
        var inOlder = olderIds.ToHashSet(StringComparer.Ordinal);
        var commonIds = common is null ? newerIds.Where(inOlder.Contains).ToList() : Unique(common.Songs);
        var inCommon = commonIds.ToHashSet(StringComparer.Ordinal);

        // Who moved songs, judged by the ones all three have.
        bool Everywhere(string id) => inCommon.Contains(id) && inNewer.Contains(id) && inOlder.Contains(id);
        // The newer side leads when it did. Else the older one: either it did, or nobody did, and then what was added
        // later stands behind what was added first.
        var newerLeads = !newerIds.Where(Everywhere).SequenceEqual(commonIds.Where(Everywhere));
        var (lead, other) = newerLeads ? (newerIds, olderIds) : (olderIds, newerIds);
        var (inLead, inOther) = newerLeads ? (inNewer, inOlder) : (inOlder, inNewer);

        // Songs the other side removed leave; songs only the other side added come in.
        var order = lead.Where(id => inOther.Contains(id) || !inCommon.Contains(id)).ToList();
        var placed = order.ToHashSet(StringComparer.Ordinal);
        string? previous = null;
        foreach (var id in other)
        {
            if (placed.Contains(id))
            {
                previous = id;
                continue;
            }
            // In the common version but not in the lead: removed there.
            if (inLead.Contains(id) || inCommon.Contains(id)) continue;
            var at = previous is null ? 0 : order.IndexOf(previous) + 1;
            // Behind the songs the lead added in the same place.
            while (at < order.Count && !inOther.Contains(order[at])) at++;
            order.Insert(at, id);
            placed.Add(id);
            previous = id;
        }

        var songs = new Dictionary<string, Track>(StringComparer.Ordinal);
        foreach (var track in newer.Tracks) songs.TryAdd(track.Id, track);
        foreach (var track in older.Tracks) songs.TryAdd(track.Id, track);

        // Fields this version doesn't know how to merge come from the newer side.
        var merged = newer with
        {
            Tracks = [.. order.Select(id => songs[id])],
            Created = local.Created < remote.Created ? local.Created : remote.Created,
            Updated = Later(local.Updated > remote.Updated ? local.Updated : remote.Updated, now),
        };
        if (common is null) return merged with { About = newer.About ?? older.About, Cover = newer.Cover ?? older.Cover };
        if (newer.Title == common.Title) merged = merged with { Title = older.Title };
        if ((newer.About ?? "") == (common.About ?? "")) merged = merged with { About = older.About };
        if (MixSnapshot.Hash(newer.Cover) == common.Cover) merged = merged with { Cover = older.Cover };
        if (newer.Pinned?.ToUnixTimeSeconds() == common.Pinned) merged = merged with { Pinned = older.Pinned };
        return merged;
    }

    /// <summary>Now in whole seconds, but at least a second after <paramref name="previous"/>: the hub compares whole
    /// seconds, and a change in the same second as the version it has (or with a clock that is behind) would not count as
    /// newer.</summary>
    public static DateTimeOffset Later(DateTimeOffset previous, DateTimeOffset now) =>
        DateTimeOffset.FromUnixTimeSeconds(Math.Max(now.ToUnixTimeSeconds(), previous.ToUnixTimeSeconds() + 1));

    private static List<string> Unique(IEnumerable<string> ids) => [.. ids.Distinct(StringComparer.Ordinal)];
}

public enum KeptReason
{
    Deleted,
    Replaced,
}

/// <summary>A playlist that was deleted, or a version of one that was replaced by another device's change, a merge or a
/// restored backup. Kept on this PC for a month, for Recently Deleted and Restore Earlier Version. Saved as JSON like the
/// playlists (<c>mixes-kept.json</c>), the oldest first.</summary>
public sealed record KeptMix(Guid Id, Mix Mix, DateTimeOffset At, KeptReason Reason)
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    /// <summary>Earlier versions kept of one playlist.</summary>
    public const int VersionsPerMix = 10;
    /// <summary>Changes arriving this close together replace one version, not one each: what was there before them is kept.</summary>
    public static readonly TimeSpan SameChange = TimeSpan.FromMinutes(10);

    /// <summary>Whole days until it goes for good, at least 1.</summary>
    public int DaysLeft(DateTimeOffset now) => Math.Max(1, (int)Math.Ceiling((KeepFor - (now - At)).TotalDays));

    /// <summary><paramref name="kept"/> without what is older than a month.</summary>
    public static List<KeptMix> Current(IEnumerable<KeptMix> kept, DateTimeOffset now) => [.. kept.Where(k => now - k.At < KeepFor)];

    /// <summary><paramref name="kept"/> with a deleted playlist (once each, its last deletion).</summary>
    public static List<KeptMix> Deleting(Mix mix, IEnumerable<KeptMix> kept, DateTimeOffset now) =>
        [.. Current(kept, now).Where(k => !(k.Reason == KeptReason.Deleted && k.Mix.Id == mix.Id)), new(Guid.NewGuid(), mix, now, KeptReason.Deleted)];

    /// <summary><paramref name="kept"/> with a version that is being replaced by <paramref name="replacement"/>. Nothing is
    /// added when both have the same content, or when a version of the playlist was kept a moment ago (a song at a time
    /// arriving from another device), unless <paramref name="always"/> (it holds changes made here).</summary>
    public static List<KeptMix> Replacing(Mix mix, Mix replacement, IEnumerable<KeptMix> kept, DateTimeOffset now, bool always = false)
    {
        var list = Current(kept, now);
        if (MixMerge.SameContent(mix, replacement)) return list;
        var versions = list.Where(k => k.Reason == KeptReason.Replaced && k.Mix.Id == mix.Id).ToList();
        if (versions.Count > 0)
        {
            if (MixMerge.SameContent(versions[^1].Mix, mix)) return list;
            if (!always && now - versions[^1].At < SameChange) return list;
        }
        list.Add(new KeptMix(Guid.NewGuid(), mix, now, KeptReason.Replaced));
        foreach (var old in versions.Take(versions.Count + 1 - VersionsPerMix)) list.Remove(old);
        return list;
    }

    /// <summary>Deleted playlists, the last deleted first.</summary>
    public static IReadOnlyList<KeptMix> DeletedIn(IEnumerable<KeptMix> kept) => [.. kept.Where(k => k.Reason == KeptReason.Deleted).Reverse()];

    /// <summary>Earlier versions of one playlist, the newest first.</summary>
    public static IReadOnlyList<KeptMix> VersionsOf(Guid id, IEnumerable<KeptMix> kept) =>
        [.. kept.Where(k => k.Reason == KeptReason.Replaced && k.Mix.Id == id).Reverse()];

    // MARK: JSON (the iPhone's shape)

    internal static JsonArray ToNode(IEnumerable<KeptMix> kept) => new([.. kept.Select(k => (JsonNode)new JsonObject
    {
        ["at"] = MixStore.Iso(k.At),
        ["id"] = k.Id.ToString().ToUpperInvariant(),
        ["mix"] = MixStore.ToNode([k.Mix])[0]!.DeepClone(),
        ["reason"] = k.Reason == KeptReason.Deleted ? "deleted" : "replaced",
    })]);

    /// <summary>Entries that can't be read are left out.</summary>
    internal static List<KeptMix> FromNode(JsonArray array)
    {
        var list = new List<KeptMix>();
        foreach (var entry in array.OfType<JsonObject>())
        {
            KeptReason? reason = SharedRecords.String(entry["reason"]) switch { "deleted" => KeptReason.Deleted, "replaced" => KeptReason.Replaced, _ => null };
            if (reason is null || !Guid.TryParse(SharedRecords.String(entry["id"]), out var id)
                || !DateTimeOffset.TryParse(SharedRecords.String(entry["at"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)
                || entry["mix"] is not JsonObject mix) continue;
            if (MixStore.FromNodeLenient(new JsonArray(mix.DeepClone()), out _) is [var one]) list.Add(new KeptMix(id, one, when, reason.Value));
        }
        return list;
    }
}
