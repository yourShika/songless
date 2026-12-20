using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// The artist and album pages across services (port of ArtistHub.swift's finding and merging, and AlbumLinks.swift's
// matching): the same artist or album found on the other services by name, remembered per item and service, and the
// services' lists merged for "All".

/// <summary>What a service has for an item from another service.</summary>
public abstract record LinkLookup<T>
{
    private LinkLookup() { }

    /// <summary>Not asked yet, or the answer is old.</summary>
    public sealed record Unknown : LinkLookup<T>;
    /// <summary>The service doesn't have it.</summary>
    public sealed record Missing : LinkLookup<T>;
    /// <summary>Found; <c>Score</c> says how exactly it agrees (100: the same name).</summary>
    public sealed record Found(T Item, int Score) : LinkLookup<T>;
}

/// <summary>
/// The answers, remembered per item and service (as the iPhone's UserDefaults <c>artistLinks.v1</c> and
/// <c>albumLinks.v1</c>), so a page asks each service once. A found item is asked again after a month, a miss after two
/// days (it may be new there). At most 400 answers, the oldest go first. Use it on the UI thread.
/// </summary>
public sealed class ServiceLinkStore<T> where T : class
{
    private sealed record Entry(T? Item, int Score, DateTimeOffset Date);

    private static readonly TimeSpan FoundLifetime = TimeSpan.FromDays(30), MissLifetime = TimeSpan.FromDays(2);
    private const int Limit = 400;

    private readonly string? _path;
    private readonly JsonTypeInfo<T> _type;
    private readonly TimeProvider _time;
    private Dictionary<string, Entry>? _entries;

    /// <param name="path">The file the answers live in; null keeps them in memory (demo runs, tests).</param>
    public ServiceLinkStore(string? path, JsonTypeInfo<T> type, TimeProvider? time = null)
    {
        _path = path;
        _type = type;
        _time = time ?? TimeProvider.System;
    }

    private static string Key(string id, ProviderId service) => $"{id}>{service.RawValue()}";

    private Dictionary<string, Entry> Load()
    {
        if (_entries is not null) return _entries;
        _entries = [];
        try
        {
            if (_path is not null && File.Exists(_path) && JsonNode.Parse(File.ReadAllText(_path)) is JsonObject root)
            {
                foreach (var (key, value) in root)
                {
                    if (value is not JsonObject o) continue;
                    var item = o["item"] is JsonNode node ? System.Text.Json.JsonSerializer.Deserialize(node, _type) : null;
                    var score = o["score"]?.GetValue<int>() ?? 0;
                    var date = DateTimeOffset.FromUnixTimeMilliseconds((long)((o["date"]?.GetValue<double>() ?? 0) * 1000));
                    _entries[key] = new Entry(item, score, date);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            _entries = [];
        }
        return _entries;
    }

    public LinkLookup<T> Lookup(string id, ProviderId service)
    {
        if (!Load().TryGetValue(Key(id, service), out var entry)) return new LinkLookup<T>.Unknown();
        var age = _time.GetUtcNow() - entry.Date;
        if (entry.Item is null) return age < MissLifetime ? new LinkLookup<T>.Missing() : new LinkLookup<T>.Unknown();
        return age < FoundLifetime ? new LinkLookup<T>.Found(entry.Item, entry.Score) : new LinkLookup<T>.Unknown();
    }

    /// <summary>Remembers the answer and, given <paramref name="back"/> (the item it was found for and the match's id), the
    /// way back.</summary>
    public void Save((T Item, int Score)? match, string id, ProviderId service, (T Item, string MatchId, ProviderId Service)? back = null)
    {
        var all = Load();
        var now = _time.GetUtcNow();
        all[Key(id, service)] = new Entry(match?.Item, match?.Score ?? 0, now);
        if (match is { } m && back is { } b) all[Key(b.MatchId, b.Service)] = new Entry(b.Item, m.Score, now);
        if (all.Count > Limit)
            foreach (var old in all.OrderBy(p => p.Value.Date).Take(all.Count - Limit).Select(p => p.Key).ToList()) all.Remove(old);
        Write(all);
    }

    private void Write(Dictionary<string, Entry> all)
    {
        if (_path is null) return;
        var root = new JsonObject();
        foreach (var (key, entry) in all)
        {
            var o = new JsonObject
            {
                ["score"] = entry.Score,
                ["date"] = entry.Date.ToUnixTimeMilliseconds() / 1000.0,
            };
            if (entry.Item is not null) o["item"] = System.Text.Json.JsonSerializer.SerializeToNode(entry.Item, _type);
            root[key] = o;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString());
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>The same artist on another service, by name.</summary>
public static class ArtistLinks
{
    /// <summary><see cref="Artist.Extra"/> keys (Models.swift's <c>Artist.followersKey</c>, <c>verifiedKey</c>).</summary>
    public const string FollowersKey = "followers", VerifiedKey = "verified";

    /// <summary>How exactly two artist names agree, 0 to 100: 100 the same (case, accents and punctuation aside), 95 the
    /// same without spaces ("AC/DC" and "ACDC"), 85 the same but for "The" or a channel suffix ("ArtistVEVO",
    /// "Artist Official"). Below that they're different artists.</summary>
    public static int Score(string candidate, string name)
    {
        var a = SongMatching.Normalize(name);
        var b = SongMatching.Normalize(candidate);
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 100;
        var ga = a.Replace(" ", "", StringComparison.Ordinal);
        var gb = b.Replace(" ", "", StringComparison.Ordinal);
        if (ga == gb) return 95;
        if (Bare(ga) == Bare(gb) && Bare(ga).Length >= 3) return 85;
        return 0;
    }

    private static string Bare(string glued)
    {
        var s = glued;
        if (s.StartsWith("the", StringComparison.Ordinal) && s.Length > 5) s = s[3..];
        foreach (var suffix in new[] { "official", "vevo", "music", "tv" })
        {
            if (s.EndsWith(suffix, StringComparison.Ordinal) && s.Length > suffix.Length + 2)
            {
                s = s[..^suffix.Length];
                break;
            }
        }
        return s;
    }

    /// <summary>The candidate that is this artist: the closest name, then the verified account, then the most followed,
    /// then the service's own order (it ranks by popularity).</summary>
    public static (Artist Artist, int Score)? Best(IReadOnlyList<Artist> candidates, string name)
    {
        var scored = candidates.Select((a, i) => (Index: i, Artist: a, Score: Score(a.Name, name))).Where(c => c.Score >= 85).ToList();
        if (scored.Count == 0) return null;
        var best = scored
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.Artist.Extra.GetValueOrDefault(VerifiedKey) == "1" ? 1 : 0)
            .ThenByDescending(c => ArtistStats.Followers(c.Artist) ?? -1)
            .ThenBy(c => c.Index)
            .First();
        return (best.Artist, best.Score);
    }
}

/// <summary>The same album on another service: the same name, an artist of the same name and the same number of songs.</summary>
public static class AlbumLinks
{
    public static bool TitleMatches(string a, string b)
    {
        var x = SongMatching.Normalize(a);
        return x.Length > 0 && x == SongMatching.Normalize(b);
    }

    public static bool ArtistMatches(Album candidate, Album album)
    {
        var names = album.Artists.Select(a => a.Name).Where(n => n.Length > 0).ToList();
        if (names.Count == 0 || candidate.Artists.Count == 0) return true;
        return candidate.Artists.Any(c => names.Any(n => ArtistLinks.Score(c.Name, n) >= 85));
    }

    /// <summary>What to search for on the other service: the title and the first artist.</summary>
    public static string Query(Album album) => string.Join(' ', new[] { album.Title }.Concat(album.Artists.Take(1).Select(a => a.Name)));
}

/// <summary>The audience numbers services give for an artist, shown under the name.</summary>
public static class ArtistStats
{
    public sealed record Stat(ProviderId Service, int Count, StatKind Kind);

    public enum StatKind { Followers, MonthlyListeners, Subscribers }

    /// <summary>Followers (SoundCloud's count) or the number in a subtitle such as "3.4M subscribers".</summary>
    public static int? Followers(Artist artist)
    {
        if (artist.Extra.TryGetValue(ArtistLinks.FollowersKey, out var raw) && int.TryParse(raw, CultureInfo.InvariantCulture, out var n)) return n;
        var subtitle = artist.Subtitle?.ToLowerInvariant();
        if (subtitle is null || !new[] { "subscriber", "listener", "audience", "follower" }.Any(w => subtitle.Contains(w, StringComparison.Ordinal))) return null;
        return Number(subtitle);
    }

    /// <summary>The first number in <paramref name="text"/>, with a K, M or B after it ("12.3M", "1,234", "980K").</summary>
    public static int? Number(string text)
    {
        var start = -1;
        for (var i = 0; i < text.Length; i++) if (char.IsDigit(text[i])) { start = i; break; }
        if (start < 0) return null;
        var end = start;
        while (end < text.Length && (char.IsDigit(text[end]) || text[end] is '.' or ',')) end++;
        var digits = text[start..end];
        // "1,234" groups thousands; "1,5" (a decimal comma) has one or two digits after it.
        var comma = digits.LastIndexOf(',');
        if (comma >= 0 && digits.Length - comma - 1 < 3 && !digits.Contains('.', StringComparison.Ordinal))
            digits = digits[..comma] + "." + digits[(comma + 1)..];
        digits = digits.Replace(",", "", StringComparison.Ordinal);
        if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;
        var next = end;
        while (next < text.Length && text[next] == ' ') next++;
        if (next < text.Length)
        {
            value *= text[next] switch
            {
                'k' or 'K' => 1_000,
                'm' or 'M' => 1_000_000,
                'b' or 'B' => 1_000_000_000,
                _ => 1,
            };
        }
        return (int)Math.Min(value, int.MaxValue);
    }

    /// <summary>The service's audience number for the artist, and what it counts; null when it gives none.</summary>
    public static Stat? For(ArtistDetail detail) => For(detail.Artist);

    /// <summary>The same from the artist alone (a card in a list): what its subtitle counts.</summary>
    public static Stat? For(Artist artist)
    {
        var subtitle = artist.Subtitle?.ToLowerInvariant() ?? "";
        if (artist.Extra.TryGetValue(ArtistLinks.FollowersKey, out var raw) && int.TryParse(raw, CultureInfo.InvariantCulture, out var f))
            return new Stat(artist.Provider, f, StatKind.Followers);
        if (Number(subtitle) is not { } n) return null;
        if (subtitle.Contains("monthly", StringComparison.Ordinal) || subtitle.Contains("listener", StringComparison.Ordinal) || subtitle.Contains("audience", StringComparison.Ordinal))
            return new Stat(artist.Provider, n, StatKind.MonthlyListeners);
        if (subtitle.Contains("subscriber", StringComparison.Ordinal)) return new Stat(artist.Provider, n, StatKind.Subscribers);
        if (subtitle.Contains("follower", StringComparison.Ordinal)) return new Stat(artist.Provider, n, StatKind.Followers);
        return null;
    }
}

/// <summary>"All": the services' lists made one, each song or release once.</summary>
public static class ArtistMerge
{
    /// <param name="Track">The copy that plays: from the service the page was opened from when it has the song.</param>
    /// <param name="Services">Every service that lists it.</param>
    public sealed record Song(Track Track, IReadOnlyList<ProviderId> Services, string Key);

    /// <param name="Others">The same release on the other services.</param>
    public sealed record Release(Album Album, IReadOnlyList<Album> Others)
    {
        public int? Year => Album.Year ?? Others.Select(o => o.Year).FirstOrDefault(y => y is not null);
    }

    /// <summary>Same song: the same name and the same kind of recording ("Live" and "Remix" stay apart).</summary>
    public static string SongKey(Track track)
    {
        var parts = SongMatching.Parts(track.Title);
        var name = parts.Base.Length == 0 ? SongMatching.Normalize(track.Title) : parts.Base;
        if (name.Length == 0) return "";
        return name + "|" + string.Join(',', parts.Versions.Select(v => v.RawValue()).Order(StringComparer.Ordinal));
    }

    /// <summary>The top songs of every service in one ranking: a song high on several services comes first (reciprocal
    /// rank), ties in the order the services are given (the page's own service first).</summary>
    public static List<Song> TopSongs(IEnumerable<(ProviderId Service, IReadOnlyList<Track> Tracks)> lists)
    {
        var score = new Dictionary<string, double>();
        var copy = new Dictionary<string, Track>();
        var services = new Dictionary<string, List<ProviderId>>();
        var order = new List<string>();
        foreach (var (service, tracks) in lists)
        {
            var here = new HashSet<string>();
            for (var rank = 0; rank < tracks.Count; rank++)
            {
                var track = tracks[rank];
                var key = SongKey(track);
                if (key.Length == 0 || !here.Add(key)) continue;
                score[key] = score.GetValueOrDefault(key) + 1.0 / (rank + 4);
                if (!services.TryGetValue(key, out var list)) services[key] = list = [];
                list.Add(service);
                if (copy.TryGetValue(key, out var have))
                {
                    if (!have.IsPlayable && track.IsPlayable) copy[key] = track;
                }
                else
                {
                    copy[key] = track;
                    order.Add(key);
                }
            }
        }
        return order.Select((k, i) => (Key: k, Position: i))
            .OrderByDescending(p => score.GetValueOrDefault(p.Key))
            .ThenBy(p => p.Position)
            .Select(p => new Song(copy[p.Key], services.GetValueOrDefault(p.Key) ?? [], p.Key))
            .ToList();
    }

    public static string ReleaseKey(Album album) => SongMatching.Normalize(album.Title);

    /// <summary>Releases from every service, each once (by name) with its copies on the others, newest first where the
    /// year is known. <paramref name="excluding"/>: keys already shown (a release one service calls an album and another
    /// a single).</summary>
    public static List<Release> Releases(IEnumerable<IReadOnlyList<Album>> lists, IReadOnlySet<string>? excluding = null)
    {
        var albums = new List<Album>();
        var others = new List<List<Album>>();
        var index = new Dictionary<string, int>();
        foreach (var list in lists)
        {
            foreach (var album in list)
            {
                var key = ReleaseKey(album);
                if (key.Length == 0 || excluding?.Contains(key) == true) continue;
                if (index.TryGetValue(key, out var i))
                {
                    if (albums[i].Provider != album.Provider && !others[i].Any(o => o.Provider == album.Provider)) others[i].Add(album);
                    continue;
                }
                index[key] = albums.Count;
                albums.Add(album);
                others.Add([]);
            }
        }
        return albums.Select((a, i) => (Release: new Release(a, others[i]), Position: i))
            .OrderByDescending(p => p.Release.Year ?? int.MinValue)
            .ThenBy(p => p.Position)
            .Select(p => p.Release)
            .ToList();
    }

    /// <summary>Similar artists from every service, alternating, each name once, without the artist itself.</summary>
    public static List<Artist> Related(IReadOnlyList<IReadOnlyList<Artist>> lists, string excludingName)
    {
        var seen = new HashSet<string> { SongMatching.Normalize(excludingName) };
        var result = new List<Artist>();
        var longest = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
        for (var i = 0; i < longest; i++)
        {
            foreach (var list in lists)
            {
                if (i >= list.Count) continue;
                var key = SongMatching.Normalize(list[i].Name);
                if (key.Length > 0 && seen.Add(key)) result.Add(list[i]);
            }
        }
        return result;
    }

    public static List<Playlist> Playlists(IEnumerable<IReadOnlyList<Playlist>> lists)
    {
        var seen = new HashSet<string>();
        return lists.SelectMany(l => l).Where(p => seen.Add(p.Id)).ToList();
    }

    /// <summary>A loosely named match ("ArtistVEVO") counts once it shares a song or a release with the page's own service.</summary>
    public static bool SharesMusic(ArtistDetail mine, ArtistDetail theirs)
    {
        var songs = mine.TopTracks.Select(SongKey).ToHashSet();
        var releases = mine.Albums.Concat(mine.Singles).Select(ReleaseKey).ToHashSet();
        return theirs.TopTracks.Any(t => songs.Contains(SongKey(t))) || theirs.Albums.Concat(theirs.Singles).Any(a => releases.Contains(ReleaseKey(a)));
    }
}
