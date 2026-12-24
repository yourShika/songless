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

    /// <summary>What the device a change comes from didn't have of the version before: an app that doesn't know parts skips
    /// a playlist whose songs are in parts, and gets one whose cover is in a part without it.</summary>
    public enum Unseen
    {
        Nothing,
        Cover,
        Songs,
    }

    /// <param name="madeFrom">The version <paramref name="remote"/> was made from. Every app that knows parts says it.</param>
    /// <param name="coverApart"><paramref name="remote"/> says that its cover didn't come along.</param>
    /// <param name="had">What the hub had in parts of the version before.</param>
    public static Unseen UnseenBy(Mix remote, long? madeFrom, bool coverApart, MixParts had)
    {
        if (madeFrom is not null || coverApart) return Unseen.Nothing;
        if (had.Songs > 0) return Unseen.Songs;
        return had.Cover && remote.Cover is not { Length: > 0 } ? Unseen.Cover : Unseen.Nothing;
    }

    /// <param name="known">The version this device and the hub last had in common (0: none yet).</param>
    /// <param name="madeFrom">The version <paramref name="remote"/> was made from, when it says so.</param>
    /// <param name="own">This device sent it itself.</param>
    /// <param name="unseen">What its device didn't have; then it is merged even when nothing changed here, so that isn't
    /// lost.</param>
    public static Arrival ArrivalOf(Mix remote, long? madeFrom, bool own, Mix? local, long known, Unseen unseen = Unseen.Nothing)
    {
        if (local is null || own || known <= 0 || SharedRecords.Version(remote) <= known) return Arrival.Newest;
        if (unseen == Unseen.Nothing && (SharedRecords.Version(local) <= known || madeFrom == SharedRecords.Version(local))) return Arrival.Newest;
        return SameContent(local, remote) && local.Pinned == remote.Pinned ? Arrival.Newest : Arrival.Merge;
    }

    /// <summary>The common version as the device that made <paramref name="remote"/> had it: songs it doesn't have were never
    /// there for it (not removed), and neither was the cover.</summary>
    public static MixSnapshot? BaseFor(MixSnapshot? common, Mix remote, Unseen unseen)
    {
        if (common is null || unseen == Unseen.Nothing) return common;
        if (unseen == Unseen.Songs)
        {
            var there = remote.Tracks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            common = common with { Songs = [.. common.Songs.Where(there.Contains)] };
        }
        return remote.Cover is { Length: > 0 } ? common : common with { Cover = null };
    }

    /// <summary>What a version from the hub does to a playlist that is here, with the listener's own songs in mind
    /// (<see cref="OwnPlaylists"/>, docs/own-files.md).</summary>
    public enum OwnStep
    {
        /// <summary>The rule from before decides: the newer one stays.</summary>
        Newest,
        /// <summary>One playlist from both, counted from <see cref="OwnArrival.Base"/>.</summary>
        Merge,
        /// <summary>The one here stays, but the own songs in <see cref="OwnArrival.Back"/> got lost here and go in again, or the hub's
        /// lacks some of the same version: it goes to the hub as changed now.</summary>
        Insert,
    }

    /// <param name="Missing">Own songs that never got there (<see cref="OwnPlaylists.Missing"/>).</param>
    /// <param name="Back">Own songs that were lost here (<see cref="OwnPlaylists.Back"/>).</param>
    /// <param name="Base">What <see cref="OwnStep.Merge"/> counts from.</param>
    public sealed record OwnArrival(OwnStep Step, IReadOnlyList<string> Missing, IReadOnlyList<string> Back, MixSnapshot? Base = null);

    /// <summary><see cref="ArrivalOf"/> and <see cref="BaseFor"/>, so that no own song leaves only because an app that doesn't know
    /// them was in between.</summary>
    /// <param name="goneThere">The own songs <paramref name="remote"/> says a listener took out.</param>
    /// <param name="gone">The ones taken out here.</param>
    /// <param name="common">The version both had, when it is kept.</param>
    public static OwnArrival OwnArrivalOf(Mix remote, IReadOnlyCollection<string> goneThere, long? madeFrom, bool own, Mix local, long known, MixSnapshot? common,
        IReadOnlyDictionary<string, long> gone, Unseen unseen = Unseen.Nothing)
    {
        var missing = OwnPlaylists.Missing(local, remote, goneThere);
        var back = OwnPlaylists.Back(local, remote, gone);
        if (ArrivalOf(remote, madeFrom, own, local, known, unseen) == Arrival.Merge)
        {
            // Neither ever in common: the ones count as added here, the others as added there.
            var before = BaseFor(common, remote, unseen);
            return new(OwnStep.Merge, missing, back, before is null ? null : before with { Songs = [.. before.Songs.Where(id => !missing.Contains(id) && !back.Contains(id))] });
        }
        if (remote.Updated > local.Updated)
        {
            if (missing.Count == 0) return new(OwnStep.Newest, missing, back);
            // It would simply have been taken: it is, with what never got there.
            var here = MixSnapshot.Of(local);
            return new(OwnStep.Merge, missing, back, here with { Songs = [.. here.Songs.Where(id => !missing.Contains(id))] });
        }
        // This very version, but an app from before gave it to a hub that hadn't it: nobody would send it again.
        var lacksHere = missing.Count > 0 && SharedRecords.Version(remote) == SharedRecords.Version(local);
        return new(back.Count > 0 || lacksHere ? OwnStep.Insert : OwnStep.Newest, missing, back);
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
        // An own song is as this device has it.
        foreach (var track in local.Tracks.Where(t => t.IsOwn)) songs[track.Id] = track;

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

    /// <summary>Dates this far (seconds) ahead of the hub's clock come from a wrong clock.</summary>
    private const long AheadOfHub = 300;

    /// <summary>The version a change made here goes to the hub with. One dated ahead of the hub's clock (this PC's is wrong)
    /// gets the hub's time, or it would win over every later change of the other devices for as long; still later than
    /// <paramref name="known"/>, the version the hub has. All in Unix seconds.</summary>
    public static long VersionToSend(long version, long known, long hubNow) =>
        version > hubNow + AheadOfHub ? Math.Min(version, Math.Max(hubNow, known + 1)) : version;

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

    /// <summary>The version (Unix seconds) that replaced it, when that came from the hub. While the playlist still is that
    /// version, nothing was changed here since.</summary>
    public long? By { get; init; }

    /// <summary>Whole days until it goes for good, at least 1.</summary>
    public int DaysLeft(DateTimeOffset now) => Math.Max(1, (int)Math.Ceiling((KeepFor - (now - At)).TotalDays));

    /// <summary><paramref name="kept"/> without what is older than a month.</summary>
    public static List<KeptMix> Current(IEnumerable<KeptMix> kept, DateTimeOffset now) => [.. kept.Where(k => now - k.At < KeepFor)];

    /// <summary><paramref name="kept"/> with a deleted playlist (once each, its last deletion).</summary>
    public static List<KeptMix> Deleting(Mix mix, IEnumerable<KeptMix> kept, DateTimeOffset now) =>
        [.. Current(kept, now).Where(k => !(k.Reason == KeptReason.Deleted && k.Mix.Id == mix.Id)), new(Guid.NewGuid(), mix, now, KeptReason.Deleted)];

    /// <summary><paramref name="kept"/> with a version that is being replaced by <paramref name="replacement"/>. Nothing is
    /// added when both have the same content, or when <paramref name="mix"/> is itself one of several changes arriving from
    /// the hub (a song at a time): a version from before them was kept a moment ago, and nothing was changed here since.</summary>
    /// <param name="fromHub"><paramref name="replacement"/> is another device's version, or a merge with one.</param>
    public static List<KeptMix> Replacing(Mix mix, Mix replacement, IEnumerable<KeptMix> kept, DateTimeOffset now, bool fromHub)
    {
        var list = Current(kept, now);
        var versions = list.Where(k => k.Reason == KeptReason.Replaced && k.Mix.Id == mix.Id).ToList();
        long? by = fromHub ? SharedRecords.Version(replacement) : null;
        var last = list.FindLastIndex(k => k.Reason == KeptReason.Replaced && k.Mix.Id == mix.Id);
        var goesOn = last >= 0 && list[last].By == SharedRecords.Version(mix);
        if (MixMerge.SameContent(mix, replacement))
        {
            if (goesOn) list[last] = list[last] with { By = by };
            return list;
        }
        if (last >= 0 && (MixMerge.SameContent(list[last].Mix, mix) || (fromHub && goesOn && now - list[last].At < SameChange)))
        {
            list[last] = list[last] with { By = by };
            return list;
        }
        list.Add(new KeptMix(Guid.NewGuid(), mix, now, KeptReason.Replaced) { By = by });
        foreach (var old in versions.Take(versions.Count + 1 - VersionsPerMix)) list.Remove(old);
        return list;
    }

    /// <summary>Deleted playlists, the last deleted first.</summary>
    public static IReadOnlyList<KeptMix> DeletedIn(IEnumerable<KeptMix> kept) => [.. kept.Where(k => k.Reason == KeptReason.Deleted).Reverse()];

    /// <summary>Earlier versions of one playlist, the newest first.</summary>
    public static IReadOnlyList<KeptMix> VersionsOf(Guid id, IEnumerable<KeptMix> kept) =>
        [.. kept.Where(k => k.Reason == KeptReason.Replaced && k.Mix.Id == id).Reverse()];

    // MARK: JSON (the iPhone's shape)

    internal static JsonArray ToNode(IEnumerable<KeptMix> kept) => new([.. kept.Select(k =>
    {
        var node = new JsonObject { ["at"] = MixStore.Iso(k.At) };
        if (k.By is { } by) node["by"] = by;
        node["id"] = k.Id.ToString().ToUpperInvariant();
        node["mix"] = MixStore.ToNode([k.Mix])[0]!.DeepClone();
        node["reason"] = k.Reason == KeptReason.Deleted ? "deleted" : "replaced";
        return (JsonNode)node;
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
            if (MixStore.FromNodeLenient(new JsonArray(mix.DeepClone()), out _) is [var one]) list.Add(new KeptMix(id, one, when, reason.Value) { By = SharedRecords.Long(entry["by"]) });
        }
        return list;
    }
}
