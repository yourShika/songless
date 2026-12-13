using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>
/// Automatic downloads up to a limit: which songs are kept offline, which one is saved next, and which of the songs saved
/// this way go when space is needed. A song the listener downloaded is never touched. Only ids and sizes here; the app
/// brings the songs and saves them. The iPhone's SmartDownloads.swift, with the same cases in <c>smart-downloads.json</c>.
/// </summary>
public static class SmartDownloads
{
    /// <summary>Where the songs come from, as saved in the settings (<c>downloads.smartSources</c>): the queue, the songs
    /// played most lately, Your Mix of the day, the newest liked songs, and the most played, liked and newest songs of chosen
    /// playlists.</summary>
    public const string Next = "next", Played = "played", DailyMix = "dailyMix", Liked = "liked", Playlists = "playlists";
    public static readonly string[] AllSources = [Next, Played, DailyMix, Liked, Playlists];

    /// <summary>Known ones of a saved list, each once, in their fixed order; all of them when nothing was saved.</summary>
    public static IReadOnlyList<string> ReadSources(IEnumerable<string>? saved) => saved is null ? AllSources : [.. AllSources.Where(saved.Contains)];

    /// <summary>The limits to choose from, in GB.</summary>
    public static readonly int[] Limits = [1, 2, 5, 10, 20, 50];
    public const int DefaultLimit = 2;
    public static int Limit(int? saved) => saved is { } limit && Limits.Contains(limit) ? limit : DefaultLimit;

    /// <summary>Songs of the queue that count as coming up.</summary>
    public const int NextSongs = 25;
    /// <summary>Longer ones (mixes, radio shows) aren't saved by themselves.</summary>
    public const double Longest = 1800;
    /// <summary>This much of the disk stays free.</summary>
    public const long Reserve = 2_000_000_000;
    /// <summary>Kept free below the limit, since a song's size is only known once it is there.</summary>
    private const long Slack = 20_000_000;
    /// <summary>Between two songs, in seconds; longer when one has to go for the other, so a full store doesn't keep turning over.</summary>
    public const double Pace = 120, PaceWhenFull = 900;
    /// <summary>After a bot check YouTube is left alone for longer than the listener's own downloads.</summary>
    public const double BotRest = 2 * 3600;
    /// <summary>After Cancel All or Remove All.</summary>
    public const double StopRest = 3600;
    /// <summary>How long a song is left out that can't be saved (no copy, removed, age-restricted), and one the connection
    /// or the service failed.</summary>
    public const double LastingRest = 3 * 86_400, PassingRest = 3 * 3600;

    /// <summary>After a failure that isn't the song's fault: 5 minutes, twice as long each time in a row, at most 2 hours.</summary>
    public static double TroubleRest(int times) => Math.Min(300 * Math.Pow(2, Math.Max(0, Math.Min(times, 10) - 1)), 7200);

    // MARK: Which songs

    /// <summary>The songs played most lately, best first: a play counts half after 30 days, and one play isn't enough.</summary>
    public static List<string> Heard(IEnumerable<(string Id, double At)> plays, double now, int limit = 150)
    {
        var counts = new Dictionary<string, (int Plays, double Score)>(StringComparer.Ordinal);
        foreach (var (id, at) in plays)
        {
            var days = (now - at) / 86_400;
            if (days is < -1 or > 180) continue;
            var known = counts.GetValueOrDefault(id);
            counts[id] = (known.Plays + 1, known.Score + Math.Pow(0.5, Math.Max(0, days) / 30));
        }
        return [.. counts.Where(c => c.Value.Plays > 1).OrderByDescending(c => c.Value.Score).ThenBy(c => c.Key, StringComparer.Ordinal).Take(limit).Select(c => c.Key)];
    }

    /// <summary>A playlist's songs in the order they are worth keeping: played, liked and newest take turns.
    /// <paramref name="songs"/>: as in the playlist, the newest at its end.</summary>
    public static List<string> Playlist(IReadOnlyList<string> songs, IEnumerable<string> heard, IReadOnlySet<string> liked, int limit = 100)
    {
        var here = songs.ToHashSet(StringComparer.Ordinal);
        List<string> newest = [.. songs.Reverse()];
        return [.. Turns([[.. heard.Where(here.Contains)], [.. newest.Where(liked.Contains)], newest]).Take(limit)];
    }

    /// <summary>The lists take turns, each song once.</summary>
    public static List<string> Turns(IReadOnlyList<IReadOnlyList<string>> lists)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var all = new List<string>();
        for (var index = 0; index < lists.Select(l => l.Count).DefaultIfEmpty().Max(); index++)
            foreach (var list in lists)
                if (index < list.Count && seen.Add(list[index])) all.Add(list[index]);
        return all;
    }

    /// <summary>The song the listener chose, for a stand-in: the copy's artist and album links are its own service's and are
    /// left out (iOS <c>Track.chosen</c>).</summary>
    public static Track Chosen(Track track)
    {
        if (track.Extra.GetValueOrDefault("substituteFor") is not { } original || original.IndexOf(':') is not (> 0 and var colon)
            || ProviderIdExtensions.Parse(original[..colon]) is not { } service) return track;
        var own = service == track.Provider;
        return new Track
        {
            ProviderID = original[(colon + 1)..], Provider = service, Title = track.Title, Duration = track.Duration, Artwork = track.Artwork,
            IsExplicit = track.IsExplicit, Artists = own ? track.Artists : [.. track.Artists.Select(a => new ArtistRef(null, a.Name))],
            Album = own || track.Album is null ? track.Album : new AlbumRef(null, track.Album.Title),
            Extra = track.Extra.GetValueOrDefault("webURL") is { } page ? new Dictionary<string, string> { ["webURL"] = page } : new Dictionary<string, string>(),
        };
    }

    // MARK: What to do

    /// <param name="Bytes">Its size, or about its size before it is saved (<see cref="Estimate"/>).</param>
    public sealed record Song(string Id, long Bytes);

    /// <param name="Load">The song to save now.</param>
    /// <param name="Remove">Songs saved by themselves that go first.</param>
    /// <param name="IsFull">Whether something goes for the new song.</param>
    /// <param name="NoSpace">Nothing can be saved because the disk is too full; the limit would allow it.</param>
    public sealed record Plan(string? Load, IReadOnlyList<string> Remove, bool IsFull, bool NoSpace = false);

    /// <summary>About how big a song of this length is (AAC, 128 kbit/s).</summary>
    public static long Estimate(double? seconds) => (long)((seconds ?? 240) * 16_500);

    /// <param name="order">The wanted songs, most wanted first.</param>
    /// <param name="smart">The songs saved by themselves, oldest first.</param>
    /// <param name="manual">Songs the listener downloaded: there already, and they don't count.</param>
    /// <param name="held">Songs that can't go now (playing, next).</param>
    /// <param name="limit">What the songs saved by themselves may take.</param>
    /// <param name="free">What is free on the disk.</param>
    public static Plan Decide(IReadOnlyList<Song> order, IReadOnlyList<Song> smart, IReadOnlySet<string> manual, IReadOnlySet<string> held, long limit, long free)
    {
        var room = Room(smart, limit, free);
        var plan = Decide(order, smart, manual, held, room);
        return plan.Load is null && room < limit ? plan with { NoSpace = Decide(order, smart, manual, held, limit).Load is not null } : plan;
    }

    /// <summary>What all songs saved by themselves may take: the limit, or less when the disk is nearly full.</summary>
    private static long Room(IReadOnlyList<Song> smart, long limit, long free) => Math.Max(0, Math.Min(limit, smart.Sum(s => s.Bytes) + free - Reserve));

    /// <summary>Whether songs have to go at once: they take more than the limit, or too little of the disk is free.</summary>
    public static bool IsOver(IReadOnlyList<Song> smart, IReadOnlySet<string> held, long limit, long free) =>
        smart.Sum(s => s.Bytes) > Room(smart, limit, free) && smart.Any(s => !held.Contains(s.Id));

    /// <summary>The songs that go then, without one being saved: also while saving has to wait (a metered connection, a bot check).</summary>
    public static IReadOnlyList<string> Surplus(IReadOnlyList<Song> order, IReadOnlyList<Song> smart, IReadOnlySet<string> held, long limit, long free)
    {
        var here = smart.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        return Decide([.. order.Where(s => here.Contains(s.Id))], smart, new HashSet<string>(), held, Room(smart, limit, free)).Remove;
    }

    private static Plan Decide(IReadOnlyList<Song> order, IReadOnlyList<Song> smart, IReadOnlySet<string> manual, IReadOnlySet<string> held, long room)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var song in smart) sizes[song.Id] = song.Bytes;
        var used = smart.Sum(s => s.Bytes);
        var keep = new HashSet<string>(StringComparer.Ordinal);
        long sum = 0;
        Song? load = null;
        foreach (var song in order)
        {
            if (manual.Contains(song.Id) || keep.Contains(song.Id)) continue;
            var saved = sizes.TryGetValue(song.Id, out var size);
            if (sum + (saved ? size : song.Bytes + Slack) > room) continue;
            sum += saved ? size : song.Bytes;
            keep.Add(song.Id);
            if (!saved) load ??= song;
        }
        // What isn't wanted any more goes first, the oldest before the others; then the least wanted.
        var wanted = order.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var spare = new Queue<string>(smart.Select(s => s.Id).Where(id => !wanted.Contains(id) && !held.Contains(id))
            .Concat(order.Reverse().Select(s => s.Id).Where(id => sizes.ContainsKey(id) && !keep.Contains(id) && !held.Contains(id))).Distinct(StringComparer.Ordinal));
        var remove = new List<string>();
        var left = used;
        void MakeRoom(long bytes)
        {
            while (left + bytes > room && spare.TryDequeue(out var id))
            {
                remove.Add(id);
                left -= sizes[id];
            }
        }
        MakeRoom(0);
        if (load is null) return new Plan(null, remove, false);
        var before = remove.ToList();
        MakeRoom(load.Bytes);
        return left + load.Bytes <= room ? new Plan(load.Id, remove, remove.Count > before.Count) : new Plan(null, before, false);
    }

    /// <summary>The battery allows it: charging, or neither low (under 30 %) nor saving power. Unknown: yes.</summary>
    public static bool BatteryAllows(double? level, bool charging, bool saving) => charging || (!saving && (level ?? 1) >= 0.3);

    /// <summary>Whether a song failed for good (no copy, removed, age-restricted) rather than because of the connection or
    /// the service.</summary>
    public static bool IsLasting(Exception error) => error is ProviderException { Kind: ProviderErrorKind.Unplayable or ProviderErrorKind.NotFound };

    // MARK: What is remembered

    /// <summary>What automatic downloads remember on this PC (times in Unix seconds). Without it every saved song counts as
    /// the listener's own. Not thread-safe.</summary>
    public sealed class Record
    {
        /// <summary>The songs saved by themselves.</summary>
        [JsonPropertyName("songs")] public List<string> Songs { get; set; } = [];
        /// <summary>Songs the listener removed: not again by themselves.</summary>
        [JsonPropertyName("declined")] public List<string> Declined { get; set; } = [];
        /// <summary>Songs that couldn't be saved, and when they may be tried again.</summary>
        [JsonPropertyName("failed")] public Dictionary<string, double> Failed { get; set; } = [];
        /// <summary>When the last one began.</summary>
        [JsonPropertyName("startedAt")] public double? StartedAt { get; set; }
        /// <summary>Nothing begins before.</summary>
        [JsonPropertyName("restUntil")] public double? RestUntil { get; set; }
        /// <summary>Failures in a row that weren't the song's fault.</summary>
        [JsonPropertyName("troubles")] public int? Troubles { get; set; }

        public void Saved(string id)
        {
            if (!Songs.Contains(id)) Songs.Add(id);
            Failed.Remove(id);
            Troubles = null;
        }

        /// <summary>The listener (or Download Liked Songs, Keep Downloaded) wants these: they aren't ours any more. Returns
        /// whether that changed anything.</summary>
        public bool Claim(IEnumerable<string> ids)
        {
            if (Songs.Count == 0 && Declined.Count == 0) return false;
            var wanted = ids.ToHashSet(StringComparer.Ordinal);
            return Songs.RemoveAll(wanted.Contains) + Declined.RemoveAll(wanted.Contains) > 0;
        }

        /// <summary>The listener removed it.</summary>
        public void Decline(string id)
        {
            Songs.Remove(id);
            Declined.Remove(id);
            Declined.Add(id);
            if (Declined.Count > 500) Declined.RemoveRange(0, Declined.Count - 500);
        }

        /// <summary>Removed to make room: it may come back.</summary>
        public void Dropped(string id) => Songs.Remove(id);

        /// <summary>It couldn't be saved. <paramref name="lasting"/>: because of the song, which is left out for three days.
        /// Otherwise (the connection, the service) everything rests a while, and the song is tried again the same day.</summary>
        public void Fail(string id, bool lasting, double now)
        {
            foreach (var over in Failed.Where(f => f.Value <= now).Select(f => f.Key).ToList()) Failed.Remove(over);
            Failed[id] = now + (lasting ? LastingRest : PassingRest);
            Troubles = lasting ? null : Math.Min(Troubles ?? 0, 100) + 1;
            if (Troubles is { } times) Rest(TroubleRest(times), now);
        }

        /// <summary>Not to be saved by themselves.</summary>
        public bool LeavesOut(string id, double now) => Declined.Contains(id) || Failed.GetValueOrDefault(id) > now;

        public void Rest(double seconds, double now) => RestUntil = Math.Max(RestUntil ?? 0, now + seconds);

        /// <summary>When the next song may begin.</summary>
        public double NextAt(bool isFull) => Math.Max((StartedAt ?? 0) + (isFull ? PaceWhenFull : Pace), RestUntil ?? 0);
    }

    public static string Encode(Record record) => JsonSerializer.Serialize(record, SmartDownloadsJson.Default.Record);

    /// <summary>Throws <see cref="JsonException"/> when it can't be read.</summary>
    public static Record Decode(string json)
    {
        var record = JsonSerializer.Deserialize(json, SmartDownloadsJson.Default.Record) ?? new Record();
        record.Songs ??= [];
        record.Declined ??= [];
        record.Failed ??= [];
        return record;
    }
}

[JsonSerializable(typeof(SmartDownloads.Record))]
internal sealed partial class SmartDownloadsJson : JsonSerializerContext;
