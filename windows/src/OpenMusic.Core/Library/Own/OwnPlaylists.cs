using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnPlaylists.swift. Both run Tests/SonglessLogicTests/Fixtures/own-playlists.json and
// "ownSongs" in mix-merge.json.

/// <summary>An own song of a playlist.</summary>
/// <param name="After">The id of the song before it; null: it is the first.</param>
public sealed record OwnMixSong(Track Track, string? After);

/// <summary>What a device remembers about the own songs of one playlist (<c>mixes-own.json</c>).</summary>
/// <param name="Songs">The own songs that are in it.</param>
/// <param name="Gone">The ones a listener took out, with the time (Unix seconds).</param>
public sealed record OwnMix(IReadOnlyList<OwnMixSong> Songs, IReadOnlyDictionary<string, long> Gone)
{
    public static OwnMix Empty { get; } = new([], new Dictionary<string, long>());
    public bool IsEmpty => Songs.Count == 0 && Gone.Count == 0;
}

/// <summary>
/// The listener's own songs in playlists (docs/own-files.md, "Playlists and older versions"). A Songless from before leaves them
/// out of what it reads and sends the shorter playlist on, so one that is missing says nothing by itself: a song leaves only
/// where a listener took it out, and that is kept apart (<see cref="OwnMix.Gone"/>), never worked out by comparing versions.
/// Only the rules; <see cref="MixStore"/> keeps the file.
/// </summary>
public static class OwnPlaylists
{
    /// <summary>What the id of an own song starts with.</summary>
    public const string IdPrefix = "local:";
    /// <summary>Removals kept of one playlist.</summary>
    public const int MaxGone = 500;

    public static bool IsOwnId(string id) => id.StartsWith(IdPrefix, StringComparison.Ordinal);

    /// <summary>What a playlist with these songs is remembered as. Nothing that is there is gone.</summary>
    public static OwnMix Of(IReadOnlyList<Track> songs, IReadOnlyDictionary<string, long>? gone = null)
    {
        var own = new List<OwnMixSong>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? previous = null;
        foreach (var track in songs)
        {
            if (!seen.Add(track.Id)) continue;
            if (track.IsOwn) own.Add(new OwnMixSong(track, previous));
            previous = track.Id;
        }
        return new OwnMix(own, Trimmed((gone ?? OwnMix.Empty.Gone).Where(g => !seen.Contains(g.Key))));
    }

    /// <summary>The listener changed a playlist here: the own songs that are missing now were taken out.</summary>
    /// <param name="before">The ids of the songs it had.</param>
    public static OwnMix Changed(IEnumerable<string> before, IReadOnlyList<Track> after, IReadOnlyDictionary<string, long> gone, DateTimeOffset now)
    {
        var there = after.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var all = new Dictionary<string, long>(gone, StringComparer.Ordinal);
        foreach (var id in before)
            if (IsOwnId(id) && !there.Contains(id)) all[id] = now.ToUnixTimeSeconds();
        return Of(after, all);
    }

    /// <summary>When the app starts: the songs of a playlist with the own ones that got lost (an older version shortened the file, an
    /// entry couldn't be read, the .bak was used) back behind the song they stood behind. The same list when none is missing.</summary>
    public static IReadOnlyList<Track> Restored(IReadOnlyList<Track> songs, OwnMix own)
    {
        List<Track>? list = null;
        var there = songs.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (track, after) in own.Songs)
        {
            if (own.Gone.ContainsKey(track.Id) || !there.Add(track.Id)) continue;
            list ??= [.. songs];
            var at = after is null ? 0 : list.FindIndex(t => t.Id == after) is >= 0 and var before ? before + 1 : list.Count;
            list.Insert(at, track);
        }
        return list ?? songs;
    }

    /// <summary>A playlist that isn't here comes from the hub (it was deleted, or its file damaged): its songs with the own ones that are
    /// still remembered and that it doesn't say to be taken out. The same list when it lacks none.</summary>
    public static IReadOnlyList<Track> Returned(IReadOnlyList<Track> remote, OwnMix own, IReadOnlyCollection<string> goneThere) =>
        Restored(remote, own with { Songs = [.. own.Songs.Where(s => !goneThere.Contains(s.Track.Id))] });

    /// <summary>Own songs that are here and that a version from the hub neither has nor says to be taken out: they never got
    /// there.</summary>
    public static IReadOnlyList<string> Missing(Mix local, Mix remote, IReadOnlyCollection<string> goneThere)
    {
        var there = remote.Tracks.Select(t => t.Id).Concat(goneThere).ToHashSet(StringComparer.Ordinal);
        return [.. local.Tracks.Where(t => t.IsOwn && !there.Contains(t.Id)).Select(t => t.Id).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Own songs of a version from the hub that aren't here and that nobody took out here: they were lost.</summary>
    public static IReadOnlyList<string> Back(Mix local, Mix remote, IReadOnlyDictionary<string, long> gone)
    {
        var here = local.Tracks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        return [.. remote.Tracks.Where(t => t.IsOwn && !here.Contains(t.Id) && !gone.ContainsKey(t.Id)).Select(t => t.Id).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The songs here with the ones in <paramref name="back"/>, each directly behind the nearest song before it there that is
    /// here (none: at the front).</summary>
    public static IReadOnlyList<Track> Inserted(IReadOnlyList<Track> local, IReadOnlyList<Track> remote, IReadOnlyList<string> back)
    {
        var list = local.ToList();
        var here = local.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var wanted = back.ToHashSet(StringComparer.Ordinal);
        string? previous = null;
        foreach (var track in remote)
        {
            if (!here.Contains(track.Id))
            {
                if (!wanted.Contains(track.Id)) continue;
                list.Insert(previous is null ? 0 : list.FindIndex(t => t.Id == previous) + 1, track);
                here.Add(track.Id);
            }
            previous = track.Id;
        }
        return list;
    }

    /// <summary>The removals after a version from the hub arrived: these and the ones it names, less what is in the playlist now. A
    /// time that is there stays.</summary>
    /// <param name="version">The arriving version, Unix seconds.</param>
    public static OwnMix Arrived(IReadOnlyDictionary<string, long> gone, IEnumerable<string> goneThere, long version, IReadOnlyList<Track> result)
    {
        var all = new Dictionary<string, long>(gone, StringComparer.Ordinal);
        foreach (var id in goneThere.Where(IsOwnId)) all.TryAdd(id, version);
        return Of(result, all);
    }

    /// <summary>What a playlist's record says in <c>gone</c>, sorted; null: nothing, the field is left out.</summary>
    public static IReadOnlyList<string>? ToSend(IReadOnlyDictionary<string, long> gone, IReadOnlyList<Track> songs)
    {
        if (gone.Count == 0) return null;
        var there = songs.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        List<string> ids = [.. gone.Keys.Where(id => !there.Contains(id)).Order(StringComparer.Ordinal)];
        return ids.Count == 0 ? null : ids;
    }

    /// <summary>A record's <c>gone</c>: only ids of own songs count.</summary>
    internal static IReadOnlyList<string> GoneFrom(JsonNode? node) =>
        node is JsonArray list ? [.. list.Select(SharedRecords.String).OfType<string>().Where(IsOwnId).Distinct(StringComparer.Ordinal)] : [];

    /// <summary>The newest <see cref="MaxGone"/>; at the same time the first by id go.</summary>
    private static Dictionary<string, long> Trimmed(IEnumerable<KeyValuePair<string, long>> gone)
    {
        var all = gone.ToList();
        IEnumerable<KeyValuePair<string, long>> kept = all.Count <= MaxGone ? all
            : all.OrderByDescending(g => g.Value).ThenByDescending(g => g.Key, StringComparer.Ordinal).Take(MaxGone);
        return kept.ToDictionary(StringComparer.Ordinal);
    }

    // MARK: mixes-own.json: { "version": 1, "mixes": { "UUID": { "songs": [ { "track": a song as in mixes.json, "after"?: id } ],
    // "gone": { id: Unix seconds } } } }

    internal static string Encode(IReadOnlyDictionary<Guid, OwnMix> mixes)
    {
        var all = new JsonObject();
        foreach (var (id, own) in mixes.OrderBy(m => SharedRecords.MixId(m.Key), StringComparer.Ordinal))
        {
            if (own.IsEmpty) continue;
            var gone = new JsonObject();
            foreach (var (song, at) in own.Gone.OrderBy(g => g.Key, StringComparer.Ordinal)) gone[song] = at;
            all[SharedRecords.MixId(id)] = new JsonObject
            {
                ["gone"] = gone,
                ["songs"] = new JsonArray([.. own.Songs.Select(s =>
                {
                    var node = new JsonObject();
                    if (s.After is not null) node["after"] = s.After;
                    node["track"] = JsonNode.Parse(OpenMusicJson.Serialize(s.Track, OpenMusicJsonContext.Default.Track));
                    return (JsonNode)node;
                })]),
            };
        }
        return new JsonObject { ["mixes"] = all, ["version"] = 1 }.ToJsonString(MixStore.Indented);
    }

    /// <summary>Entries that can't be read are left out. Throws when it isn't such a file at all.</summary>
    internal static (Dictionary<Guid, OwnMix> Mixes, int Skipped) Decode(byte[] bytes)
    {
        if (JsonNode.Parse(bytes) is not JsonObject root) throw new JsonException("not a file about own songs");
        var mixes = new Dictionary<Guid, OwnMix>();
        var skipped = 0;
        foreach (var (key, value) in root["mixes"] as JsonObject ?? [])
        {
            if (!Guid.TryParse(key, out var id) || value is not JsonObject entry)
            {
                skipped++;
                continue;
            }
            var songs = new List<OwnMixSong>();
            foreach (var song in entry["songs"] as JsonArray ?? [])
            {
                if (song is JsonObject node && MixStore.TrackFrom(node["track"]) is { IsOwn: true } track) songs.Add(new OwnMixSong(track, SharedRecords.String(node["after"])));
                else skipped++;
            }
            var gone = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var (song, at) in entry["gone"] as JsonObject ?? [])
            {
                if (IsOwnId(song) && SharedRecords.Long(at) is { } when) gone[song] = when;
                else skipped++;
            }
            mixes[id] = new OwnMix(songs, gone);
        }
        return (mixes, skipped);
    }
}
